using System.Globalization;
using System.Windows.Automation;
using System.Windows.Controls;
using ZetPDF.Core.Contracts;

namespace ZetPDF.Editing.Ui.Dialogs;

/// <summary>Kąt obrotu obiektu: suwak i pole; każda zmiana trafia do podglądu na stronie.</summary>
internal sealed class AngleDialog : DialogBase
{
    private readonly TextBox _box = Ui.Box("15", 70);

    public AngleDialog(ILocalizationService loc, Action<double> preview) : base(loc, "Edit.Angle.Title", 340)
    {
        var slider = new Slider { Minimum = -180, Maximum = 180, Value = 15 };
        AutomationProperties.SetName(slider, loc["Edit.Angle.Label"]);
        AutomationProperties.SetName(_box, loc["Edit.Angle.Label"]);
        slider.ValueChanged += (_, _) => { if (slider.IsKeyboardFocusWithin || slider.IsMouseCaptureWithin) _box.Text = Math.Round(slider.Value).ToString(CultureInfo.CurrentCulture); };
        _box.TextChanged += (_, _) =>
        {
            if (!TryAngle(out var a)) return;
            slider.Value = Math.Clamp(a, -180, 180);
            preview(a);
        };
        var body = new StackPanel();
        body.Children.Add(Ui.Label(loc, "Edit.Angle.Label"));
        body.Children.Add(slider);
        body.Children.Add(_box);
        SetBody(body);
        AddOkCancel();
        Loaded += (_, _) => { preview(Angle); _box.Focus(); _box.SelectAll(); };
    }

    public double Angle => TryAngle(out var a) ? a : 0;

    private bool TryAngle(out double angle) =>
        double.TryParse(_box.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out angle) && angle is >= -360 and <= 360;

    protected override bool Validate()
    {
        if (TryAngle(out _)) return true;
        ShowError(L["Edit.Angle.Invalid"]);
        return false;
    }
}
