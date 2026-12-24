using Oops.Core;
using Xunit;

namespace Oops.Tests;

public class LogTests
{
    [Fact]
    public void NoKeyThatTypesSomethingIsEverNamed()
    {
        // Код буквы и цифры и есть символ: до 2.4.5 по логу читались пароли.
        for (int vk = 0; vk <= 0xFF; vk++)
        {
            bool harmless = vk is >= 0x10 and <= 0x12 or >= 0xA0 and <= 0xA5 or 0x5B or 0x5C
                or >= 0x70 and <= 0x87;
            for (int mods = 0; mods < 16; mods++)
            {
                var line = Log.DescribeKey(vk, (mods & 1) != 0, (mods & 2) != 0, (mods & 4) != 0, (mods & 8) != 0);
                if (!harmless) Assert.Null(line);
            }
            if (!harmless) Assert.Equal("клавиша", Log.KeyName(vk));
        }
    }

    [Fact]
    public void ShiftPressIsNotWrittenEvenUnderAStuckCtrl()
        => Assert.Null(Log.DescribeKey(0xA0, true, false, true, false));   // показал бы, где заглавные

    [Fact]
    public void ChordsStayReadable()
    {
        // Ради этого лог и включают: видно, сошлось ли сочетание.
        Assert.Equal("Ctrl+Win+VK 0x5B", Log.DescribeKey(0x5B, true, false, false, true));
        Assert.Equal("Ctrl+Shift+Win+VK 0x5B", Log.DescribeKey(0x5B, true, false, true, true));
    }

    [Fact]
    public void OldKeyLogsAreDeletedAndNothingElse()
    {
        var dir = Path.Combine(Path.GetTempPath(), "oops-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "oops-20261001-101010.log"), "VK 0x41");
            File.WriteAllText(Path.Combine(dir, "diag-20261224-101010.log"), "");

            Log.DeleteOldKeyLogs(dir);

            Assert.Equal("diag-20261224-101010.log", Path.GetFileName(Assert.Single(Directory.GetFiles(dir))));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
