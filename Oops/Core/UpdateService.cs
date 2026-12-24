using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;

namespace Oops.Core;

/// <summary>Сведения о доступном релизе на GitHub.</summary>
public sealed record ReleaseInfo(
    Version Version,
    string TagName,
    string Title,
    string Notes,
    string? InstallerUrl,
    string PageUrl,
    string? ChecksumsUrl = null,
    string? SignatureUrl = null)
{
    /// <summary>
    /// Все ли файлы на месте. Без любого из них ставить нельзя — либо релиз
    /// ещё выкладывается, либо с ним что-то не так.
    /// </summary>
    public bool CanInstall => InstallerUrl != null && ChecksumsUrl != null && SignatureUrl != null;
}

/// <summary>
/// Проверка и установка обновлений через GitHub Releases.
///
/// Берём последний релиз через публичный API, сравниваем его версию с версией
/// текущей сборки. Если новее — скачиваем приложенный инсталлятор и запускаем
/// его, после чего выходим, чтобы он мог заменить файлы.
///
/// Запросы анонимные: лимит GitHub — 60 обращений в час на IP, чего с запасом
/// хватает при проверке раз в сутки. Токен намеренно не используется, чтобы
/// не хранить секрет в клиентском приложении.
/// </summary>
public static class UpdateService
{
    // ВАЖНО: должно совпадать с именем репозитория на GitHub. После переименования
    // репозитория GitHub держит редирект со старого имени, но полагаться на него
    // не стоит — проверка обновлений молча перестанет находить релизы.
    private const string Owner = "vladvysotsky";
    private const string Repo = "oops";
    private static readonly Uri LatestReleaseApi =
        new($"https://api.github.com/repos/{Owner}/{Repo}/releases/latest");

    public static string ReleasesPageUrl => $"https://github.com/{Owner}/{Repo}/releases";

    /// <summary>
    /// Ссылка на новый issue с уже заполненными заголовком и телом. Пересказывать
    /// ошибку своими словами человек не должен — он её и не понял.
    /// </summary>
    public static string NewIssueUrl(string title, string body, string? labels = null) =>
        $"https://github.com/{Owner}/{Repo}/issues/new"
        + $"?title={Uri.EscapeDataString(title)}&body={Uri.EscapeDataString(body)}"
        + (labels != null ? $"&labels={Uri.EscapeDataString(labels)}" : "");

