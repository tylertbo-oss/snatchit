using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;

namespace SnatchIt.App.Shell;

/// <summary>SnatchIt's own two-colour icons, drawn on a 24 × 24 grid: text colour for the object, brand colour for what it does.</summary>
public static class Icons
{
    // Main: stroked in the text colour. Accent: stroked in the brand colour. Fill / AccentFill: solid.
    private sealed record Def(string Main = "", string Accent = "", string Fill = "", string AccentFill = "");

    private static readonly Dictionary<string, Def> All = new()
    {
        ["Select"] = new(Main: "M6,3 L6,18.5 L10,14.8 L12.8,20.8 L15.3,19.6 L12.5,13.8 L17.8,13.4 Z"),
        ["Eyedropper"] = new(Main: "M10,7 L17,14 M11.5,8.5 L4,16 V20 H8 L15.5,12.5", Accent: "M13,9 L18,4 A2.1,2.1 0 0 1 21,7 L16,12"),
        ["Arrow"] = new(Main: "M4.5,19.5 L14.5,9.5", AccentFill: "M20,4 L17.4,13.2 L10.8,6.6 Z"),
        ["Callout"] = new(Main: "M5.5,4 H18.5 A2,2 0 0 1 20.5,6 V13 A2,2 0 0 1 18.5,15 H12 L7,20 V15 H5.5 A2,2 0 0 1 3.5,13 V6 A2,2 0 0 1 5.5,4 Z", Accent: "M7.5,8 H16.5 M7.5,11 H13"),
        ["Text"] = new(Main: "M5,8 V5 H19 V8 M12,5 V17.5", Accent: "M8,20 H16"),
        ["Step"] = new(Main: "M12,3 A9,9 0 1 1 11.99,3 Z", Accent: "M10,9.2 L12.6,7.6 V16.4"),
        ["Shape"] = new(Main: "M3.5,9.5 H14.5 V20.5 H3.5 Z", Accent: "M15.5,3.5 A5.2,5.2 0 1 1 14.6,13.6"),
        ["Highlight"] = new(Main: "M14.5,3.5 L19.5,8.5 L11.5,16 L7,16 L7,11.5 Z M9.5,9 L14,13.6", Accent: "M4,20.5 H20"),
        ["Redact"] = new(Fill: "M3.5,3.5 H9 V9 H3.5 Z M15,3.5 H20.5 V9 H15 Z M9.3,9.3 H14.7 V14.7 H9.3 Z M3.5,15 H9 V20.5 H3.5 Z M15,15 H20.5 V20.5 H15 Z", AccentFill: "M9.3,3.5 H14.7 V9 H9.3 Z M3.5,9.3 H9 V14.7 H3.5 Z M15,9.3 H20.5 V14.7 H15 Z M9.3,15 H14.7 V20.5 H9.3 Z"),
        ["Pen"] = new(Main: "M4,16 L14.5,5.5 L18,9 L7.5,19.5 L3.5,20 Z", Accent: "M12.5,20 C14.5,16.5 16,22.5 18,19.5 C19,18 20,18.5 21,19.5"),
        ["Spotlight"] = new(Main: "M3,5 H21 V19 H3 Z", AccentFill: "M12,7.8 A4.2,4.2 0 1 1 11.99,7.8 Z"),
        ["Crop"] = new(Main: "M7,2.5 V17 H21.5", Accent: "M2.5,7 H17 V21.5"),
        ["Effects"] = new(Main: "M4,3.5 H17 V14.5 L15,16.5 L12.5,14.8 L10,17 L7.5,15 L4,17 Z", Accent: "M7,20.5 H20.5 V7"),
        ["Library"] = new(Main: "M4,4 H8 V20 H4 Z M10,4 H14 V20 H10 Z", Accent: "M16,5 L19.5,4 L22,19 L18.5,20 Z"),
        ["Settings"] = new(Main: "M12,2.8 L14,5 L17,4.3 L17.7,7.3 L20.7,8.3 L19.8,11.2 L21.5,13.6 L19,15.4 L19.2,18.5 L16.1,18.6 L14.6,21.3 L12,19.8 L9.4,21.3 L7.9,18.6 L4.8,18.5 L5,15.4 L2.5,13.6 L4.2,11.2 L3.3,8.3 L6.3,7.3 L7,4.3 L10,5 Z", Accent: "M12,9 A3,3 0 1 1 11.99,9 Z"),
        ["Magnify"] = new(Main: "M10.5,3.5 A7,7 0 1 1 10.49,3.5 Z M15.6,15.6 L20.5,20.5", Accent: "M10.5,7.6 V13.4 M7.6,10.5 H13.4"),
        ["Stamp"] = new(Main: "M12,3 A9,9 0 1 1 11.99,3 Z", Accent: "M7.8,12.4 L10.8,15.4 L16.4,9"),
        ["CutOut"] = new(Main: "M4,8 V3.5 H20 V8 M4,16 V20.5 H20 V16", Accent: "M2.5,12 H5.5 M8.5,12 H11 M13.5,12 H16 M18.8,12 H21.5"),
        ["Keyboard"] = new(Main: "M3,6 H21 V18 H3 Z", Accent: "M7,10 H7.1 M11,10 H11.1 M15,10 H15.1 M8,14 H16"),
        ["Start"] = new(Main: "M7.5,6 A8,8 0 1 0 16.5,6", Accent: "M12,3 V12"),
        ["Grab"] = new(Main: "M3.5,8 V3.5 H8 M16,3.5 H20.5 V8 M20.5,16 V20.5 H16 M8,20.5 H3.5 V16", Accent: "M8,9.5 V8 H16 V9.5 M12,8 V16.2"),
        ["Image"] = new(Main: "M3.5,5 H20.5 V19 H3.5 Z M3.5,16 L9,10.5 L14,15.5 L16.5,13 L20.5,17", AccentFill: "M16,7.4 A1.7,1.7 0 1 1 15.99,7.4 Z"),
        ["Copy"] = new(Main: "M8.5,8.5 H20 V20.5 H8.5 Z M15.5,8.5 V3.5 H4 V15.5 H8.5"),
        ["AllInOne"] = new(Main: "M3.5,8 V3.5 H8 M16,3.5 H20.5 V8 M20.5,16 V20.5 H16 M8,20.5 H3.5 V16", AccentFill: "M12,8 A4,4 0 1 1 11.99,8 Z"),
        ["Video"] = new(Main: "M3.5,6.5 H15 V17.5 H3.5 Z M15,11 L20.5,7.5 V16.5 L15,13", AccentFill: "M9.2,9.8 A2.2,2.2 0 1 1 9.19,9.8 Z"),
        ["Area"] = new(Main: "M4,4 H20 V20 H4 Z"),
        ["Scroll"] = new(Main: "M6,3 H18 V21 H6 Z", Accent: "M12,7 V16 M8.8,13 L12,16.5 L15.2,13"),
        ["Clock"] = new(Main: "M12,3.5 A8.5,8.5 0 1 1 11.99,3.5 Z", Accent: "M12,7.5 V12 L15.2,14"),
    };

    public static FrameworkElement Get(string name, double size = 24, bool onBrand = false, double weight = 1.7)
    {
        var d = All[name];
        var c = new Canvas { Width = 24, Height = 24 };
        void Add(string data, bool accent, bool solid)
        {
            if (data.Length == 0) return;
            var p = new Path { Data = Geometry.Parse(data), StrokeThickness = weight, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
            var prop = solid ? Shape.FillProperty : Shape.StrokeProperty;
            if (onBrand) p.SetValue(prop, Brushes.White);
            else p.SetResourceReference(prop, accent ? "SD.Brand" : "SD.Text");
            c.Children.Add(p);
        }
        Add(d.Fill, false, true);
        Add(d.Main, false, false);
        Add(d.AccentFill, true, true);
        Add(d.Accent, true, false);
        return new Viewbox { Width = size, Height = size, Child = c, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Center };
    }

    /// <summary>The brand mark used on the capture button: crop corners snapping shut on a dot.</summary>
    public static FrameworkElement Mark(double size) => Get("AllInOne", size, onBrand: true, weight: 2.4);
}
