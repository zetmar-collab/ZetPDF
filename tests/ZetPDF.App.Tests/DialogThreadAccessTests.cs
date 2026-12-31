using System.Text.RegularExpressions;

namespace ZetPDF.App.Tests;

/// <summary>
/// Operacje na dokumencie i z paskiem postępu działają w wątku roboczym, a kontrolki WPF można czytać tylko w wątku UI.
/// Wartości z okna dialogowego trzeba więc odczytać do zmiennych przed przekazaniem lambdy.
/// </summary>
public class DialogThreadAccessTests
{
    private static string SourceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ZetPDF.sln"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "src");
    }

    [Fact]
    public void Background_lambdas_do_not_read_dialog_controls()
    {
        var files = Directory.EnumerateFiles(SourceRoot(), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Select(f => (Name: Path.GetFileName(f), Text: File.ReadAllText(f))).ToList();

        // właściwości okien, które przy każdym odczycie sięgają do kontrolki
        var live = new HashSet<string>();
        foreach (var (_, text) in files)
        {
            var classes = Regex.Matches(text, @"\bclass\s+(\w+)").ToList();
            foreach (Match p in Regex.Matches(text, @"public\s+[\w<>?\[\], ]+?\s(\w+)\s*=>([^;]*);"))
            {
                if (!Regex.IsMatch(p.Groups[2].Value, @"_\w+[!?]?\.(Text|IsChecked|SelectedItem|SelectedIndex|Value|RangeText|Pages)\b|ComboValue|\bRangeText\b|Ui\.Selected")) continue;
                var owner = classes.LastOrDefault(c => c.Index < p.Index)?.Groups[1].Value;
                if (owner is not null) live.Add(owner + "." + p.Groups[1].Value);
            }
        }
        Assert.Contains("RotateDialog.Degrees", live);

        var found = new List<string>();
        foreach (var (name, text) in files)
        {
            var vars = Regex.Matches(text, @"\b(\w+)\s*=\s*new\s+(?:[\w]+\.)*(\w+(?:Dialog|Window|Popup))\b")
                .Select(m => (Var: m.Groups[1].Value, Type: m.Groups[2].Value, m.Index)).ToList();
            foreach (Match call in Regex.Matches(text, @"\b(RunWithProgressAsync|RunAsync|ExecAsync|Task\.Run)\s*\("))
            {
                int depth = 1, i = call.Index + call.Length;
                for (; i < text.Length && depth > 0; i++) depth += text[i] == '(' ? 1 : text[i] == ')' ? -1 : 0;
                var args = text[(call.Index + call.Length)..i];
                int arrow = args.IndexOf("=>", StringComparison.Ordinal);
                if (arrow < 0) continue;
                // tylko sama lambda: kolejne argumenty wywołania są obliczane w wątku UI
                int end = arrow, nested = 0;
                for (; end < args.Length; end++)
                {
                    if (args[end] is '(' or '[' or '{') nested++;
                    else if (args[end] is ')' or ']' or '}') nested--;
                    else if (args[end] == ',' && nested == 0) break;
                }
                foreach (Match use in Regex.Matches(args[arrow..end], @"\b(\w+)\.(\w+)\b"))
                {
                    var dialog = vars.LastOrDefault(v => v.Var == use.Groups[1].Value && v.Index < call.Index);
                    if (dialog.Type is not null && live.Contains(dialog.Type + "." + use.Groups[2].Value))
                        found.Add($"{name}:{text[..call.Index].Count(c => c == '\n') + 1} {use.Value}");
                }
            }
        }
        Assert.True(found.Count == 0, string.Join("; ", found.Distinct()));
    }
}
