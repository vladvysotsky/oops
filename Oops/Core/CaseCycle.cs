using System.Globalization;

namespace Oops.Core;

/// <summary>
/// Регистр выделенного текста по кругу, как Shift+F3 в Word:
/// ПРИВЕТ → привет → ПРИВЕТ → Привет, привет → ПРИВЕТ → привет → Привет.
///
/// Первые два шага — переключить и вернуть, третий — заглавной остаётся только
/// первая буква всего куска. Дальше круг повторяется.
///
/// К набранному тексту не относится: там повторное нажатие расширяет область
/// (<see cref="ScopeEditor"/>), а у выделения границу человек уже показал.
/// </summary>
public sealed class CaseCycle
{
    /// <summary>
    /// Сколько ещё узнаём свой текст, выделенный заново. Дольше нельзя: такое же
    /// слово в другом месте начало бы круг с середины.
    /// </summary>
    private static readonly TimeSpan Remember = TimeSpan.FromSeconds(10);

    private string[] _variants = Array.Empty<string>();
    private int _step;
    private DateTime _lastUtc;

    /// <summary>Что напечатали последним; переводы строк — одним символом.</summary>
    public string Current { get; private set; } = string.Empty;

    /// <summary>Выделен текст: начинаем круг или продолжаем, если это наш же результат.</summary>
    public string Start(string selection, DateTime nowUtc)
    {
        var text = Normalize(selection);
        if (_variants.Length == 0 || text != Current || nowUtc - _lastUtc > Remember)
        {
            var first = ScopeEditor.ToggleCase(text);
            var lower = text.ToLowerInvariant();
            _variants = new[] { first, first == lower ? text.ToUpperInvariant() : lower, Sentence(text) };
            _step = 0;
            Current = text;
        }
        // Менять нечего — отдаём как было, вместе с переводами строк.
        var next = Next(nowUtc);
        return next == text ? selection : next;
    }

    /// <summary>
    /// Следующий вид. Совпавшие с текущим пропускаем: у «а» заглавная буква и
    /// ВЕРХНИЙ регистр — одно и то же, и нажатие выглядело бы пропавшим.
    /// </summary>
    public string Next(DateTime nowUtc)
    {
        _lastUtc = nowUtc;
        for (int i = 0; i < _variants.Length; i++)
        {
            var next = _variants[_step];
            _step = (_step + 1) % _variants.Length;
            if (next != Current) return Current = next;
        }
        return Current;
    }

    public static string Sentence(string text)
    {
        var chars = text.ToLowerInvariant().ToCharArray();
        int first = Array.FindIndex(chars, char.IsLetter);
        if (first >= 0) chars[first] = char.ToUpperInvariant(chars[first]);
        return new string(chars);
    }

    /// <summary>
    /// Чем заменить один вид текста на другой, когда каретка стоит сразу за ним:
    /// сколько стереть и что напечатать. Совпадающее начало не трогаем.
    ///
    /// null — стирать вслепую нельзя: один Backspace там убирает не один символ.
    /// Это эмодзи и составные буквы, а ещё отступы — редакторы кода съедают их
    /// целой ступенью, и мы стёрли бы чужой текст перед своим.
    /// </summary>
    public static (int Erase, string Text)? Rewrite(string from, string to)
    {
        if (from.Length != to.Length) return null;
        int common = 0;
        while (common < from.Length && from[common] == to[common]) common++;

        for (int i = common; i < from.Length; i++)
        {
            char c = from[i];
            if (c is ' ' or '\t' && i > 0 && from[i - 1] == '\n') return null;
            if (c == '\n') continue;
            if (char.IsControl(c) || char.IsSurrogate(c)) return null;
            if (char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark
                or UnicodeCategory.EnclosingMark or UnicodeCategory.Format) return null;
        }
        return (from.Length - common, to[common..]);
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');
}
