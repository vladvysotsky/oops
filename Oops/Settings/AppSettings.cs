using System.Text.Json;
using System.Text.Json.Serialization;
using Oops.Core;

namespace Oops.Settings;

public sealed class AppSettings
{
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Язык интерфейса: «auto» (по языку Windows), «ru» или «en».
    /// См. <see cref="Core.L10n"/>.
    /// </summary>
    public string Language { get; set; } = Core.L10n.Auto;

    /// <summary>
    /// Тема оформления: «auto» (по системе), «light» или «dark».
    /// См. <see cref="Core.ThemePref"/> и <see cref="Oops.UI.Theme"/>.
    /// </summary>
    public string Theme { get; set; } = Core.ThemePref.Auto;

    /// <summary>
    /// Мастер первого запуска уже показывали.
    ///
    /// Автозапуска здесь намеренно НЕТ: единственный источник правды —
    /// запись в реестре (<see cref="Autostart"/>). Инсталлятор создаёт её сам,
    /// по галочке в мастере установки, а настройки при первом сохранении
    /// затирали её значением по умолчанию (false) — галочку приходилось
    /// ставить заново руками.
    /// </summary>
    public bool FirstRunCompleted { get; set; } = false;

    /// <summary>Сколько секунд бездействия обнуляют набранный буфер.</summary>
    public int BufferIdleTimeoutSeconds { get; set; } = 30;

    /// <summary>Сколько секунд следующее нажатие продолжает расширять ту же область.</summary>
    public int ExpandWindowSeconds { get; set; } = 2;

    /// <summary>
    /// Печатать результат строго по одному символу. Медленно (фраза в тридцать
    /// символов переписывается около секунды вместо десятков миллисекунд), зато
    /// переживает приёмники, которые теряют события из batched SendInput —
    /// такое встречается в Electron и браузерных полях ввода.
    /// </summary>
    public bool CharByCharTyping { get; set; } = false;

    /// <summary>
    /// Версия, о которой человеку уже рассказали в окне «Что нового».
    ///
    /// Пусто — программу поставили только что: тогда окно не показываем, там
    /// своё дело делает мастер первого запуска.
    /// </summary>
    public string LastSeenVersion { get; set; } = string.Empty;

    /// <summary>
    /// Подробный лог в %AppData%\Oops\logs. Выключен по умолчанию: нужен
    /// только для разбора «перестало работать». По нему нельзя узнать,
    /// какие буквы и цифры нажимали (см. Log.DescribeKey).
    /// </summary>
    public bool VerboseLog { get; set; } = false;

    /// <summary>
    /// Пропускать слова, которые и так выглядят настоящими словами своего
    /// языка: «password» внутри русской фразы остаётся «password», а не
    /// превращается в «зфыыцщкв».
    ///
    /// Выключать имеет смысл, только если модель ошиблась и хоткей молчит там,
    /// где не должен: тогда конвертируется всё подряд, как раньше.
    /// </summary>
    public bool SmartWordSelection { get; set; } = true;

    /// <summary>Проверять обновления на GitHub при запуске (не чаще раза в сутки).</summary>
    public bool AutoCheckUpdates { get; set; } = true;

    /// <summary>Когда последний раз проверяли обновления.</summary>
    public DateTime LastUpdateCheckUtc { get; set; } = DateTime.MinValue;

    public HotkeyConfig ConvertHotkey { get; set; } = HotkeyConfig.Default;
    public HotkeyConfig ChangeCaseHotkey { get; set; } = HotkeyConfig.ChangeCaseDefault;

    /// <summary>
    /// Локальный перевод выделения или набранного текста. Работает только
    /// когда скачаны модели — без них хоткей сообщает об этом и предлагает
    /// их скачать, а не молчит.
    /// </summary>
    public HotkeyConfig TranslateHotkey { get; set; } = HotkeyConfig.TranslateDefault;

    /// <summary>Перевод включён пользователем (модели скачаны и не удалены).</summary>
    public bool TranslationEnabled { get; set; } = false;

    /// <summary>
    /// Голосовой ввод: нажали — говорите, нажали ещё раз — текст печатается.
    /// Как и перевод, работает только со скачанной моделью.
    /// </summary>
    public HotkeyConfig VoiceHotkey { get; set; } = HotkeyConfig.VoiceDefault;

    /// <summary>
    /// Замена в выделенном тексте: открывает диалог поиска и замены, в том
    /// числе по регулярному выражению.
    /// </summary>
    public HotkeyConfig ReplaceHotkey { get; set; } = HotkeyConfig.ReplaceDefault;

    /// <summary>Список сниппетов: выбрать и вставить, не помня сокращения.</summary>
    public HotkeyConfig SnippetsHotkey { get; set; } = HotkeyConfig.SnippetsDefault;

    /// <summary>Модель распознавания речи, см. <see cref="Core.VoiceModel"/>.</summary>
    public string VoiceModel { get; set; } = Core.VoiceModel.OpenAi;

