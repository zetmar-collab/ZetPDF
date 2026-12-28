using System.Windows;
using ZetPDF.Core.Contracts;
using ZetPDF.Editing.Ui.Tools;

namespace ZetPDF.Editing.Tests;

/// <summary>Wyśrodkowanie obiektu na stronie (menu narzędzia Edytuj obiekt) – kierunki tak, jak widać je na ekranie.</summary>
public class CenterOnPageTests
{
    private static readonly PdfRect Obj = new(20, 30, 60, 50); // 40 x 20, środek (40, 40)

    private static PdfPoint CenterAfter(int rotation, bool horizontal, bool vertical)
    {
        var t = new PageTransform(new PdfSize(200, 400), new PdfPoint(10, 10), rotation, 2, new Point(5, 7));
        var m = EditObjectTool.CenteringMatrix(t, Obj, horizontal, vertical);
        return m.Transform(new PdfPoint(40, 40));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void Both_axes_put_object_in_page_center(int rotation)
    {
        var c = CenterAfter(rotation, horizontal: true, vertical: true);
        Assert.Equal(110, c.X, 6);
        Assert.Equal(210, c.Y, 6);
    }

    [Theory]
    [InlineData(0, 110, 40)]
    [InlineData(90, 40, 210)] // strona obrócona: poziom na ekranie to oś Y strony
    public void Horizontal_follows_what_the_user_sees(int rotation, double x, double y)
    {
        var c = CenterAfter(rotation, horizontal: true, vertical: false);
        Assert.Equal(x, c.X, 6);
        Assert.Equal(y, c.Y, 6);
    }

    [Theory]
    [InlineData(0, 40, 210)]
    [InlineData(90, 110, 40)]
    public void Vertical_follows_what_the_user_sees(int rotation, double x, double y)
    {
        var c = CenterAfter(rotation, horizontal: false, vertical: true);
        Assert.Equal(x, c.X, 6);
        Assert.Equal(y, c.Y, 6);
    }
}
