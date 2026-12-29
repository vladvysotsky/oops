using System.Diagnostics;
using Oops.Core;
using Xunit;
using Xunit.Abstractions;

namespace Oops.Tests;

/// <summary>
/// Распознавание настоящей речи обеими моделями — так, как его ведёт App:
/// промежуточные проходы по растущей записи и итоговый. Качает модели, поэтому
/// работает только там, где задан OOPS_TEST_SPEECH (путь к wav), то есть в CI.
/// </summary>
public class VoiceRecognitionTests
{
    private readonly ITestOutputHelper _output;
    public VoiceRecognitionTests(ITestOutputHelper output) => _output = output;

    [Theory]
    [InlineData(VoiceModel.Telegram)]
    [InlineData(VoiceModel.OpenAi)]
    public async Task RecognisesSpeechLiveAndInTheEnd(string model)
    {
        var path = Environment.GetEnvironmentVariable("OOPS_TEST_SPEECH");
        if (string.IsNullOrEmpty(path)) return;

        Assert.True(VoiceInput.IsAvailable(model), "в сборке нет oops-tinyasr.exe");
        await VoiceInput.EnsureModelAsync(model);
        VoiceInput.Model = model;
        try
        {
            // Заголовок у чужого файла может быть длиннее нашего — берём только звук.
            var file = await File.ReadAllBytesAsync(path);
            int data = file.AsSpan().IndexOf("data"u8) + 8;
            var pcm = file[data..];

            // Два раза: второй идёт с уже загруженной моделью.
            for (int run = 0; run < 2; run++)
            {
                var session = VoiceInput.StartSession("en,ru");
                string live = string.Empty;
                foreach (int part in new[] { 1, 2, 3, 3 })
                {
                    var heard = Recorder.WrapInWav(pcm[..(pcm.Length * part / 3 / 2 * 2)]);
                    var clock = Stopwatch.StartNew();
                    live = await session.PartialAsync(heard, default);
                    _output.WriteLine($"{model} {part}/3: {clock.ElapsedMilliseconds} мс — {live}");
                }
                var end = Stopwatch.StartNew();
                var text = await session.FinishAsync(Recorder.WrapInWav(pcm));
                _output.WriteLine($"{model} итог: {end.ElapsedMilliseconds} мс — {text}");

                Assert.Contains("weather", live, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("weather tomorrow morning", text, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("meeting", text, StringComparison.OrdinalIgnoreCase);
            }
        }
        finally { VoiceInput.Unload(); }
    }
}
