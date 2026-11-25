namespace HezbClean.App.Controls;

using System.Windows;
using System.Windows.Controls;

/// <summary>Label tag + value + sub line next to a round icon. Set IsRight to mirror it for the right column.</summary>
public partial class StatBadge : UserControl
{
    public static readonly DependencyProperty LabelProperty = Register(nameof(Label));
    public static readonly DependencyProperty ValueProperty = Register(nameof(Value));
    public static readonly DependencyProperty SubProperty = Register(nameof(Sub));
    public static readonly DependencyProperty GlyphProperty = Register(nameof(Glyph));

    public static readonly DependencyProperty IsRightProperty = DependencyProperty.Register(
        nameof(IsRight), typeof(bool), typeof(StatBadge), new PropertyMetadata(false, (d, _) => ((StatBadge)d).Mirror()));

    public StatBadge()
    {
        InitializeComponent();
        Mirror();
    }

    public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public string Value { get => (string)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public string Sub { get => (string)GetValue(SubProperty); set => SetValue(SubProperty, value); }
    public string Glyph { get => (string)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }
    public bool IsRight { get => (bool)GetValue(IsRightProperty); set => SetValue(IsRightProperty, value); }

    private static DependencyProperty Register(string name) =>
        DependencyProperty.Register(name, typeof(string), typeof(StatBadge), new PropertyMetadata(string.Empty));

    private void Mirror()
    {
        if (TextPanel is null)
        {
            return;
        }

        // Left column: text then icon (icon faces the gauge). Right column: icon then text.
        Grid.SetColumn(TextPanel, IsRight ? 1 : 0);
        Grid.SetColumn(IconHost, IsRight ? 0 : 1);
        LeftCol.Width = IsRight ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        RightCol.Width = IsRight ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        IconHost.Margin = IsRight ? new Thickness(0, 0, 10, 0) : new Thickness(10, 0, 0, 0);
    }
}
