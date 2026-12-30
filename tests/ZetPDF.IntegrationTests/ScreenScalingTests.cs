using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ZetPDF.App.Dialogs;
using ZetPDF.App.Services;
using ZetPDF.Core.Contracts;
using ZetPDF.Editing.Profiles;
using ZetPDF.Editing.Ui.Dialogs;
using ZetPDF.IntegrationTests.Infrastructure;
using ZetPDF.Security.UI;
using ZetPDF.Security.Watching;

namespace ZetPDF.IntegrationTests;

/// <summary>Ekran 1920×1080 z paskiem zadań przy skalowaniu 125–200%: okno razem z przyciskami musi zmieścić się na ekranie.</summary>
public class ScreenScalingTests
{
    [Theory]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(2.0)]
    public void Windows_and_their_buttons_fit_on_the_screen(double scaling) => Sta.Run(async () =>
    {
        using var host = new TestHost(withShellFakes: true);
        var loc = host.Get<ILocalizationService>();
        loc.RegisterResources(ZetPDF.Security.SecurityModule.Strings);
        loc.RegisterResources(ZetPDF.Editing.EditingModule.Strings);
        var area = new Rect(0, 0, 1920 / scaling, (1080 - 48) / scaling);
        var windows = new Window[]
        {
            new WatchedFoldersWindow(loc, host.Get<FolderWatchService>(), host.Get<IActionWizard>(), host.Dialogs),
            new ActionWizardWindow(loc, host.Get<IActionWizard>(), host.Dialogs, Array.Empty<string>()),
            new ExportProfileDialog(loc, host.Get<ExportProfileService>(), host.Dialogs, 1, 5),
            new MessageWindow("Tytuł", string.Concat(Enumerable.Repeat("Długi komunikat o błędzie w pliku. ", 30)), MessageSeverity.Error, false, new[] { new MessageWindow.ButtonSpec("OK", 1, true, true) }, 1),
            new Window { Width = 700, Height = 760, ResizeMode = ResizeMode.NoResize, Content = Tall() },
            new Window { Width = 700, Height = 760, MinHeight = 640, Content = Tall() },
        };
        foreach (var w in windows)
        {
            w.ShowActivated = false;
            w.ShowInTaskbar = false;
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Left = 100;
            w.Top = 40; // w pobliżu środka, jak przy CenterOwner
            w.Opacity = 0;
            w.Show();
            try
            {
                await Task.Delay(50);
                WindowThemer.FitToWorkArea(w, area);
                await Task.Delay(50);
                var name = $"{w.GetType().Name} {w.ActualWidth:0}×{w.ActualHeight:0}, ekran {area.Width:0}×{area.Height:0}";
                Assert.True(w.ActualWidth <= area.Width + 1 && w.ActualHeight <= area.Height + 1, name);
                Assert.True(w.Left >= -1 && w.Top >= -1 && w.Left + w.ActualWidth <= area.Right + 1 && w.Top + w.ActualHeight <= area.Bottom + 1, name);
                var root = (FrameworkElement)VisualTreeHelper.GetChild(w, 0);
                foreach (var b in Buttons(w))
                {
                    var r = b.TransformToAncestor(root).TransformBounds(new Rect(b.RenderSize));
                    Assert.True(r.Bottom <= root.ActualHeight + 1 && r.Right <= root.ActualWidth + 1, $"{name}: przycisk „{b.Content}” {r}");
                }
            }
            finally { w.Close(); }
        }
    });

    [Fact]
    public void Window_that_fits_is_left_alone() => Sta.Run(async () =>
    {
        var w = new Window { Width = 400, Height = 300, Left = 700, Top = 500, Opacity = 0, ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Content = new Grid() };
        w.Show();
        await Task.Delay(20);
        WindowThemer.FitToWorkArea(w, new Rect(0, 0, 960, 516));
        Assert.Equal((400, 300, 700, 500), (w.Width, w.Height, w.Left, w.Top));
        Assert.True(((Grid)w.Content).LayoutTransform.Value.IsIdentity);
        w.Close();
    });

    private static FrameworkElement Tall()
    {
        var root = new DockPanel();
        var b = new Button { Content = "OK", Height = 30 };
        DockPanel.SetDock(b, Dock.Bottom);
        root.Children.Add(b);
        root.Children.Add(new Border { MinHeight = 580 });
        return root;
    }

    /// <summary>Widoczne przyciski poza obszarami przewijania (do tych w środku można przewinąć).</summary>
    private static IEnumerable<Button> Buttons(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is ScrollViewer) continue;
            if (child is Button { IsVisible: true } b) yield return b;
            foreach (var x in Buttons(child)) yield return x;
        }
    }
}
