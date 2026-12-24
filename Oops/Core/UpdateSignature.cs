using System.Security.Cryptography;

namespace Oops.Core;

/// <summary>
/// Подпись обновлений: SHA256SUMS.txt подписан ключом, закрытая половина
/// которого лежит в секретах GitHub, а открытая вшита в программу.
///
/// Контрольная сумма сама по себе приходит оттуда же, откуда и установщик:
/// кто смог подменить файл в релизе, подменит и сумму. Подпись он подделать не
/// сможет. От того, кто управляет самим репозиторием и запускает в нём сборку,
/// это не защищает — подпишет за него CI.
/// </summary>
public static class UpdateSignature
{
    /// <summary>
    /// Открытые ключи, вшитые в сборку. Их может быть несколько: при смене
    /// ключа одна версия обязана знать и старый, и новый.
    /// </summary>
    public static IReadOnlyList<string> LoadKeys()
    {
        var assembly = typeof(UpdateSignature).Assembly;
        var keys = new List<string>();
        foreach (var name in assembly.GetManifestResourceNames())
        {
            if (!name.StartsWith("Oops.Resources.update-key", StringComparison.Ordinal)) continue;
            using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
            keys.Add(reader.ReadToEnd());
        }
        return keys;
    }

    /// <summary>
    /// Подписаны ли данные одним из ключей. Любая неясность — «нет»: нет
    /// ключей, испорченная подпись, не тот формат.
    /// </summary>
    public static bool Verify(byte[] data, string signatureBase64, IEnumerable<string> publicKeys)
    {
        byte[] signature;
        try { signature = Convert.FromBase64String(signatureBase64.Trim()); }
        catch (FormatException) { return false; }

        foreach (var pem in publicKeys)
        {
            try
            {
                using var key = ECDsa.Create();
                key.ImportFromPem(pem);
                if (key.VerifyData(data, signature, HashAlgorithmName.SHA256)) return true;
            }
            catch (Exception ex) when (ex is CryptographicException or ArgumentException) { }
        }
        return false;
    }
}
