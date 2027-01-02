// Fork (docs/specs/ux-overhaul.md, the parameter panel, layout D; AUD3-05): the controls of Knobs mode. A knob (the Neo editors' Knob:
// vertical drag, Shift for fine, double click types a value, right click opens the menu), a segmented strip, a toggle, a momentary 0→1
// trigger button, a 12-note C..B bitmask strip, or a drop-down, each in a DeviceCell that also holds the inline value editor.

using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using BuzzGUI.Interfaces;
using NeoBuzz.Editor;
using ReBuzz.Core;
using ReBuzz.Studio.Shell.Design;

namespace ReBuzz.Studio.Views.Device
{
    using Control = Avalonia.Controls.Control;

    /// <summary>What a cell's control does besides drawing: follows the parameter, and asks for the menu.</summary>
    internal interface IDeviceFace
    {
        /// <summary>Shows the parameter's value now (it moved outside the control).</summary>
        void Sync();

        /// <summary>A gesture is in progress (a drag): the cell is not refreshed under it.</summary>
        bool Busy { get; }

        event Action ContextRequested;

        /// <summary>The pointer entered or pressed the control (the explain strip speaks of it).</summary>
        event Action Touched;
    }

    internal sealed class DeviceKnob : Knob, IDeviceFace
    {
        readonly DeviceParam p;
        readonly ReBuzzCore core;
        int from, shown = int.MinValue;
        bool down;

        public const double Diameter = 38;

        /// <summary>
        /// The height of a knob cell: the knob, a label box of two lines (a one-line label sits at its top) and the value under it, so the
        /// values of a row share one baseline whatever their labels are.
        /// </summary>
        public const double FaceHeight = Diameter + 34 + KnobModel.LineHeight;

        readonly AvaloniaCanvas valueCanvas;
        bool hover;

        public DeviceKnob(IMachine machine, DeviceParam param, ReBuzzCore core, NeoColor accent, string labelOverride = null) : base(accent, Diameter)
        {
            p = param;
            this.core = core;
            valueCanvas = new AvaloniaCanvas(this);
            MaxLabelWidth = DeviceCell.CellWidth - 4 - 2;
            Label = labelOverride ?? p.Label;
            Width = DeviceCell.CellWidth - 4;
            Height = FaceHeight;
            Origin = p.ZeroFraction;
            Steps = p.Max - p.Min;
            Default = p.Fraction(p.Default);
            UserChanged += t =>
            {
                DeviceEdits.SetLive(p, p.Min + (int)Math.Round(t * (p.Max - p.Min)));
                Show(p.Value);
            };
            Phase += ph =>
            {
                if (ph == KnobPhase.Touch) { from = p.Value; Touched?.Invoke(); }
                else if (ph == KnobPhase.Enter) { hover = true; Touched?.Invoke(); }
                else if (ph == KnobPhase.Leave) hover = false;
                else if (ph == KnobPhase.Release)
                {
                    int to = p.Value;
                    if (to != from) DeviceEdits.Changed(core, p, from, to, stepped: !down);
                    down = false;
                }
            };
            RightClicked += () => ContextRequested?.Invoke();
            if (p.Parameter != null && p.Parameter.Type != ParameterType.Note)
                BindModulation(machine, p.Parameter, p.Track, p.Fraction);
            Sync();
        }

        public DeviceParam Param => p;

        public bool Busy => down;

        public event Action ContextRequested;
        public event Action Touched;

        /// <summary>A double click: the value is typed (not reset to the default as the editors' knob does).</summary>
        public event Action TypeRequested;

        void Show(int raw)
        {
            shown = raw;
            Value = p.Fraction(raw);
            ValueText = p.Describe(raw);
            Refresh();
        }

        public void Sync()
        {
            if (down) return;
            int v = p.Value;
            if (v != shown) Show(v);
        }

