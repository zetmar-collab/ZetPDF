using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Theming;

namespace ZetPDF.Security.UI;

/// <summary>
/// Wyniki porównania: lista zmian z filtrem (tekst / grafika) i oba dokumenty obok siebie, przewijane razem. Strony, które sobie
/// odpowiadają, leżą w jednym rzędzie o wspólnej wysokości, więc wspólne przesunięcie pokazuje zawsze ten sam fragment obu wersji.
/// Podświetlenia: wstawione / usunięte / zmienione (pędzle Brush.Diff.*). Ctrl+. / Ctrl+, – następna/poprzednia zmiana.
/// </summary>
internal sealed class CompareWindow : Window
{
    private enum ChangeFilter { All, Text, Graphics }

    private const double RenderScale = 1.5;
    private readonly ILocalizationService _loc;
    private readonly CompareResult _result;
    private readonly ListBox _changes = new();
    private readonly ComboBox _filter = new() { Margin = new Thickness(8, 0, 8, 6) };
    private readonly CheckBox _sync;
    private readonly TextBlock _headerA, _headerB, _summary;
    private readonly Pane _a, _b;
    private double _zoom = 1;
    private bool _following;

    /// <summary>Jedna strona dokumentu na liście; obraz powstaje dopiero, gdy strona jest blisko widocznego obszaru.</summary>
    private sealed class PageView
    {
        public required int Page { get; init; }
        public required Grid Host { get; init; }
        public Image Image { get; } = new();
        public Canvas Overlay { get; } = new();
        public bool Requested { get; set; }
    }

