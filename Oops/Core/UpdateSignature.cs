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
    /// Подписаны ли данные одним из ключей. Подписей в файле может быть
    /// несколько, по одной в строке: после смены ключа релиз подписывают и
    /// старым, и новым, иначе тот, кто пропустил переходную версию, больше не
    /// смог бы обновиться. Любая неясность — «нет».
    /// </summary>
    public static bool Verify(byte[] data, string signatures, IReadOnlyList<string> publicKeys)
    {
        foreach (var line in signatures.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            byte[] signature;
            try { signature = Convert.FromBase64String(line); }
            catch (FormatException) { continue; }

            foreach (var pem in publicKeys)
                if (VerifyOne(data, signature, pem)) return true;
        }
        return false;
    }

    private static bool VerifyOne(byte[] data, byte[] signature, string pem)
    {
        try
        {
            using var key = ECDsa.Create();
            key.ImportFromPem(pem);
            return key.VerifyData(data, signature, HashAlgorithmName.SHA256);
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException) { return false; }
    }
}
