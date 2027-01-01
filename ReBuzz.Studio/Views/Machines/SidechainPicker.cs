// #376: the source menu of a machine's sidechain, on its device: "Sidechain: Kick ▾" with a small level of what arrives. The button says when
// the machine waits for a source that isn't there, or ignores the one it has.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Core.Session;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Shell.Design;
using ReBuzz.Studio.Views.Device;

namespace ReBuzz.Studio.Views.Machines
{
    internal sealed class SidechainPicker : StackPanel
    {
        const double MeterWidth = 48;

        readonly ReBuzzCore core;
        readonly IMachine machine;
        readonly TextBlock text;
        readonly Button button;
        readonly Border level;
        readonly Border track;
        (IMachine Source, string Name, SidechainState State)? shown;
        int ticks;

        /// <param name="poll">Follows the song by itself, for a place with no poll of its own.</param>
        public SidechainPicker(ReBuzzCore core, IMachine machine, bool poll = false)
        {
            this.core = core;
            this.machine = machine;
            Orientation = Orientation.Horizontal;
            Spacing = 6;
            IsVisible = SidechainRouting.Has(machine);
            if (!IsVisible) return;
            text = new TextBlock { FontSize = StudioTokens.FontBody, MaxWidth = 210, TextTrimming = TextTrimming.CharacterEllipsis };
            button = StudioButtons.KeepFocus(new Button { Content = text, BorderThickness = new Thickness(1) });
            DeviceView.Face(button, false);
            button.Click += (s, e) => { LastMenu = Menu(core, machine); LastMenu.Open(button); };
            level = new Border { Height = 4, Width = 0, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(2), Background = StudioTokens.MeterNormalBrush };
            track = new Border { Height = 4, Width = MeterWidth, CornerRadius = new CornerRadius(2), Background = StudioTokens.ControlTrackBrush, VerticalAlignment = VerticalAlignment.Center, Child = level };
            ToolTip.SetTip(track, "What arrives at the " + SidechainRouting.NameOf(machine));
            Children.Add(button);
            Children.Add(track);
            Refresh();
            if (!poll) return;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            timer.Tick += (s, e) => { if (IsEffectivelyVisible) Refresh(); };
            AttachedToVisualTree += (s, e) => timer.Start();
            DetachedFromVisualTree += (s, e) => timer.Stop();
        }

        /// <summary>For a narrow bar: a shorter name and no meter.</summary>
        public bool Compact
        {
            get => text != null && !track.IsVisible;
            set { if (text == null) return; track.IsVisible = !value; text.MaxWidth = value ? 110 : 210; }
        }

        public Button Button => button;
        public string Text => text?.Text ?? "";
        public ContextMenu LastMenu { get; private set; }

        /// <summary>Follows the song; cheap when nothing changed (the device panel's poll calls it).</summary>
        public void Refresh()
        {
            if (!IsVisible) return;
            var wire = SidechainRouting.WireOf(machine);
            var state = SidechainRouting.StateOf(machine);
            var now = (wire?.Source, wire?.Source?.Name, state);
            // The track a source ends can be renamed without the source itself changing: read its name again every two seconds.
            if (shown != now || ++ticks % 20 == 0)
            {
                shown = now;
                string input = SidechainRouting.NameOf(machine), from = SidechainRouting.LabelOf(core, wire?.Source);
                text.Text = input + ": " + state switch
                {
                    SidechainState.On => from,
                    SidechainState.Off => from + " (Off)",
                    SidechainState.Missing => "Choose a Source",
                    _ => "None",
                } + "  ▾";
                text.Foreground = state is SidechainState.Missing or SidechainState.Off ? StudioTokens.WarningBrush : StudioTokens.TextPrimaryBrush;
                AutomationProperties.SetName(button, $"{input} source of {machine.Name}: " + (from ?? "none") + (state == SidechainState.Off ? ", off" : ""));
                string hint = SidechainRouting.PerBandHint(machine);
                ToolTip.SetTip(button, state switch
                {
                    SidechainState.On => $"{machine.Name} listens to {from}. Click to choose another source." + (hint != null ? " " + hint : ""),
                    SidechainState.Off => $"{from} is connected, but {machine.Name} listens to its own input. Click and choose {from} to use it.",
                    SidechainState.Missing => $"{machine.Name} waits for a source and nothing is connected. Click to choose one.",
                    _ => $"Choose what {machine.Name} listens to, such as a kick that ducks this track." + (hint != null ? " " + hint : ""),
                });
                track.IsVisible = wire != null;
            }
            if (wire == null) return;
            var (l, r) = SessionMixer.PeakOf(wire);
            double db = 20 * Math.Log10(Math.Max(1e-6, Math.Max(l, r)));
            double w = Math.Round(Math.Clamp((db + 60) / 60, 0, 1) * MeterWidth);
            if (level.Width != w) level.Width = w;
        }

        /// <summary>None, the tracks, the tracks before their effects, and machines that are no track.</summary>
        public static ContextMenu Menu(ReBuzzCore core, IMachine machine)
        {
            var menu = new ContextMenu();
            foreach (var i in Items(core, machine)) menu.Items.Add(i);
            return menu;
        }

        public static List<object> Items(ReBuzzCore core, IMachine machine)
        {
            var current = SidechainRouting.WireOf(machine)?.Source;
            string group = "sidechain-" + machine.Name;
            MenuItem Choice(string label, IMachine source, string why)
            {
                var item = new MenuItem
                {
                    Header = label.Replace("_", "__"),
                    Command = new Command(() => SidechainRouting.Set(core, machine, source)),
                    ToggleType = MenuItemToggleType.Radio,
                    GroupName = group,
                    IsChecked = current == source,
                    IsEnabled = why == null,
                };
                if (why != null)
                {
                    ToolTip.SetTip(item, why);
                    ToolTip.SetShowOnDisabled(item, true);
                }
                return item;
            }
            MenuItem Sub(string header, IEnumerable<SidechainSource> sources)
            {
                var sub = new MenuItem { Header = header };
                foreach (var s in sources) sub.Items.Add(Choice(s.Label, s.Machine, s.Why));
                return sub;
            }
            var items = new List<object> { Choice("None", null, null), new Separator() };
            var tracks = SidechainRouting.TrackSources(core, machine);
            items.AddRange(tracks.Select(s => Choice(s.Label, s.Machine, s.Why)));
            var before = SidechainRouting.BeforeEffects(core, machine);
            var others = SidechainRouting.OtherSources(core, machine);
            if (tracks.Count == 0 && others.Count == 0) items.Add(new MenuItem { Header = "No other track to listen to", IsEnabled = false });
            if (before.Count > 0 || others.Count > 0) items.Add(new Separator());
            if (before.Count > 0) items.Add(Sub("Before Effects", before));
            if (others.Count > 0) items.Add(Sub("Other Machines", others));
            return items;
        }
    }
}
