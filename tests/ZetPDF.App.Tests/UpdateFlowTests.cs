using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using Microsoft.Extensions.Logging.Abstractions;
using ZetPDF.App.Shell;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Localization;
using ZetPDF.Core.Services;
using ZetPDF.TestData;

namespace ZetPDF.App.Tests;

/// <summary>Przebieg aktualizacji: propozycja, pominięcie wersji, pobranie i uruchomienie instalatora po zamknięciu. Bez sieci.</summary>
public class UpdateFlowTests
{
    private static readonly byte[] Installer = Encoding.ASCII.GetBytes("MZ instalator");

    private sealed class Handler(bool offline) : HttpMessageHandler
    {
        public int Lists;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            if (offline) throw new HttpRequestException("offline");
            if (r.RequestUri!.Host != "api.github.com") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Installer) });
            Lists++;
            var json = $$"""[{"tag_name":"v9.0.0-test","body":"Nowości","assets":[{"name":"ZetPDF-Setup-9.0.0-test.exe","size":{{Installer.Length}},"digest":"sha256:{{Convert.ToHexString(SHA256.HashData(Installer))}}","browser_download_url":"https://github.com/zetmar-collab/ZetPDF/releases/download/v9.0.0-test/ZetPDF-Setup-9.0.0-test.exe"}]}]""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        }
    }

    private sealed class Dialogs : IDialogService
    {
        public List<string> Messages { get; } = new();
        public void ShowMessage(string text, string? title = null, MessageSeverity severity = MessageSeverity.Info) => Messages.Add(text);
        public async Task<bool> RunWithProgressAsync(string title, Func<IProgress<OperationProgress>, CancellationToken, Task> work, bool cancellable = true)
        {
            await work(new Progress<OperationProgress>(), CancellationToken.None);
            return true;
        }
        public IReadOnlyList<string>? OpenFiles(string title, IReadOnlyList<FileFilter> filters, bool multiselect = false, string? initialDirectory = null) => throw new NotSupportedException();
        public string? SaveFile(string title, IReadOnlyList<FileFilter> filters, string? defaultFileName = null, string? initialDirectory = null) => throw new NotSupportedException();
        public string? SelectFolder(string title, string? initialDirectory = null) => throw new NotSupportedException();
        public bool Confirm(string text, string? title = null, MessageSeverity severity = MessageSeverity.Warning) => throw new NotSupportedException();
        public YesNoCancel AskYesNoCancel(string text, string? title = null) => throw new NotSupportedException();
        public string? AskPassword(string documentName, bool isRetry) => throw new NotSupportedException();
        public bool? ShowDialog(Window dialog) => throw new NotSupportedException();
        public void ShowModeless(Window window) => throw new NotSupportedException();
        public void ShowError(Exception exception, string? contextText = null) => throw new NotSupportedException();
    }

    private sealed class Setup
    {
        public AppPaths Paths { get; } = new(TestPaths.NewDirectory());
        public SettingsService Settings { get; }
        public Dialogs Dialogs { get; } = new();
        public Handler Http { get; }
        public List<string> Launched { get; } = new();
        public int Asked, Closed;
        public UpdateFlow Flow { get; }

        public Setup(UpdateChoice choice, bool installed = true, bool offline = false)
        {
            Settings = new SettingsService(Paths);
            Http = new Handler(offline);
            var loc = new LocalizationService(null, new System.Globalization.CultureInfo("pl"));
            loc.RegisterResources(ZetPDF.App.App.Strings);
            Flow = new UpdateFlow(Settings, Dialogs, loc, Paths, new UpdateService(Http), NullLogger<UpdateFlow>.Instance)
            {
                CurrentVersion = "0.3.0-test", IsInstalled = installed, Ask = _ => { Asked++; return choice; }, Launch = Launched.Add, CloseProgram = () => Closed++,
            };
        }
    }

    [Fact]
    public async Task Installer_starts_only_after_program_was_closed()
    {
        var s = new Setup(UpdateChoice.Install);
        await s.Flow.CheckOnStartupAsync();
        Assert.Equal(1, s.Closed);
        Assert.Empty(s.Launched);
        s.Flow.LaunchPendingInstaller();
        Assert.EndsWith("ZetPDF-Setup-9.0.0-test.exe", Assert.Single(s.Launched));
        Assert.True(File.Exists(s.Launched[0]));
        await s.Flow.CheckOnStartupAsync(); // następny start sprząta instalator
        Assert.False(File.Exists(s.Launched[0]));
    }

    [Fact]
    public async Task Cancelled_closing_cancels_installation()
    {
        var s = new Setup(UpdateChoice.Install);
        await s.Flow.CheckNowAsync();
        s.Flow.CancelInstall();
        s.Flow.LaunchPendingInstaller();
        Assert.Empty(s.Launched);
    }

    [Fact]
    public async Task Tampered_installer_is_not_started()
    {
        var s = new Setup(UpdateChoice.Install);
        await s.Flow.CheckNowAsync();
        File.WriteAllText(Directory.GetFiles(Path.Combine(s.Paths.LocalDataDirectory, "updates")).Single(), "podmieniony");
        s.Flow.LaunchPendingInstaller();
        Assert.Empty(s.Launched);
    }

    [Fact]
    public async Task Skipped_version_is_offered_again_only_on_request()
    {
        var s = new Setup(UpdateChoice.Skip);
        await s.Flow.CheckOnStartupAsync();
        s.Settings.Update(x => x.LastUpdateCheckUtc = null);
        await s.Flow.CheckOnStartupAsync();
        Assert.Equal((1, 2), (s.Asked, s.Http.Lists));
        await s.Flow.CheckNowAsync();
        Assert.Equal(2, s.Asked);
    }

    [Fact]
    public async Task Startup_check_runs_once_a_day_and_can_be_turned_off()
    {
        var s = new Setup(UpdateChoice.Later);
        await s.Flow.CheckOnStartupAsync();
        await s.Flow.CheckOnStartupAsync();
        Assert.Equal(1, s.Http.Lists);
        var now = DateTime.UtcNow;
        Assert.True(UpdateFlow.IsDue(new AppSettings { LastUpdateCheckUtc = now.AddDays(-1) }, now));
        Assert.True(UpdateFlow.IsDue(new AppSettings { LastUpdateCheckUtc = now.AddDays(3) }, now)); // przestawiony zegar
        Assert.False(UpdateFlow.IsDue(new AppSettings { CheckForUpdates = false }, now));
    }

    [Fact]
    public async Task Offline_startup_is_silent_but_command_reports_it()
    {
        var s = new Setup(UpdateChoice.Install, offline: true);
        await s.Flow.CheckOnStartupAsync();
        Assert.Empty(s.Dialogs.Messages);
        await s.Flow.CheckNowAsync();
        Assert.Single(s.Dialogs.Messages);
    }

    [Fact]
    public async Task Portable_version_opens_download_page_instead_of_installer()
    {
        var s = new Setup(UpdateChoice.Install, installed: false);
        await s.Flow.CheckNowAsync();
        Assert.Equal(UpdateService.ReleasesPage, Assert.Single(s.Launched));
        Assert.Equal(0, s.Closed);
    }
}
