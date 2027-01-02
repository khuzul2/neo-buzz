// Fork (UX pass 2, Option 2B): minimal underline tab strip (Machines | Arrangement | Session)
// above the main view. Flush text tabs with a 2 px bottom AccentBrush underline on the active tab,
// SemiBold primary text vs muted secondary text, subtle hover highlight, and clear keyboard focus ring.

using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using ReBuzz.Studio.Shell.Design;

namespace ReBuzz.Studio.Shell
{
    /// <summary>The names the main window's views had, and have: <c>ShowView</c> takes either.</summary>
    internal static class ViewNames
    {
        public static string Canonical(string name) => name switch
        {
            "Sequence" => "Arrangement",
            _ => name,
        };
    }

    internal sealed class ViewSwitcher : Border
    {
        readonly StackPanel strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        readonly Dictionary<string, Button> buttons = new Dictionary<string, Button>();

        public ViewSwitcher()
        {
            Background = StudioTokens.SurfacePanelBrush;
            BorderBrush = StudioTokens.SurfaceBorderBrush;
            BorderThickness = new Thickness(0, 0, 0, 1);
            Padding = new Thickness(12, 0, 12, 0);
            Child = strip;
            AutomationProperties.SetName(this, "View");
        }

        /// <summary>#368: a part of the top bar: no strip of its own.</summary>
        internal void InBar()
        {
            Background = Brushes.Transparent;
            BorderThickness = new Thickness(0);
            Padding = new Thickness(0);
            VerticalAlignment = VerticalAlignment.Center;
        }

        /// <summary>#368: the names closer together, for a narrow window.</summary>
        internal void SetTight(bool tight)
        {
            foreach (var b in buttons.Values)
            {
                b.MinWidth = tight ? 0 : 76;
                b.Padding = tight ? new Thickness(4, 7, 4, 6) : new Thickness(12, 7, 12, 6);
            }
            strip.Spacing = tight ? 2 : 4;
            isTight = tight;
        }

        bool isTight;

        /// <summary>The view tabs, in order (Machines, Arrangement, Session).</summary>
        public IReadOnlyDictionary<string, Button> Segments => buttons;

        public void Add(string title, string tip, Action run)
        {
            var b = new Segment
            {
                Content = title,
                FontSize = 13,
                Padding = new Thickness(12, 7, 12, 6),
                MinHeight = 32,
                MinWidth = 76,
                Focusable = true,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0, 0, 0, 2),
                CornerRadius = new CornerRadius(0),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
            };
            b.Styles.Add(new Style(x => x.OfType<Button>().Class(":pointerover").Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"))
            {
                Setters =
                {
                    new Setter(ContentPresenter.BackgroundProperty, StudioTokens.SurfaceControlBrush),
                },
            });
            b.Styles.Add(new Style(x => x.OfType<Button>().Class(":pressed").Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"))
            {
                Setters =
                {
                    new Setter(ContentPresenter.BackgroundProperty, StudioTokens.SurfaceControlBrush),
                },
            });
            AutomationProperties.SetName(b, title);
            ToolTip.SetTip(b, tip);
            b.Click += (s, e) => run();
            // Tab reaches each view tab (Enter picks it); a focus indicator marks keyboard focus.
            b.GotFocus += (s, e) => { focusRing = b; Mark(b, selected == title); };
            b.LostFocus += (s, e) => { if (focusRing == b) focusRing = null; Mark(b, selected == title); };
            Mark(b, false);
            buttons[title] = b;
            strip.Children.Add(b);
            if (isTight) SetTight(true);      // added after the bar had its width
        }

        string selected;
        static Button focusRing;

        public void Select(string title)
        {
            selected = title;
            foreach (var pair in buttons) Mark(pair.Value, pair.Key == title);
        }

        static void Mark(Button b, bool on)
        {
            bool ring = focusRing == b && b.IsKeyboardFocusWithin;
            var weight = on ? FontWeight.SemiBold : FontWeight.Normal;
            bool weightChanged = b.FontWeight != weight;
            b.Background = Brushes.Transparent;
            b.BorderBrush = on ? StudioTokens.AccentBrush : ring ? StudioTokens.TextSecondaryBrush : Brushes.Transparent;
            b.BorderThickness = ring && !on ? new Thickness(1, 1, 1, 2) : new Thickness(0, 0, 0, 2);
            b.Foreground = on ? StudioTokens.TextPrimaryBrush : StudioTokens.TextSecondaryBrush;
            b.FontWeight = weight;
            if (weightChanged)
            {
                b.InvalidateMeasure();
                b.Presenter?.InvalidateMeasure();
            }
        }
    }

    /// <summary>
    /// A tab of the switcher: Tab-focusable, Enter and a click pick it, and Space is left to the window (it plays and stops everywhere,
    /// studio-mvp.md §3.11), so a focused tab never takes it.
    /// </summary>
    internal sealed class Segment : Button
    {
        protected override Type StyleKeyOverride => typeof(Button);

        protected override void OnKeyDown(Avalonia.Input.KeyEventArgs e)
        {
            if (e.Key == Avalonia.Input.Key.Space) return;
            base.OnKeyDown(e);
        }

        protected override void OnKeyUp(Avalonia.Input.KeyEventArgs e)
        {
            if (e.Key == Avalonia.Input.Key.Space) return;
            base.OnKeyUp(e);
        }
    }
}
