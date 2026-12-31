using ZetPDF.Core.Contracts;
using ZetPDF.Core.Localization;
using ZetPDF.Editing;
using ZetPDF.Editing.Ai;
using ZetPDF.Editing.Ui;
using ZetPDF.Editing.Ui.Ai;
using ZetPDF.IntegrationTests.Infrastructure;

namespace ZetPDF.IntegrationTests;

public class OllamaSetupTests
{
    private static bool Found(string existing, string? path = null, bool running = false) =>
        OllamaInstall.IsInstalled(f => string.Equals(f, existing, StringComparison.OrdinalIgnoreCase), path, @"C:\Users\x\AppData\Local", @"C:\Program Files", () => running);

    [Fact]
    public void Ollama_is_found_in_its_usual_places_or_when_running()
    {
        Assert.True(Found(@"C:\Users\x\AppData\Local\Programs\Ollama\ollama.exe"));
        Assert.True(Found(@"C:\Program Files\Ollama\ollama.exe"));
        Assert.True(Found(@"D:\narzedzia\ollama.exe", path: @"C:\Windows;""D:\narzedzia"";;"));
        Assert.True(Found("", running: true));
        Assert.False(Found(@"C:\inne\ollama.exe", path: @"C:\Windows"));
    }

    private static void WithPanel(bool installed, bool consent, Action<AiPanel, FakeDialogService, List<string>> check, Action<AiSettings>? configure = null) => Sta.Run(() =>
    {
        using var host = new TestHost(withShellFakes: true);
        host.Get<ILocalizationService>().RegisterResources(EditingModule.Strings);
        var ctx = new EditingContext(host.Services);
        if (configure is not null) { var ai = new AiSettings(); configure(ai); ctx.SettingsService!.SetModuleSettings(AiSettings.Key, ai); }
        var opened = new List<string>();
        using var client = new OllamaClient();
        var panel = new AiPanel(ctx, new AiService(client)) { IsOllamaInstalled = () => installed, OpenPage = opened.Add };
        host.Dialogs.ConfirmResult = consent;
        check(panel, host.Dialogs, opened);
        return Task.CompletedTask;
    });

    [Fact]
    public void Missing_Ollama_is_offered_once_and_the_page_opens_after_consent() => WithPanel(installed: false, consent: true, (panel, dialogs, opened) =>
    {
        panel.OnOpenedByUser();
        panel.OnOpenedByUser();

        Assert.Single(dialogs.Confirmations);
        Assert.Equal(new[] { "https://ollama.com/download" }, opened);
    });

    [Fact]
    public void Refusal_opens_nothing() => WithPanel(installed: false, consent: false, (panel, dialogs, opened) =>
    {
        panel.OnOpenedByUser();

        Assert.Single(dialogs.Confirmations);
        Assert.Empty(opened);
    });

    [Fact]
    public void Own_remote_server_does_not_need_Ollama_here() => WithPanel(installed: false, consent: true, (panel, dialogs, opened) =>
    {
        panel.OnOpenedByUser();

        Assert.Empty(dialogs.Confirmations);
    }, ai => { ai.Address = "http://serwer:11434"; ai.AllowRemote = true; });

    [Fact]
    public void Installed_Ollama_is_not_mentioned() => WithPanel(installed: true, consent: true, (panel, dialogs, opened) =>
    {
        panel.OnOpenedByUser();

        Assert.Empty(dialogs.Confirmations);
        Assert.Empty(opened);
    });
}
