namespace Oops.Core;

/// <summary>Какой моделью распознавать речь. В настройках — строкой, как и тема.</summary>
public static class VoiceModel
{
    /// <summary>Whisper от OpenAI: почти сто языков, но тяжёлая и небыстрая.</summary>
    public const string OpenAi = "openai";

    /// <summary>TinyASR от Telegram: лёгкая и быстрая; русский, английский, украинский.</summary>
    public const string Telegram = "telegram";

    /// <summary>Порядок — как в переключателе настроек.</summary>
    public static readonly string[] All = { OpenAi, Telegram };

    public static string Sanitize(string? value) => All.Contains(value) ? value! : OpenAi;
}

/// <summary>Распознавание одной записи, от начала речи до итогового текста.</summary>
public interface IVoiceSession
{
    /// <summary>Как часто имеет смысл спрашивать промежуточный текст.</summary>
    int TickMilliseconds { get; }

    /// <summary>Весь текст на текущий момент; дальше он может уточниться.</summary>
    /// <param name="wav">Вся запись с начала, а не только новое.</param>
    Task<string> PartialAsync(byte[] wav, CancellationToken ct);

    /// <summary>Итоговый текст всей записи.</summary>
    Task<string> FinishAsync(byte[] wav);
}
