using System.Text;

namespace Oops.Core;

/// <summary>
/// Подробный лог — только для разбора «программа вдруг перестала работать».
///
/// **Набранный текст в лог НЕ ПОПАДАЕТ НИКОГДА — и коды клавиш тоже.** До 2.4.5
/// сюда писался код каждой клавиши, «без символов». Но код буквы и цифры и
/// ЕСТЬ символ (VK 0x41 — это «A»), Shift стоял рядом, и по такому логу
/// читалось всё набранное, включая пароли, — а настройки просили приложить его
/// к публичному сообщению о проблеме. Теперь по коду пишутся только
/// модификаторы и F-клавиши, любая другая — словом «клавиша».
///
/// По умолчанию выключен. Включается в настройках, пишется в
/// %AppData%\Oops\logs, старые файлы удаляются.
/// </summary>
public static class Log
{
    private static readonly object Gate = new();
    private static StreamWriter? _writer;
    private static string? _path;

    /// <summary>Лог включён и пишется.</summary>
    public static bool Enabled { get; private set; }

    /// <summary>Папка с логами — её открывают кнопкой из настроек.</summary>
    public static string Directory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Oops", "logs");

    /// <summary>Файл текущей сессии, если лог включён.</summary>
    public static string? CurrentFile => _path;

    /// <summary>
    /// Потолок одного файла. Хук пишет строку на каждое нажатие: за рабочий
    /// день это десятки тысяч строк, и без потолка лог съедал бы диск ровно у
    /// того человека, который включил его, чтобы помочь.
    /// </summary>
    private const long MaxBytes = 8L * 1024 * 1024;

    /// <summary>Сколько файлов храним — остальные удаляются при старте.</summary>
    private const int KeepFiles = 5;

    public static void Start()
    {
        lock (Gate)
        {
            if (Enabled) return;
            try
            {
                System.IO.Directory.CreateDirectory(Directory);
                Cleanup();
                _path = Path.Combine(Directory,
                    $"diag-{DateTime.Now:yyyyMMdd-HHmmss}.log");
                _writer = new StreamWriter(_path, append: true, Encoding.UTF8) { AutoFlush = true };
                Enabled = true;
            }
            catch
            {
                // Не смогли писать лог — это не повод не запускаться.
                _writer = null;
                _path = null;
                Enabled = false;
                return;
            }
        }

        Write("=== лог включён, oops " + UpdateService.CurrentVersion);
        Write("Windows: " + Environment.OSVersion.VersionString
              + ", процессоров: " + Environment.ProcessorCount);
    }

    public static void Stop()
    {
        lock (Gate)
        {
            if (!Enabled) return;
            try { _writer?.WriteLine(Stamp() + "=== лог выключен"); _writer?.Dispose(); } catch { }
            _writer = null;
            Enabled = false;
        }
    }

    /// <summary>Одна строка в лог. Ничего не делает, когда лог выключен.</summary>
    public static void Write(string message)
    {
        if (!Enabled) return;
        lock (Gate)
        {
            if (_writer == null) return;
            try
            {
                _writer.WriteLine(Stamp() + message);
                if (_writer.BaseStream.Length > MaxBytes)
                {
                    _writer.WriteLine(Stamp() + "=== файл вырос до потолка, лог остановлен");
                    _writer.Dispose();
                    _writer = null;
                    Enabled = false;
                }
            }
            catch { }
        }
    }

    /// <summary>
    /// Нажатие. Строка на клавишу пишется, только когда в ней есть модификатор
    /// или F-клавиша. Обычный набор — одной строкой раз в несколько секунд:
    /// по отдельным строкам были бы видны длина пароля и ритм печати, а для
    /// разбора довольно знать, что клавиши до программы доходят.
    /// </summary>
    public static void Key(int vk, bool ctrl, bool alt, bool shift, bool win, bool repeat)
    {
        if (!Enabled) return;
        var line = DescribeKey(vk, ctrl, alt, shift, win);
        if (line == null) Rarely("клавиши доходят, идёт набор");
        else Write("нажатие: " + line + (repeat ? " (автоповтор)" : ""));
    }

    /// <summary>
    /// Что можно написать о нажатии, или null, если это обычный набор.
    ///
    /// Код самой клавиши не раскрывается даже под Ctrl и Alt. Залипший
    /// модификатор — одна из поломок, ради которых лог и включают, и тогда
    /// «Ctrl+клавиша» — это на самом деле набираемый текст; а Ctrl+Alt (AltGr)
    /// и Alt с цифрами печатают символы и без всяких поломок.
    /// </summary>
    public static string? DescribeKey(int vk, bool ctrl, bool alt, bool shift, bool win)
    {
        // Shift сам по себе — это заглавная буква, то есть тот же набор.
        bool shiftKey = vk is 0x10 or 0xA0 or 0xA1;
        bool named = IsNamed(vk) && !(shiftKey && !ctrl && !alt && !win);
        if (!named && !ctrl && !alt && !win) return null;

        var line = new StringBuilder();
        if (ctrl) line.Append("Ctrl+");
        if (alt) line.Append("Alt+");
        if (shift) line.Append("Shift+");
        if (win) line.Append("Win+");
        return line.Append(KeyName(vk)).ToString();
    }

    /// <summary>Код — только для клавиш, которые ничего не печатают.</summary>
    public static string KeyName(int vk) => IsNamed(vk) ? $"VK 0x{vk:X2}" : "клавиша";

    /// <summary>Модификаторы и F1–F24.</summary>
    private static bool IsNamed(int vk) =>
        vk is >= 0x10 and <= 0x12 or >= 0xA0 and <= 0xA5 or 0x5B or 0x5C
           or >= 0x70 and <= 0x87;

    /// <summary>
    /// То, что повторяется на каждое нажатие, — не чаще раза в десять секунд.
    /// </summary>
    public static void Rarely(string message)
    {
        if (!Enabled) return;
        lock (Gate)
        {
            var now = DateTime.UtcNow;
            if (message == _rareMessage && now - _rareUtc < TimeSpan.FromSeconds(10)) return;
            _rareMessage = message;
            _rareUtc = now;
        }
        Write(message);
    }

    private static string? _rareMessage;
    private static DateTime _rareUtc;

    /// <summary>
    /// Удаляет логи версий до 2.4.5: по ним читается набранный текст. Вызывается
    /// при каждом старте, даже если лог выключен, — файлы остались у тех, кто
    /// включал его раньше, а старую сборку могли запустить и после обновления.
    /// </summary>
    public static void DeleteOldKeyLogs() => DeleteOldKeyLogs(Directory);

    public static void DeleteOldKeyLogs(string directory)
    {
        try
        {
            if (!System.IO.Directory.Exists(directory)) return;
            foreach (var file in System.IO.Directory.GetFiles(directory, "oops-*.log"))
                try { File.Delete(file); } catch { }
        }
        catch { }
    }

    private static string Stamp() => DateTime.Now.ToString("HH:mm:ss.fff") + "  ";

    /// <summary>Оставляем последние файлы, остальные удаляем.</summary>
    private static void Cleanup()
    {
        try
        {
            var files = new DirectoryInfo(Directory)
                .GetFiles("diag-*.log")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Skip(KeepFiles - 1);
            foreach (var file in files) file.Delete();
        }
        catch { }
    }
}