    /// <summary>Максимальная длина одной записи, секунд.</summary>
    public int VoiceMaxSeconds { get; set; } = 120;

    /// <summary>
    /// Печатать расшифровку по ходу речи, не дожидаясь конца фразы.
    ///
    /// Whisper распознаёт кусок целиком и может передумать насчёт уже
    /// сказанного, поэтому текст в поле иногда переписывается — на медленной
    /// машине это заметно. Выключите, если мельтешение мешает: тогда текст
    /// появится один раз, после повторного нажатия хоткея.
    /// </summary>
    public bool VoiceLiveText { get; set; } = true;

    /// <summary>
    /// О каких соседних переключателях уже предупредили. Предупреждаем один раз:
    /// кто-то держит обе программы сознательно, и окно при каждом входе в
    /// систему превратилось бы в наказание за это.
    /// </summary>
    public List<string> RivalsWarned { get; set; } = new();

    /// <summary>
    /// Между какими раскладками переводить — их HKL, как их отдаёт
    /// <see cref="Oops.Core.SystemLayouts"/>. Пусто или раскладку удалили из
    /// Windows — берётся пара по умолчанию (английская и русская, см.
    /// <see cref="Oops.Core.LayoutPair.Choose"/>).
    /// </summary>
    public string LayoutFirst { get; set; } = string.Empty;
    public string LayoutSecond { get; set; } = string.Empty;

    /// <summary>
    /// Сниппеты: сокращение → текст. Обычным текстом, решение автора: это то,
    /// что человек вписал сам, а не перехваченный набор, так что правилу
    /// «набранное не попадает на диск» оно не противоречит. Шифровать средствами
    /// Windows смысла мало — расшифровывает та же учётная запись, то есть и любая
    /// программа, запущенная от неё, — а перенести файл на другую машину стало бы
    /// нельзя.
    /// </summary>
    public List<Oops.Core.Snippet> Snippets { get; set; } = new();

    /// <summary>
    /// Поля, которых эта версия не знает, — чтобы записать их обратно как были.
    ///
    /// Без этого любая СТАРАЯ версия, запущенная хоть раз, тихо стирала новые
    /// настройки: при каждом старте программа пересохраняет файл (запоминает
    /// версию для «Что нового»), а незнакомое поле при чтении отбрасывается.
    /// Так пропали сниппеты, заведённые в 2.4.0: после локальной сборки или
    /// автозапуска установленной 2.3 файл переписала версия, не знавшая слова
    /// Snippets. Помогает с этой версии и дальше — уже вышедшим её не дать.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Unknown { get; set; }

    private static string FilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Oops", "settings.json");

    /// <summary>
    /// Почему настройки не прочитались, если файл был. Заполняется при загрузке
    /// и показывается один раз при старте: молча вернуть дефолты — значит отобрать
    /// у человека настроенные хоткеи без единого слова, и он решит, что программа
    /// сломалась сама.
    /// </summary>
    [JsonIgnore]
    public string? LoadError { get; private set; }

    public static AppSettings Load() => Load(FilePath);

    /// <summary>
    /// Читает настройки. Нечитаемый файл НЕ остаётся на месте под дефолтами:
    /// первое же сохранение затёрло бы его, и всё, что в нём было, — сниппеты,
    /// хоткеи — пропало бы без следа. Он откладывается рядом с датой в имени, а
    /// вместо него берётся копия с прошлого сохранения, если она читается.
    /// </summary>
    public static AppSettings Load(string path)
    {
        if (!File.Exists(path)) return new AppSettings();

        var (settings, error) = TryRead(path);
        if (settings != null) return settings;

        try { File.Copy(path, UnreadableCopyPath(path), overwrite: false); } catch { }

        var (backup, _) = TryRead(BackupPath(path));
        if (backup != null)
        {
            backup.LoadError = error;
            return backup;
        }
        return new AppSettings { LoadError = error };
    }

