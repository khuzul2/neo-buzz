// Fork (UX19, AUD1 PA-5): the toolbar every piano roll shares (the Detail panel's, the Arrangement's panel, the Session's roll window).
// One fixed row: the roll's main controls (Grid, Snap, Quantize, Key and scale, Fold, Ghosts, the lane chooser) in order, the rest under
// a "more" button that opens a small flyout. Nothing wraps and nothing is hidden by what the notes do, so a selection moves no control:
// the status text is not in this row (the roll puts it right-aligned in its ruler row; a host without a ruler gives it the row's right end).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using ReBuzz.Studio.Shell.Design;

namespace ReBuzz.Studio.Views.Detail
{
    using Control = Avalonia.Controls.Control;

    /// <summary>The piano roll's one-row toolbar: main controls, then an overflow flyout for the rest.</summary>
    internal sealed class RollToolbar : Border
    {
        /// <summary>The row's height; it never changes (#371: single 34 pt title bar).</summary>
        public const double RowHeight = 34;

        /// <summary>Room a combo box's chrome (padding and arrow) takes beside its longest item.</summary>
        const double ComboChrome = 40;

        readonly StackPanel main = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        readonly WrapPanel more = new WrapPanel { MaxWidth = 340 };
        readonly List<Control> primary = new List<Control>();      // every main control in order, wherever it sits now
        readonly List<Control> native = new List<Control>();       // the controls that belong to the overflow
        int limit = int.MaxValue;
        bool arranging;
        readonly Flyout flyout;
        readonly Button moreButton;
        readonly TextBlock status;

        public RollToolbar(bool withStatus = false)
        {
            Height = RowHeight;
            ClipToBounds = true;
            Padding = new Thickness(8, 0);
            AutomationProperties.SetName(this, "Piano roll toolbar");

            moreButton = StudioButtons.KeepFocus(new Button { Content = "⋯", VerticalAlignment = VerticalAlignment.Center });
            moreButton.Classes.Add("ghost");
            AutomationProperties.SetName(moreButton, "More Clip Tools");
            ToolTip.SetTip(moreButton, "More clip tools: fold, ghosts, lane, follow, step input, color by sample, zoom, clip panel");
            flyout = new Flyout { Content = new Border { Padding = new Thickness(6), Child = more }, Placement = PlacementMode.BottomEdgeAlignedRight };
            moreButton.Flyout = flyout;

            var dock = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(moreButton, Dock.Right);
            dock.Children.Add(moreButton);
            if (withStatus)
            {
                status = new TextBlock
                {
                    VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = StudioTokens.TextSecondaryBrush, FontSize = StudioTokens.FontBody, Margin = new Thickness(8, 0),
                };
                AutomationProperties.SetName(status, "Piano roll summary");
                DockPanel.SetDock(status, Dock.Right);
                dock.Children.Add(status);
            }
            dock.Children.Add(main);
            Child = dock;
            // The row never wraps: when the room is less than the main controls need, the last ones go under the overflow (and come back with the room).
            SizeChanged += (s, e) => { if (e.WidthChanged) Fit(); };
        }

        const double MoreRoom = 44;

        internal void Fit()
        {
            if (arranging || Bounds.Width <= 0) return;
            double avail = Bounds.Width - Padding.Left - Padding.Right - MoreRoom - (status != null ? Math.Min(240, Bounds.Width * 0.3) : 0);
            int n = 0;
            int visibleCount = 0;
            double used = 0;
            foreach (var c in primary)
            {
                if (!c.IsVisible) { n++; continue; }
                c.Measure(Size.Infinity);
                double w = c.DesiredSize.Width + (visibleCount > 0 ? main.Spacing : 0);
                if (used + w > avail && visibleCount >= 1) break;
                used += w;
                visibleCount++;
                n++;
            }
            limit = n;
            if (n == main.Children.Count) return;
            Rebuild(n);
        }

        void Rebuild(int n)
        {
            arranging = true;
            main.Children.Clear();
            more.Children.Clear();
            for (int i = 0; i < primary.Count; i++)
            {
                var c = primary[i];
                if (i < n) { c.Margin = new Thickness(0); main.Children.Add(c); }
                else { c.Margin = new Thickness(2); more.Children.Add(c); }
            }
            foreach (var c in native) more.Children.Add(c);
            arranging = false;
        }

        /// <summary>Adds a control to the main row (its own margin is dropped: the row spaces them).</summary>
        public T Add<T>(T control) where T : Control
        {
            control.VerticalAlignment = VerticalAlignment.Center;
            primary.Add(control);
            Rebuild(Math.Min(limit, primary.Count));
            return control;
        }

        /// <summary>Adds a control to the overflow flyout.</summary>
        public T AddMore<T>(T control) where T : Control
        {
            control.Margin = new Thickness(2);
            native.Add(control);
            more.Children.Add(control);
            return control;
        }

        /// <summary>The main row's controls, left to right.</summary>
        public IReadOnlyList<Control> Main => main.Children.Cast<Control>().ToList();

        /// <summary>The controls under the overflow, in order (the main row's last ones first when the row had no room for them).</summary>
        public IReadOnlyList<Control> Overflow => more.Children.Cast<Control>().ToList();

        public Button MoreButton => moreButton;

        public bool IsOverflowOpen => flyout.IsOpen;

        public void CloseOverflow() => flyout.Hide();

        /// <summary>The status text, for a host with no ruler row to put it in (null otherwise).</summary>
        public TextBlock Status => status;

        /// <summary>Sets the main combos' width from their longest item, so a choice never moves its neighbours.</summary>
        public static void FitWidth(ComboBox box, double max = double.PositiveInfinity)
        {
            double widest = 0;
            var face = new Typeface(box.FontFamily);
            foreach (var item in box.Items)
            {
                string text = item is ComboBoxItem { Content: var c } ? c?.ToString() : item?.ToString();
                if (string.IsNullOrEmpty(text)) continue;
                var layout = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, box.FontSize, Brushes.Black);
                widest = Math.Max(widest, layout.Width);
            }
            box.MinWidth = Math.Min(max, Math.Ceiling(widest) + ComboChrome);
        }
    }
}
