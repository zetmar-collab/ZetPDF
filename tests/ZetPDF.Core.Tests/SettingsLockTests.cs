using System.IO;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Services;
using ZetPDF.TestData;

namespace ZetPDF.Core.Tests;

/// <summary>Plik ustawień chwilowo zablokowany (antywirus, synchronizacja) nie może zostać zastąpiony domyślnymi.</summary>
public class SettingsLockTests
{
    public sealed class Module { public string Value { get; set; } = ""; }

    [Fact]
    public void Locked_settings_file_is_not_replaced_with_defaults()
    {
        var paths = new AppPaths(TestPaths.NewDirectory());
        var first = new SettingsService(paths);
        first.Update(s => { s.AuthorName = "Żaneta"; s.MaxRecentFiles = 7; });
        first.SetModuleSettings("A", new Module { Value = "stare" });
        var saved = File.ReadAllText(paths.SettingsFile);

        SettingsService second;
        using (new FileStream(paths.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.Delete)) // zamiana pliku byłaby możliwa, odczyt nie
        {
            second = new SettingsService(paths);
            second.Update(s => s.MaxRecentFiles = 9);
            second.SetModuleSettings("B", new Module { Value = "nowe" });
            Assert.Equal(9, second.Current.MaxRecentFiles);
        }
        Assert.Equal(saved, File.ReadAllText(paths.SettingsFile));

        second.Update(s => s.UndoLevels = 33);
        foreach (var x in new[] { second, new SettingsService(paths) })
        {
            Assert.Equal("Żaneta", x.Current.AuthorName);
            Assert.Equal(9, x.Current.MaxRecentFiles); // zmiana z czasu blokady
            Assert.Equal(33, x.Current.UndoLevels);
            Assert.Equal("stare", x.GetModuleSettings<Module>("A").Value);
            Assert.Equal("nowe", x.GetModuleSettings<Module>("B").Value);
        }
    }

    [Fact]
    public void One_invalid_value_does_not_reset_the_other_settings()
    {
        var paths = new AppPaths(TestPaths.NewDirectory());
        var first = new SettingsService(paths);
        first.Update(s => { s.AuthorName = "Żaneta"; s.UndoLevels = 33; });
        first.SetModuleSettings("A", new Module { Value = "moje" });
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(paths.SettingsFile))!;
        json["General"]!["MaxRecentFiles"] = "dużo";
        File.WriteAllText(paths.SettingsFile, json.ToJsonString());

        var loaded = new SettingsService(paths);

        Assert.Equal("Żaneta", loaded.Current.AuthorName);
        Assert.Equal(33, loaded.Current.UndoLevels);
        Assert.Equal("moje", loaded.GetModuleSettings<Module>("A").Value);
        Assert.Equal(new[] { "MaxRecentFiles" }, loaded.InvalidKeys);
        Assert.True(File.Exists(paths.SettingsFile + ".invalid"));
    }

    [Fact]
    public void Briefly_locked_settings_file_is_read_at_start()
    {
        var paths = new AppPaths(TestPaths.NewDirectory());
        new SettingsService(paths).Update(s => s.AuthorName = "Żaneta");
        var locked = new FileStream(paths.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None);
        var log = new ReleaseOnWarning(locked); // blokada puszcza po pierwszej nieudanej próbie, nie po czasie
        Assert.Equal("Żaneta", new SettingsService(paths, log).Current.AuthorName);
        Assert.Equal(1, log.Warnings);
    }

    private sealed class ReleaseOnWarning(IDisposable locked) : Microsoft.Extensions.Logging.ILogger<SettingsService>
    {
        public int Warnings { get; private set; }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel level) => true;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel level, Microsoft.Extensions.Logging.EventId id, TState state, Exception? ex, Func<TState, Exception?, string> format)
        {
            Warnings++;
            locked.Dispose();
        }
    }
}
