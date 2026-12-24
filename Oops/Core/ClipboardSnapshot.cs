using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace Oops.Core;

/// <summary>
/// Снимок буфера обмена: всё содержимое целиком, а не один текст.
///
/// Чтобы узнать выделение, приходится послать Ctrl+C, и приложение затирает
/// то, что человек копировал раньше. Возвращался только обычный текст: снимок
/// экрана, файлы из проводника и таблица из Excel после нажатия хоткея
/// пропадали. Поэтому копируем байты каждого формата напрямую через Win32 —
/// Clipboard из WinForms понимает только знакомые ему типы.
///
/// Вызывать из потока с циклом сообщений (UI): владелец буфера может отдавать
/// данные по запросу.
/// </summary>
public sealed class ClipboardSnapshot
{
    private const uint CF_TEXT = 1, CF_BITMAP = 2, CF_METAFILEPICT = 3, CF_OEMTEXT = 7,
        CF_DIB = 8, CF_PALETTE = 9, CF_UNICODETEXT = 13, CF_ENHMETAFILE = 14, CF_DIBV5 = 17;
    private const uint GMEM_MOVEABLE = 0x0002;

    /// <summary>
    /// Форматы OLE — указатели на живой объект приложения, а не данные. После
    /// чужого Ctrl+C объекта уже нет, и возвращать такой указатель опасно.
    /// </summary>
    private static readonly HashSet<string> LiveObjects = new(StringComparer.OrdinalIgnoreCase)
    {
        "DataObject", "Ole Private Data", "Embed Source", "Embedded Object",
        "Link Source", "Link Source Descriptor", "Object Descriptor",
    };

    /// <summary>
    /// Пометки «не в историю Win+V и не в облако»: возвращаем то, что там уже
    /// было, и второй раз записывать это некуда.
    /// </summary>
    private static readonly string[] Exclusions =
    {
        "ExcludeClipboardContentFromMonitorProcessing",
        "CanIncludeInClipboardHistory",
        "CanUploadToCloudClipboard",
    };

    private readonly List<(uint Format, byte[] Data)> _items = new();

    private ClipboardSnapshot() { }

    /// <summary>В буфере не было ничего, что можно вернуть.</summary>
    public bool IsEmpty => _items.Count == 0;

    /// <summary>
    /// Снимок или null, если буфер занят другой программой. null — не «пусто»:
    /// раньше эти случаи не различались, и содержимое терялось.
    /// </summary>
    public static ClipboardSnapshot? Take()
    {
        if (!Open(IntPtr.Zero)) return null;
        try
        {
            var snapshot = new ClipboardSnapshot();
            bool text = false, image = false;
            uint format = 0;
            while ((format = EnumClipboardFormats(format)) != 0)
            {
                // Windows сама достраивает родственные форматы (Unicode ↔ ANSI,
                // DIB ↔ DIBV5) и перечисляет их ПОСЛЕ исходного. Хватает
                // первого из семейства, а второй снимок экрана весил бы ещё
                // десятки мегабайт.
                if (format is CF_TEXT or CF_OEMTEXT && IsClipboardFormatAvailable(CF_UNICODETEXT)) continue;
                if (format == CF_UNICODETEXT) { if (text) continue; text = true; }
                if (format is CF_DIB or CF_DIBV5) { if (image) continue; image = true; }
                if (!IsPlainMemory(format)) continue;

                var data = Read(format);
                if (data != null) snapshot._items.Add((format, data));
            }
            return snapshot;
        }
        finally { CloseClipboard(); }
    }

    /// <summary>Возвращает содержимое. false — буфер занят, вернуть не удалось.</summary>
    public bool Restore()
    {
        // Владелец обязателен: после OpenClipboard(NULL) + EmptyClipboard
        // SetClipboardData отказывает. Окно можно сразу уничтожить — данные
        // к тому моменту уже принадлежат системе.
        var owner = new NativeWindow();
        try
        {
            owner.CreateHandle(new CreateParams());
            if (!Open(owner.Handle)) return false;
            try
            {
                if (!EmptyClipboard()) return false;
                bool ok = true;
                foreach (var (format, data) in _items) ok &= Write(format, data);
                if (!IsEmpty)
                    foreach (var name in Exclusions)
                        Write(RegisterClipboardFormat(name), new byte[4]);
                return ok;
            }
            finally { CloseClipboard(); }
        }
        finally { owner.DestroyHandle(); }
    }

    /// <summary>Лежит ли за форматом обычная память, которую можно скопировать.</summary>
    private static bool IsPlainMemory(uint format)
    {
        // Описатели GDI и форматы, которые рисует сам владелец.
        if (format is CF_BITMAP or CF_METAFILEPICT or CF_PALETTE or CF_ENHMETAFILE) return false;
        if (format is >= 0x0080 and <= 0x008E) return false;
        if (format is >= 0x0200 and <= 0x03FF) return false;
        if (format < 0xC000) return true;

        var name = new StringBuilder(256);
        return GetClipboardFormatName(format, name, name.Capacity) == 0
            || !LiveObjects.Contains(name.ToString());
    }

    private static byte[]? Read(uint format)
    {
        var handle = GetClipboardData(format);
        if (handle == IntPtr.Zero) return null;
        var size = (ulong)GlobalSize(handle);
        if (size == 0 || size > int.MaxValue) return null;
        var source = GlobalLock(handle);
        if (source == IntPtr.Zero) return null;
        try
        {
            var data = new byte[(int)size];
            Marshal.Copy(source, data, 0, data.Length);
            return data;
        }
        finally { GlobalUnlock(handle); }
    }

    private static bool Write(uint format, byte[] data)
    {
        if (format == 0) return false;
        var handle = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)(uint)data.Length);
        if (handle == IntPtr.Zero) return false;
        var target = GlobalLock(handle);
        if (target == IntPtr.Zero) { GlobalFree(handle); return false; }
        Marshal.Copy(data, 0, target, data.Length);
        GlobalUnlock(handle);

        // После удачи память принадлежит системе, освобождать её нельзя.
        if (SetClipboardData(format, handle) != IntPtr.Zero) return true;
        GlobalFree(handle);
        return false;
    }

    /// <summary>Буфер открывает кто-то один; занят он обычно на миллисекунды.</summary>
    private static bool Open(IntPtr owner)
    {
        for (int attempt = 0; attempt < 20; attempt++)
        {
            if (OpenClipboard(owner)) return true;
            Thread.Sleep(10);
        }
        Log.Write("буфер обмена занят другой программой");
        return false;
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(IntPtr hWndNewOwner);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool CloseClipboard();
    [DllImport("user32.dll", SetLastError = true)] private static extern bool EmptyClipboard();
    [DllImport("user32.dll", SetLastError = true)] private static extern uint EnumClipboardFormats(uint format);
    [DllImport("user32.dll")] private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr GetClipboardData(uint format);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetClipboardData(uint format, IntPtr handle);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterClipboardFormat(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetClipboardFormatName(uint format, StringBuilder name, int capacity);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalLock(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalUnlock(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern UIntPtr GlobalSize(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalFree(IntPtr handle);
}
