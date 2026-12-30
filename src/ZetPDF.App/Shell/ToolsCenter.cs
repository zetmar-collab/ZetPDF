using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using ZetPDF.App.Services;
using ZetPDF.Core.Commands;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Localization;
using ZetPDF.Core.Theming;

namespace ZetPDF.App.Shell;

/// <summary>
/// Centrum szybkich narzędzi na ekranie startowym: 12 kafelków. Kliknięcie pyta o plik, upuszczenie pliku na kafelek otwiera go i od razu
/// uruchamia narzędzie. Przypięte kafelki są na początku (zapamiętane w ustawieniach powłoki).
/// </summary>
internal sealed class ToolsCenter : UserControl
{
    /// <param name="TakesFiles">Narzędzie dostaje listę plików (Połącz, Obrazy → PDF); pozostałe działają na otwartym dokumencie.</param>
    internal sealed record Tool(string Id, string CommandId, string Glyph, bool TakesFiles = false, bool Images = false);

    internal static readonly IReadOnlyList<Tool> Tools = new Tool[]
    {
        new("Merge", CommandIds.Pages.Merge, "\uE8F1", TakesFiles: true),
        new("Split", CommandIds.Pages.Split, "\uE8C6"),
        new("Compress", CommandIds.File.CompressToSize, "\uE73F"),
        new("ToWord", CommandIds.Convert.ToDocx, "\uE8A5"),
        new("ToJpg", CommandIds.Convert.ToImages, "\uEB9F"),
        new("FromImages", CommandIds.File.CreateFromFile, "\uE91B", TakesFiles: true, Images: true),
        new("Ocr", CommandIds.Ocr.RecognizeDocument, "\uE8FE"),
        new("Sign", CommandIds.FillSign.Open, "\uEE56"),
        new("Protect", CommandIds.Security.PasswordProtect, "\uE72E"),
        new("Rotate", CommandIds.Pages.Rotate, "\uE7AD"),
        new("DeletePages", CommandIds.Pages.Delete, "\uE74D"),
        new("Edit", CommandIds.Edit.EditText, "\uE70F"),
    };

    private static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff", ".gif" };

    private readonly ILocalizationService _loc;
    private readonly ISettingsService _settings;
    private readonly Func<Tool, IReadOnlyList<string>, Task> _run;
    private readonly WrapPanel _tiles = new() { HorizontalAlignment = HorizontalAlignment.Left };

    public ToolsCenter(ILocalizationService loc, ISettingsService settings, Func<Tool, IReadOnlyList<string>, Task> run)
    {
        _loc = loc;
        _settings = settings;
        _run = run;
        Focusable = false;
        AutomationProperties.SetAutomationId(this, "ToolsCenter");
        Content = _tiles;
        Build();
    }

    internal IReadOnlyList<Tool> Order
    {
        get
        {
            var pinned = Pinned;
            return Tools.OrderBy(t => pinned.IndexOf(t.Id) is var i && i >= 0 ? i : int.MaxValue).ToList();
        }
    }

    private List<string> Pinned => (_settings.GetModuleSettings<ShellSettings>(ShellSettings.Key).PinnedTools ?? new()).Where(id => Tools.Any(t => t.Id == id)).Distinct().ToList();

    internal void TogglePin(string id)
    {
        var s = _settings.GetModuleSettings<ShellSettings>(ShellSettings.Key);
        var pinned = Pinned;
        if (!pinned.Remove(id)) pinned.Add(id);
        s.PinnedTools = pinned;
        _settings.SetModuleSettings(ShellSettings.Key, s);
        Build();
    }

    /// <summary>Pliki, które narzędzie przyjmuje (PDF albo obrazy).</summary>
    internal static IReadOnlyList<string> Accepted(Tool tool, IEnumerable<string> files) =>
        files.Where(f => (tool.Images ? ImageExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()) : f.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) && File.Exists(f)).ToList();

    private void Build()
    {
        _tiles.Children.Clear();
        var pinned = Pinned;
        foreach (var tool in Order) _tiles.Children.Add(CreateTile(tool, pinned.Contains(tool.Id)));
    }

    private FrameworkElement CreateTile(Tool tool, bool pinned)
    {
        var icon = new TextBlock { Text = tool.Glyph, FontSize = 24, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 8) };
        icon.SetResourceReference(StyleProperty, "Shell.IconText");
        icon.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.Accent);
        var label = new TextBlock { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
        label.SetBinding(TextBlock.TextProperty, Loc.Bind(_loc, "Shell.Tools." + tool.Id));
        var content = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { icon, label } };

        var button = new Button { Content = content, Width = 132, Height = 96, Padding = new Thickness(6), AllowDrop = true };
        button.SetBinding(AutomationProperties.NameProperty, Loc.Bind(_loc, "Shell.Tools." + tool.Id));
        button.SetBinding(ToolTipProperty, Loc.Bind(_loc, tool.Images ? "Shell.Tools.TipImages" : "Shell.Tools.Tip"));
        AutomationProperties.SetAutomationId(button, "Shell.Tool." + tool.Id);
        button.Click += async (_, _) => await _run(tool, Array.Empty<string>());
        button.DragEnter += (_, e) => Over(e);
        button.DragOver += (_, e) => Over(e);
        button.DragLeave += (_, _) => button.ClearValue(BorderBrushProperty);
        button.Drop += async (_, e) =>
        {
            button.ClearValue(BorderBrushProperty);
            e.Handled = true;
            var files = Dropped(e);
            if (files.Count > 0) await _run(tool, files);
        };

        var pinIcon = new TextBlock { Text = pinned ? "\uE841" : "\uE718", FontSize = 11 };
        pinIcon.SetResourceReference(StyleProperty, "Shell.IconText");
        var pin = new Button { Content = pinIcon, Width = 24, Height = 24, MinWidth = 24, MinHeight = 24, Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 2, 0) };
        pin.SetResourceReference(StyleProperty, "Shell.Button.Subtle");
        var pinKey = pinned ? "Shell.Tools.Unpin" : "Shell.Tools.Pin";
        pin.SetBinding(ToolTipProperty, Loc.Bind(_loc, pinKey));
        AutomationProperties.SetName(pin, _loc[pinKey] + ": " + _loc["Shell.Tools." + tool.Id]);
        AutomationProperties.SetAutomationId(pin, "Shell.Tool.Pin." + tool.Id);
        pin.Click += (_, _) => TogglePin(tool.Id);

        return new Grid { Margin = new Thickness(0, 0, 8, 8), Children = { button, pin } };

        IReadOnlyList<string> Dropped(DragEventArgs e) => e.Data.GetData(DataFormats.FileDrop) is string[] f ? Accepted(tool, f) : Array.Empty<string>();

        void Over(DragEventArgs e)
        {
            bool ok = Dropped(e).Count > 0;
            e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
            if (ok) button.SetResourceReference(BorderBrushProperty, ThemeKeys.Accent);
            e.Handled = true; // okno główne nie pokazuje wtedy własnej nakładki
        }
    }
}
