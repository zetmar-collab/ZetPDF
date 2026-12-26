using System.Windows;
using System.Windows.Controls;
using ZetPDF.Core.Contracts;

namespace ZetPDF.Editing.Ui.Dialogs;

/// <summary>Raport po zastosowaniu redakcji: co usunięto, gdzie te same teksty zostały i czego nie dało się sprawdzić.</summary>
internal sealed class RedactionReportDialog : DialogBase
{
    public RedactionReportDialog(ILocalizationService loc, RedactionReport report) : base(loc, "Edit.Redact.Report.Title", 560)
    {
        var body = new StackPanel();
        body.Children.Add(Ui.Text(loc.Format("Edit.Redact.Report.Summary", report.Areas, report.Pages)));
        var result = Ui.Text(Verdict(loc, report));
        result.FontWeight = FontWeights.SemiBold;
        result.Margin = new Thickness(0, 10, 0, 6);
        body.Children.Add(result);
        if (report.Leftovers.Count > 0)
        {
            var list = new ListBox { MaxHeight = 220 };
            System.Windows.Automation.AutomationProperties.SetName(list, loc["Edit.Redact.Report.List"]);
            foreach (var line in Lines(loc, report)) list.Items.Add(line);
            body.Children.Add(list);
        }
        if (report.PagesNotChecked.Count > 0) body.Children.Add(Note(loc.Format("Edit.Redact.Report.Pages", Pages(report.PagesNotChecked))));
        if (report.AttachmentsNotChecked > 0) body.Children.Add(Note(loc.Format("Edit.Redact.Report.Attachments", report.AttachmentsNotChecked)));
        if (report.DataNotChecked > 0) body.Children.Add(Note(loc.Format("Edit.Redact.Report.Data", report.DataNotChecked)));
        SetBody(body);
        Buttons.Children.Add(Ui.Button(loc, "Edit.Dialog.Ok", (_, _) => DialogResult = true, isDefault: true, isCancel: true));
    }

    private static TextBlock Note(string text)
    {
        var t = Ui.Text(text);
        t.Margin = new Thickness(0, 8, 0, 0);
        return t;
    }

    internal static string Verdict(ILocalizationService loc, RedactionReport r) =>
        loc[r.Leftovers.Count > 0 ? "Edit.Redact.Report.Found" : r.Fragments == 0 ? "Edit.Redact.Report.NoText" : "Edit.Redact.Report.Clean"];

    internal static IEnumerable<string> Lines(ILocalizationService loc, RedactionReport r) => r.Leftovers.Select(l =>
        loc.Format(l.PageIndex >= 0 ? "Edit.Redact.Report.ItemPage" : "Edit.Redact.Report.Item", l.Text, loc["Edit.Redact.Report.Place." + l.Place], l.PageIndex + 1));

    /// <summary>Numery stron od 1; długa lista jest skracana.</summary>
    internal static string Pages(IReadOnlyList<int> pages) => string.Join(", ", pages.Take(20).Select(p => p + 1)) + (pages.Count > 20 ? "…" : string.Empty);
}
