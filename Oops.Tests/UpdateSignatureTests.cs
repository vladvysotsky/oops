using System.Security.Cryptography;
using System.Text;
using Oops.Core;
using Xunit;

namespace Oops.Tests;

public class UpdateSignatureTests
{
    private static readonly byte[] Sums = Encoding.ASCII.GetBytes("aaa  oops-Setup-2.4.6.exe\r\n");

    private static (string Public, string Signature) Sign(byte[] data)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (key.ExportSubjectPublicKeyInfoPem(),
            Convert.ToBase64String(key.SignData(data, HashAlgorithmName.SHA256)));
    }

    [Fact]
    public void OwnSignatureIsAccepted()
    {
        var (key, signature) = Sign(Sums);
        Assert.True(UpdateSignature.Verify(Sums, signature + "\r\n", new[] { key }));
    }

    [Fact]
    public void AnyOfSeveralKeysWillDo()
    {
        // Смена ключа: одна версия обязана знать и старый, и новый.
        var (key, signature) = Sign(Sums);
        Assert.True(UpdateSignature.Verify(Sums, signature, new[] { Sign(Sums).Public, key }));
    }

    [Fact]
    public void SecondSignatureInTheFileCounts()
    {
        // Пропустил переходную версию — знает только старый ключ.
        var (oldKey, oldSignature) = Sign(Sums);
        var both = Sign(Sums).Signature + "\r\n" + oldSignature + "\n";
        Assert.True(UpdateSignature.Verify(Sums, both, new[] { oldKey }));
        Assert.False(UpdateSignature.Verify(Sums, both, new[] { Sign(Sums).Public }));
    }

    [Fact]
    public void ChangedFileIsRefused()
    {
        var (key, signature) = Sign(Sums);
        var changed = Encoding.ASCII.GetBytes("bbb  oops-Setup-2.4.6.exe\r\n");
        Assert.False(UpdateSignature.Verify(changed, signature, new[] { key }));
    }

    [Fact]
    public void ForeignKeyIsRefused()
        => Assert.False(UpdateSignature.Verify(Sums, Sign(Sums).Signature, new[] { Sign(Sums).Public }));

    [Theory]
    [InlineData("")]
    [InlineData("не подпись")]
    [InlineData("AAAA")]
    public void GarbageIsRefused(string signature)
        => Assert.False(UpdateSignature.Verify(Sums, signature, new[] { Sign(Sums).Public }));

    [Fact]
    public void WithoutKeysNothingIsAccepted()
    {
        var (_, signature) = Sign(Sums);
        Assert.False(UpdateSignature.Verify(Sums, signature, Array.Empty<string>()));
        Assert.False(UpdateSignature.Verify(Sums, signature, new[] { "мусор" }));
    }

    /// <summary>
    /// Без вшитого ключа программа отказалась бы от ВСЕХ обновлений. Красный
    /// тест здесь значит: ключ ещё не создан, см. tools/new-update-key.ps1.
    /// </summary>
    [Fact]
    public void PublicKeyIsBuiltInAndPrivateOneIsNot()
    {
        var keys = UpdateSignature.LoadKeys();
        Assert.NotEmpty(keys);
        foreach (var pem in keys)
        {
            Assert.DoesNotContain("PRIVATE", pem);
            using var key = ECDsa.Create();
            key.ImportFromPem(pem);
            Assert.Equal(256, key.KeySize);
        }
    }

    [Theory]
    [InlineData("v2.4.6", "oops-Setup-2.4.6.exe", true)]
    [InlineData("v9.9.9", "oops-Setup-2.4.6.exe", false)]   // старый подписанный файл под новым номером
    [InlineData("v2.4.6", "oops-portable-2.4.6.zip", false)]
    public void InstallerMustBelongToThisVersion(string tag, string file, bool expected)
        => Assert.Equal(expected, UpdateService.IsInstallerOf(tag, file));
}
