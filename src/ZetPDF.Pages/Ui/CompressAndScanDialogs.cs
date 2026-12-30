using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Localization;
using ZetPDF.Core.Theming;

namespace ZetPDF.Pages.Ui;

/// <summary>Wybór rozmiaru docelowego: 1, 2, 5, 10 MB albo własny. 1 MB = 1 000 000 bajtów, więc wynik mieści się w limicie liczonym w obie strony.</summary>
internal sealed class CompressToSizeDialog : PagesDialog
{
    private static readonly int[] Presets = { 1, 2, 5, 10 };
    private readonly List<RadioButton> _presets = new();
    private readonly RadioButton _custom;
    private readonly TextBox _size;

    public CompressToSizeDialog(ILocalizationService loc, IDialogService dialogs, string currentSize) : base(loc, dialogs, "Pages.Compress.Title")
    {
        Body.Children.Add(new TextBlock { Text = loc.Format("Pages.Compress.Current", currentSize), Margin = new Thickness(0, 0, 0, 8) });
        foreach (var mb in Presets)
        {
            var r = Radio("Pages.Compress.Title", "size", mb == 5);
            r.Content = loc.Format("Pages.Compress.Preset", mb);
            r.Tag = mb;
            _presets.Add(r);
            Body.Children.Add(r);
        }
        _custom = Radio("Pages.Compress.Custom", "size");
        _size = Box("3", 70);
        AutomationProperties.SetName(_size, T("Pages.Compress.Custom"));
        _size.GotKeyboardFocus += (_, _) => _custom.IsChecked = true;
        Body.Children.Add(Horizontal(_custom, _size, Label("Pages.Compress.Unit")));
        Body.Children.Add(Hint("Pages.Compress.Hint"));
    }

    protected override string OkKey => "Pages.Compress.Calculate";

    public long TargetBytes { get; private set; }

    protected override bool Accept()
    {
        double mb;
        if (_presets.FirstOrDefault(p => p.IsChecked == true) is { Tag: int preset }) mb = preset;
        else if (!TryNumber(_size, out mb, 0.05, 1000)) return Error("Pages.Error.InvalidNumber");
        TargetBytes = (long)(mb * 1_000_000);
        return true;
    }
}

/// <summary>Podgląd przed zapisaniem kompresji: ta sama strona przed i po, rozmiary i ostrzeżenie o dużej utracie jakości.</summary>
internal sealed class CompressPreviewDialog : PagesDialog
{
    private readonly IPdfRenderer _renderer;
    private readonly byte[] _before, _after;
    private readonly Image _left = new() { Stretch = Stretch.None }, _right = new() { Stretch = Stretch.None };
    private readonly TextBlock _pageText = new() { VerticalAlignment = VerticalAlignment.Center, MinWidth = 90, TextAlignment = TextAlignment.Center };
    private readonly int _pages;
    private int _page;