        /// <summary>The knob and its label as the kit draws them, then the value at the one baseline under a two-line label box.</summary>
        protected override void OnRender(DrawingContext dc)
        {
            string text = ValueText;
            ValueText = "";
            try { base.OnRender(dc); }
            finally { ValueText = text; }
            bool lit = down || hover;
            bool outside = Safe is (double lo, double hi) && (Value < lo - 1e-9 || Value > hi + 1e-9);
            var colour = outside ? KnobModel.Unsafe : lit ? Accent : Palette.DimText;
            double w = Bounds.Width > 0 ? Bounds.Width : Width;
            valueCanvas.On(dc).Text(text, w / 2, 6 + Diameter + KnobModel.LineHeight + 14, 11, colour, align: NeoAlign.Center);
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                TypeRequested?.Invoke();
                e.Handled = true;
                return;
            }
            down = true;
            base.OnMouseLeftButtonDown(e);
        }
    }

    /// <summary>A choice: a strip of buttons (2–3 choices), a toggle, a momentary 0→1 trigger button, a 12-note C..B toggle strip, or a compact drop-down.</summary>
    internal sealed class DeviceChoice : NeoElement, IDeviceFace
    {
        public enum Face { Strip, Toggle, Dropdown, Trigger, NoteMask }

        public const int StripMax = 3;
        const double NoteGap = 2;
        const double NoteBtnHeight = 22;
        static readonly bool[] BlackKey = { false, true, false, true, false, false, true, false, true, false, true, false };

        readonly DeviceParam p;
        readonly ReBuzzCore core;
        readonly NeoColor accent;
        readonly AvaloniaCanvas canvas;
        readonly ChoiceStrip strip;
        readonly ToggleFace toggle;
        readonly string[] names;
        readonly string displayLabel;
        int selected = -1, hover = -1;
        bool triggerActive;

        public DeviceChoice(DeviceParam param, ReBuzzCore core, NeoColor accent, string labelOverride = null)
        {
            p = param;
            this.core = core;
            this.accent = accent;
            displayLabel = labelOverride ?? p.Label;
            canvas = new AvaloniaCanvas(this);
            if (p.Kind == DeviceKind.NoteMask)
            {
                Mode = Face.NoteMask;
                names = DeviceLayout.NoteMaskNames;
                Width = DeviceCell.CellWidth * 4 - 4;
                Height = ChoiceStrip.LabelHeight + NoteBtnHeight;
            }
            else if (p.Kind == DeviceKind.Trigger)
            {
                Mode = Face.Trigger;
                names = new[] { "Off", "Trigger" };
                toggle = new ToggleFace(displayLabel, DeviceCell.CellWidth - 6, canvas);
                Width = toggle.Width;
                Height = toggle.Height;
            }
            else
            {
                names = new string[p.Max - p.Min + 1];
                for (int i = 0; i < names.Length; i++) names[i] = i < p.Choices.Count ? p.Choices[i] : (p.Min + i).ToString();
                if (p.Kind == DeviceKind.Toggle)
                {
                    Mode = Face.Toggle;
                    toggle = new ToggleFace(displayLabel, DeviceCell.CellWidth - 6, canvas);
                    Width = toggle.Width;
                    Height = toggle.Height;
                }
                else if (names.Length <= StripMax)
                {
                    Mode = Face.Strip;
                    strip = new ChoiceStrip(displayLabel, names, 0, false, canvas);
                    Width = strip.Width;
                    Height = strip.Height;
                }
                else
                {
                    Mode = Face.Dropdown;
                    Width = DeviceCell.CellWidth * 2 - 4;
                    Height = DropdownFace.Height;
                }
            }
            Cursor = Cursors.Hand;
            Focusable = false;
            Avalonia.Automation.AutomationProperties.SetName(this, displayLabel);
            Sync();
        }

        public Face Mode { get; }

        public DeviceParam Param => p;

        public bool Busy => triggerActive;

        public int NoteToggleCount => Mode == Face.NoteMask ? 12 : 0;

        bool trimmed;

        /// <summary>
        /// A toggle or trigger alone in its card (no strip or drop-down beside it) drops the label row the kit gives it, so the card has no empty row over it.
        /// </summary>
        public bool Trimmed
        {
            get => trimmed && Mode is Face.Toggle or Face.Trigger;
            set
            {
                if (trimmed == value || Mode is not (Face.Toggle or Face.Trigger)) return;
                trimmed = value;
                Height = toggle.Height - Lift;
                InvalidateVisual();
            }
        }

        double Lift => Trimmed ? ChoiceStrip.LabelHeight : 0;

        public bool IsOn => Mode == Face.Trigger ? triggerActive || selected > 0 : selected > 0;

        public int Selected => selected;

        public event Action ContextRequested;
        public event Action Touched;

        public void Sync()
        {
            int v = p.Value - p.Min;
            if (v == selected) return;
            selected = v;
            InvalidateVisual();
        }

        /// <summary>Where choice <paramref name="i"/>'s button (or note 0..11 for a NoteMask) is, for hit-testing and tests.</summary>
        public Rect CellBounds(int i)
        {
            if (Mode == Face.NoteMask) return NoteRect(i);
            var r = toggle?.Button ?? strip?.Cell(i) ?? new NeoRect(0, 0, Width, Height);
            return new Rect(r.X, r.Y - Lift, r.Width, r.Height);
        }

        Rect NoteRect(int note)
        {
            double w = Bounds.Width > 0 ? Bounds.Width : Width;
            double cellW = (w - NoteGap * 11) / 12.0;
            return new Rect(note * (cellW + NoteGap), ChoiceStrip.LabelHeight, Math.Max(8, cellW), NoteBtnHeight);
        }

        int NoteAt(Point pt)
        {
            for (int i = 0; i < 12; i++)
                if (NoteRect(i).Contains(pt)) return i;
            return -1;
        }

        void Set(int index)
        {
            DeviceEdits.Set(core, p, p.Min + index);
            Sync();
        }

        public void PressTrigger()
        {
            if (Mode != Face.Trigger) return;
            triggerActive = true;
            InvalidateVisual();
            DeviceEdits.FireTrigger(p, () =>
            {
                triggerActive = false;
                Sync();
                InvalidateVisual();
            });
            Sync();
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            Touched?.Invoke();
            if (Mode == Face.NoteMask)
            {
                int note = NoteAt(e.GetPosition(this));
                if (note >= 0)
                {
                    DeviceEdits.Set(core, p, p.Value ^ (1 << note));
                    Sync();
                }
                e.Handled = true;
                return;
            }
            var pt = e.GetPosition(this) + new Point(0, Lift);
            if (Mode == Face.Trigger)
            {
                if (toggle.Hit(pt.X, pt.Y)) PressTrigger();
            }
            else if (Mode == Face.Toggle)
            {
                if (toggle.Hit(pt.X, pt.Y)) Set(selected > 0 ? 0 : names.Length - 1);
            }
            else if (Mode == Face.Strip)
            {
                int i = strip.CellAt(pt.X, pt.Y);
                if (i >= 0) Set(i);
            }
            else
            {
                PickerPopup.Show(this, 0, Height, names, Set, names.Length > 12);
            }
            e.Handled = true;
        }

        protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
        {
            ContextRequested?.Invoke();
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int i;
            if (Mode == Face.NoteMask)
            {
                i = NoteAt(e.GetPosition(this));
            }
            else
            {
                var pt = e.GetPosition(this) + new Point(0, Lift);
                i = Mode == Face.Strip ? strip.CellAt(pt.X, pt.Y) : Mode is Face.Toggle or Face.Trigger ? (toggle.Hit(pt.X, pt.Y) ? 0 : -1) : 0;
            }
            if (i == hover) return;
            hover = i;
            InvalidateVisual();
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            hover = -1;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (Mode == Face.NoteMask)
            {
                DrawNoteMask(dc);
                return;
            }
            using var shift = dc.PushTransform(Matrix.CreateTranslation(0, -Lift));
            var c = canvas.On(dc);
            if (Mode == Face.Trigger) DrawTrigger(c);
            else if (Mode == Face.Toggle) toggle.Draw(c, selected > 0, hover >= 0, accent);
            else if (Mode == Face.Strip) strip.Draw(c, selected, hover, accent);
            else DropdownFace.Draw(c, Bounds.Width > 0 ? Bounds.Width : Width, displayLabel, DropdownFace.TextOf(names, selected), accent);
        }

        void DrawTrigger(INeoCanvas c)
        {
            var r = toggle.Button;
            bool lit = triggerActive || selected > 0;
            byte alpha = lit ? (byte)0x70 : hover >= 0 ? (byte)0x30 : (byte)0x16;
            var stroke = new NeoStroke(lit || hover >= 0 ? accent : Palette.PanelEdge, lit ? 2 : 1.2);
            c.Rect(r, accent.WithAlpha(alpha), stroke, 5);
            var textCol = lit && !Tokens.IsLight ? Palette.Text : (lit || hover >= 0 ? accent : Palette.Text);
            c.Text(displayLabel, r.X + r.Width / 2, r.Y + (r.Height - 13) / 2, 11, textCol, bold: true, align: NeoAlign.Center, maxWidth: r.Width - 8);
        }

        void DrawNoteMask(DrawingContext dc)
        {
            var c = canvas.On(dc);
            c.Text(displayLabel, 0, 0, 10, Palette.DimText);
            int mask = p.Value;
            for (int i = 0; i < 12; i++)
            {
                var r = NoteRect(i);
                var nr = new NeoRect(r.X, r.Y, r.Width, r.Height);
                bool on = (mask & (1 << i)) != 0;
                bool hov = hover == i;
                NeoColor fill = on ? accent : BlackKey[i] ? Palette.Background : Palette.Panel;
                if (!on && hov) fill = accent.WithAlpha(0x28);
                var edge = new NeoStroke(on || hov ? accent : Palette.PanelEdge, 1);
                c.Rect(nr, fill, edge, 3);
                var ink = StudioTokens.TextOn(Color.FromRgb(accent.R, accent.G, accent.B));
                var fg = on ? NeoColor.FromRgb(ink.R, ink.G, ink.B) : Palette.DimText;
                c.Text(names[i], nr.X + nr.Width / 2, nr.Y + (nr.Height - 11) / 2, 9.5, fg, bold: on, align: NeoAlign.Center);
            }
        }
    }

    /// <summary>A control with the inline editor a double click opens over it.</summary>
    internal sealed class DeviceCell : Grid
    {
        /// <summary>The width a knob cell is; a card is four of them.</summary>
        public const double CellWidth = 68;

        readonly DeviceParam p;
        readonly ReBuzzCore core;
        readonly Control face;
        readonly TextBox editor;
        readonly LockMark lockMark;

        public DeviceCell(IMachine machine, DeviceParam param, ReBuzzCore core, NeoColor accent, Action<DeviceCell> context, Action<DeviceParam> touched, string labelOverride = null)
        {
            p = param;
            this.core = core;
            rules = DeviceRules.Of(machine);
            face = p.Kind == DeviceKind.Slider
                ? new DeviceKnob(machine, p, core, accent, labelOverride)
                : new DeviceChoice(p, core, accent, labelOverride);
            var f = (IDeviceFace)face;
            f.ContextRequested += () => context?.Invoke(this);
            f.Touched += () => touched?.Invoke(p);
            if (face is DeviceKnob k) k.TypeRequested += BeginType;
            // #374: Menu key or Shift+F10 on a device control opens the "What Moves It" panel.
            Focusable = true;
            IsTabStop = false;
            KeyDown += (s, e) =>
            {
                if (e.Key == Key.Apps || (e.Key == Key.F10 && e.KeyModifiers.HasFlag(KeyModifiers.Shift)))
                {
                    context?.Invoke(this);
                    e.Handled = true;
                }
            };
            Width = p.Kind == DeviceKind.Slider ? CellWidth : Math.Ceiling((face.Width + 4) / CellWidth - 0.001) * CellWidth;
            Height = p.Kind == DeviceKind.Slider ? DeviceKnob.FaceHeight : face.Height + 4;
            if (p.Parameter != null && p.Parameter.Type != ParameterType.Note)
            {
                ReBuzz.Studio.Views.Midi.MidiMap.SetTarget(this, () => ReBuzz.Core.MidiMapping.TargetOf(p.Parameter, p.Track));
                AddHandler(PointerPressedEvent, OnAltPressed, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            }
            lockMark = new LockMark { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 1, 0), IsVisible = false };
            face.HorizontalAlignment = HorizontalAlignment.Left;
            face.Margin = new Thickness(2, 0, 0, 0);
            face.VerticalAlignment = VerticalAlignment.Top;
            Children.Add(face);
            Children.Add(lockMark);
            RefreshMarks();
            editor = new TextBox
            {
                IsVisible = false,
                MinHeight = 0,
                Height = 22,
                Width = CellWidth - 4,
                Padding = new Thickness(3, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                FontSize = StudioTokens.FontBody,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, DeviceKnob.Diameter / 2 - 6, 0, 0),
            };
            Avalonia.Automation.AutomationProperties.SetName(editor, "Value");
            editor.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter) { Commit(); e.Handled = true; }
                else if (e.Key == Key.Escape) { Close(); e.Handled = true; }
            };
            editor.LostFocus += (s, e) => Close();
            Children.Add(editor);
        }

        public DeviceParam Param => p;

        async void OnAltPressed(object sender, PointerPressedEventArgs e)
        {
            if (!e.KeyModifiers.HasFlag(KeyModifiers.Alt) || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            var target = ReBuzz.Core.MidiMapping.TargetOf(p.Parameter, p.Track);
            try { await DragDrop.DoDragDropAsync(e, ReBuzz.Studio.Views.Inspector.MidiTargetDrag.Package(target), DragDropEffects.Copy); }
            catch (Exception) { }
        }

        public Control Face => face;

        /// <summary>Drops (or restores) the label row of a toggle or trigger (see <see cref="DeviceChoice.Trimmed"/>); the cell follows its height.</summary>
        public void TrimToggle(bool on)
        {
            if (face is not DeviceChoice c || c.Mode is not (DeviceChoice.Face.Toggle or DeviceChoice.Face.Trigger) || c.Trimmed == on) return;
            c.Trimmed = on;
            Height = c.Height + 4;
        }

        public bool IsTyping => editor.IsVisible;

        public TextBox Editor => editor;

        public string TypeError { get; private set; }

        /// <summary>A gesture or the editor is open: the cell is left alone.</summary>
        public bool Busy => ((IDeviceFace)face).Busy || editor.IsVisible;

        public void Sync()
        {
            ((IDeviceFace)face).Sync();
            bool locked = p.CanLock && p.Locked;
            if (lockMark.IsVisible != locked) lockMark.IsVisible = locked;
            Dim();
        }

        readonly DeviceRules rules;
        bool? applied;

        /// <summary>The parameter applies (Params.def's `when`) with the others as they are now.</summary>
        public bool Applies => applied ?? true;

        void Dim()
        {
            bool applies = rules.Applies(p);
            if (applied == applies) return;
            bool first = applied == null;
            applied = applies;
            Opacity = p.Hidden ? 0.5 : applies ? 1 : Tokens.DimmedOpacity;
            if (first || !applies)
                if (rules.When(p) is { } when) ToolTip.SetTip(this, when);
        }

        public void RefreshMarks()
        {
            lockMark.IsVisible = p.CanLock && p.Locked;
            applied = null;
            Dim();
            if (p.Hidden) Opacity = 0.5;
        }

        public bool LockShown => lockMark.IsVisible;

        public void BeginType()
        {
            if (face is not DeviceKnob) return;
            TypeError = null;
            editor.Text = p.Describe(p.Value);
            editor.IsVisible = true;
            editor.Focus();
            editor.SelectAll();
            Dispatcher.UIThread.Post(() => { if (editor.IsVisible) { editor.Focus(); editor.SelectAll(); } }, DispatcherPriority.Loaded);
        }

        public bool Commit()
        {
            string error = DeviceEdits.Type(core, p, editor.Text);
            TypeError = error;
            if (error != null)
            {
                ToolTip.SetTip(editor, error);
                return false;
            }
            Close();
            Sync();
            return true;
        }

        public void Close()
        {
            if (!editor.IsVisible) return;
            editor.IsVisible = false;
            ToolTip.SetTip(editor, null);
        }
    }

    /// <summary>A small padlock, drawn: marks a locked parameter (left out of Randomize and Morph).</summary>
    internal sealed class LockMark : Control
    {
        public LockMark()
        {
            Width = 10;
            Height = 11;
            IsHitTestVisible = false;
            Avalonia.Automation.AutomationProperties.SetName(this, "Locked");
        }

        public override void Render(DrawingContext ctx)
        {
            var brush = StudioTokens.TextSecondaryBrush;
            var pen = new Pen(brush, 1.4);
            ctx.DrawRectangle(brush, null, new Rect(1, 5, 8, 6), 1.5, 1.5);
            ctx.DrawGeometry(null, pen, StreamGeometry.Parse("M 2.8,5 L 2.8,3.6 A 2.2,2.2 0 0 1 7.2,3.6 L 7.2,5"));
        }
    }

    /// <summary>The colour the Device panel draws with: the machine's identity colour, nudged until it has 3:1 against the panel (knobs, bars, segments and switches alike).</summary>
    internal static class DeviceColour
    {
        public static NeoColor Of(IMachine machine) => Of(ReBuzz.Studio.Views.MachineIdentity.PanelCategoryOf(machine));

        public static NeoColor Of(MachineCategory category)
        {
            var colour = Tokens.Identity(category);
            var panel = Tokens.SurfacePanel;
            bool darken = Contrast.Luminance(panel) > 0.5;
            for (int i = 0; i < 24 && Contrast.Ratio(colour, panel) < 3.0; i++)
                colour = darken
                    ? NeoColor.FromRgb((byte)(colour.R * 0.9), (byte)(colour.G * 0.9), (byte)(colour.B * 0.9))
                    : colour.Tint(0.08);
            return colour;
        }
    }
}
