using System.Collections.Specialized;
using System.Drawing;
using System.Runtime.ExceptionServices;
using System.Windows.Forms;
using Oops.Core;
using Xunit;

namespace Oops.Tests;

public class ClipboardSnapshotTests
{
    /// <summary>Буфер обмена требует STA-потока, а xUnit запускает тесты в MTA.</summary>
    private static void OnSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() => { try { action(); } catch (Exception ex) { error = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
    }

    /// <summary>Снять, затереть чужим текстом — как это делает Ctrl+C — и вернуть.</summary>
    private static void OverwriteAndRestore()
    {
        var snapshot = ClipboardSnapshot.Take();
        Assert.NotNull(snapshot);
        Clipboard.SetText("выделение");
        Assert.True(snapshot!.Restore());
    }

    [Fact]
    public void ScreenshotSurvives() => OnSta(() =>
    {
        using var picture = new Bitmap(7, 5);
        using (var g = Graphics.FromImage(picture)) g.Clear(Color.FromArgb(10, 200, 30));
        Clipboard.SetImage(picture);

        OverwriteAndRestore();

        Assert.False(Clipboard.ContainsText());
        using var restored = new Bitmap(Clipboard.GetImage()!);
        Assert.Equal(new Size(7, 5), restored.Size);
        Assert.Equal(Color.FromArgb(10, 200, 30).ToArgb(), restored.GetPixel(3, 2).ToArgb());
    });

    [Fact]
    public void CopiedFilesSurvive() => OnSta(() =>
    {
        var file = typeof(ClipboardSnapshotTests).Assembly.Location;
        Clipboard.SetFileDropList(new StringCollection { file });

        OverwriteAndRestore();

        Assert.Equal(file, Assert.Single(Clipboard.GetFileDropList().Cast<string>()));
    });

    [Fact]
    public void TextKeepsItsFormattingAndStaysOutOfHistory() => OnSta(() =>
    {
        const string rtf = @"{\rtf1\ansi {\b bold}}";
        var data = new DataObject();
        data.SetText("жирный", TextDataFormat.UnicodeText);
        data.SetText(rtf, TextDataFormat.Rtf);
        Clipboard.SetDataObject(data, copy: true);

        OverwriteAndRestore();

        Assert.Equal("жирный", Clipboard.GetText());
        Assert.Equal(rtf, Clipboard.GetText(TextDataFormat.Rtf));
        Assert.True(Clipboard.ContainsData("ExcludeClipboardContentFromMonitorProcessing"));
    });

    [Fact]
    public void EmptyClipboardIsEmptyAgain() => OnSta(() =>
    {
        Clipboard.Clear();
        OverwriteAndRestore();
        Assert.False(Clipboard.ContainsText());
    });
}
