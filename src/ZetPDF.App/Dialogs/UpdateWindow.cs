using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using ZetPDF.App.Shell;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Services;
using ZetPDF.Core.Theming;

namespace ZetPDF.App.Dialogs;

/// <summary>Propozycja nowej wersji: numer, opis zmian i decyzja. Zamknięcie okna = „Później”.</summary>
internal sealed class UpdateWindow : Window
{
    public UpdateWindow(ILocalizationService loc, UpdateInfo info, string currentVersion, bool installed)
    {
        Title = loc["Shell.Update.Title"];
        Width = 560;
        Height = 440;
        MinWidth = 460;
        MinHeight = 320;
        AutomationProperties.SetAutomationId(this, "Shell.UpdateWindow");

        var install = Choose(loc[installed ? "Shell.Update.Install" : "Shell.Update.OpenPage"], UpdateChoice.Install);
        install.IsDefault = true;
        var later = Choose(loc["Shell.Update.Later"], UpdateChoice.Later);
        later.IsCancel = true;
        var skip = Choose(loc["Shell.Update.Skip"], UpdateChoice.Skip);
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Children = { install, later, skip } };
        var footer = new Border { Padding = new Thickness(16, 12, 16, 12), Child = buttons };
        footer.SetResourceReference(Border.BackgroundProperty, ThemeKeys.SurfaceAlt);
        DockPanel.SetDock(footer, Dock.Bottom);

        var top = new StackPanel { Margin = new Thickness(16, 14, 16, 10) };
        top.Children.Add(new TextBlock { Text = loc.Format("Shell.Update.Available", info.Version), FontSize = 18, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        var details = new TextBlock
        {
            Text = loc.Format(installed ? "Shell.Update.Details" : "Shell.Update.DetailsPortable", currentVersion, (info.Size / 1048576.0).ToString("0", System.Globalization.CultureInfo.CurrentCulture)),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0),
        };
        details.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.TextSecondary);
        top.Children.Add(details);
        DockPanel.SetDock(top, Dock.Top);

        var notes = new TextBox
        {
            Text = info.Notes.Length > 0 ? info.Notes : loc["Shell.Update.NoNotes"], IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(16, 0, 16, 12), Padding = new Thickness(8), VerticalContentAlignment = VerticalAlignment.Top,
        };
        AutomationProperties.SetName(notes, loc["Shell.Update.Notes"]);
        Content = new DockPanel { Children = { footer, top, notes } };
    }

    public UpdateChoice Choice { get; private set; } = UpdateChoice.Later;

    private Button Choose(string text, UpdateChoice choice)
    {
        var b = new Button { Content = text, MinWidth = 88, Margin = new Thickness(8, 0, 0, 0) };
        b.Click += (_, _) => { Choice = choice; Close(); };
        return b;
    }
}
