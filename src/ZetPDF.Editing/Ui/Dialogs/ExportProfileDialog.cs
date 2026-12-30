using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using ZetPDF.Core.Contracts;
using ZetPDF.Editing.Profiles;

namespace ZetPDF.Editing.Ui.Dialogs;

/// <summary>Wybór profilu z listy oraz tworzenie, zmiana i usuwanie własnych. OK wykonuje wybrany profil z ustawieniami widocznymi w oknie.</summary>
internal sealed class ExportProfileDialog : DialogBase
{
    private readonly ExportProfileService _profiles;
    private readonly IDialogService? _dialogs;
    private readonly ListBox _list = new() { Width = 220, Height = 330, Margin = new Thickness(0, 0, 16, 0) };
    private readonly TextBox _name = Ui.Box(), _dpi = Ui.Box("150", 70), _quality = Ui.Box("75", 70), _target = Ui.Box("0", 70), _copies = Ui.Box("1", 70);
    private readonly ComboBox _kind, _format, _perSheet = new() { Width = 70, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 3, 0, 3) };
    private readonly CheckBox _gray, _annotations, _actual, _high;
    private readonly PageRangePicker _range;
    private readonly StackPanel _editor = new(), _rangeBox = new();
    private readonly Dictionary<ExportProfileKind, List<UIElement>> _rows = new();
    private readonly TextBlock _hint, _readOnly;
    private readonly Button _save, _delete;
    private bool _loading;

    public ExportProfileDialog(ILocalizationService loc, ExportProfileService profiles, IDialogService? dialogs, int page, int count) : base(loc, "Edit.Profile.Title", 720)
    {
        _profiles = profiles;
        _dialogs = dialogs;
        _kind = Ui.Combo(loc, new[] { (ExportProfileKind.Pdf, "Edit.Profile.Kind.Pdf"), (ExportProfileKind.PdfA, "Edit.Profile.Kind.PdfA"), (ExportProfileKind.Images, "Edit.Profile.Kind.Images"), (ExportProfileKind.Print, "Edit.Profile.Kind.Print") }, ExportProfileKind.Pdf);
        _format = Ui.Combo(loc, new[] { (ImageFormat.Jpeg, "Edit.Format.Jpeg"), (ImageFormat.Png, "Edit.Format.Png"), (ImageFormat.Tiff, "Edit.Format.Tiff"), (ImageFormat.Bmp, "Edit.Format.Bmp") }, ImageFormat.Jpeg);
        foreach (int n in new[] { 1, 2, 4, 6, 9, 16 }) _perSheet.Items.Add(n);
        _gray = Ui.Check(loc, "Edit.Profile.Grayscale", false);
        _annotations = Ui.Check(loc, "Edit.Profile.Annotations", true);
        _actual = Ui.Check(loc, "Edit.Profile.ActualSize", false);
        _high = Ui.Check(loc, "Edit.Profile.HighQuality", false);
        _range = new PageRangePicker(loc, page, count, "profile");
        _hint = Ui.Text(string.Empty, secondary: true);
        _readOnly = Ui.Label(loc, "Edit.Profile.ReadOnly", secondary: true);

        _editor.Children.Add(Ui.Form((Ui.Label(loc, "Edit.Profile.Name"), Named(_name, "Edit.Profile.Name", loc)), (Ui.Label(loc, "Edit.Profile.Kind"), Named(_kind, "Edit.Profile.Kind", loc))));
        Row("Edit.Profile.Target", _target, ExportProfileKind.Pdf);
        Row("Edit.Convert.Format", _format, ExportProfileKind.Images);
        Row("Edit.Profile.Dpi", _dpi, ExportProfileKind.Pdf, ExportProfileKind.Images);
        Row("Edit.Convert.JpegQuality", _quality, ExportProfileKind.Pdf, ExportProfileKind.Images);
        Row("Edit.Profile.Copies", _copies, ExportProfileKind.Print);
        Row("Edit.Profile.PagesPerSheet", _perSheet, ExportProfileKind.Print);
        Row(null, _high, ExportProfileKind.Print);
        Row(null, _actual, ExportProfileKind.Print);
        Row(null, _annotations, ExportProfileKind.Print);
        Row(null, _gray, ExportProfileKind.Pdf, ExportProfileKind.PdfA, ExportProfileKind.Images, ExportProfileKind.Print);

        _rangeBox.Children.Add(Ui.Label(loc, "Edit.Range.Title"));
        _rangeBox.Children.Add(_range);
        var right = new StackPanel();
        right.Children.Add(_readOnly);
        right.Children.Add(_editor);
        right.Children.Add(_hint);
        right.Children.Add(_rangeBox);

        var add = Ui.Button(loc, "Edit.Profile.New", (_, _) => CreateCopy());
        add.Margin = new Thickness(0);
        _save = Ui.Button(loc, "Edit.Profile.Save", (_, _) => SaveCurrent());
        _delete = Ui.Button(loc, "Edit.Profile.Delete", (_, _) => DeleteCurrent());
        var manage = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var b in new[] { add, _save, _delete }) manage.Children.Add(b);
        right.Children.Add(manage);

        var body = new DockPanel();
        AutomationProperties.SetName(_list, loc["Edit.Profile.Title"]);
        DockPanel.SetDock(_list, Dock.Left);
        body.Children.Add(_list);
        body.Children.Add(right);
        SetBody(body);
        AddOkCancel("Edit.Profile.Run");

        _kind.SelectionChanged += (_, _) => UpdateRows();
        _list.SelectionChanged += (_, _) => ShowSelected();
        Fill(profiles.LastUsed);
    }

    /// <summary>Wybrany profil z wartościami z okna.</summary>
    public ExportProfile Profile { get; private set; } = ExportProfileService.BuiltIn[0];

    public string RangeText => _rangeBox.Visibility == Visibility.Visible ? _range.RangeText ?? string.Empty : string.Empty;

    private static T Named<T>(T control, string key, ILocalizationService loc) where T : FrameworkElement
    {
        AutomationProperties.SetName(control, loc[key]);
        return control;
    }

    private void Row(string? key, FrameworkElement control, params ExportProfileKind[] kinds)
    {
        FrameworkElement row = control;
        if (key is not null)
        {
            if (control is TextBox) control.HorizontalAlignment = HorizontalAlignment.Left;
            AutomationProperties.SetName(control, L[key]);
            var label = Ui.Label(L, key);
            label.Width = 210;
            var panel = new DockPanel();
            DockPanel.SetDock(label, Dock.Left);
            panel.Children.Add(label);
            panel.Children.Add(control);
            row = panel;
        }
        foreach (var k in kinds) (_rows.TryGetValue(k, out var l) ? l : _rows[k] = new List<UIElement>()).Add(row);
        _editor.Children.Add(row);
    }

    internal void Fill(string selectId)
    {
        _list.Items.Clear();
        foreach (var p in _profiles.Profiles)
        {
            var item = new ListBoxItem { Content = p.IsBuiltIn ? L[p.Name] : p.Name, Tag = p };
            _list.Items.Add(item);
            if (p.Id == selectId) _list.SelectedItem = item;
        }
        if (_list.SelectedItem is null) _list.SelectedIndex = 0;
    }

    private ExportProfile? Selected => (_list.SelectedItem as ListBoxItem)?.Tag as ExportProfile;

    private void ShowSelected()
    {
        if (Selected is not { } p) return;
        ShowError(null);
        _loading = true;
        _name.Text = p.IsBuiltIn ? L[p.Name] : p.Name;
        _kind.SelectedItem = _kind.Items.Cast<ComboBoxItem>().First(i => Equals(i.Tag, p.Kind));
        _format.SelectedItem = _format.Items.Cast<ComboBoxItem>().First(i => Equals(i.Tag, p.Format));
        _dpi.Text = p.Dpi.ToString(CultureInfo.CurrentCulture);
        _quality.Text = p.JpegQuality.ToString(CultureInfo.CurrentCulture);
        _target.Text = p.TargetMegabytes.ToString("0.##", CultureInfo.CurrentCulture);
        _copies.Text = p.Copies.ToString(CultureInfo.CurrentCulture);
        _perSheet.SelectedItem = p.PagesPerSheet;
        _gray.IsChecked = p.Grayscale;
        _annotations.IsChecked = p.PrintAnnotations;
        _actual.IsChecked = p.ActualSize;
        _high.IsChecked = p.HighQuality;
        _loading = false;
        _editor.IsEnabled = _save.IsEnabled = _delete.IsEnabled = !p.IsBuiltIn;
        _readOnly.Visibility = p.IsBuiltIn ? Visibility.Visible : Visibility.Collapsed;
        UpdateRows();
    }

    private void UpdateRows()
    {
        if (_loading) return;
        var kind = Ui.Selected<ExportProfileKind>(_kind);
        var visible = _rows[kind];
        foreach (var row in _rows.Values.SelectMany(r => r).Distinct()) row.Visibility = visible.Contains(row) ? Visibility.Visible : Visibility.Collapsed;
        _rangeBox.Visibility = kind is ExportProfileKind.Images or ExportProfileKind.Print ? Visibility.Visible : Visibility.Collapsed;
        _hint.Text = L["Edit.Profile.Hint." + kind];
    }

    /// <summary>Wartości z okna albo null z komunikatem o błędnej.</summary>
    internal ExportProfile? Read()
    {
        if (Selected is not { } p) return null;
        if (p.IsBuiltIn) return p;
        var kind = Ui.Selected<ExportProfileKind>(_kind);
        if (string.IsNullOrWhiteSpace(_name.Text)) return Fail("Edit.Profile.Error.Name");
        int dpi = p.Dpi, quality = p.JpegQuality, copies = p.Copies;
        double target = p.TargetMegabytes;
        if (kind is ExportProfileKind.Pdf or ExportProfileKind.Images)
        {
            if (!Int(_dpi, out dpi) || (dpi < 36 && !(kind == ExportProfileKind.Pdf && dpi == 0)) || dpi > 1200) return Fail("Edit.Profile.Error.Dpi");
            if (!Int(_quality, out quality) || quality is < 1 or > 100) return Fail("Edit.Profile.Error.Quality");
        }
        if (kind == ExportProfileKind.Pdf && (!double.TryParse(_target.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out target) || target is < 0 or > 2000)) return Fail("Edit.Profile.Error.Target");
        if (kind == ExportProfileKind.Print && (!Int(_copies, out copies) || copies is < 1 or > 999)) return Fail("Edit.Profile.Error.Copies");
        ShowError(null);
        return p with
        {
            Name = _name.Text.Trim(), Kind = kind, Format = Ui.Selected<ImageFormat>(_format), Dpi = dpi, JpegQuality = quality, TargetMegabytes = target, Copies = copies,
            PagesPerSheet = _perSheet.SelectedItem is int n ? n : 1, Grayscale = _gray.IsChecked == true, PrintAnnotations = _annotations.IsChecked == true,
            ActualSize = _actual.IsChecked == true, HighQuality = _high.IsChecked == true,
        };
    }

    private static bool Int(TextBox box, out int value) => int.TryParse(box.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out value);

    private ExportProfile? Fail(string key)
    {
        ShowError(L[key]);
        return null;
    }

    internal void CreateCopy()
    {
        if (Selected is not { } p) return;
        var names = _profiles.Profiles.Select(x => x.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        var first = L.Format("Edit.Profile.CopyName", p.IsBuiltIn ? L[p.Name] : p.Name);
        var name = first;
        for (int i = 2; names.Contains(name); i++) name = $"{first} {i}";
        var copy = p with { Id = Guid.NewGuid().ToString("N"), Name = name };
        _profiles.Save(copy);
        Fill(copy.Id);
        _name.Focus();
        _name.SelectAll();
    }

    internal bool SaveCurrent()
    {
        if (Read() is not { } p) return false;
        if (p.IsBuiltIn) return true;
        _profiles.Save(p);
        Fill(p.Id);
        return true;
    }

    private void DeleteCurrent()
    {
        if (Selected is not { IsBuiltIn: false } p || _dialogs?.Confirm(L.Format("Edit.Profile.ConfirmDelete", p.Name), L["Edit.Profile.Title"]) == false) return;
        _profiles.Delete(p.Id);
        Fill(string.Empty);
    }

    protected override bool Validate()
    {
        if (Read() is not { } p) return false;
        if (_rangeBox.Visibility == Visibility.Visible && _range.RangeText is null) { ShowError(L["Edit.Range.Invalid"]); return false; }
        if (!p.IsBuiltIn) _profiles.Save(p);
        _profiles.LastUsed = p.Id;
        Profile = p;
        return true;
    }
}