    private static (AppSettings? Settings, string? Error) TryRead(string path)
    {
        try
        {
            if (!File.Exists(path)) return (null, "no file");
            var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path));
            if (s == null) return (null, "settings file is empty");
            s.Sanitize();
            Log.Write($"настройки прочитаны: сниппетов {s.Snippets.Count}");
            return (s, null);
        }
        catch (Exception ex)
        {
            return (null, ex.Message);
        }
    }

    /// <summary>Предыдущее сохранение: восстановить, если основной файл испорчен.</summary>
    public static string BackupPath(string path) => path + ".bak";

    private static string UnreadableCopyPath(string path)
        => Path.ChangeExtension(path, null) + $".unreadable-{DateTime.Now:yyyyMMdd-HHmmss}.json";

    /// <summary>
    /// Чинит настройки из старых/битых файлов, чтобы хоткей не «молчал»:
    ///   - null после десериализации (свойства не было в старом файле) → дефолт;
    ///   - Alt+Shift → дефолт: это системный шорткат смены раскладки Windows,
    ///     он перехватывается системой и до нашего хука в рабочем виде не доходит.
    /// </summary>
    private void Sanitize()
    {
        RivalsWarned ??= new();
        LayoutFirst ??= string.Empty;
        LayoutSecond ??= string.Empty;
        Snippets ??= new();
        Snippets.RemoveAll(s => s == null);
        foreach (var snippet in Snippets)
        {
            snippet.Trigger ??= string.Empty;
            snippet.Text ??= string.Empty;
        }

        ConvertHotkey = Fix(ConvertHotkey, HotkeyConfig.Default);
        ChangeCaseHotkey = Fix(ChangeCaseHotkey, HotkeyConfig.ChangeCaseDefault);
        TranslateHotkey = Fix(TranslateHotkey, HotkeyConfig.TranslateDefault);
        VoiceHotkey = Fix(VoiceHotkey, HotkeyConfig.VoiceDefault);
        ReplaceHotkey = Fix(ReplaceHotkey, HotkeyConfig.ReplaceDefault);
        SnippetsHotkey = Fix(SnippetsHotkey, HotkeyConfig.SnippetsDefault);

        // Совпавшие сочетания = второй хоткей мёртв: App проверяет их по
        // порядку и до второго сравнения не доходит вообще — «никакой
        // реакции» и ни одного признака причины.
        if (ConvertHotkey.SameCombo(ChangeCaseHotkey))
        {
            ChangeCaseHotkey = HotkeyConfig.ChangeCaseDefault;
            if (ConvertHotkey.SameCombo(ChangeCaseHotkey))
                ConvertHotkey = HotkeyConfig.Default;
        }
        if (TranslateHotkey.SameCombo(ConvertHotkey) || TranslateHotkey.SameCombo(ChangeCaseHotkey))
            TranslateHotkey = HotkeyConfig.TranslateDefault;
        if (VoiceHotkey.SameCombo(ConvertHotkey) || VoiceHotkey.SameCombo(ChangeCaseHotkey)
            || VoiceHotkey.SameCombo(TranslateHotkey))
            VoiceHotkey = HotkeyConfig.VoiceDefault;
        if (ReplaceHotkey.SameCombo(ConvertHotkey) || ReplaceHotkey.SameCombo(ChangeCaseHotkey)
            || ReplaceHotkey.SameCombo(TranslateHotkey) || ReplaceHotkey.SameCombo(VoiceHotkey))
            ReplaceHotkey = HotkeyConfig.ReplaceDefault;
        if (SnippetsHotkey.SameCombo(ConvertHotkey) || SnippetsHotkey.SameCombo(ChangeCaseHotkey)
            || SnippetsHotkey.SameCombo(TranslateHotkey) || SnippetsHotkey.SameCombo(VoiceHotkey)
            || SnippetsHotkey.SameCombo(ReplaceHotkey))
            SnippetsHotkey = HotkeyConfig.SnippetsDefault;

        if (BufferIdleTimeoutSeconds < 5) BufferIdleTimeoutSeconds = 30;
        if (ExpandWindowSeconds < 1) ExpandWindowSeconds = 2;
        VoiceModel = Core.VoiceModel.Sanitize(VoiceModel);
        if (VoiceMaxSeconds < 10 || VoiceMaxSeconds > 600) VoiceMaxSeconds = 120;

        // Мусор из старого файла (null или неизвестное значение) не должен
        // ронять окно на первой же попытке применить тему.
        Theme = Core.ThemePref.Sanitize(Theme);

        static HotkeyConfig Fix(HotkeyConfig? h, HotkeyConfig fallback)
        {
            if (h == null) return fallback;
            bool isAltShift = h.Alt && h.Shift && !h.Ctrl && !h.Win;
            if (isAltShift) return fallback;
            // Сочетание без единой клавиши сработать не может — только молчать.
            if (!h.Ctrl && !h.Shift && !h.Alt && !h.Win && h.Key == 0) return fallback;
            return h;
        }
    }

    /// <summary>
    /// Сохраняет настройки. Возвращает текст ошибки, если не удалось, — раньше
    /// отказ проглатывался, и человек закрывал окно в уверенности, что хоткеи
    /// переназначены, а после перезапуска получал прежние.
    /// </summary>
    public string? Save() => Save(FilePath);

    /// <summary>
    /// Пишет через временный файл и подмену, а прежнюю версию оставляет рядом
    /// (<see cref="BackupPath"/>). File.WriteAllText сначала обрезает файл, потом
    /// пишет: оборви процесс посередине — установщик при обновлении как раз
    /// завершает программу принудительно — и на диске остаётся огрызок, который
    /// не прочитается, а следующее сохранение запишет поверх него дефолты.
    /// </summary>
    public string? Save(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
            var temp = path + ".tmp";
            File.WriteAllText(temp, json);
            if (File.Exists(path)) File.Replace(temp, path, BackupPath(path), ignoreMetadataErrors: true);
            else File.Move(temp, path);
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /// <summary>Куда пишутся настройки — чтобы показать путь в сообщении об ошибке.</summary>
    public static string Location => FilePath;
}
