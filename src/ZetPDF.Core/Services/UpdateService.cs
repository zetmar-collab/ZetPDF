using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using ZetPDF.Core.Contracts;

namespace ZetPDF.Core.Services;

/// <summary>Nowsza wersja programu: instalator z wydania GitHub i jego skrót SHA-256.</summary>
public sealed record UpdateInfo(string Version, string Notes, Uri InstallerUrl, string FileName, long Size, string Sha256);

/// <summary>
/// Aktualizacje z publicznych wydań projektu na GitHub (docs/DECYZJE.md D-47). Zapytanie nie zawiera danych użytkownika ani dokumentów.
/// Tylko https i tylko hosty GitHub, także po przekierowaniu; pobrany plik musi mieć rozmiar i skrót podane w opisie wydania.
/// Skrót chroni przed uszkodzeniem i podmianą pliku po drodze; przed przejęciem konta wydawcy chroni dopiero podpis cyfrowy (<see cref="CheckPublisher"/>).
/// </summary>
public sealed class UpdateService : IDisposable
{
    public const string ProjectUrl = "https://github.com/zetmar-collab/ZetPDF/";
    public const string ReleasesPage = ProjectUrl + "releases";
    public const long MaxInstallerBytes = 1024L * 1024 * 1024;
    private const string ApiUrl = "https://api.github.com/repos/zetmar-collab/ZetPDF/releases?per_page=30";
    private const int MaxListBytes = 4 * 1024 * 1024, MaxNotesLength = 20_000, MaxRedirects = 5;
    private static readonly TimeSpan ListTimeout = TimeSpan.FromSeconds(20), StallTimeout = TimeSpan.FromSeconds(60);

    private readonly HttpClient _http;
    /// <summary>Podpis działającego programu.</summary>
    private readonly CodeSignature _own;

