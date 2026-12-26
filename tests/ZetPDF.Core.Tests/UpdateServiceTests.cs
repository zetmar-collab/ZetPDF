using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using ZetPDF.Core.Services;

namespace ZetPDF.Core.Tests;

/// <summary>Aktualizacje programu: wybór wersji, sprawdzenie pobranego pliku i ograniczenie adresów. Bez sieci (podstawiony handler).</summary>
public sealed class UpdateServiceTests : IDisposable
{
    private const string Cdn = "https://release-assets.githubusercontent.com/plik";
    private static readonly byte[] Installer = Encoding.ASCII.GetBytes("MZ udawany instalator");
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ZetPDF-test-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    private sealed class Handler : HttpMessageHandler
    {
        public required Func<HttpRequestMessage, HttpResponseMessage> Reply { get; init; }
        public List<HttpRequestMessage> Requests { get; } = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(Reply(request));
        }
    }

    private static string Url(string v) => $"https://github.com/zetmar-collab/ZetPDF/releases/download/v{v}/ZetPDF-Setup-{v}.exe";

    private static string Release(string v, bool draft = false, string? digest = null, string? url = null, bool asset = true) =>
        $$"""{"tag_name":"v{{v}}","draft":{{(draft ? "true" : "false")}},"body":"Zmiany {{v}}","assets":[{{(asset
            ? $$"""{"name":"ZetPDF-Setup-{{v}}.exe","size":{{Installer.Length}},"digest":"{{digest ?? "sha256:" + Convert.ToHexString(SHA256.HashData(Installer)).ToLowerInvariant()}}","browser_download_url":"{{url ?? Url(v)}}"}""" : "")}}]}""";

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    private static HttpResponseMessage Redirect(string to)
    {
        var r = new HttpResponseMessage(HttpStatusCode.Found);
        r.Headers.Location = new Uri(to);
        return r;
    }

    private static Task<UpdateInfo?> Check(string current, params string[] releases) =>
        new UpdateService(new Handler { Reply = _ => Json("[" + string.Join(",", releases) + "]") }).CheckAsync(current);

    [Theory]
    [InlineData("0.3.0-test", "0.4.0-test", true)]
    [InlineData("0.3.0-test", "0.3.0", true)]
    [InlineData("0.9.0", "0.10.0", true)]
    [InlineData("0.3.0-test.2", "0.3.0-test.10", true)]
    [InlineData("0.3.0-test", "0.3.0-test", false)]
    [InlineData("0.3.0", "0.3.0-test", false)]
    [InlineData("0.3.0", "0.2.9", false)]
    [InlineData("0.3.0", "0.4.0-test", false)] // wersja zwykła nie dostaje testowych
    [InlineData("0.3.0", "bzdura", false)]
    public async Task Newer_version_is_offered(string current, string available, bool offered) =>
        Assert.Equal(offered ? available : null, (await Check(current, Release(available)))?.Version);

    [Fact]
    public async Task Highest_usable_release_wins_and_carries_notes()
    {
        var info = await Check("0.3.0-test", Release("0.4.0-test"), Release("0.6.0-test", draft: true), Release("0.5.0-test"), Release("0.7.0-test", asset: false));
        Assert.Equal("0.5.0-test", info!.Version);
        Assert.Equal("Zmiany 0.5.0-test", info.Notes);
    }

    [Theory]
    [InlineData("", null)]
    [InlineData("md5:00", null)]
    [InlineData(null, "https://example.com/ZetPDF-Setup-0.4.0.exe")]
    [InlineData(null, "http://github.com/zetmar-collab/ZetPDF/releases/download/v0.4.0/ZetPDF-Setup-0.4.0.exe")]
    [InlineData(null, "https://github.com/inny/projekt/releases/download/v0.4.0/ZetPDF-Setup-0.4.0.exe")]
    public async Task Release_without_checksum_or_from_other_address_is_ignored(string? digest, string? url) =>
        Assert.Null(await Check("0.3.0", Release("0.4.0", digest: digest, url: url)));

    [Fact]
    public async Task Request_carries_no_user_data()
    {
        var h = new Handler { Reply = _ => Json("[]") };
        await new UpdateService(h).CheckAsync("0.3.0-test");
        var r = Assert.Single(h.Requests);
        Assert.Equal("https://api.github.com/repos/zetmar-collab/ZetPDF/releases?per_page=30", r.RequestUri!.ToString());
        Assert.Equal("ZetPDF", r.Headers.UserAgent.ToString());
        Assert.Equal(new[] { "Accept", "User-Agent" }, r.Headers.Select(x => x.Key).Order());
    }

    private async Task<(UpdateService Service, UpdateInfo Info)> Prepared(Func<HttpRequestMessage, HttpResponseMessage> download)
    {
        var s = new UpdateService(new Handler { Reply = r => r.RequestUri!.Host == "api.github.com" ? Json("[" + Release("0.4.0") + "]") : download(r) });
        return (s, (await s.CheckAsync("0.3.0"))!);
    }

    [Fact]
    public async Task Installer_is_downloaded_through_github_redirect_and_verified()
    {
        var (s, info) = await Prepared(r => r.RequestUri!.Host == "github.com" ? Redirect(Cdn) : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Installer) });
        var path = await s.DownloadAsync(info, _dir);
        Assert.Equal("ZetPDF-Setup-0.4.0.exe", Path.GetFileName(path));
        Assert.Equal(Installer, File.ReadAllBytes(path));
        using (UpdateService.OpenVerified(path, info)) { }
        File.AppendAllText(path, "x"); // podmiana między pobraniem a uruchomieniem
        Assert.Throws<InvalidDataException>(() => UpdateService.OpenVerified(path, info));
    }

    [Theory]
    [InlineData("MZ podmieniony plik!!")]        // ta sama długość, inny skrót
    [InlineData("MZ udawany instalator i więcej")]
    [InlineData("MZ")]
    public async Task Wrong_download_is_rejected_and_removed(string content)
    {
        var (s, info) = await Prepared(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(content)) });
        await Assert.ThrowsAsync<InvalidDataException>(() => s.DownloadAsync(info, _dir));
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Theory]
    [InlineData("https://example.com/plik")]
    [InlineData("http://release-assets.githubusercontent.com/plik")]
    [InlineData("https://githubusercontent.com.example.com/plik")]
    public async Task Redirect_outside_github_is_refused(string target)
    {
        var (s, info) = await Prepared(_ => Redirect(target));
        await Assert.ThrowsAsync<HttpRequestException>(() => s.DownloadAsync(info, _dir));
    }
}
