using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using ZetPDF.Core.Contracts;
using ZetPDF.Core.Theming;

namespace ZetPDF.App.Dialogs;

/// <summary>Lista stanów dokumentu z historii Cofnij/Ponów; wybrany stan przywracany jednym krokiem.</summary>
internal sealed class UndoHistoryWindow : Window
{
    private readonly ILocalizationService _loc;
    private readonly IPdfDocumentSession _session;
    private readonly ListBox _list = new() { Margin = new Thickness(16, 0, 16, 0) };
    private readonly Button _go;

    public UndoHistoryWindow(ILocalizationService loc, IPdfDocumentSession session)
    {
        _loc = loc;
        _session = session;
        Title = loc.Format("Shell.History.Title", session.DisplayName);
        Width = 460;
        Height = 520;
        MinWidth = 340;
        MinHeight = 300;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this.SetResourceReference(BackgroundProperty, ThemeKeys.WindowBackground);
        this.SetResourceReference(ForegroundProperty, ThemeKeys.TextPrimary);
        AutomationProperties.SetAutomationId(this, "Shell.UndoHistoryWindow");

        var intro = new TextBlock { Text = loc["Shell.History.Intro"], TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16, 14, 16, 10) };
        _go = new Button { Content = loc["Shell.History.Go"], MinWidth = 88, IsDefault = true };
        _go.SetResourceReference(StyleProperty, "Shell.Button.Accent");
        _go.Click += async (_, _) => await GoAsync();
        var close = new Button { Content = loc["Core.Button.Close"], MinWidth = 88, Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
        close.Click += (_, _) => Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(16, 12, 16, 12), Children = { _go, close } };
        DockPanel.SetDock(intro, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        AutomationProperties.SetName(_list, Title);
        _list.MouseDoubleClick += async (_, _) => await GoAsync();
        _list.SelectionChanged += (_, _) => _go.IsEnabled = Selected is { } s && s != 0;
        Content = new DockPanel { Children = { intro, buttons, _list } };
        Refresh();
    }

    /// <summary>Stany od najnowszego: liczba kroków od bieżącego i klucz operacji, po której stan powstał (null = początek).</summary>
    internal static IReadOnlyList<(int Steps, string? Key)> States(IUndoRedoService history)
    {
        var redo = history.RedoDescriptionKeys;
        var undo = history.UndoDescriptionKeys;
        var result = new List<(int, string?)>();
        for (int i = redo.Count - 1; i >= 0; i--) result.Add((i + 1, redo[i]));
        for (int i = 0; i < undo.Count; i++) result.Add((-i, undo[i]));
        result.Add((-undo.Count, null));
        return result;
    }

    private int? Selected => (_list.SelectedItem as ListBoxItem)?.Tag as int?;

    private void Refresh()
    {
        _list.Items.Clear();
        foreach (var (steps, key) in States(_session.History))
        {
            var text = key is null ? _loc["Shell.History.Start"]
                : _loc.Format("Shell.History.After", _loc.HasKey(key) ? _loc[key] : _loc["Shell.Versions.UnknownOperation"]);
            var item = new ListBoxItem { Content = steps == 0 ? _loc.Format("Shell.History.Now", text) : text, Tag = steps };
            if (steps == 0) item.FontWeight = FontWeights.SemiBold;
            if (steps > 0) item.Opacity = 0.6; // stany cofnięte
            _list.Items.Add(item);
        }
        _list.SelectedItem = _list.Items.Cast<ListBoxItem>().First(i => (int)i.Tag == 0);
    }

    private async Task GoAsync()
    {
        if (Selected is not { } steps || steps == 0) return;
        _go.IsEnabled = false;
        await _session.History.JumpAsync(steps);
        Refresh();
    }
}
