using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Oops.Core;

/// <summary>
/// Читает выделенный в активном окне текст.
///
/// Единственное место в программе, которое касается буфера обмена, и только на
/// ЧТЕНИЕ: Windows не даёт другого универсального способа узнать выделение.
/// Наш результат в clipboard никогда не пишется — он печатается эмуляцией
/// клавиатуры поверх выделения.
///
/// Факт копирования определяем по системному счётчику буфера обмена
/// (`GetClipboardSequenceNumber`): он растёт только когда кто-то реально
/// записал данные. Это надёжный положительный сигнал, в отличие от «очистили
/// и посмотрели, появился ли текст» — при пустом выделении или медленном
/// приложении такая проверка давала ложный результат.
///
/// Прежнее содержимое буфера обмена восстанавливается сразу, с форматами
/// исключения из истории Win+V и облачного clipboard.
/// </summary>
internal static class SelectionReader
{
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();

    /// <summary>
    /// Возвращает выделенный текст или null, если выделения нет.
    /// Вызывать только из UI-потока (Clipboard требует STA).
    /// </summary>
    /// <param name="stillThere">
    /// Активно ли ещё нужное окно. Снимок буфера обмена может занять время, и
    /// Ctrl+C не должен уйти в другое.
    /// </param>
    public static string? TryRead(Func<bool> stillThere)
    {
        // Не смогли сохранить прежнее содержимое — не посылаем и Ctrl+C: он бы
        // его затёр. Лучше промолчать один раз, чем потерять скопированное.
        var previous = ClipboardSnapshot.Take();
        if (previous == null || !stillThere()) return null;

        uint seqBefore = GetClipboardSequenceNumber();
        Sender.SendCtrlKey('C');

        string? selection = null;
        var deadline = DateTime.UtcNow.AddMilliseconds(400);
        while (DateTime.UtcNow < deadline)
        {
            Application.DoEvents();
            System.Threading.Thread.Sleep(10);
            if (GetClipboardSequenceNumber() == seqBefore) continue;

            // Счётчик сдвинулся — приложение положило данные. Даём ему мгновение
            // дописать форматы, затем читаем.
            System.Threading.Thread.Sleep(20);
            try
            {
                if (Clipboard.ContainsText())
                {
                    var t = Clipboard.GetText();
                    if (!string.IsNullOrEmpty(t)) selection = t;
                }
            }
            catch { }
            break;
        }

        // Возвращаем прежнее содержимое. Если счётчик не менялся, буфер обмена
        // не трогали вообще — и не трогаем (иначе затрём скопированную картинку).
        if (GetClipboardSequenceNumber() != seqBefore && !previous.Restore())
            Log.Write("прежнее содержимое буфера обмена вернуть не удалось");

        return selection;
    }
}