    public CompressPreviewDialog(ILocalizationService loc, IDialogService dialogs, IPdfRenderer renderer, byte[] before, CompressToSizeResult result, int page, int pages,
        string sizeBefore, string sizeAfter) : base(loc, dialogs, "Pages.Compress.Preview")
    {
        _renderer = renderer;
        _before = before;
        _after = result.Pdf;
        _page = page;
        _pages = pages;
        Body.Children.Add(new TextBlock { Text = loc.Format("Pages.Compress.Summary", sizeBefore, sizeAfter, result.JpegQuality, result.MaxImageDpi), Margin = new Thickness(0, 0, 0, 4) });
        if (!result.TargetReached) Body.Children.Add(Warning("Pages.Compress.NotReached"));
        if (result.ExcessiveLoss) Body.Children.Add(Warning("Pages.Compress.Loss"));

        var grid = new Grid { Margin = new Thickness(0, 8, 0, 8) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var a = View("Pages.Compress.Before", _left);
        var b = View("Pages.Compress.After", _right);
        Grid.SetColumn(b.Panel, 1);
        grid.Children.Add(a.Panel);
        grid.Children.Add(b.Panel);
        // Oba podglądy przewijają się razem, żeby porównywać to samo miejsce.
        a.Scroll.ScrollChanged += (_, _) => { b.Scroll.ScrollToHorizontalOffset(a.Scroll.HorizontalOffset); b.Scroll.ScrollToVerticalOffset(a.Scroll.VerticalOffset); };
        b.Scroll.ScrollChanged += (_, _) => { a.Scroll.ScrollToHorizontalOffset(b.Scroll.HorizontalOffset); a.Scroll.ScrollToVerticalOffset(b.Scroll.VerticalOffset); };
        Body.Children.Add(grid);

        var previous = Step("Pages.Compress.PreviousPage", -1);
        var next = Step("Pages.Compress.NextPage", 1);
        var nav = Horizontal(previous, _pageText, next);
        nav.HorizontalAlignment = HorizontalAlignment.Center;
        Body.Children.Add(nav);
        Loaded += async (_, _) => await ShowPageAsync();
    }

    protected override string OkKey => "Pages.Compress.Apply";

    protected override bool Accept() => true;

    private TextBlock Warning(string key)
    {
        var t = Hint(key);
        t.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.StatusWarning);
        t.MaxWidth = 860;
        return t;
    }

    private (FrameworkElement Panel, ScrollViewer Scroll) View(string key, Image image)
    {
        var scroll = new ScrollViewer { Content = image, Width = 430, Height = 420, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        AutomationProperties.SetName(scroll, T(key));
        var border = new Border { Child = scroll, BorderThickness = new Thickness(1), Margin = new Thickness(0, 4, 8, 0) };
        border.SetResourceReference(Border.BorderBrushProperty, ThemeKeys.Border);
        var p = new StackPanel();
        p.Children.Add(Label(key));
        p.Children.Add(border);
        return (p, scroll);
    }

    private Button Step(string key, int delta)
    {
        var b = new Button { Padding = new Thickness(12, 4, 12, 4), IsEnabled = _pages > 1 };
        Bind(b, ContentControl.ContentProperty, key);
        b.Click += async (_, _) => { _page = (_page + delta + _pages) % _pages; await ShowPageAsync(); };
        return b;
    }

    private async Task ShowPageAsync()
    {
        int page = _page;
        _pageText.Text = Loc.Format("Pages.Compress.Page", page + 1, _pages);
        try
        {
            var before = await RenderAsync(_renderer, _before, page, 110);
            var after = await RenderAsync(_renderer, _after, page, 110);
            if (page != _page) return;
            _left.Source = before;
            _right.Source = after;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Error("Pages.Compress.NoPreview"); }
    }

    internal static async Task<BitmapSource> RenderAsync(IPdfRenderer renderer, byte[] pdf, int page, double dpi)
    {
        using var doc = await renderer.OpenAsync(pdf);
        var b = await doc.RenderPageAsync(page, RenderRequest.ForDpi(Math.Min(dpi, RenderLimits.MaxDpiFor(new[] { doc.Pages[page].Size }))));
        var s = BitmapSource.Create(b.Width, b.Height, 96, 96, PixelFormats.Pbgra32, null, b.Bgra, b.Stride);
        s.Freeze();
        return s;
    }
}

/// <summary>Co szukać i z jaką tolerancją.</summary>
internal sealed class PageScanDialog : PagesDialog
{
    private readonly CheckBox _blank, _duplicates;
    private readonly ComboBox _tolerance;

    public PageScanDialog(ILocalizationService loc, IDialogService dialogs) : base(loc, dialogs, "Pages.Scan.Title")
    {
        _blank = Check("Pages.Scan.Blank", true);
        _duplicates = Check("Pages.Scan.Duplicates", true);
        _tolerance = Combo(Enum.GetValues<PageScanTolerance>().Select(t => (t, "Pages.Scan.Tolerance." + t)), PageScanTolerance.Medium, 280);
        Body.Children.Add(_blank);
        Body.Children.Add(_duplicates);
        Body.Children.Add(Row("Pages.Scan.Tolerance", _tolerance));
        Body.Children.Add(Hint("Pages.Scan.Hint"));
    }

