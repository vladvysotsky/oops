using Oops.Core;
using Xunit;

namespace Oops.Tests;

public class ChecksumTests
{
    private const string Sums = "aaa  oops-portable-2.4.5.zip\r\nbbb  other.exe\r\nccc *oops-Setup-2.4.5.exe\r\n";

    [Fact]
    public void ChecksumBelongsToExactlyThisFile()
    {
        Assert.Equal("ccc", UpdateService.FindChecksum(Sums, "oops-Setup-2.4.5.exe"));
        Assert.Equal("bbb", UpdateService.FindChecksum(Sums, "other.exe"));
    }

    [Theory]
    [InlineData("oops-Setup-9.9.9.exe")]
    [InlineData("Setup-2.4.5.exe")]
    [InlineData("")]
    public void UnknownFileHasNoChecksum(string name)
        => Assert.Null(UpdateService.FindChecksum(Sums, name));

    [Fact]
    public async Task ReleaseWithoutChecksumsIsRefusedBeforeDownloading()
    {
        // Адрес заведомо нерабочий: дойди дело до загрузки, ошибка была бы другой.
        var release = new ReleaseInfo(new Version(9, 9, 9), "v9.9.9", "", "",
            "https://github.invalid/oops-Setup-9.9.9.exe", "", null);
        await Assert.ThrowsAsync<InvalidOperationException>(() => UpdateService.DownloadInstallerAsync(release));
    }
}