    private sealed class Pane
    {
        public required IRenderDocument? Document { get; init; }
        public required bool SideA { get; init; }
        public ScrollViewer Scroll { get; } = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = true };
        public StackPanel Pages { get; } = new();
        public ScaleTransform Scale { get; } = new(1, 1);
        public List<PageView> Views { get; } = new();
        public PageView? Find(int page) => page < 0 ? null : Views.FirstOrDefault(v => v.Page == page);
    }

    public CompareWindow(ILocalizationService loc, CompareResult result, IRenderDocument? docA, IRenderDocument? docB, Action report,
        Action<IReadOnlyList<(int PageA, int PageB)>>? rematch = null, string pairs = "")
    {
        _loc = loc;
        _result = result;
        this.Loc(TitleProperty, loc, "Security.Compare.Window.Title");
        Width = 1200;
        Height = 800;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this.Themed(BackgroundProperty, ThemeKeys.WindowBackground).Themed(ForegroundProperty, ThemeKeys.TextPrimary);
        SetResourceReference(FontFamilyProperty, ThemeKeys.FontUi);

        _summary = Ui.Plain(string.Empty);
        _summary.Margin = new Thickness(8);
        _headerA = Ui.Plain(string.Empty, wrap: false);
        _headerB = Ui.Plain(string.Empty, wrap: false);

        _changes.SelectionChanged += (_, _) => ShowSelected();
        System.Windows.Automation.AutomationProperties.SetName(_changes, loc["Security.Compare.Changes"]);
        foreach (var f in Enum.GetValues<ChangeFilter>())
            _filter.Items.Add(new ComboBoxItem { Tag = f }.Loc(ContentControl.ContentProperty, loc, "Security.Compare.Filter." + f));
        _filter.SelectedIndex = 0;
        _filter.SelectionChanged += (_, _) => FillChanges();
        System.Windows.Automation.AutomationProperties.SetName(_filter, loc["Security.Compare.Filter"]);

        var toolbar = Ui.Row(
            Ui.Button(loc, "Security.Compare.Previous", (_, _) => Move(-1)),
            Ui.Button(loc, "Security.Compare.Next", (_, _) => Move(+1)),
            Ui.Button(loc, "Security.Compare.ReportButton", (_, _) => report()));
        toolbar.Margin = new Thickness(8, 8, 8, 0);
        _sync = Ui.Check(loc, "Security.Compare.Sync", true);
        _sync.Checked += (_, _) => { if (_a is not null) Follow(_a, _b!); };
        var zoomRow = Ui.Row(_sync, ZoomButton("−", "Security.Compare.ZoomOut", 1 / 1.25), ZoomButton("+", "Security.Compare.ZoomIn", 1.25));
        zoomRow.Margin = new Thickness(8, 0, 8, 6);

        var tools = new List<FrameworkElement> { toolbar, _summary };
        if (rematch is not null) tools.Add(PairsPanel(rematch, pairs));
        tools.Add(_filter);
        tools.Add(zoomRow);
        var left = new DockPanel { Width = 330 };
        foreach (var e in tools)
        {
            DockPanel.SetDock(e, Dock.Top);
            left.Children.Add(e);
        }
        left.Children.Add(_changes);

        _a = new Pane { Document = docA, SideA = true };
        _b = new Pane { Document = docB, SideA = false };
        BuildRows();
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(left);
        var colA = Column(_headerA, _a);
        var colB = Column(_headerB, _b);
        Grid.SetColumn(colA, 1);
        Grid.SetColumn(colB, 2);
        grid.Children.Add(colA);
        grid.Children.Add(colB);
        Content = grid;
        _a.Scroll.ScrollChanged += (_, _) => { Follow(_a, _b); ShowVisible(_a); };
        _b.Scroll.ScrollChanged += (_, _) => { Follow(_b, _a); ShowVisible(_b); };
        _a.Scroll.SizeChanged += (_, _) => ApplyZoom();

        InputBindings.Add(new KeyBinding(new RelayCommand(() => Move(+1)), Key.OemPeriod, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new RelayCommand(() => Move(-1)), Key.OemComma, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new RelayCommand(Close), Key.Escape, ModifierKeys.None));
        _loc.CultureChanged += OnCultureChanged;
        Closed += (_, _) => _loc.CultureChanged -= OnCultureChanged;

        UpdateSummary();
        FillChanges();
        UpdateHeaders();
        Loaded += (_, _) =>
        {
            ApplyZoom();
            if (_changes.Items.Count > 0) Dispatcher.BeginInvoke(ShowSelected, System.Windows.Threading.DispatcherPriority.Loaded);
        };
    }

    internal IEnumerable<CompareChange> ShownChanges => _changes.Items.Cast<ListBoxItem>().Select(i => (CompareChange)i.Tag);
    internal ComboBox Filter => _filter;
    internal (ScrollViewer A, ScrollViewer B) Panes => (_a.Scroll, _b.Scroll);

    private Button ZoomButton(string text, string key, double factor)
    {
        var b = new Button { Content = text, MinWidth = 32, Margin = new Thickness(8, 0, 0, 0) }.Tip(_loc, key);
        System.Windows.Automation.AutomationProperties.SetName(b, _loc[key]);
        b.Click += (_, _) => { _zoom = Math.Clamp(_zoom * factor, 0.5, 6); ApplyZoom(); };
        return b;
    }

    private FrameworkElement PairsPanel(Action<IReadOnlyList<(int PageA, int PageB)>> rematch, string current)
    {
        var box = new TextBox { Text = current, MinWidth = 170 };
        System.Windows.Automation.AutomationProperties.SetName(box, _loc["Security.Compare.Pairs.Label"]);
        var error = Ui.Plain(string.Empty, secondary: true);
        var apply = Ui.Button(_loc, "Security.Compare.Pairs.Apply", (_, _) =>
        {
            if (CompareService.TryParsePairs(box.Text, _result.PageCountA, _result.PageCountB, out var parsed)) rematch(parsed);
            else error.Text = _loc["Security.Compare.Pairs.Error"];
        });
        var label = Ui.Plain(string.Empty);
        label.Loc(TextBlock.TextProperty, _loc, "Security.Compare.Pairs.Label");
        var panel = new StackPanel { Margin = new Thickness(8, 0, 8, 6) };
        panel.Children.Add(label);
        panel.Children.Add(Ui.Row(box, apply));
        panel.Children.Add(error);
        return panel;
    }

    private static bool IsGraphic(CompareChange c) => c.TextA.Length == 0 && c.TextB.Length == 0;

    private bool Passes(CompareChange c) => (_filter.SelectedItem as ComboBoxItem)?.Tag switch
    {
        ChangeFilter.Text => !IsGraphic(c),
        ChangeFilter.Graphics => IsGraphic(c),
        _ => true,
    };

    private void FillChanges()
    {
        var current = Current;
        _changes.Items.Clear();
        foreach (var c in _result.Changes.Where(Passes)) _changes.Items.Add(new ListBoxItem { Content = BuildChangeItem(c), Tag = c });
        _changes.SelectedItem = _changes.Items.Cast<ListBoxItem>().FirstOrDefault(i => ReferenceEquals(i.Tag, current)) ?? (_changes.Items.Count > 0 ? _changes.Items[0] : null);
        if (_changes.Items.Count == 0) DrawOverlays();
    }

    private CompareChange? Current => (_changes.SelectedItem as ListBoxItem)?.Tag as CompareChange;

    private void OnCultureChanged(object? sender, EventArgs e)
    {
        UpdateSummary();
        foreach (ListBoxItem item in _changes.Items) item.Content = BuildChangeItem((CompareChange)item.Tag);
        UpdateHeaders();
    }

    private void UpdateSummary()
    {
        var r = _result;
        _summary.Text = r.Changes.Count == 0 ? _loc["Security.Compare.NoChanges"]
            : _loc.Format("Security.Compare.Report.Summary", r.Changes.Count, r.Changes.Count(x => x.Kind == CompareChangeKind.Inserted),
                r.Changes.Count(x => x.Kind == CompareChangeKind.Deleted), r.Changes.Count(x => x.Kind == CompareChangeKind.Changed));
        if (r.NotCompared.Count > 0) _summary.Text += Environment.NewLine + CompareService.NotComparedText(r, _loc.CurrentCulture);
        foreach (var line in CompareService.CompletenessLines(r, _loc.CurrentCulture)) _summary.Text += Environment.NewLine + line;
    }

    private FrameworkElement BuildChangeItem(CompareChange c)
    {
        var culture = _loc.CurrentCulture;
        var p = new StackPanel { Margin = new Thickness(2, 3, 2, 3) };
        var head = Ui.Plain(string.Format(culture, "{0}. {1} – {2} / {3}", c.Index + 1, CompareService.KindText(c.Kind, culture), CompareService.PageText(c.PageA), CompareService.PageText(c.PageB)), wrap: false);
        head.FontWeight = FontWeights.SemiBold;
        var swatch = new Rectangle { Width = 10, Height = 10, Margin = new Thickness(0, 0, 6, 0) };
        swatch.SetResourceReference(Shape.FillProperty, BrushKey(c.Kind));
        p.Children.Add(Ui.Row(swatch, head));
        if (c.TextA.Length == 0 && c.TextB.Length == 0) p.Children.Add(Ui.Plain(_loc["Security.Compare.Graphic"], secondary: true));
        if (c.TextA.Length > 0) p.Children.Add(Ui.Plain("− " + Trim(c.TextA), secondary: true));
        if (c.TextB.Length > 0) p.Children.Add(Ui.Plain("+ " + Trim(c.TextB), secondary: true));
        return p;
    }

    private static string Trim(string s) => s.Length > 160 ? s[..160] + "…" : s;

    private static string BrushKey(CompareChangeKind k) => k switch
    {
        CompareChangeKind.Inserted => ThemeKeys.DiffInserted,
        CompareChangeKind.Deleted => ThemeKeys.DiffDeleted,
        _ => ThemeKeys.DiffChanged,
    };

    private FrameworkElement Column(TextBlock header, Pane pane)
    {
        header.Margin = new Thickness(8, 8, 8, 4);
        pane.Pages.LayoutTransform = pane.Scale;
        pane.Pages.HorizontalAlignment = HorizontalAlignment.Center;
        pane.Scroll.Content = pane.Pages;
        pane.Scroll.SetResourceReference(BackgroundProperty, ThemeKeys.ViewerBackground);
        System.Windows.Automation.AutomationProperties.SetName(pane.Scroll, pane.SideA ? _result.NameA : _result.NameB);
        var dock = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        dock.Children.Add(header);
        dock.Children.Add(pane.Scroll);
        return dock;
    }

    private static Size PageSize(IRenderDocument? doc, int page) =>
        doc is null || page < 0 || page >= doc.PageCount ? Size.Empty : new Size(doc.Pages[page].DisplaySize.Width * RenderScale, doc.Pages[page].DisplaySize.Height * RenderScale);

    private void BuildRows()
    {
        // Strony dodane w nowej wersji stoją w mapie na końcu; w widoku trafiają na swoje miejsce między pozostałe.
        var rows = _result.PageMap.Where(m => m.PageA >= 0).ToList();
        foreach (var added in _result.PageMap.Where(m => m.PageA < 0).OrderBy(m => m.PageB))
        {
            int after = rows.FindLastIndex(m => m.PageB >= 0 && m.PageB < added.PageB);
            rows.Insert(after + 1, added);
        }
        foreach (var (pageA, pageB) in rows)
        {
            var a = PageSize(_a.Document, pageA);
            var b = PageSize(_b.Document, pageB);
            double height = Math.Max(a.IsEmpty ? 0 : a.Height, b.IsEmpty ? 0 : b.Height);
            if (height <= 0) continue;
            AddRow(_a, pageA, a, height);
            AddRow(_b, pageB, b, height);
        }
    }

    private static void AddRow(Pane pane, int page, Size size, double height)
    {
        var row = new Border { Height = height, Margin = new Thickness(8), HorizontalAlignment = HorizontalAlignment.Center };
        pane.Pages.Children.Add(row);
        if (size.IsEmpty) return; // strony nie ma w tej wersji: pusty rząd trzyma wyrównanie
        var host = new Grid { Width = size.Width, Height = size.Height, VerticalAlignment = VerticalAlignment.Top };
        var view = new PageView { Page = page, Host = host };
        view.Image.Stretch = Stretch.Fill;
        host.Children.Add(view.Image);
        host.Children.Add(view.Overlay);
        var frame = new Border { Child = host, BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Top };
        frame.SetResourceReference(Border.BorderBrushProperty, ThemeKeys.ViewerPageBorder);
        frame.SetResourceReference(Border.BackgroundProperty, ThemeKeys.SurfaceRaised);
        row.Child = frame;
        pane.Views.Add(view);
    }

    /// <summary>Skala wspólna dla obu stron: najszersza strona obu dokumentów mieści się w oknie, dalej zmienia ją użytkownik.</summary>
    private void ApplyZoom()
    {
        double widest = _a.Views.Concat(_b.Views).Select(v => v.Host.Width).DefaultIfEmpty(0).Max();
        double available = Math.Min(_a.Scroll.ActualWidth, _b.Scroll.ActualWidth) - SystemParameters.VerticalScrollBarWidth - 4;
        if (widest <= 0 || available <= 20) return;
        double scale = available / (widest + 20) * _zoom;
        double ratio = scale / _a.Scale.ScaleY, offset = _a.Scroll.VerticalOffset;
        foreach (var p in new[] { _a, _b }) p.Scale.ScaleX = p.Scale.ScaleY = scale;
        _a.Scroll.ScrollToVerticalOffset(offset * ratio);
        ShowVisible(_a);
        ShowVisible(_b);
    }

    private void Follow(Pane source, Pane target)
    {
        if (_following || _sync.IsChecked != true) return;
        _following = true;
        try
        {
            if (Math.Abs(target.Scroll.VerticalOffset - source.Scroll.VerticalOffset) > 0.5) target.Scroll.ScrollToVerticalOffset(source.Scroll.VerticalOffset);
            if (Math.Abs(target.Scroll.HorizontalOffset - source.Scroll.HorizontalOffset) > 0.5) target.Scroll.ScrollToHorizontalOffset(source.Scroll.HorizontalOffset);
        }
        finally { _following = false; }
    }

    /// <summary>Rysuje strony w zasięgu widoku, a obrazy dalekich zwalnia (długie dokumenty nie zajmują pamięci).</summary>
    private void ShowVisible(Pane pane)
    {
        double viewport = pane.Scroll.ViewportHeight;
        if (viewport <= 0) return;
        PageView? top = null;
        double best = double.MaxValue;
        foreach (var v in pane.Views)
        {
            if (!v.Host.IsDescendantOf(pane.Scroll)) continue;
            var bounds = v.Host.TransformToAncestor(pane.Scroll).TransformBounds(new Rect(0, 0, v.Host.Width, v.Host.Height));
            double distance = Math.Abs((bounds.Top + bounds.Bottom) / 2 - viewport / 2);
            if (distance < best) { best = distance; top = v; }
            bool near = bounds.Bottom > -viewport && bounds.Top < 2 * viewport;
            if (near && !v.Requested) _ = RenderAsync(pane, v);
            else if (!near && v.Requested && v.Image.Source is not null)
            {
                v.Requested = false;
                v.Image.Source = null;
                v.Overlay.Children.Clear();
            }
        }
        SetHeader(pane, top?.Page ?? -1);
    }

    private async Task RenderAsync(Pane pane, PageView v)
    {
        v.Requested = true;
        try
        {
            var bmp = await pane.Document!.RenderPageAsync(v.Page, new RenderRequest(RenderScale));
            if (!v.Requested) return;
            var src = BitmapSource.Create(bmp.Width, bmp.Height, 96, 96, PixelFormats.Pbgra32, null, bmp.Bgra, bmp.Stride);
            src.Freeze();
            v.Image.Source = src;
            DrawOverlay(pane, v);
        }
        catch (Exception ex) when (ex is InvalidOperationException or PdfCorruptException or OperationCanceledException) { } // okno zamknięte albo uszkodzona strona
    }

    private void UpdateHeaders()
    {
        SetHeader(_a, _result.PageCountA > 0 ? 0 : -1);
        SetHeader(_b, _result.PageCountB > 0 ? 0 : -1);
        ShowVisible(_a);
        ShowVisible(_b);
    }

    private void SetHeader(Pane pane, int page) => (pane.SideA ? _headerA : _headerB).Text =
        _loc.Format(pane.SideA ? "Security.Compare.Window.Old" : "Security.Compare.Window.New", pane.SideA ? _result.NameA : _result.NameB, page >= 0 ? (page + 1).ToString(_loc.CurrentCulture) : "–");

    /// <summary>Przejście do następnej (+1) lub poprzedniej (-1) zmiany.</summary>
    public void Move(int delta)
    {
        if (_changes.Items.Count == 0) return;
        int i = _changes.SelectedIndex < 0 ? (delta > 0 ? 0 : _changes.Items.Count - 1) : _changes.SelectedIndex + delta;
        _changes.SelectedIndex = Math.Clamp(i, 0, _changes.Items.Count - 1);
        _changes.ScrollIntoView(_changes.SelectedItem);
    }

    private void ShowSelected()
    {
        if (Current is not { } c) return;
        DrawOverlays();
        ScrollTo(_a, c.PageA, c.RectsA);
        ScrollTo(_b, c.PageB, c.RectsB);
    }

    private void ScrollTo(Pane pane, int page, IReadOnlyList<PdfRect> rects)
    {
        if (pane.Find(page) is not { } v || !v.Host.IsDescendantOf(pane.Pages) || pane.Scroll.ViewportHeight <= 0) return;
        // Przy wspólnym przewijaniu prowadzi strona, na której zmiana ma treść; druga idzie za nią.
        if (_sync.IsChecked == true && Current is { } c && !pane.SideA && _a.Find(c.PageA) is not null) return;
        double y = rects.Count > 0 ? Transform(pane, page).ToView(rects[0]).Top : 0;
        double inContent = v.Host.TransformToAncestor(pane.Pages).Transform(new Point(0, y)).Y * pane.Scale.ScaleY;
        pane.Scroll.ScrollToVerticalOffset(Math.Max(0, inContent - pane.Scroll.ViewportHeight / 3));
    }

    private static PageTransform Transform(Pane pane, int page)
    {
        var info = pane.Document!.Pages[page];
        return new PageTransform(info.Size, info.CropOrigin, info.Rotation, RenderScale, new Point(0, 0));
    }

    private void DrawOverlays()
    {
        foreach (var p in new[] { _a, _b })
            foreach (var v in p.Views)
                if (v.Image.Source is not null) DrawOverlay(p, v);
    }

    private void DrawOverlay(Pane pane, PageView v)
    {
        v.Overlay.Children.Clear();
        var transform = Transform(pane, v.Page);
        foreach (var c in _result.Changes.Where(Passes))
        {
            if ((pane.SideA ? c.PageA : c.PageB) != v.Page) continue;
            bool isCurrent = c.Index == Current?.Index;
            foreach (var r in pane.SideA ? c.RectsA : c.RectsB)
            {
                var box = transform.ToView(r);
                var shape = new Rectangle { Width = Math.Max(2, box.Width + 2), Height = Math.Max(2, box.Height + 2), Opacity = isCurrent ? 0.55 : 0.3, StrokeThickness = isCurrent ? 2 : 0 };
                shape.SetResourceReference(Shape.FillProperty, BrushKey(c.Kind));
                shape.SetResourceReference(Shape.StrokeProperty, ThemeKeys.Focus);
                Canvas.SetLeft(shape, box.X - 1);
                Canvas.SetTop(shape, box.Y - 1);
                v.Overlay.Children.Add(shape);
            }
        }
    }

    private sealed class RelayCommand : ICommand
    {
        private readonly Action _a;
        public RelayCommand(Action a) => _a = a;
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => _a();
    }
}
