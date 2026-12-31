// Fork (docs/specs/ux-overhaul.md P6b, §9): the MIDI-focus functions of ReBuzz.exe's toolbar (BuzzGUI.ToolBar), at the right of the status
// line: a light that flashes on MIDI input, the machine that receives MIDI notes and controllers (a menu of the song's machines), and
// the lock that keeps it there while another machine is selected (otherwise selecting a machine moves the focus, as before).
// Choosing with the lock on moves the focus and keeps the lock, as the toolbar does.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Studio.Shell.Design;

namespace ReBuzz.Studio.Shell.Tools
{
    /// <summary>
    /// UX23 (A-017, A-023): "● MIDI to: [Lead ▾] Lock Keys ⋯". It never wraps: given less room than it needs it puts Keys, then Lock, then the machine
    /// chooser into the "⋯" menu, in that order (the light and the menu stay).
    /// </summary>
    internal sealed class MidiFocusBar : Panel
    {
        readonly Func<ReBuzzCore> core;
        readonly Ellipse light = new Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
        /// <summary>The widest the machine chooser grows to for a long name; a longer one is cut with an ellipsis and its full name is the tooltip.</summary>
        internal const double MaxChooserWidth = 180, MinChooserWidth = 84;
        readonly TextBlock caption = new TextBlock { Text = "MIDI to:", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Foreground = StudioTokens.TextSecondaryBrush };
        internal readonly Button More = new Button { Content = "⋯", VerticalAlignment = VerticalAlignment.Center };
        internal readonly ComboBox Machines = new ComboBox { MinWidth = MinChooserWidth, MaxWidth = MaxChooserWidth, FontSize = 12, Padding = new Thickness(6, 0), MinHeight = 22, VerticalAlignment = VerticalAlignment.Center };
        internal readonly ToggleButton Lock = new ToggleButton { Content = "Lock" };
        /// <summary>P6c: the on-screen piano keyboard (a window that plays the focus machine).</summary>
        internal readonly Button Keys = new Button { Content = "Keys" };
        List<IMachine> listed = new List<IMachine>();
        bool updating;

        public MidiFocusBar(Func<ReBuzzCore> core)
        {
            this.core = core;
            Margin = new Thickness(4, 1);
            ClipToBounds = true;
            Children.Add(light);
            Children.Add(caption);
            Machines.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<string>((name, _) => new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis });
            Children.Add(Machines);
            Children.Add(Lock);
            Children.Add(Keys);
            Children.Add(More);
            AutomationProperties.SetName(More, "More MIDI controls");
            ToolTip.SetTip(More, "The MIDI machine, Lock and the keyboard, when the window is too narrow to show them");
            More.Click += (s, e) => OpenMore();
            AutomationProperties.SetName(Machines, "MIDI focus machine");
            AutomationProperties.SetName(Lock, "Lock the MIDI focus");
            AutomationProperties.SetName(light, "MIDI activity");
            ToolTip.SetTip(Machines, "The machine that receives MIDI notes and controllers");
            ToolTip.SetTip(Lock, "Keep the MIDI focus on this machine while you select others");
            ToolTip.SetTip(light, "Lights when MIDI arrives");
            AutomationProperties.SetName(Keys, "On-screen piano keyboard");
            ToolTip.SetTip(Keys, "Open the on-screen piano keyboard: it plays the machine that has the MIDI focus");
            Keys.Click += (s, e) => PianoKeyboardWindow.Open(StudioHost.Current, TopLevel.GetTopLevel(this) as Window);
            Machines.SelectionChanged += (s, e) =>
            {
                if (updating) return;
                var c = core();
                int i = Machines.SelectedIndex;
                if (c != null) Choose(c, i >= 0 && i < listed.Count ? listed[i] : null);
            };
            Lock.Click += (s, e) => { var c = core(); if (c != null) c.MIDIFocusLocked = Lock.IsChecked == true; };
            Refresh();
        }

        // ---- layout: one row, by priority
        const double Gap = 4;
        // What is hidden now, as the layout decided it (tests).
        internal bool KeysHidden { get; private set; }
        internal bool LockHidden { get; private set; }
        internal bool MachinesHidden { get; private set; }

        /// <summary>The least width: the light and the "⋯" menu.</summary>
        internal const double CollapsedWidth = 56;

        static double W(Avalonia.Controls.Control c) => c.IsVisible ? c.DesiredSize.Width : 0;

