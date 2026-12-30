using System.IO;
using System.Windows;
using ZetPDF.Core.Contracts;

namespace ZetPDF.App.Dialogs;

/// <summary>Teksty pomocy: instrukcja obsługi (rozdziały z zasobów) i licencja programu (osadzony plik).</summary>
public partial class HelpTextWindow : Window
{
    public sealed record Section(string Title, string Body);

    private readonly Func<IReadOnlyList<Section>> _sections;
    private readonly Func<string> _title;

    private HelpTextWindow(ILocalizationService loc, Func<string> title, Func<IReadOnlyList<Section>> sections, Action? showShortcuts)
    {
        InitializeComponent();
        _title = title;
        _sections = sections;
        SectionList.SelectionChanged += (_, _) =>
        {
            if (SectionList.SelectedItem is not Section s) return;
            BodyText.Text = s.Body;
            BodyText.ScrollToHome();
        };
        if (showShortcuts is null) ShortcutsButton.Visibility = Visibility.Collapsed;
        else ShortcutsButton.Click += (_, _) => showShortcuts();
        loc.CultureChanged += OnCulture;
        Closed += (_, _) => loc.CultureChanged -= OnCulture;
        Refresh();
    }

    public static HelpTextWindow Manual(ILocalizationService loc, Action showShortcuts) =>
        new(loc, () => loc["Cmd.Help.Manual"], () => ManualSections(loc), showShortcuts);

    public static HelpTextWindow ProgramLicense(ILocalizationService loc)
    {
        var w = new HelpTextWindow(loc, () => loc["Shell.About.ProgramLicense"],
            () => new[] { new Section(loc["Shell.About.ProgramLicense"], ReadProgramLicense()) }, null);
        w.SectionList.Visibility = Visibility.Collapsed;
        return w;
    }

    /// <summary>Rozdziały instrukcji: kolejne klucze Shell.Manual.N.Title/Body w bieżącym języku.</summary>
    public static IReadOnlyList<Section> ManualSections(ILocalizationService loc) =>
        Enumerable.Range(1, ManualSectionCount).Select(i => new Section(loc[$"Shell.Manual.{i}.Title"], loc[$"Shell.Manual.{i}.Body"])).ToList();

    public const int ManualSectionCount = 9;

    public static string ReadProgramLicense()
    {
        var assembly = typeof(HelpTextWindow).Assembly;
        var name = assembly.GetManifestResourceNames().Single(n => n.EndsWith("Licenses.ZetPDF-LICENSE.txt", StringComparison.Ordinal));
        using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
        return reader.ReadToEnd();
    }

    private void OnCulture(object? sender, EventArgs e) => Refresh();

    private void Refresh()
    {
        int selected = Math.Max(0, SectionList.SelectedIndex);
        Title = _title();
        SectionList.ItemsSource = _sections();
        SectionList.SelectedIndex = selected;
    }
}
