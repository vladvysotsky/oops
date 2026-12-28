using System.Diagnostics;
using System.Text;

namespace Oops.Core;

/// <summary>
/// Модель Telegram (TinyASR). Работает в отдельной программе oops-tinyasr.exe
/// (папка tinyasr в репозитории): мы шлём ей звук, она отвечает текстом.
///
/// Отдельной — по двум причинам. TinyASR под GPL, а oops под MIT: две
/// программы, говорящие через канал, остаются каждая под своей лицензией. И
/// сбой в чужом нативном коде не роняет процесс, который держит хук клавиатуры.
///
/// Программа живёт между фразами: модель загружена, и ждать её не надо. Звук и
/// текст идут только по каналам, на диск не попадает ничего. Умрёт oops —
/// закроется канал, и она выйдет сама.
/// </summary>
internal static class TinyAsr
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Process? _process;

    /// <summary>Дольше не считает даже десятиминутная запись на слабой машине.</summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(3);

    private const int MaxAnswer = 16 * 1024 * 1024;

    public static string HelperPath => Path.Combine(AppContext.BaseDirectory, "oops-tinyasr.exe");

    /// <summary>Нет её только в своей сборке без Rust, см. tools/build-tinyasr.ps1.</summary>
    public static bool IsAvailable => File.Exists(HelperPath);

    /// <summary>
    /// Одна запись. Уже отправленный звук второй раз не шлём: программа помнит
    /// его сама и разбирает только новое — в этом весь выигрыш перед Whisper.
    /// </summary>
    internal sealed class Session : IVoiceSession
    {
        private readonly string _languages;
        private int _sent;                  // сколько байт звука уже у программы
        private Process? _owner;            // кому отправляли: после сбоя это будет другой процесс

        public Session(string languages)
        {
            _languages = languages;
            // Грузим модель, пока человек произносит первые слова.
            _ = Task.Run(async () =>
            {
                try { await Locked(p => Task.FromResult(string.Empty)).ConfigureAwait(false); }
                catch { /* скажет настоящий проход */ }
            });
        }

        /// <summary>Чаще, чем у Whisper: считается только новое.</summary>
        public int TickMilliseconds => 300;

        public Task<string> PartialAsync(byte[] wav, CancellationToken ct) =>
            Locked(p => SendAsync(p, 'A', wav), ct);

        public async Task<string> FinishAsync(byte[] wav)
        {
            try { return await Locked(p => SendAsync(p, 'F', wav)).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException)
            {
                // Программа упала посреди записи. Звук весь у нас — запускаем
                // её заново и отдаём целиком: сказанное терять нельзя.
                Log.Write("распознавание: перезапуск после сбоя: " + ex.GetType().Name);
                return await Locked(p => SendAsync(p, 'F', wav)).ConfigureAwait(false);
            }
            finally
            {
                // Модель сменили, пока мы досчитывали: программа больше не нужна.
                if (VoiceInput.Model != VoiceModel.Telegram) Kill();
            }
        }

        private async Task<string> SendAsync(Process process, char kind, byte[] wav)
        {
            var pipe = process.StandardInput.BaseStream;
            if (_owner != process)
            {
                _owner = process;
                _sent = 0;
                await WriteFrameAsync(pipe, 'B', Encoding.UTF8.GetBytes(_languages)).ConfigureAwait(false);
            }

            int from = Math.Min(Recorder.WavHeaderSize + _sent, wav.Length);
            await WriteFrameAsync(pipe, kind, wav.AsMemory(from)).ConfigureAwait(false);
            _sent = wav.Length - Recorder.WavHeaderSize;

            var (answer, text) = await AnswerAsync(process, Timeout).ConfigureAwait(false);
            if (answer != (kind == 'A' ? 'T' : 'D')) throw new InvalidOperationException(text);
            return text;
        }

        /// <summary>
        /// По одному: ответы идут по порядку, и два запроса сразу перепутали бы
        /// их. После любой ошибки канал в неизвестном состоянии — программу
        /// завершаем, следующий запрос запустит новую.
        /// </summary>
        private static async Task<string> Locked(Func<Process, Task<string>> work, CancellationToken ct = default)
        {
            // Отмена действует, пока ждём очереди: начатый запрос доводим до ответа.
            await Gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                return await work(await ProcessAsync().ConfigureAwait(false)).ConfigureAwait(false);
            }
            catch
            {
                Kill();
                throw;
            }
            finally { Gate.Release(); }
        }
    }

    private static async Task<Process> ProcessAsync()
    {
        if (_process is { HasExited: false }) return _process;
        Kill();

        var package = ModelCatalog.VoiceTelegram;
        if (!IsAvailable || !ModelStore.IsInstalled(package))
            throw new InvalidOperationException(L10n.T("voice.err.noModel"));

        var info = new ProcessStartInfo(HelperPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        };
        foreach (var file in package.Files) info.ArgumentList.Add(ModelStore.PathTo(package, file));

        var process = Process.Start(info) ?? throw new InvalidOperationException("oops-tinyasr");
        _process = process;
        var (kind, text) = await AnswerAsync(process, TimeSpan.FromSeconds(30)).ConfigureAwait(false);
        if (kind != 'R') throw new InvalidOperationException(text);
        return process;
    }

    /// <summary>
    /// Ждёт ответа не дольше срока. Чтение из канала отменить нельзя, поэтому
    /// зависшую программу завершаем — тогда канал закрывается, и чтение обрывается.
    /// </summary>
    private static async Task<(char Kind, string Text)> AnswerAsync(Process process, TimeSpan timeout)
    {
        var output = process.StandardOutput.BaseStream;
        using var limit = new CancellationTokenSource(timeout);
        using var _ = limit.Token.Register(() => { try { process.Kill(); } catch { /* уже вышла */ } });
        return await ReadFrameAsync(output).ConfigureAwait(false);
    }

    /// <summary>
    /// Завершает программу и освобождает её память. Без очереди: при выходе ждать
    /// конца распознавания незачем, а оборванный запрос получит ошибку канала.
    /// </summary>
    public static void Kill()
    {
        var process = Interlocked.Exchange(ref _process, null);
        if (process == null) return;
        try { process.Kill(); } catch { /* уже вышла */ }
        process.Dispose();
    }

    // Кадр в обе стороны: байт вида, длина (4 байта, младшие вперёд), данные.

    internal static async Task WriteFrameAsync(Stream pipe, char kind, ReadOnlyMemory<byte> data)
    {
        var head = new byte[5];
        head[0] = (byte)kind;
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(1), data.Length);
        await pipe.WriteAsync(head).ConfigureAwait(false);
        await pipe.WriteAsync(data).ConfigureAwait(false);
        await pipe.FlushAsync().ConfigureAwait(false);
    }

    internal static async Task<(char Kind, string Text)> ReadFrameAsync(Stream pipe)
    {
        var head = new byte[5];
        await pipe.ReadExactlyAsync(head).ConfigureAwait(false);
        int length = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(1));
        if (length is < 0 or > MaxAnswer) throw new IOException("oops-tinyasr: " + length);
        var data = new byte[length];
        await pipe.ReadExactlyAsync(data).ConfigureAwait(false);
        return ((char)head[0], Encoding.UTF8.GetString(data));
    }
}