        protected override Size MeasureOverride(Size available)
        {
            foreach (var c in Children) c.Measure(Size.Infinity);
            double Sum(bool keys, bool lck, bool machines, bool more)
            {
                double total = W(light);
                void Add(double w) { total += w + Gap; }
                if (machines) { Add(W(caption)); Add(W(Machines)); }
                if (lck) Add(W(Lock));
                if (keys) Add(W(Keys));
                if (more) Add(W(More));
                return total;
            }
            double room = available.Width;
            KeysHidden = LockHidden = MachinesHidden = false;
            if (Sum(true, true, true, false) > room) KeysHidden = true;
            if (KeysHidden && Sum(false, true, true, true) > room) LockHidden = true;
            if (LockHidden && Sum(false, false, true, true) > room) MachinesHidden = true;
            bool more = KeysHidden || LockHidden || MachinesHidden;
            double width = Sum(!KeysHidden, !LockHidden, !MachinesHidden, more);
            double height = Children.Where(c => c.IsVisible).Select(c => c.DesiredSize.Height).DefaultIfEmpty(0).Max();
            return new Size(width, height);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            double x = 0;
            void Place(Avalonia.Controls.Control c, bool show)
            {
                if (c is Button or ToggleButton or ComboBox) c.IsEnabled = show;      // what is out of sight is not a tab stop (its menu item is the way in)
                if (!show || !c.IsVisible) { c.Arrange(new Rect(-100000, 0, c.DesiredSize.Width, c.DesiredSize.Height)); return; }     // out of sight: this panel clips
                double w = c.DesiredSize.Width, h = c.DesiredSize.Height;
                c.Arrange(new Rect(x, (finalSize.Height - h) / 2, w, h));
                x += w + Gap;
            }
            bool more = KeysHidden || LockHidden || MachinesHidden;
            Place(light, true);
            Place(caption, !MachinesHidden);
            Place(Machines, !MachinesHidden);
            Place(Lock, !LockHidden);
            Place(Keys, !KeysHidden);
            Place(More, more);
            return finalSize;
        }

        /// <summary>The "⋯" menu: what the bar had no room for, as menu items.</summary>
        internal ContextMenu MoreMenu()
        {
            var items = new List<object>();
            if (MachinesHidden)
            {
                var pick = new MenuItem { Header = "MIDI to: " + (Machines.SelectedItem as string ?? "none") };
                var names = new List<object>();
                for (int i = 0; i < listed.Count; i++)
                {
                    int at = i;
                    var item = new MenuItem { Header = listed[i].Name, ToggleType = MenuItemToggleType.Radio, IsChecked = at == Machines.SelectedIndex, GroupName = "midi-machine" };
                    item.Click += (s, e) => { var cc = core(); if (cc != null) Choose(cc, listed[at]); };
                    names.Add(item);
                }
                pick.ItemsSource = names;
                items.Add(pick);
            }
            if (LockHidden)
            {
                var item = new MenuItem { Header = "Lock the MIDI focus", ToggleType = MenuItemToggleType.CheckBox, IsChecked = Lock.IsChecked == true };
                item.Click += (s, e) => { var cc = core(); if (cc != null) cc.MIDIFocusLocked = !(Lock.IsChecked == true); };
                items.Add(item);
            }
            if (KeysHidden)
            {
                var item = new MenuItem { Header = "On-screen keyboard…" };
                item.Click += (s, e) => Keys.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                items.Add(item);
            }
            return new ContextMenu { ItemsSource = items };
        }

        void OpenMore() => MoreMenu().Open(More);

        /// <summary>The widest of the names at the chooser's size, plus its chrome: a name that fits is never cut (up to <see cref="MaxChooserWidth"/>).</summary>
        static double ChooserWidth(IEnumerable<string> names, double fontSize)
        {
            double widest = 0;
            foreach (var n in names)
            {
                var text = new FormattedText(n, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Typeface.Default, fontSize, null);
                widest = Math.Max(widest, text.Width);
            }
            return Math.Clamp(Math.Ceiling(widest) + 44, MinChooserWidth, MaxChooserWidth);   // padding, border and the chevron
        }

        /// <summary>The toolbar's rule: with the lock on, the focus moves and the lock stays; unlocked, StudioSelection stays unified with it.</summary>
        internal static void Choose(ReBuzzCore c, IMachine machine)
        {
            if (c.MIDIFocusLocked)
            {
                c.MIDIFocusLocked = false;
                c.MIDIFocusMachine = machine;
                c.MIDIFocusLocked = true;
            }
            else
            {
                c.MIDIFocusMachine = machine;
                if (machine != null) Views.StudioSelection.For(c).SelectMachine(machine, null);
            }
        }

        internal bool Active { get; private set; }

        /// <summary>The names shown, in order (tests).</summary>
        internal IReadOnlyList<string> Names => listed.Select(m => m.Name).ToList();

        /// <summary>From the engine: the machines, the focus, the lock, the light.</summary>
        public void Refresh()
        {
            var c = core();
            IsVisible = c?.SongCore != null;
            if (c?.SongCore == null) return;
            var machines = c.SongCore.MachinesList.Where(m => !m.Hidden && m.DLL.Info.Type != MachineType.Master).OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).Cast<IMachine>().ToList();
            updating = true;
            try
            {
                if (!machines.SequenceEqual(listed) || !Machines.Items.Cast<object>().SequenceEqual(machines.Select(m => (object)m.Name)))
                {
                    listed = machines;
                    Machines.ItemsSource = machines.Select(m => m.Name).ToList();
                    Machines.MinWidth = ChooserWidth(machines.Select(m => m.Name), Machines.FontSize);
                }
                int at = listed.IndexOf(c.MIDIFocusMachine);
                if (Machines.SelectedIndex != at) Machines.SelectedIndex = at;
                ToolTip.SetTip(Machines, at >= 0 ? listed[at].Name + ": the machine that receives MIDI notes and controllers" : "The machine that receives MIDI notes and controllers");
                if (Lock.IsChecked != c.MIDIFocusLocked) Lock.IsChecked = c.MIDIFocusLocked;
            }
            finally { updating = false; }
            Active = c.MIDIActivity;
            light.Fill = Active ? StudioTokens.PlayBrush : StudioTokens.ControlTrackBrush;
        }
    }
}
