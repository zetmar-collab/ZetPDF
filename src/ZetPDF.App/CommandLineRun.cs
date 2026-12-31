using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Localization;
using ZetPDF.Security;

namespace ZetPDF.App;

/// <summary>
/// Działanie z Kreatora uruchomione z linii poleceń, bez okien:
/// <c>ZetPDF.exe --run-action "nazwa lub id" --out folder [--suffix _x] [--overwrite] [--report plik.txt] pliki-lub-foldery…</c>.
/// Kod wyjścia: 0 – wszystko się udało, 1 – część plików nie, 2 – błędne wywołanie (nic nie przetworzono).
/// </summary>
internal static class CommandLineRun
{
    public const string Argument = "--run-action";
    public const int Ok = 0, SomeFailed = 1, BadUsage = 2;

    public sealed record Request(string Action, string Output, string Suffix, bool Overwrite, string? Report, IReadOnlyList<string> Inputs);

    public static Request? Parse(IReadOnlyList<string> args)
    {
        string? action = null, output = null, report = null;
        string suffix = string.Empty;
        bool overwrite = false;
        var inputs = new List<string>();
        for (int i = 0; i < args.Count; i++)
        {
            var a = args[i];
            string? Next() => i + 1 < args.Count ? args[++i] : null;
            switch (a.ToLowerInvariant())
            {
                case Argument: action = Next(); break;
                case "--out": output = Next(); break;
                case "--suffix": if (Next() is { } s) suffix = s; else return null; break;
                case "--report": if ((report = Next()) is null) return null; break;
                case "--overwrite": overwrite = true; break;
                default:
                    if (a.StartsWith("--", StringComparison.Ordinal)) return null;
                    inputs.Add(a);
                    break;
            }
        }
        return string.IsNullOrWhiteSpace(action) || string.IsNullOrWhiteSpace(output) || inputs.Count == 0 ? null : new Request(action, output, suffix, overwrite, report, inputs);
    }

    public static async Task<int> ExecuteAsync(IActionWizard wizard, ILocalizationService loc, IReadOnlyList<string> args, TextWriter console, CancellationToken ct = default)
    {
        var log = new StringBuilder();
        void Line(string text)
        {
            console.WriteLine(text);
            log.AppendLine(text);
        }

        if (Parse(args) is not { } request)
        {
            Line(loc["Shell.Cli.Usage"]);
            return BadUsage;
        }
        int code;
        try { code = await RunAsync(wizard, loc, request, Line, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        {
            Line(loc.Describe(ex));
            code = BadUsage;
        }
        if (request.Report is { } path)
        {
            try { File.WriteAllText(path, log.ToString(), new UTF8Encoding(true)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                console.WriteLine(loc.Describe(ex, path));
                code = Math.Max(code, SomeFailed);
            }
        }
        return code;
    }

    private static async Task<int> RunAsync(IActionWizard wizard, ILocalizationService loc, Request request, Action<string> line, CancellationToken ct)
    {
        var actions = await wizard.GetActionsAsync(ct).ConfigureAwait(false);
        string Name(ActionDefinition a) => loc.HasKey(a.Name) ? loc[a.Name] : a.Name;
        var matches = actions.Where(a => string.Equals(a.Id, request.Action, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count == 0) matches = actions.Where(a => string.Equals(Name(a), request.Action, StringComparison.CurrentCultureIgnoreCase)).ToList();
        if (matches.Count != 1)
        {
            line(loc.Format("Shell.Cli.UnknownAction", request.Action));
            foreach (var a in actions) line($"  {a.Id}  {Name(a)}");
            return BadUsage;
        }
        var action = matches[0];
        if (ActionWizard.NeedsPasswords(action) || ActionWizard.NeedsSignature(action))
        {
            line(loc["Shell.Cli.Interactive"]);
            return BadUsage;
        }

        var files = new List<string>();
        foreach (var input in request.Inputs)
        {
            if (Directory.Exists(input)) files.AddRange(Directory.EnumerateFiles(input, "*.pdf").Order(StringComparer.CurrentCultureIgnoreCase));
            else files.Add(input);
        }
        if (files.Count == 0)
        {
            line(loc["Shell.Cli.NoFiles"]);
            return BadUsage;
        }
        var report = await wizard.RunAsync(action, files, new ActionRunOptions
        {
            OutputDirectory = Path.GetFullPath(request.Output), FileNameSuffix = request.Suffix, OverwriteExisting = request.Overwrite,
        }, ct: ct).ConfigureAwait(false);
        foreach (var r in report.Files)
        {
            line(r.Success ? $"OK    {r.InputPath} -> {r.OutputPath}" : $"{loc["Shell.Cli.Failed"]}  {r.InputPath}: {r.Error}");
            if (r.Warning is not null) line("      " + r.Warning);
        }
        line(loc.Format("Shell.Cli.Summary", report.Succeeded, report.Failed));
        return report.Failed == 0 ? Ok : SomeFailed;
    }

    /// <summary>Program okienkowy nie ma konsoli; wypisujemy do tej, z której go uruchomiono (przekierowanie wyjścia działa bez tego).</summary>
    public static TextWriter Console()
    {
        // do pliku lub potoku w UTF-8, żeby polskie znaki w raporcie nie zależały od strony kodowej
        if (System.Console.IsOutputRedirected) return new StreamWriter(System.Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        AttachConsole(-1);
        return System.Console.Out;
    }

    [DllImport("kernel32")]
    private static extern bool AttachConsole(int processId);
}
