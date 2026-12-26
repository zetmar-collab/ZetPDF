using System.Windows;
using System.Windows.Controls;
using ZetPDF.Annotations.Forms;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Theming;

namespace ZetPDF.Annotations.UI.Dialogs;

/// <summary>Seryjne wypełnianie: podsumowanie dopasowania kolumn do pól, folder wyników i kolumna z nazwą pliku.</summary>
internal sealed class BatchFillDialog : Window
{
    private readonly TextBox _folder = new() { MinWidth = 300, IsReadOnly = true };
    private readonly ComboBox _name = new() { MinWidth = 220 };

    public BatchFillDialog(ILocalizationService loc, IDialogService? dialogs, SheetTable table, IReadOnlyList<string> matched, string folder)
    {
        Ui.SetupDialog(this, loc, "Annot.Batch.Title");
        var root = new StackPanel { Margin = new Thickness(16), Width = 480 };
        root.Children.Add(Text(loc.Format("Annot.Batch.Summary", table.Rows.Count, matched.Count, string.Join(", ", matched.Take(15)) + (matched.Count > 15 ? "…" : string.Empty)), ThemeKeys.TextPrimary));
        var ignored = table.Headers.Where(h => h.Length > 0 && !matched.Contains(h, StringComparer.OrdinalIgnoreCase)).ToList();
        if (ignored.Count > 0) root.Children.Add(Text(loc.Format("Annot.Batch.Ignored", string.Join(", ", ignored.Take(15)) + (ignored.Count > 15 ? "…" : string.Empty)), ThemeKeys.TextSecondary));

        root.Children.Add(Ui.Label(loc, "Annot.Batch.Folder"));
        _folder.Text = folder;
        System.Windows.Automation.AutomationProperties.SetName(_folder, loc["Annot.Batch.Folder"]);
        var row = new DockPanel();
        var browse = Ui.Button(loc, "Core.Button.Browse", (_, _) => { if (dialogs?.SelectFolder(loc["Annot.Batch.Folder"], _folder.Text) is { } f) _folder.Text = f; });
        DockPanel.SetDock(browse, Dock.Right);
        row.Children.Add(browse);
        row.Children.Add(_folder);
        root.Children.Add(row);

        root.Children.Add(Ui.Label(loc, "Annot.Batch.NameColumn"));
        System.Windows.Automation.AutomationProperties.SetName(_name, loc["Annot.Batch.NameColumn"]);
        _name.Items.Add(new ComboBoxItem { Content = loc["Annot.Batch.NameNumber"] });
        foreach (var h in table.Headers.Where(h => h.Length > 0).Distinct()) _name.Items.Add(new ComboBoxItem { Content = h, Tag = h });
        _name.SelectedIndex = 0;
        _name.HorizontalAlignment = HorizontalAlignment.Left;
        root.Children.Add(_name);
        root.Children.Add(Text(loc["Annot.Batch.Note"], ThemeKeys.TextSecondary));

        root.Children.Add(Ui.ButtonRow(
            Ui.Button(loc, "Annot.Batch.Create", (_, _) => DialogResult = true, isDefault: true),
            Ui.Button(loc, "Annot.Dialog.Cancel", (_, _) => DialogResult = false, isCancel: true)));
        Content = root;
    }

    public string Folder => _folder.Text;
    public string? NameColumn => (_name.SelectedItem as ComboBoxItem)?.Tag as string;

    private static TextBlock Text(string text, string brush)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 6) };
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }
}
