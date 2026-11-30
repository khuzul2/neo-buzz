// Fork (docs/specs/ux-overhaul.md, UX3 of #246): the studio's one number field, on the TempoField pattern. A number to drag (up raises it, a few
// pixels per step, Shift ten times as fast), scroll, step with the arrow keys or the optional small steppers, and double-click to type.
// 24 pt high; the text box is as wide as the longest value its range (or Digits) can print, so a value is never clipped. It replaces
// Avalonia's NumericUpDown (two 22 pt arrow buttons, taller than the row, "60" shown as "6C"), which a style test bans under ReBuzz.Studio/.
//
// The API follows NumericUpDown's small part the studio used: Minimum, Maximum, Increment, Value (decimal?), ValueChanged, so a screen
// changes the type and keeps its code. Value changes from code raise ValueChanged as they did there; Edited is only the person's.

using System;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace ReBuzz.Studio.Shell.Design
{
    /// <summary>The value before and after a change.</summary>
    internal sealed class StudioNumberChangedEventArgs : EventArgs
    {
        public StudioNumberChangedEventArgs(decimal? oldValue, decimal? newValue)
        {
            OldValue = oldValue;
            NewValue = newValue;
        }

        public decimal? OldValue { get; }
        public decimal? NewValue { get; }
    }

    internal sealed class StudioNumberField : Border
    {
        public const double FieldHeight = 24;
        public const double StepperWidth = 16;

        /// <summary>Logical pixels of a vertical drag for one step.</summary>
        public const double PixelsPerStep = 3;

        readonly TextBox box = new TextBox
        {
            FontFamily = new FontFamily("monospace"),
            FontSize = StudioTokens.FontBody,
            MinWidth = 0,           // the theme's 64 pt minimum would push a short number's box past the field's edges
            MinHeight = 0,
            Height = FieldHeight - 2,
            Padding = new Thickness(6, 0),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            HorizontalContentAlignment = HorizontalAlignment.Right,
            VerticalContentAlignment = VerticalAlignment.Center,
            Focusable = true,
        };

        readonly RepeatButton up = Stepper("Increase", true), down = Stepper("Decrease", false);
        readonly StackPanel steppers = new StackPanel { Orientation = Orientation.Vertical, Width = StepperWidth };

        decimal minimum, maximum = 100, increment = 1;
        decimal? value = 0;
        int? digits;
        string format = "0";
        bool showSteppers, dragging;
        double startY;
        decimal startValue;

        public StudioNumberField()
        {
            Height = FieldHeight;
            Background = StudioTokens.SurfaceControlBrush;
            BorderBrush = StudioTokens.SurfaceBorderBrush;
            BorderThickness = new Thickness(1);
            CornerRadius = new CornerRadius(4);
            ClipToBounds = true;
            Cursor = new Cursor(StandardCursorType.SizeNorthSouth);
            HorizontalAlignment = HorizontalAlignment.Left;
            VerticalAlignment = VerticalAlignment.Center;

            steppers.Children.Add(up);
            steppers.Children.Add(down);
            steppers.IsVisible = false;
            var row = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(steppers, Dock.Right);
            row.Children.Add(steppers);
            row.Children.Add(box);
            Child = row;

            up.Click += (s, e) => Step(1, e);
            down.Click += (s, e) => Step(-1, e);
            AddHandler(PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel);
            box.GotFocus += (s, e) =>
            {
                Cursor = new Cursor(StandardCursorType.Ibeam);
                BorderBrush = StudioTokens.AccentBrush;
            };
            box.LostFocus += (s, e) =>
            {
                Cursor = new Cursor(StandardCursorType.SizeNorthSouth);
                BorderBrush = StudioTokens.SurfaceBorderBrush;
                Commit();
            };
            box.KeyDown += OnKey;
            Show();
            Resize();
        }

        /// <summary>The value changed, from code or from the person.</summary>
        public event EventHandler<StudioNumberChangedEventArgs> ValueChanged;

        /// <summary>The person chose a value (a drag step, the wheel, a key, a stepper, a typed number), already clamped.</summary>
        public event Action<decimal> Edited;

        public TextBox Box => box;

        public decimal Minimum
        {
            get => minimum;
            set { minimum = value; if (maximum < minimum) maximum = minimum; Reclamp(); }
        }

        public decimal Maximum
        {
            get => maximum;
            set { maximum = value; if (minimum > maximum) minimum = maximum; Reclamp(); }
        }

        public decimal Increment
        {
            get => increment;
            set => increment = value <= 0 ? 1 : value;
        }

        /// <summary>The .NET format of the shown number ("0" by default; "0.0" for one decimal).</summary>
        public string FormatString
        {
            get => format;
            set { format = value ?? "0"; Show(); Resize(); }
        }

        /// <summary>At least this many digits of room, whatever the range says (a range that changes with the content keeps one width).</summary>
        public int? Digits
        {
            get => digits;
            set { digits = value; Resize(); }
        }

        /// <summary>The two small steppers at the right (off by default: drag, wheel and keys do the work).</summary>
        public bool ShowSteppers
        {
            get => showSteppers;
            set { showSteppers = value; steppers.IsVisible = value; Resize(); }
        }

        public HorizontalAlignment TextAlignment
        {
            get => box.HorizontalContentAlignment;
            set => box.HorizontalContentAlignment = value;
        }

        public decimal? Value
        {
            get => value;
            set => Set(value, fromPerson: false);
        }

        /// <summary>The person is dragging or typing: a screen that refreshes itself leaves the field alone.</summary>
        public bool Busy => dragging || box.IsFocused;

        /// <summary>The width the number needs, text only: what "no clipping" is measured against.</summary>
        public double TextWidthNeeded => LongestWidth();

        /// <summary>Starts typing: the number selected.</summary>
        public void BeginEdit()
        {
            box.Focus();
            box.SelectAll();
        }

        /// <summary>Takes the typed text as the value (Enter, or the focus leaving); text that is no number puts the value back.</summary>
        public void Commit()
        {
            string text = (box.Text ?? "").Trim().Replace('−', '-');
            if (decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal v)) Set(v, fromPerson: true);
            Show();
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == AutomationProperties.NameProperty) AutomationProperties.SetName(box, change.NewValue as string);
        }

        // ------------------------------------------------------------------ the value

        void Set(decimal? v, bool fromPerson)
        {
            if (v is decimal d) v = Math.Clamp(d, minimum, maximum);
            if (v == value)
            {
                if (!box.IsFocused) Show();
                return;
            }
            var old = value;
            value = v;
            if (!box.IsFocused) Show();
            ValueChanged?.Invoke(this, new StudioNumberChangedEventArgs(old, v));
            if (fromPerson && v is decimal chosen) Edited?.Invoke(chosen);
        }

        void Reclamp()
        {
            if (value is decimal d && (d < minimum || d > maximum)) Set(d, fromPerson: false);
            Resize();
        }

        void Show() => box.Text = value is decimal d ? d.ToString(format, CultureInfo.InvariantCulture) : "";

        void Step(int direction, RoutedEventArgs e = null, bool coarse = false)
        {
            Commit();
            decimal by = increment * (coarse ? 10 : 1) * direction;
            Set((value ?? minimum) + by, fromPerson: true);
            if (e != null) e.Handled = true;
        }

        // ------------------------------------------------------------------ the size: as wide as the longest value it can print

        double LongestWidth()
        {
            double w = 0;
            foreach (string s in Longest())
            {
                var text = new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(box.FontFamily), box.FontSize, Brushes.Black);
                w = Math.Max(w, text.Width);
            }
            return Math.Ceiling(w);
        }

        System.Collections.Generic.IEnumerable<string> Longest()
        {
            // Every digit is as wide as the widest one: print the range's ends with 8s.
            yield return Eights(minimum.ToString(format, CultureInfo.InvariantCulture));
            yield return Eights(maximum.ToString(format, CultureInfo.InvariantCulture));
            if (digits is int n) yield return new string('8', n);
        }

        static string Eights(string s)
        {
            var c = s.ToCharArray();
            for (int i = 0; i < c.Length; i++) if (char.IsDigit(c[i])) c[i] = '8';
            return new string(c);
        }

        void Resize()
        {
            double text = LongestWidth();
            // Padding 6 + 6, the text box's caret, and a pixel of slack: the last digit is never cut.
            box.Width = text + box.Padding.Left + box.Padding.Right + 6;
            Width = box.Width + 2 + (showSteppers ? StepperWidth : 0);
        }

        // ------------------------------------------------------------------ the person

        void OnPressed(object sender, PointerPressedEventArgs e)
        {
            if (box.IsFocused || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            if (e.Source is Visual v && IsStepper(v)) return;
            e.Handled = true;
            if (e.ClickCount >= 2)
            {
                BeginEdit();
                return;
            }
            dragging = true;
            startY = e.GetPosition(this).Y;
            startValue = value ?? minimum;
            e.Pointer.Capture(this);
        }

        bool IsStepper(Visual v)
        {
            for (Visual p = v; p != null && p != this; p = p.GetVisualParent()) if (p == up || p == down) return true;
            return false;
        }

        /// <summary>One step of a drag: the increment, scaled up on a range too wide to cross in a few thousand pixels.</summary>
        decimal DragStep => increment * Math.Max(1, Math.Ceiling((maximum - minimum) / increment / 2000));

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (!dragging) return;
            double rate = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 10 : 1;
            int steps = (int)Math.Round((startY - e.GetPosition(this).Y) / PixelsPerStep * rate);
            Set(startValue + steps * DragStep, fromPerson: true);
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (!dragging) return;
            dragging = false;
            e.Pointer.Capture(null);
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            dragging = false;
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            base.OnPointerWheelChanged(e);
            if (e.Delta.Y == 0 || !IsEnabled) return;
            Step(Math.Sign(e.Delta.Y), null, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            e.Handled = true;
        }

        void OnKey(object sender, KeyEventArgs e)
        {
            bool coarse = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            switch (e.Key)
            {
                case Key.Up:
                    Step(1, null, coarse);
                    e.Handled = true;
                    break;
                case Key.Down:
                    Step(-1, null, coarse);
                    e.Handled = true;
                    break;
                case Key.PageUp:
                    Step(1, null, true);
                    e.Handled = true;
                    break;
                case Key.PageDown:
                    Step(-1, null, true);
                    e.Handled = true;
                    break;
                case Key.Enter:
                    Commit();
                    TopLevel.GetTopLevel(this)?.FocusManager?.Focus(null);
                    e.Handled = true;
                    break;
                case Key.Escape:
                    Show();
                    TopLevel.GetTopLevel(this)?.FocusManager?.Focus(null);
                    e.Handled = true;
                    break;
            }
        }

        static RepeatButton Stepper(string name, bool upward)
        {
            var arrow = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse(upward ? "M0,4 L4,0 L8,4" : "M0,0 L4,4 L8,0"),
                Stroke = StudioTokens.TextSecondaryBrush,
                StrokeThickness = 1.5,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var b = new RepeatButton
            {
                Content = arrow,
                Width = StepperWidth,
                Height = (FieldHeight - 2) / 2,
                MinHeight = 0,
                MinWidth = 0,
                Padding = new Thickness(0),
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Focusable = false,
                IsTabStop = false,
                Interval = 80,
                Delay = 400,
            };
            AutomationProperties.SetName(b, name);
            return b;
        }
    }
}