    public UpdateService() : this(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(10) }, OwnSignature())
    {
    }

    internal UpdateService(HttpMessageHandler handler, CodeSignature own = default)
    {
        _own = own;
        _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan }; // limity czasu osobno dla listy i dla przerw w pobieraniu
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("ZetPDF"); // GitHub wymaga nagłówka; bez wersji i danych komputera
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    public void Dispose() => _http.Dispose();

    /// <summary>Najwyższa wersja nowsza od bieżącej albo null. Wersje testowe są proponowane tylko w wersji testowej.</summary>
    public async Task<UpdateInfo?> CheckAsync(string currentVersion, CancellationToken ct = default)
    {
        if (!ProgramVersion.TryParse(currentVersion, out var current)) return null;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(ListTimeout);
        try
        {
            using var response = await GetAsync(new Uri(ApiUrl), limit.Token).ConfigureAwait(false);
            await using var body = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
            using var json = new MemoryStream();
            await CopyAsync(body, json, MaxListBytes, null, limit, ListTimeout).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json.ToArray());
            if (doc.RootElement.ValueKind != JsonValueKind.Array) throw new InvalidDataException("Unexpected release list.");
            return doc.RootElement.EnumerateArray().Select(Read)
                .Where(r => r.Info is not null && r.Version.CompareTo(current) > 0 && (current.IsPrerelease || !r.Version.IsPrerelease))
                .OrderByDescending(r => r.Version).Select(r => r.Info).FirstOrDefault();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new HttpRequestException("The update server did not respond in time."); }
        catch (JsonException ex) { throw new InvalidDataException("Unexpected release list.", ex); }
    }

    private static (ProgramVersion Version, UpdateInfo? Info) Read(JsonElement release)
    {
        if (release.ValueKind != JsonValueKind.Object || !ProgramVersion.TryParse(Text(release, "tag_name"), out var version)) return default;
        if (release.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) return default;
        if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return default;
        var name = $"ZetPDF-Setup-{version.Text}.exe";
        foreach (var a in assets.EnumerateArray())
        {
            if (a.ValueKind != JsonValueKind.Object || Text(a, "name") != name) continue;
            var digest = Text(a, "digest") ?? string.Empty;
            if (!Regex.IsMatch(digest, "^sha256:[0-9a-fA-F]{64}$")) continue;
            if (!a.TryGetProperty("size", out var s) || !s.TryGetInt64(out var size) || size <= 0 || size > MaxInstallerBytes) continue;
            var url = Text(a, "browser_download_url") ?? string.Empty;
            if (!url.StartsWith(ProjectUrl + "releases/download/", StringComparison.Ordinal) || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
                || !uri.AbsoluteUri.StartsWith(ProjectUrl + "releases/download/", StringComparison.Ordinal)) continue;
            var notes = (Text(release, "body") ?? string.Empty).Trim();
            return (version, new UpdateInfo(version.Text, notes.Length > MaxNotesLength ? notes[..MaxNotesLength] + "…" : notes, uri, name, size, digest[7..]));
        }
        return default;
    }

    private static string? Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>Pobiera instalator do folderu i sprawdza go. Plik niezgodny z opisem jest usuwany (<see cref="InvalidDataException"/>).</summary>
    public async Task<string> DownloadAsync(UpdateInfo info, string directory, IProgress<OperationProgress>? progress = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, info.FileName);
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(StallTimeout);
            using (var response = await GetAsync(info.InstallerUrl, limit.Token).ConfigureAwait(false))
            await using (var body = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false))
            await using (var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
                await CopyAsync(body, file, info.Size, progress, limit, StallTimeout).ConfigureAwait(false);
            using (OpenInstaller(path, info)) { }
            return path;
        }
        catch (Exception ex)
        {
            try { File.Delete(path); } catch (Exception io) when (io is IOException or UnauthorizedAccessException) { }
            if (ex is OperationCanceledException && !ct.IsCancellationRequested) throw new HttpRequestException("The download stopped responding.");
            throw;
        }
    }

    private static CodeSignature OwnSignature() =>
        Environment.ProcessPath is { } exe && Path.GetFileName(exe).Equals("ZetPDF.exe", StringComparison.OrdinalIgnoreCase) ? Authenticode.Read(exe) : default;

    /// <summary>Jak <see cref="OpenVerified"/>, a dodatkowo sprawdza wydawcę instalatora.</summary>
    public FileStream OpenInstaller(string path, UpdateInfo info)
    {
        var file = OpenVerified(path, info);
        try
        {
            CheckPublisher(Authenticode.Read(path, checkRevocation: true), _own);
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Uszkodzony lub niezaufany podpis zawsze odrzuca plik. Podpisany program przyjmuje tylko instalator z ważnym podpisem tego samego
    /// wydawcy, więc przejęcie samego konta GitHub nie wystarczy. Program z podpisem, którego nie da się
    /// potwierdzić, nie przyjmuje żadnego. Niepodpisana wersja może sprawdzić tylko skrót.
    /// </summary>
    internal static void CheckPublisher(CodeSignature installer, CodeSignature own)
    {
        if (installer.Status == CodeSignatureStatus.Invalid) throw new InvalidDataException("The installer signature is not valid.");
        if (own.Status == CodeSignatureStatus.Invalid) throw new InvalidDataException("The signature of this program is not valid.");
        if (own.Status == CodeSignatureStatus.Valid && (installer.Status != CodeSignatureStatus.Valid || installer.Publisher != own.Publisher))
            throw new InvalidDataException("The installer is not signed by the publisher of this program.");
    }

    /// <summary>Otwiera plik z blokadą zapisu, dopiero gdy zgadza się rozmiar i skrót. Trzymaj otwarty do uruchomienia instalatora.</summary>
    public static FileStream OpenVerified(string path, UpdateInfo info)
    {
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (file.Length != info.Size || !string.Equals(Convert.ToHexString(SHA256.HashData(file)), info.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The downloaded installer does not match the published checksum.");
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    private static async Task CopyAsync(Stream from, Stream to, long max, IProgress<OperationProgress>? progress, CancellationTokenSource limit, TimeSpan stall)
    {
        var buffer = new byte[81920];
        long total = 0;
        int percent = -1;
        for (int n; (n = await from.ReadAsync(buffer, limit.Token).ConfigureAwait(false)) > 0;)
        {
            total += n;
            if (total > max) throw new InvalidDataException("The response is larger than expected.");
            await to.WriteAsync(buffer.AsMemory(0, n), limit.Token).ConfigureAwait(false);
            if (progress is null) continue;
            limit.CancelAfter(stall); // liczy się przerwa w danych, nie cały czas pobierania
            int now = (int)(total * 100 / max);
            if (now != percent) progress.Report(OperationProgress.Of(percent = now, 100));
        }
    }

    private async Task<HttpResponseMessage> GetAsync(Uri uri, CancellationToken ct)
    {
        for (int i = 0; i <= MaxRedirects; i++)
        {
            if (!IsGitHub(uri)) throw new HttpRequestException("Refused an address outside GitHub.");
            var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect
                && response.Headers.Location is { } location)
            {
                response.Dispose();
                uri = new Uri(uri, location);
                continue;
            }
            if (response.IsSuccessStatusCode) return response;
            var status = response.StatusCode;
            response.Dispose();
            throw new HttpRequestException($"The update server returned {(int)status}.", null, status);
        }
        throw new HttpRequestException("Too many redirects.");
    }

    private static bool IsGitHub(Uri uri) => uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort
        && (uri.Host is "github.com" or "api.github.com" || uri.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase));
}

/// <summary>Wersja programu X.Y.Z z opcjonalnym przyrostkiem wersji testowej (porządek jak w SemVer).</summary>
internal readonly record struct ProgramVersion(Version Number, string Suffix) : IComparable<ProgramVersion>
{
    public bool IsPrerelease => Suffix.Length > 0;
    public string Text => Number.ToString(3) + (IsPrerelease ? "-" + Suffix : string.Empty);

    public static bool TryParse(string? text, out ProgramVersion version)
    {
        version = default;
        var m = Regex.Match(text ?? string.Empty, @"\Av?(\d{1,6}\.\d{1,6}\.\d{1,6})(?:-([0-9A-Za-z.-]{1,40}))?(?:\+[0-9A-Za-z.-]*)?\z", RegexOptions.CultureInvariant);
        if (!m.Success) return false;
        version = new ProgramVersion(Version.Parse(m.Groups[1].Value), m.Groups[2].Value);
        return true;
    }

    public int CompareTo(ProgramVersion other)
    {
        int c = Number.CompareTo(other.Number);
        if (c != 0) return c;
        if (!IsPrerelease || !other.IsPrerelease) return other.IsPrerelease.CompareTo(IsPrerelease);
        string[] a = Suffix.Split('.'), b = other.Suffix.Split('.');
        for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            bool na = long.TryParse(a[i], NumberStyles.None, CultureInfo.InvariantCulture, out var x), nb = long.TryParse(b[i], NumberStyles.None, CultureInfo.InvariantCulture, out var y);
            c = na && nb ? x.CompareTo(y) : na ? -1 : nb ? 1 : string.CompareOrdinal(a[i], b[i]);
            if (c != 0) return c;
        }
        return a.Length.CompareTo(b.Length);
    }
}
