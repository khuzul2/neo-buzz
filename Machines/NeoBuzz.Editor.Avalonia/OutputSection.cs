// UX6 (#245): the Output section every effect shows, built the same way: Amount, then Mix, first and at
// one size; then Output and the editor's own extras; the meters at the section's right edge, each with
// its caption (Meter). House rule: docs/specs/machines.md "Mix and Amount".
// UX31: an optional column count puts the knobs in a grid (Neo Delay and Neo Verb, whose Output panel was a wide, mostly empty row); 0 keeps the one row.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;

namespace NeoBuzz.Editor
{
    /// <summary>The Output section of an effect's editor.</summary>
    internal static class OutputSection
    {
        /// <summary>The size of every knob it builds (Amount and Mix, and Output).</summary>
        public const double KnobSize = 40;

        /// <summary>
        /// The section: Amount, Mix, Output (each if the machine has it), then <paramref name="extra"/>, left to right in one
        /// row; <paramref name="meters"/> (Meter) at its right edge. Inside Layout.Rows it takes the slack of its row, so
        /// the meters end at the row's edge. <paramref name="columns"/> above 0: the knobs, in the same order, fill a grid of that many columns.
        /// </summary>
        public static Section Create(EditorContext ctx, Control[] extra = null, Control[] meters = null, string title = "Output", double knobSize = KnobSize, int columns = 0)
        {
            var knobs = new List<Control>();
            foreach (string name in new[] { "Amount", "Mix", "Output" })
            {
                int i = IndexOf(ctx, name);
                if (i >= 0) knobs.Add(new ParamKnob(ctx, i, diameter: knobSize));
            }
            if (extra != null) knobs.AddRange(extra.Where(e => e != null));

            var body = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
            Control left = columns > 0 ? Layout.Grid(columns, knobs.ToArray()) : Layout.Row(knobs.ToArray());
            left.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
            Grid.SetColumn(left, 0);
            body.Children.Add(left);
            if (meters != null && meters.Any(m => m != null))
            {
                var right = Layout.Row(meters.Where(m => m != null).ToArray());
                right.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right;
                right.Margin = new Thickness(10, 0, 0, 0);
                Grid.SetColumn(right, 2);
                body.Children.Add(right);
            }
            return new Section(title, ctx.Accent, body);
        }

        /// <summary>The table index of the parameter called <paramref name="name"/> (-1: the machine has none).</summary>
        public static int IndexOf(EditorContext ctx, string name)
        {
            for (int i = 0; i < ctx.Table.Length; i++)
                if (string.Equals(ctx.Table[i].Name, name, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }
    }
}
