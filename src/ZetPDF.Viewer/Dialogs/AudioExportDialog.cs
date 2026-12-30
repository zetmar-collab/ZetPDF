using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Theming;
using ZetPDF.Viewer.ReadAloud;
using ZetPDF.Viewer.ReadAloud.Export;
using PageRange = ZetPDF.Core.Utilities.PageRange;

namespace ZetPDF.Viewer.Dialogs;

/// <summary>Ustawienia nagrania dokumentu: format, podział, głos, tempo, strony.</summary>
internal sealed class AudioExportDialog : Window
{
    private readonly ILocalizationService _loc;
    private readonly int _count;
    private readonly ComboBox _format = new(), _split = new(), _voice = new();
    private readonly Slider _rate = new() { Minimum = -10, Maximum = 10, TickFrequency = 1, IsSnapToTickEnabled = true, TickPlacement = TickPlacement.BottomRight };
    private readonly CheckBox _skip = new() { IsChecked = true, Margin = new Thickness(0, 10, 0, 4) };
    private readonly TextBox _pages = new();
    private readonly TextBlock _licence = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };

    public AudioExportDialog(ILocalizationService loc, IReadOnlyList<SpeechVoice> voices, SpeechVoice? selected, int rate, int pageCount, bool hasBookmarks, bool mp3)
    {
        _loc = loc;
        _count = pageCount;
        this.Loc(TitleProperty, loc, "Viewer.Audio.Title");
        Width = 480;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        this.Themed(BackgroundProperty, ThemeKeys.SurfaceRaised).Themed(ForegroundProperty, ThemeKeys.TextPrimary);
        _licence.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.TextSecondary);
        _error.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.StatusError);
        _licence.Loc(TextBlock.TextProperty, loc, "Viewer.Audio.Licence");
        _skip.Loc(ContentControl.ContentProperty, loc, "Viewer.Audio.SkipHeaders");
        _pages.Tip(loc, "Viewer.Print.RangeHint");
        _rate.Value = rate;

        if (mp3) Add(_format, AudioFormat.Mp3, "Viewer.Audio.Format.Mp3");
        Add(_format, AudioFormat.Wav, "Viewer.Audio.Format.Wav");
        if (hasBookmarks)
        {
            Add(_split, AudioSplit.Chapters, "Viewer.Audio.Split.Chapters");
            Add(_split, AudioSplit.AllBookmarks, "Viewer.Audio.Split.AllBookmarks");
        }
        Add(_split, AudioSplit.None, "Viewer.Audio.Split.None");
        foreach (var v in voices)
        {
            var item = new ComboBoxItem { Tag = v, Content = $"{v.Name} ({v.Culture.Name})" };
            _voice.Items.Add(item);
            if (v == selected) _voice.SelectedItem = item;
        }
        if (_voice.SelectedItem is null) _voice.SelectedIndex = 0;
        _voice.SelectionChanged += (_, _) => UpdateLicence();
        UpdateLicence();

        var root = new StackPanel { Margin = new Thickness(16) };
        Row(root, "Viewer.Audio.Voice", _voice);
        root.Children.Add(_licence);
        Row(root, "Viewer.Read.Rate", _rate);
        Row(root, "Viewer.Audio.Format", _format);
        if (!mp3) root.Children.Add(Note("Viewer.Audio.Error.NoMp3"));
        Row(root, "Viewer.Audio.Split", _split);
        if (!hasBookmarks) root.Children.Add(Note("Viewer.Audio.NoBookmarks"));
        Row(root, "Viewer.Audio.Pages", _pages);
        root.Children.Add(_skip);
        root.Children.Add(Note("Viewer.Audio.Hint"));
        root.Children.Add(_error);

        var ok = new Button { MinWidth = 80, IsDefault = true, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(10, 3, 10, 3) }.Loc(ContentControl.ContentProperty, loc, "Viewer.Audio.Start");
        var cancel = new Button { MinWidth = 80, IsCancel = true, Padding = new Thickness(10, 3, 10, 3) }.Loc(ContentControl.ContentProperty, loc, "Viewer.Dialog.Cancel");
        ok.Click += (_, _) => { if (TryBuild()) DialogResult = true; };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        root.Children.Add(buttons);
        Content = root;
    }

    public AudioExportOptions? Options { get; private set; }

    private SpeechVoice? Voice => (_voice.SelectedItem as ComboBoxItem)?.Tag as SpeechVoice;

    private void UpdateLicence() => _licence.Visibility = Voice?.Bundled == true ? Visibility.Visible : Visibility.Collapsed;

    private void Add<T>(ComboBox box, T value, string key)
    {
        box.Items.Add(new ComboBoxItem { Tag = value }.Loc(ContentControl.ContentProperty, _loc, key));
        if (box.SelectedIndex < 0) box.SelectedIndex = 0;
    }

    private void Row(StackPanel root, string key, FrameworkElement control)
    {
        AutomationProperties.SetName(control, _loc[key]);
        var label = Ui.Label(_loc, key, 0);
        label.Margin = new Thickness(0, 8, 0, 3);
        root.Children.Add(label);
        root.Children.Add(control);
    }

    private TextBlock Note(string key)
    {
        var t = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) }.Loc(TextBlock.TextProperty, _loc, key);
        t.SetResourceReference(TextBlock.ForegroundProperty, ThemeKeys.TextSecondary);
        return t;
    }

    internal bool TryBuild()
    {
        if (Voice is not { } voice) return false;
        IReadOnlyList<int>? pages = null;
        if (!string.IsNullOrWhiteSpace(_pages.Text))
        {
            if (!PageRange.TryParse(_pages.Text, _count, out var parsed) || parsed.Count == 0) { _error.Text = _loc.Format("Viewer.Print.InvalidRange", _count); return false; }
            pages = parsed.Distinct().OrderBy(p => p).ToList();
        }
        Options = new AudioExportOptions
        {
            Voice = voice, Rate = (int)_rate.Value, Pages = pages, SkipHeadersAndFooters = _skip.IsChecked == true,
            Format = (AudioFormat)((ComboBoxItem)_format.SelectedItem).Tag, Split = (AudioSplit)((ComboBoxItem)_split.SelectedItem).Tag,
        };
        return true;
    }
}
