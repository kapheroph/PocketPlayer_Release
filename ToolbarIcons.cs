using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace PocketPlayer;

internal static partial class ToolbarIcons
{
    internal static void Set(ButtonBase button, Geometry icon, string label, string tooltip = null)
    {
        if (button.Content is not Viewbox { Child: Canvas { Children: [Path] } canvas })
        {
            var path = new Path
            {
                StrokeThickness = 2,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            };
            path.SetBinding(Shape.StrokeProperty, new Binding(nameof(Control.Foreground)) { Source = button });
            canvas = new Canvas { Width = 24, Height = 24 };
            canvas.Children.Add(path);
            button.Content = new Viewbox { Width = 18, Height = 18, Child = canvas, IsHitTestVisible = false };
            ToolTipService.SetShowOnDisabled(button, true);
        }

        ((Path)canvas.Children[0]).Data = icon;
        AutomationProperties.SetName(button, label);
        button.ToolTip = tooltip ?? label;
    }

    internal static string WithShortcut(string action, Key shortcut) =>
        shortcut == Key.None ? action : $"{action} ({new KeyConverter().ConvertToString(shortcut)})";

    private static Geometry Parse(string data)
    {
        var geometry = Geometry.Parse(data);
        geometry.Freeze();
        return geometry;
    }
}