    /// <summary>Версия текущей сборки.</summary>
    public static Version CurrentVersion =>
        Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0, 0);

    private static HttpClient CreateClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(20),
            // Ответ API читается в память целиком; без потолка подменённый или
            // сломанный сервер мог бы отдавать бесконечный поток. На скачивание
            // инсталлятора не влияет — там ResponseHeadersRead и своя копия в файл.
            MaxResponseContentBufferSize = 4 * 1024 * 1024,
        };
        // GitHub отклоняет запросы без User-Agent.
        client.DefaultRequestHeaders.UserAgent.Add(
            new ProductInfoHeaderValue(Repo, CurrentVersion.ToString()));
        client.DefaultRequestHeaders.Accept.Add(
            new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    /// <summary>
    /// Итог проверки. «Релизов ещё нет» и «не удалось спросить» — разные вещи:
    /// в первом случае сообщать о проблемах с интернетом попросту неверно.
    /// </summary>
    /// <param name="Release">Последний релиз, если он есть.</param>
    /// <param name="Failed">Запрос не удался: нет сети, лимит, ошибка сервера.</param>
    /// <param name="Unavailable">
    /// Репозитория для нас не существует: он закрытый (private), переименован
    /// или удалён. Отличать обязательно — на анонимный запрос к приватному
    /// репозиторию GitHub отвечает 404, а не 403: он скрывает сам факт
    /// существования. Без этой проверки закрытый репозиторий выглядел как
    /// «релизов пока нет», и причину было не угадать.
    /// </param>
    public readonly record struct CheckResult(ReleaseInfo? Release, bool Failed, bool Unavailable = false)
    {
        /// <summary>Запрос прошёл, но опубликованных релизов в репозитории нет.</summary>
        public bool NoReleases => !Failed && !Unavailable && Release is null;
    }

    /// <summary>
    /// Спрашивает GitHub о последнем релизе. Исключения наружу не выпускает:
    /// проверка обновлений не должна мешать работе приложения.
    /// </summary>
    public static async Task<CheckResult> FetchLatestAsync(CancellationToken ct = default)
    {
        try
        {
            using var client = CreateClient();
            using var response = await client.GetAsync(LatestReleaseApi, ct).ConfigureAwait(false);

            // 404 значит одно из двух: релизов ещё нет ИЛИ репозиторий нам не
            // виден. Различаем вторым запросом — иначе закрытый репозиторий
            // сообщает «релизов нет», и человек ищет причину не там.
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                using var probe = await client
                    .GetAsync(new Uri($"https://api.github.com/repos/{Owner}/{Repo}"), ct)
                    .ConfigureAwait(false);
                bool unavailable = probe.StatusCode == System.Net.HttpStatusCode.NotFound;
                return new CheckResult(null, Failed: false, Unavailable: unavailable);
            }

            if (!response.IsSuccessStatusCode) return new CheckResult(null, Failed: true);

            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            var root = doc.RootElement;

            var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() : null;
            if (string.IsNullOrWhiteSpace(tag)) return new CheckResult(null, Failed: true);
            if (!TryParseVersion(tag, out var version)) return new CheckResult(null, Failed: true);

            var title = root.TryGetProperty("name", out var n) ? n.GetString() ?? tag : tag;
            var notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? string.Empty : string.Empty;
            var page = root.TryGetProperty("html_url", out var h) ? h.GetString() ?? ReleasesPageUrl : ReleasesPageUrl;

            var release = new ReleaseInfo(version, tag, title, notes,
                FindInstallerAsset(root), page,
                FindAsset(root, "SHA256SUMS.txt"), FindAsset(root, "SHA256SUMS.txt.sig"));
            return new CheckResult(release, Failed: false);
        }
        catch
        {
            return new CheckResult(null, Failed: true);
        }
    }

    /// <summary>Есть ли релиз новее текущей сборки.</summary>
    public static bool IsNewer(ReleaseInfo release) => release.Version > CurrentVersion;

    /// <summary>
    /// Разбирает версию из тега релиза. Понимает "v1.2.3", "1.2.3" и "1.2.3.4";
    /// суффиксы вида "-beta" отбрасываются.
    /// </summary>
    public static bool TryParseVersion(string tag, out Version version)
    {
        version = new Version(0, 0);
        var s = tag.Trim().TrimStart('v', 'V');

        int cut = s.IndexOfAny(new[] { '-', '+', ' ' });
        if (cut >= 0) s = s[..cut];

        return Version.TryParse(s, out version!) && version != null;
    }

    /// <summary>
    /// Ищет среди файлов релиза инсталлятор (.exe, в имени "setup").
    ///
    /// URL принимается ТОЛЬКО с github.com: скачанный файл мы запускаем, и
    /// это единственное место программы, где данные из сети превращаются в
    /// исполняемый код. API отдаёт ссылки на github.com и без нас, так что
    /// проверка ничего не ломает — она отсекает сценарий, в котором ответ
    /// API подменён (прокси с подложенным корневым сертификатом, компромисс
    /// аккаунта с релизом, указывающим на чужой хост).
    /// </summary>
    private static string? FindInstallerAsset(JsonElement root)
    {
        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            return null;

        string? firstExe = null;
        foreach (var asset in assets.EnumerateArray())
        {
            var name = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
            var url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
            if (name == null || url == null) continue;
            if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
            if (!IsTrustedDownloadUrl(url)) continue;

            if (name.Contains("setup", StringComparison.OrdinalIgnoreCase)) return url;
            firstExe ??= url;
        }
        return firstExe;
    }

    /// <summary>Ищет файл релиза по точному имени: суммы или подпись к ним.</summary>
    private static string? FindAsset(JsonElement root, string fileName)
    {
        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            return null;

        foreach (var asset in assets.EnumerateArray())
        {
            var name = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
            var url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
            if (name == null || url == null) continue;
            if (name.Equals(fileName, StringComparison.OrdinalIgnoreCase)
                && IsTrustedDownloadUrl(url))
                return url;
        }
        return null;
    }

    /// <summary>Только HTTPS и только github.com (файлы релизов живут именно там).</summary>
    private static bool IsTrustedDownloadUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u)
        && u.Scheme == Uri.UriSchemeHttps
        && (u.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            || u.Host.Equals("objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase)
            || u.Host.Equals("release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Скачивает инсталлятор во временную папку, сверяет SHA-256 с
    /// подписанным файлом SHA256SUMS.txt и возвращает путь.
    ///
    /// Подпись проверяется первой: пока она не сошлась, качать нечего.
    ///
    /// Сверка — не формальность: файл будет ЗАПУЩЕН. Битая докачка или
    /// подменённый по дороге файл должны умереть здесь, а не исполниться.
    /// Нет суммы — нет и установки: раньше отсутствие SHA256SUMS.txt молча
    /// пропускало сверку, то есть защита снималась удалением одного файла.
    ///
    /// Имя файла содержит случайный суффикс: путь во временной папке
    /// предсказуем, и локальный вредонос мог бы подложить свой exe на
    /// известное имя до того, как мы его запустим.
    /// </summary>
    public static async Task<string> DownloadInstallerAsync(
        ReleaseInfo release, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(release.InstallerUrl))
            throw new InvalidOperationException(L10n.T("update.err.noInstaller"));
        if (string.IsNullOrEmpty(release.ChecksumsUrl))
            throw new InvalidOperationException(L10n.T("update.err.noChecksum"));
        if (string.IsNullOrEmpty(release.SignatureUrl))
            throw new InvalidOperationException(L10n.T("update.err.noSignature"));

        using var client = CreateClient();
        var expected = await FetchSignedChecksumAsync(client, release, ct).ConfigureAwait(false);

        var dir = Path.Combine(Path.GetTempPath(), "OopsUpdate");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir,
            $"Oops-{release.TagName}-setup-{Guid.NewGuid():N}.exe");

        using var response = await client
            .GetAsync(release.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var total = response.Content.Headers.ContentLength ?? -1L;
        await using (var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        await using (var target = File.Create(path))
        {
            // Потолок размера: сверка суммы отбраковала бы бесконечный поток и
            // так, но только после того, как он забьёт диск.
            const long MaxInstallerBytes = 500L * 1024 * 1024;

            var buffer = new byte[81920];
            long read = 0;
            int n;
            while ((n = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                read += n;
                if (read > MaxInstallerBytes)
                    throw new InvalidOperationException(L10n.T("update.err.tooBig"));
                await target.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                if (total > 0) progress?.Report((int)(read * 100 / total));
            }
        }

        await VerifyChecksumAsync(path, expected, ct).ConfigureAwait(false);
        return path;
    }

    /// <summary>
    /// Сумма установщика из SHA256SUMS.txt — только если список подписан нашим
    /// ключом и файл относится к этой самой версии.
    /// </summary>
    private static async Task<string> FetchSignedChecksumAsync(
        HttpClient client, ReleaseInfo release, CancellationToken ct)
    {
        // Байты, а не строка: подписан файл как есть, вместе с переводами строк.
        var sums = await client.GetByteArrayAsync(release.ChecksumsUrl, ct).ConfigureAwait(false);
        var signature = await client.GetStringAsync(release.SignatureUrl, ct).ConfigureAwait(false);
        if (!UpdateSignature.Verify(sums, signature, UpdateSignature.LoadKeys()))
            throw new InvalidOperationException(L10n.T("update.err.badSignature"));

        var fileName = Path.GetFileName(new Uri(release.InstallerUrl!).LocalPath);
        if (!IsInstallerOf(release.TagName, fileName))
            throw new InvalidOperationException(L10n.T("update.err.badSignature"));

        return FindChecksum(System.Text.Encoding.ASCII.GetString(sums), fileName)
            ?? throw new InvalidOperationException(L10n.T("update.err.noChecksum"));
    }

    /// <summary>
    /// Установщик именно этой версии? Старый релиз подписан по-настоящему, и
    /// без этой сверки его можно было бы выдать за новый — вместе с дырами,
    /// которые с тех пор закрыты.
    /// </summary>
    public static bool IsInstallerOf(string tag, string fileName) =>
        fileName.Equals($"oops-Setup-{tag.Trim().TrimStart('v', 'V')}.exe", StringComparison.OrdinalIgnoreCase);

    /// <summary>Сверяет SHA-256 скачанного файла с ожидаемой.</summary>
    private static async Task VerifyChecksumAsync(string path, string expected, CancellationToken ct)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        await using var file = File.OpenRead(path);
        var actual = Convert.ToHexString(await sha.ComputeHashAsync(file, ct).ConfigureAwait(false));

        if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
        {
            try { File.Delete(path); } catch { }
            throw new InvalidOperationException(
                L10n.T("update.err.checksumMismatch"));
        }
    }

    /// <summary>
    /// Сумма ИМЕННО этого файла из списка в формате sha256sum («хеш  имя»).
    /// Раньше бралась первая попавшаяся строка с .exe — чужая, если их две.
    /// </summary>
    public static string? FindChecksum(string sums, string fileName)
    {
        foreach (var line in sums.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            // «*» перед именем — отметка двоичного режима у sha256sum.
            if (parts.Length == 2 && parts[1].TrimStart('*').Equals(fileName, StringComparison.OrdinalIgnoreCase))
                return parts[0];
        }
        return null;
    }

    /// <summary>
    /// Запускает скачанный инсталлятор. Он сам закроет работающую копию
    /// (в скрипте Inno Setup стоит CloseApplications) и переустановит файлы.
    /// </summary>
    public static void LaunchInstaller(string installerPath)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = installerPath,
            UseShellExecute = true,
        });
    }

    /// <summary>
    /// Открывает страницу релизов в браузере — запасной путь, если файла нет.
    ///
    /// URL приходит из ответа API (html_url), а Process.Start с UseShellExecute
    /// запускает ЧТО УГОДНО, не только браузер: file://, UNC-путь, локальный
    /// exe. Поэтому открываем только https — всё остальное заменяем нашей
    /// собственной страницей релизов.
    /// </summary>
    public static void OpenReleasesPage(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps)
            url = ReleasesPageUrl;
        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch { }
    }
}
