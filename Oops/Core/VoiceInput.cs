using System.Text;
using Whisper.net;

namespace Oops.Core;

/// <summary>
/// Голосовой ввод: распознавание речи целиком на машине — моделью OpenAI
/// (whisper.cpp) или Telegram (<see cref="TinyAsr"/>), на выбор человека.
///
/// Как и перевод, ничего никуда не отправляет. Записанный звук существует
/// только в памяти и только до конца распознавания.
///
/// Модель Whisper тяжёлая (полгигабайта), поэтому <see cref="WhisperFactory"/>
/// создаётся один раз и живёт до выхода: пересоздавать её на каждое нажатие
/// значило бы ждать несколько секунд перед каждой фразой.
/// </summary>
public static class VoiceInput
{
    private static readonly object Gate = new();
    private static WhisperFactory? _factory;
    private static int _passes;         // сколько проходов сейчас считает на _factory
    private static bool _unloadPending; // выгрузить, когда они закончатся
    private static string _model = VoiceModel.OpenAi;

    /// <summary>Выбранная модель. Смена выгружает прежнюю из памяти.</summary>
    public static string Model
    {
        get => _model;
        set
        {
            if (_model == value) return;
            _model = value;
            Unload();
        }
    }

    /// <summary>Модель скачана, и её есть чем запустить.</summary>
    public static bool IsReady(string model) =>
        IsAvailable(model) && ModelStore.IsInstalled(ModelCatalog.VoicePackage(model));

    /// <summary>Есть ли в этой сборке движок для модели.</summary>
    public static bool IsAvailable(string model) => model != VoiceModel.Telegram || TinyAsr.IsAvailable;

    public static Task EnsureModelAsync(string model,
        IProgress<ModelProgress>? progress = null, CancellationToken ct = default) =>
        ModelStore.EnsureAsync(ModelCatalog.VoicePackage(model), progress, ct);

    public static void RemoveModel(string model)
    {
        if (model == _model || model == VoiceModel.Telegram) Unload();
        ModelStore.Remove(ModelCatalog.VoicePackage(model));
    }

    /// <summary>
    /// Начинает распознавание одной записи. Модель грузится сразу, в фоне, — пока
    /// человек произносит первые слова.
    /// </summary>
    /// <param name="languages">
    /// На каких языках могут говорить («en,ru») — для модели Telegram: ей язык
    /// надо назвать. Whisper определяет его сам.
    /// </param>
    public static IVoiceSession StartSession(string languages) =>
        _model == VoiceModel.Telegram ? new TinyAsr.Session(languages) : new WhisperSession();

    /// <summary>
    /// Whisper не умеет продолжать: каждый проход разбирает запись с начала. Всё,
    /// что здесь есть, — про то, чтобы такой проход стоил дешевле.
    /// </summary>
    private sealed class WhisperSession : IVoiceSession
    {
        /// <summary>
        /// По умолчанию whisper.cpp берёт не больше четырёх потоков. Логических
        /// ядер вдвое больше настоящих, а лишние потоки только мешают друг другу.
        /// </summary>
        private static readonly int Threads =
            Math.Clamp(Environment.ProcessorCount / 2, Math.Min(4, Environment.ProcessorCount), 8);

        /// <summary>Окно Whisper: 30 секунд — это 1500 отсчётов, 50 на секунду.</summary>
        private const int FullContext = 1500;
        private const int MinContext = 768;
        private const int BytesPerSecond = Recorder.SampleRate * 2;

        /// <summary>
        /// Меньше букв — языку не верим: на тишине Whisper выдумывает короткие
        /// фразы вроде «Thanks for watching», и язык у них случайный.
        /// </summary>
        private const int LettersToTrustLanguage = 25;

        /// <summary>Язык, услышанный на стольких секундах, уже не перепроверяем.</summary>
        private const int SureSeconds = 10;

        private string? _language;   // язык записи, когда он уже ясен
        private int _trustedUntil;   // до какой длины записи ему верить

        public WhisperSession() => _ = Task.Run(() =>
        {
            try { Factory(); }
            catch { /* скажет настоящий проход */ }
        });

        public int TickMilliseconds => 1000;

        public Task<string> PartialAsync(byte[] wav, CancellationToken ct) => RunAsync(wav, partial: true, ct);

        public Task<string> FinishAsync(byte[] wav) => RunAsync(wav, partial: false, default);

