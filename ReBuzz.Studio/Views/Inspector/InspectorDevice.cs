// Fork (docs/specs/ux-overhaul.md, the parameter panel): what the Inspector shows of the selected machine's parameters: its macros (up to
// eight, from the manifest's roles) and the parameters pinned to it (up to eight, pinned from a control's right-click menu in the Device
// panel). The same knobs as the Device panel's cards.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Threading;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Studio.Shell.Design;
using ReBuzz.Studio.Views.Device;

namespace ReBuzz.Studio.Views.Inspector
{
    using Control = Avalonia.Controls.Control;

    /// <summary>
    /// Equal columns; a cell with a width of its own that is wider than a column (a choice with several buttons) takes a row to itself.
    /// </summary>
    internal sealed class FixedColumns : Panel
    {
        readonly int columns;

        public FixedColumns(int columns) => this.columns = columns;

        bool Wide(Avalonia.Controls.Control c) => !double.IsNaN(c.Width) && c.Width > DeviceCell.CellWidth;

        // Rows: (start, count, wide); the same split for measure and arrange.
        List<(int Start, int Count, bool Wide)> Rows()
        {
            var rows = new List<(int, int, bool)>();
            int i = 0, n = Children.Count;
            while (i < n)
            {
                if (Wide((Avalonia.Controls.Control)Children[i])) { rows.Add((i, 1, true)); i++; continue; }
                int start = i;
                while (i < n && i - start < columns && !Wide((Avalonia.Controls.Control)Children[i])) i++;
                rows.Add((start, i - start, false));
            }
            return rows;
        }

        protected override Size MeasureOverride(Size available)
        {
            double w = double.IsInfinity(available.Width) ? columns * DeviceCell.CellWidth : available.Width, col = w / columns, h = 0;
            foreach (var (start, count, wide) in Rows())
            {
                double rowH = 0;
                for (int k = start; k < start + count; k++)
                {
                    Children[k].Measure(new Size(wide ? w : col, double.PositiveInfinity));
                    rowH = System.Math.Max(rowH, Children[k].DesiredSize.Height);
                }
                h += rowH;
            }
            return new Size(w, h);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            double col = finalSize.Width / columns, y = 0;
            foreach (var (start, count, wide) in Rows())
            {
                double rowH = 0;
                for (int k = start; k < start + count; k++) rowH = System.Math.Max(rowH, Children[k].DesiredSize.Height);
                for (int k = start; k < start + count; k++)
                    Children[k].Arrange(wide ? new Rect(0, y, finalSize.Width, rowH) : new Rect((k - start) * col, y, col, rowH));
                y += rowH;
            }
            return new Size(finalSize.Width, y);
        }
    }

    internal sealed class InspectorDevice : StackPanel
    {
        readonly ReBuzzCore core;
        /// <summary>The knobs a row has: four columns, whatever the panel's width (a fourth macro never wraps alone).</summary>
        public const int Columns = 4;

        /// <summary>
        /// The height a knob's cell has: the knob, a label of two lines (KnobModel.LineHeight is 13) and its value. Every cell has it, so the
        /// knobs of a row sit at one height whether their labels are one line or two (a one-line cell was centred in the row, 6.5 pt lower).
        /// </summary>
        public const double CellHeight = DeviceKnob.Diameter + 34 + 13;

        readonly FixedColumns macros = new(Columns);
        readonly FixedColumns pinned = new(Columns);
        readonly InspectorSection macroSection, pinSection;
        readonly TextBlock pinHint;
        readonly DispatcherTimer poll = new() { Interval = TimeSpan.FromMilliseconds(100) };
        readonly List<DeviceCell> cells = new();
        IMachine machine;
        DeviceLayout layout;

        public InspectorDevice(ReBuzzCore core, SectionState state = null)
        {
            this.core = core;
            Margin = new Thickness(0, 4, 0, 0);
            macroSection = new InspectorSection("Macros", "MACROS", macros, state);
            pinSection = new InspectorSection("Pinned", "PINNED", pinned, state);
            pinHint = new TextBlock { FontSize = 11, Foreground = StudioTokens.TextSecondaryBrush, TextWrapping = TextWrapping.Wrap, Text = "Right-click a parameter in the Device panel and choose Pin to Inspector." };
            Children.Add(macroSection);
            Children.Add(pinSection);
            Children.Add(pinHint);
            IsVisible = false;
            Avalonia.Automation.AutomationProperties.SetName(this, "Machine parameters");
            poll.Tick += (s, e) => { foreach (var c in cells) if (!c.Busy) c.Sync(); };
        }

        public IReadOnlyList<DeviceCell> MacroCells => macros.Children.OfType<DeviceCell>().ToList();

        public IReadOnlyList<DeviceCell> PinnedCells => pinned.Children.OfType<DeviceCell>().ToList();

        public Panel MacroPanel => macros;

        public Panel PinnedPanel => pinned;

        /// <summary>The Macros section, collapsible (tests).</summary>
        internal InspectorSection MacroSection => macroSection;

        /// <summary>The Pinned section, collapsible (tests).</summary>
        internal InspectorSection PinSection => pinSection;

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            poll.Start();
            if (core.PinStore != null) core.PinStore.Changed += Rebuild;
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            poll.Stop();
            if (core.PinStore != null) core.PinStore.Changed -= Rebuild;
        }

        /// <summary>Shows a machine's macros and pins (null: nothing).</summary>
        public void Show(IMachine m)
        {
            if (m != machine) layout = m == null ? null : DeviceLayout.Build(m);
            machine = m;
            Rebuild();
        }

        void Rebuild()
        {
            if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(Rebuild); return; }
            macros.Children.Clear();
            pinned.Children.Clear();
            cells.Clear();
            IsVisible = machine != null && layout != null;
            if (!IsVisible) return;
            var category = MachineIdentity.CategoryOf(machine) ?? NeoBuzz.Editor.MachineCategory.Synth;
            var accent = NeoBuzz.Editor.Tokens.Identity(category);
            DeviceCell Make(DeviceParam p)
            {
                DeviceCell cell = null;
                cell = new DeviceCell(machine, p, core, accent, c => DeviceMenus.ForParam(machine, p, c.BeginType, Rebuild).Open(c), null);
                // Four equal columns, every knob at the top of its cell, two label lines reserved.
                if (cell.Width <= DeviceCell.CellWidth) cell.Width = double.NaN;
                cell.HorizontalAlignment = HorizontalAlignment.Stretch;
                cell.VerticalAlignment = VerticalAlignment.Top;
                cell.Height = Math.Max(cell.Height, p.Kind == DeviceKind.Slider ? CellHeight : 0);
                cells.Add(cell);
                return cell;
            }
            foreach (var p in layout.Macros) macros.Children.Add(Make(p));
            macroSection.IsVisible = layout.Macros.Count > 0;
            macroSection.Summary = layout.Macros.Count == 1 ? "1 knob" : layout.Macros.Count + " knobs";
            var names = core.PinStore?.Get(machine.Name) ?? Array.Empty<string>();
            foreach (var n in names)
                if (layout.All.FirstOrDefault(p => p.CanPin && p.Parameter.Name == n) is { } dp)
                    pinned.Children.Add(Make(dp));
            pinSection.IsVisible = pinned.Children.Count > 0;
            pinSection.Summary = pinned.Children.Count == 1 ? "1 knob" : pinned.Children.Count + " knobs";
            pinHint.IsVisible = pinned.Children.Count == 0;
        }
    }
}
