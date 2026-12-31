using System.Diagnostics;

namespace ZetPDF.Editing.Ai;

/// <summary>Czy na tym komputerze jest Ollama. Sprawdzane są tylko pliki i procesy: nic nie jest wysyłane przez sieć.</summary>
internal static class OllamaInstall
{
    /// <summary>Strona, z której użytkownik sam pobiera Ollamę; program niczego nie ściąga ani nie instaluje.</summary>
    public const string DownloadPage = "https://ollama.com/download";

    public static bool IsInstalled() => IsInstalled(File.Exists, Environment.GetEnvironmentVariable("PATH"),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), IsRunning);

    internal static bool IsInstalled(Func<string, bool> fileExists, string? pathVariable, string localAppData, string programFiles, Func<bool> isRunning)
    {
        var folders = new List<string> { Path.Combine(localAppData, "Programs", "Ollama"), Path.Combine(programFiles, "Ollama") };
        folders.AddRange((pathVariable ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(f => f.Trim('"')));
        return folders.Any(f => f.Length > 0 && fileExists(Path.Combine(f, "ollama.exe"))) || isRunning();
    }

    private static bool IsRunning()
    {
        var processes = Process.GetProcessesByName("ollama");
        foreach (var p in processes) p.Dispose();
        return processes.Length > 0;
    }
}