        /// <summary>
        /// Язык определяется автоматически: человек, который переключает
        /// раскладку по десять раз в час, говорит на обоих языках, и спрашивать
        /// его перед каждой фразой — худшее, что можно сделать. Но определение
        /// стоит лишнего прогона по полному окну — дороже самого черновика, —
        /// поэтому на каждом проходе не повторяется. Но по первым словам легко
        /// ошибиться, и ошибка испортила бы всю диктовку: язык, услышанный на
        /// коротком начале, перепроверяем, когда запись выросла вчетверо.
        /// </summary>
        private async Task<string> RunAsync(byte[] wav, bool partial, CancellationToken ct)
        {
            var factory = Acquire();
            try { return await PassAsync(factory, wav, partial, ct).ConfigureAwait(false); }
            finally { Release(); }
        }

        private async Task<string> PassAsync(WhisperFactory factory, byte[] wav, bool partial, CancellationToken ct)
        {
            string? known = wav.Length <= _trustedUntil ? _language : null;
            var builder = factory.CreateBuilder()
                .WithThreads(Threads)
                .WithLanguage(known ?? "auto");

            // Whisper всегда разбирает окно в 30 секунд, даже если сказано два
            // слова. Для черновика окно сужаем по длине записи; итоговый проход —
            // с полным: точность важнее, а он один.
            int context = Math.Max(MinContext, (wav.Length / BytesPerSecond + 3) * 50);
            if (partial && context < FullContext) builder = builder.WithAudioContextSize(context);

            await using var processor = builder.Build();
            using var audio = new MemoryStream(wav);
            var text = new StringBuilder();
            string? heard = null;
            await foreach (var segment in processor.ProcessAsync(audio, ct).ConfigureAwait(false))
            {
                text.Append(segment.Text);
                heard ??= segment.Language;
            }

            var clean = CleanText(text.ToString());
            if (known == null && clean.Count(char.IsLetter) >= LettersToTrustLanguage && !string.IsNullOrEmpty(heard))
            {
                _language = heard;
                _trustedUntil = wav.Length >= SureSeconds * BytesPerSecond ? int.MaxValue : wav.Length * 4;
            }
            return clean;
        }
    }

    /// <summary>
    /// Чистит расшифровку от служебных пометок движка.
    ///
    /// Whisper обозначает НЕ-речь текстом в квадратных скобках: на тишине он
    /// выдаёт «[BLANK_AUDIO]», на музыке «[MUSIC]», и всё это уезжало прямо в
    /// поле ввода — человек получал «[BLANK_AUDIO]» вместо своей фразы.
    /// В настоящей речи квадратных скобок не бывает, поэтому убираем их все.
    ///
    /// Круглые скобки трогаем осторожнее: «(смех)» — пометка, а «(два)» вполне
    /// может быть сказано. Убираем только когда вся расшифровка целиком и есть
    /// одна такая скобка.
    /// </summary>
    public static string CleanText(string raw)
    {
        var text = System.Text.RegularExpressions.Regex.Replace(raw, @"\[[^\]]*\]", " ");

        // Пробелы схлопываем: сегменты Whisper приходят с ведущим пробелом, на
        // стыке они складываются в двойные, а на месте вырезанных пометок
        // остаются дыры.
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim();

        if (System.Text.RegularExpressions.Regex.IsMatch(text, @"^\([^)]*\)$"))
            return string.Empty;

        return text;
    }

    /// <summary>
    /// Выгружает модель из памяти — она занимает сотни мегабайт. Если на ней ещё
    /// считают, выгрузка ждёт конца прохода: освободить память под работающим
    /// нативным кодом — уронить всю программу.
    /// </summary>
    public static void Unload()
    {
        lock (Gate)
        {
            _unloadPending = _passes > 0;
            if (!_unloadPending) DisposeFactory();
        }
        TinyAsr.Kill();
    }

    private static WhisperFactory Acquire()
    {
        lock (Gate)
        {
            var factory = Factory();
            _passes++;
            return factory;
        }
    }

    private static void Release()
    {
        lock (Gate)
        {
            if (--_passes > 0 || !_unloadPending) return;
            _unloadPending = false;
            DisposeFactory();
        }
    }

    private static void DisposeFactory()
    {
        _factory?.Dispose();
        _factory = null;
    }

    private static WhisperFactory Factory()
    {
        lock (Gate)
        {
            if (_factory != null) return _factory;
            if (!IsReady(VoiceModel.OpenAi)) throw new InvalidOperationException(L10n.T("voice.err.noModel"));

            var path = ModelStore.PathTo(ModelCatalog.Voice, ModelCatalog.Voice.Files[0]);
            return _factory = WhisperFactory.FromPath(path);
        }
    }
}
