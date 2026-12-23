using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace NetIntelligentChat.Wpf
{
    /// <summary>Interface icons: outline drawings in a 16×16 square. The color is taken from the palette by key and changes with the theme.</summary>
    internal static class Icons
    {
        private static readonly Dictionary<string, string> Outline = new Dictionary<string, string>
        {
            ["clip"] = "M5,9.5 L10,4.5 A1.5,1.5 0 0 1 12.1,6.6 L6,12.7 A3,3 0 0 1 1.8,8.5 L8,2.3 A4.4,4.4 0 0 1 14.2,8.5 L8.5,14.2",
            ["clock"] = "M8,2 A6,6 0 1 0 8,14 A6,6 0 1 0 8,2 M8,4.8 V8 L10.4,9.6",
            ["flag"] = "M3,14 V2 M3,3 Q5,1.5 8,3 T14,3 V10 Q11,11.5 8,10 T3,10",
            ["plus"] = "M8,3 V13 M3,8 H13",
            ["send"] = "M8,13 V3.5 M3.5,7.5 L8,3 L12.5,7.5",
            ["chevronDown"] = "M4,6 L8,10 L12,6",
            ["chevronRight"] = "M6,4 L10,8 L6,12",
            ["search"] = "M7,2.5 A4.5,4.5 0 1 0 7,11.5 A4.5,4.5 0 1 0 7,2.5 M10.4,10.4 L13.8,13.8",
            ["close"] = "M4,4 L12,12 M12,4 L4,12",
            ["check"] = "M3.5,8.5 L6.8,11.5 L12.5,4.5",
            ["copy"] = "M6,6 H13 V13 H6 Z M3,10 V3 H10",
            ["sidebar"] = "M2.5,3.5 H13.5 V12.5 H2.5 Z M6.5,3.5 V12.5",
            ["sliders"] = "M2,5 H8 M12,5 H14 M2,11 H4 M8,11 H14 M8.2,5 A1.8,1.8 0 1 0 11.8,5 A1.8,1.8 0 1 0 8.2,5 M4.2,11 A1.8,1.8 0 1 0 7.8,11 A1.8,1.8 0 1 0 4.2,11",
            ["edit"] = "M3,13 L3.6,10 L10.6,3 L13,5.4 L6,12.4 Z",
            ["trash"] = "M3,4.5 H13 M6,4.5 V3 H10 V4.5 M4.5,4.5 L5,13 H11 L11.5,4.5",
            ["refresh"] = "M13,8 A5,5 0 1 1 11.5,4.4 M13,2.6 V5.2 H10.4",
            ["folder"] = "M2.5,4.5 V12.5 H13.5 V6 H8 L6.5,4.5 Z",
            ["globe"] = "M8,2 A6,6 0 1 0 8,14 A6,6 0 1 0 8,2 M2,8 H14 M8,2 C5.4,5 5.4,11 8,14 M8,2 C10.6,5 10.6,11 8,14",
            ["plug"] = "M6,2.5 V6 M10,2.5 V6 M4.5,6 H11.5 V8 A3.5,3.5 0 0 1 8,11.5 A3.5,3.5 0 0 1 4.5,8 Z M8,11.5 V14",
            ["lock"] = "M4,7.5 H12 V13 H4 Z M5.5,7.5 V5.5 A2.5,2.5 0 0 1 10.5,5.5 V7.5",
            ["eye"] = "M1.5,8 C3,5.2 5.3,3.8 8,3.8 C10.7,3.8 13,5.2 14.5,8 C13,10.8 10.7,12.2 8,12.2 C5.3,12.2 3,10.8 1.5,8 Z M6.2,8 A1.8,1.8 0 1 0 9.8,8 A1.8,1.8 0 1 0 6.2,8",
            ["shieldCheck"] = "M8,1.8 L13,3.7 V7.7 C13,10.6 10.9,12.7 8,14.2 C5.1,12.7 3,10.6 3,7.7 V3.7 Z M5.7,8 L7.4,9.7 L10.4,6.5",
            ["bolt"] = "M9.2,1.8 L3.8,9 H7.9 L6.8,14.2 L12.2,7 H8.1 Z",
            ["gauge"] = "M2.2,11.8 A6,6 0 1 1 13.8,11.8 M8,11 L10.6,6.6 M7,11 A1,1 0 1 0 9,11 A1,1 0 1 0 7,11",
            ["warning"] = "M8,2.5 L14,13 H2 Z M8,6.5 V9.5 M8,11.3 V11.4",
        };

        private static readonly Dictionary<string, string> Solid = new Dictionary<string, string>
        {
            ["stop"] = "M4.5,4.5 H11.5 V11.5 H4.5 Z",
            ["spark"] = "M8,1.5 L9.7,6.3 L14.5,8 L9.7,9.7 L8,14.5 L6.3,9.7 L1.5,8 L6.3,6.3 Z",
            ["dots"] = "M2,8 A1.25,1.25 0 1 0 4.5,8 A1.25,1.25 0 1 0 2,8 M6.75,8 A1.25,1.25 0 1 0 9.25,8 A1.25,1.25 0 1 0 6.75,8 M11.5,8 A1.25,1.25 0 1 0 14,8 A1.25,1.25 0 1 0 11.5,8",
        };

        /// <summary>An icon by name. <paramref name="brushKey"/> is the palette brush key (Muted, Text, Accent, AccentText…).</summary>
        public static FrameworkElement Create(string name, double size = 16, string brushKey = "Muted", double thickness = 1.6)
        {
            if (name == "theme")
                return Contrast(size, brushKey, thickness);

            var path = new Path { Width = size, Height = size, Stretch = Stretch.Uniform, SnapsToDevicePixels = false };
            if (Solid.TryGetValue(name, out var solid))
            {
                path.Data = Geometry.Parse(solid);
                path.SetResourceReference(Shape.FillProperty, brushKey);
                return Box(path, size);
            }

            path.Data = Geometry.Parse(Outline[name]);
            path.StrokeThickness = thickness * 16 / size; // the line thickness does not depend on the icon size: the drawing is scaled as a whole
            path.StrokeStartLineCap = PenLineCap.Round;
            path.StrokeEndLineCap = PenLineCap.Round;
            path.StrokeLineJoin = PenLineJoin.Round;
            path.SetResourceReference(Shape.StrokeProperty, brushKey);
            return Box(path, size);
        }

        /// <summary>An icon on a transparent 16×16 background, scalable to the needed size.</summary>
        private static FrameworkElement Box(Path path, double size)
        {
            var viewbox = new Viewbox { Width = size, Height = size, Stretch = Stretch.Uniform, IsHitTestVisible = false };
            path.Width = 16;
            path.Height = 16;
            path.Stretch = Stretch.None;
            viewbox.Child = new Canvas { Width = 16, Height = 16, Children = { path } };
            return viewbox;
        }

        /// <summary>A circle filled halfway: the theme switch.</summary>
        private static FrameworkElement Contrast(double size, string brushKey, double thickness)
        {
            var ring = new Path
            {
                Data = Geometry.Parse("M8,2.25 A5.75,5.75 0 1 0 8,13.75 A5.75,5.75 0 1 0 8,2.25"),
                StrokeThickness = thickness * 16 / size,
            };
            ring.SetResourceReference(Shape.StrokeProperty, brushKey);
            var half = new Path { Data = Geometry.Parse("M8,2.25 A5.75,5.75 0 0 1 8,13.75 Z") };
            half.SetResourceReference(Shape.FillProperty, brushKey);
            var canvas = new Canvas { Width = 16, Height = 16 };
            canvas.Children.Add(ring);
            canvas.Children.Add(half);
            return new Viewbox { Width = size, Height = size, Stretch = Stretch.Uniform, IsHitTestVisible = false, Child = canvas };
        }
    }
}
