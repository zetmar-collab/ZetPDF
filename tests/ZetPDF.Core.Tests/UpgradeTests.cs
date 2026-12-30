using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Services;
using ZetPDF.TestData;

namespace ZetPDF.Core.Tests;

/// <summary>Aktualizacja programu: ustawienia poprzedniej wersji zostają, a nowe opcje dostają wartości domyślne.</summary>
public class UpgradeTests
{
    public sealed class Known { public string Address { get; set; } = "domyślny"; public bool Added { get; set; } = true; }

    [Fact]
    public void Settings_of_the_previous_version_survive_and_are_written_back()
    {
        var paths = new AppPaths(TestPaths.NewDirectory());
        Directory.CreateDirectory(Path.GetDirectoryName(paths.SettingsFile)!);
        File.WriteAllText(paths.SettingsFile, """
            { "General": { "Language": "pl", "Theme": "Dark", "AuthorName": "Żaneta Łoś", "UndoLevels": 33, "RemovedOption": 5,
                           "RecentFiles": [ "C:\\Dokumenty\\umowa ą.pdf" ] },
              "Modules": { "Known": { "Address": "http://tsa.example" }, "ModuleFromTheFuture": { "A": [ 1, 2 ] } } }
            """);

        var settings = new SettingsService(paths);
        Assert.Equal("Żaneta Łoś", settings.Current.AuthorName);
        Assert.Equal(AppTheme.Dark, settings.Current.Theme);
        Assert.Equal(33, settings.Current.UndoLevels);
        Assert.Equal(new AppSettings().MaxRecentFiles, settings.Current.MaxRecentFiles);
        Assert.False(settings.Current.LogFullPaths); // nowa opcja: domyślnie prywatnie
        var known = settings.GetModuleSettings<Known>("Known");
        Assert.Equal("http://tsa.example", known.Address);
        Assert.True(known.Added);

        settings.Update(s => s.UndoLevels = 40);
        var again = new SettingsService(paths);
        Assert.Equal("Żaneta Łoś", again.Current.AuthorName);
        Assert.Equal(new[] { @"C:\Dokumenty\umowa ą.pdf" }, again.Current.RecentFiles);
        Assert.Equal("[1,2]", JsonNode.Parse(File.ReadAllText(paths.SettingsFile))!["Modules"]!["ModuleFromTheFuture"]!["A"]!.ToJsonString());
    }

    [Fact]
    public void Installer_never_touches_user_data()
    {
        var script = File.ReadAllText(Path.Combine(RepoRoot(), "installer", "ZetPDF.iss"));
        var code = string.Join('\n', script.Split('\n').Where(l => !l.TrimStart().StartsWith(';')));
        Assert.DoesNotMatch(new Regex(@"\{(user|local|common|auto)?appdata\}", RegexOptions.IgnoreCase), code);
        Assert.DoesNotMatch(new Regex(@"\[(Install|Uninstall)Delete\]", RegexOptions.IgnoreCase), code);
        Assert.Contains("AppId={{6E0B7B52-3C1D-4D8E-9A51-2F7C0B9E4A11}", code); // inny identyfikator = druga instalacja zamiast aktualizacji
    }

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "ZetPDF.sln"))) dir = Path.GetDirectoryName(dir) ?? throw new DirectoryNotFoundException();
        return dir;
    }
}