    protected override string OkKey => "Pages.Scan.Search";

    public PageScanOptions Options { get; private set; } = new();

    protected override bool Accept()
    {
        if (_blank.IsChecked != true && _duplicates.IsChecked != true) return Error("Pages.Scan.NothingSelected");
        Options = new PageScanOptions { FindBlank = _blank.IsChecked == true, FindDuplicates = _duplicates.IsChecked == true, Tolerance = ComboValue<PageScanTolerance>(_tolerance) };
        return true;
    }
}

/// <summary>Znalezione strony z miniaturami. Usuwane są tylko te, które użytkownik zostawi zaznaczone.</summary>
internal sealed class PageScanResultDialog : PagesDialog
{
    private readonly IPdfRenderer? _renderer;
    private readonly List<(CheckBox Box, int Page)> _items = new();
    private readonly List<(Image Image, int Page)> _images = new();
    private readonly byte[] _pdf;
    private readonly int _pageCount;
    private bool _closed;

    public PageScanResultDialog(ILocalizationService loc, IDialogService dialogs, IPdfRenderer? renderer, byte[] pdf, int pageCount, PageScanResult result) : base(loc, dialogs, "Pages.Scan.Title")
    {
        _renderer = renderer;
        _pdf = pdf;
        _pageCount = pageCount;
        Body.Children.Add(Hint("Pages.Scan.Review"));
        var list = new StackPanel();
        foreach (var (page, original) in result.Blank.Select(p => (p, -1)).Concat(result.Duplicates.Select(d => (d.Page, d.SameAs))).OrderBy(x => x.Item1))
        {
            var box = new CheckBox
            {
                IsChecked = true, VerticalAlignment = VerticalAlignment.Center, MinWidth = 260, Tag = page,
                Content = original < 0 ? loc.Format("Pages.Scan.BlankItem", page + 1) : loc.Format("Pages.Scan.DuplicateItem", page + 1, original + 1),
            };
            _items.Add((box, page));
            list.Children.Add(original < 0 ? Horizontal(box, Thumbnail(page)) : Horizontal(box, Thumbnail(page), Thumbnail(original)));
        }
        Body.Children.Add(new ScrollViewer { Content = list, MaxHeight = 460, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Loaded += async (_, _) => await LoadAsync();
        Closed += (_, _) => _closed = true;
    }

    protected override string OkKey => "Pages.Scan.Delete";

    public IReadOnlyList<int> Pages { get; private set; } = Array.Empty<int>();

    protected override bool Accept()
    {
        var pages = _items.Where(i => i.Box.IsChecked == true).Select(i => i.Page).ToList();
        if (pages.Count == 0) return Error("Pages.Scan.NothingSelected");
        if (pages.Count >= _pageCount) return Error("Pages.Error.CannotDeleteAll");
        Pages = pages;
        return true;
    }

    private FrameworkElement Thumbnail(int page)
    {
        var image = new Image { Width = 110, Height = 140, Stretch = Stretch.Uniform };
        AutomationProperties.SetName(image, Loc.Format("Pages.Compress.Page", page + 1, _pageCount));
        _images.Add((image, page));
        var border = new Border { Child = image, BorderThickness = new Thickness(1) };
        border.SetResourceReference(Border.BorderBrushProperty, ThemeKeys.Border);
        return border;
    }

    private async Task LoadAsync()
    {
        if (_renderer is null) return;
        try
        {
            using var doc = await _renderer.OpenAsync(_pdf);
            foreach (var (image, page) in _images)
            {
                if (_closed) return;
                var b = await doc.RenderPageAsync(page, RenderRequest.ForDpi(36));
                image.Source = BitmapSource.Create(b.Width, b.Height, 96, 96, PixelFormats.Pbgra32, null, b.Bgra, b.Stride);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Error("Pages.Compress.NoPreview"); }
    }
}
