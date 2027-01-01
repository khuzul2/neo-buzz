// #371: Narrow tool palette at the right edge of the piano roll: five icon buttons
// (Select, Draw, Erase, Split, Audition) with vector glyphs in the house style. Exactly one is lit.

using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using ReBuzz.Studio.Shell.Design;

namespace ReBuzz.Studio.Views.Detail
{
    internal enum RollTool { Select, Draw, Erase, Split, Audition }

    internal sealed class ToolPalette : Border
    {
        public const double PaletteWidth = 40;

        readonly Dictionary<RollTool, ToggleButton> buttons = new Dictionary<RollTool, ToggleButton>();
        readonly List<ToggleButton> ordered = new List<ToggleButton>();
        RollTool active = RollTool.Select;
        bool syncing;

        public event Action<RollTool> ToolChanged;

        public ToolPalette()
        {
            Width = PaletteWidth;
            Background = StudioTokens.SurfacePanelBrush;
            BorderBrush = StudioTokens.SurfaceBorderBrush;
            BorderThickness = new Thickness(1, 0, 0, 0);
            AutomationProperties.SetName(this, "Clip tool palette");

            var stack = new StackPanel
            {
                Orientation = Orientation.Vertical,
                Spacing = 4,
                Margin = new Thickness(4, 6),
                HorizontalAlignment = HorizontalAlignment.Center,
            };

            Add(stack, RollTool.Select, "Select Tool",
                "Select (1): click, drag, resize, or box-select notes",
                "M3,2 L3,13 L6.5,9.5 L9.5,14 L11,13 L8,8.5 L12.5,8.5 Z");
            Add(stack, RollTool.Draw, "Draw Tool",
                "Draw (2): click and drag to draw a note; hold Shift to paint a row of grid-length notes",
                "M2.5,13.5 L3.5,10 L11,2.5 L13.5,5 L6,12.5 Z M9.5,4 L12,6.5");
            Add(stack, RollTool.Erase, "Erase Tool",
                "Erase (3): click or drag over notes to delete them",
                "M3,10.5 L8.5,5 L13,9.5 L9.5,13 L5.5,13 Z M2,13.5 H14");
            Add(stack, RollTool.Split, "Split Tool",
                "Split (4): click a note to cut it at the nearest grid line; hold Shift for the exact position",
                "M8,2 V14 M3,6 L6,8 L3,10 M13,6 L10,8 L13,10");
            Add(stack, RollTool.Audition, "Audition Tool",
                "Audition (5): click to hear a note or row pitch without changing the clip",
                "M2.5,6 H5.5 L9,3 V13 L5.5,10 H2.5 Z M11.5,5.5 A3.5,3.5 0 0 1 11.5,10.5 M13,3.5 A6,6 0 0 1 13,12.5");

            Child = stack;
            SyncButtons();
        }

        public RollTool ActiveTool
        {
            get => active;
            set
            {
                if (active == value)
                {
                    SyncButtons();
                    return;
                }
                active = value;
                SyncButtons();
                ToolChanged?.Invoke(active);
            }
        }

        internal ToggleButton ButtonFor(RollTool tool) => buttons[tool];
        internal IReadOnlyList<ToggleButton> Buttons => ordered;

        void Add(StackPanel host, RollTool tool, string name, string tip, string pathData)
        {
            var btn = StudioButtons.Icon(
                StudioButtons.KeepFocus(new ToggleButton
                {
                    Content = Glyph(pathData),
                    Width = 30,
                    Height = 28,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                }),
                name,
                tip);
            btn.Classes.Add("instant");
            btn.Click += (s, e) =>
            {
                if (syncing) return;
                ActiveTool = tool;
            };
            buttons[tool] = btn;
            ordered.Add(btn);
            host.Children.Add(btn);
        }

        void SyncButtons()
        {
            syncing = true;
            try
            {
                foreach (var kv in buttons)
                    kv.Value.IsChecked = kv.Key == active;
            }
            finally
            {
                syncing = false;
            }
        }

        static Path Glyph(string data)
        {
            var p = new Path
            {
                Data = Geometry.Parse(data),
                Width = 16,
                Height = 16,
                StrokeThickness = 1.5,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            p.Bind(Shape.StrokeProperty, p.GetObservable(TextElement.ForegroundProperty));
            return p;
        }
    }
}
