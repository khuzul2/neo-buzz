// Fork (docs/specs/ux-overhaul.md SU5, #372): what a track header does besides its buttons: its menu (fold, device window, lanes, curve,
// takes, height), the drag on its bottom edge that makes the track taller, its parameter in Automation mode, and its small level meter.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Core.Session;
using ReBuzz.Studio.Shell.Design;
using ReBuzz.Studio.Views.Mixer;

namespace ReBuzz.Studio.Views.Sequence
{
    using Control = Avalonia.Controls.Control;

    internal sealed partial class ArrangementHeaders
    {
        /// <summary>The level of a track whose header is too small for the mixer row.</summary>
        sealed class HeaderLevel
        {
            readonly IMachine machine;
            readonly MeterBar bar;
            double left, right;

            public HeaderLevel(IMachine machine, MeterBar bar)
            {
                this.machine = machine;
                this.bar = bar;
            }

            public void Refresh(SessionDocument doc, ICollection<IMachine> returns, double fall)
            {
                var peak = SessionMixer.MainPeak(doc, machine, returns);
                left = Math.Max(SessionMixer.MeterLevel(peak.Left), left - fall);
                right = Math.Max(SessionMixer.MeterLevel(peak.Right), right - fall);
                bar.Set(left, right);
            }
        }

        readonly List<HeaderLevel> levels = new();
        IMachine lastPressed;

        // ------------------------------------------------------------------ the track's height

        /// <summary>How near a header's bottom edge a press takes the edge.</summary>
        const double EdgeHit = 3;
        static readonly Cursor EdgeCursor = new Cursor(StandardCursorType.SizeNorthSouth);
        IMachine resizing;
        double resizeTop;

        void InitResize()
        {
            // On the way down, so the edge works over the buttons beside it. The pointer is the canvas's, not a cell's: the cells are made again as the height changes.
            AddHandler(PointerPressedEvent, (s, e) =>
            {
                var p = e.GetPosition(this);
                if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || EdgeAt(p.Y) is not { } row) return;
                e.Handled = true;
                if (e.ClickCount == 2)
                {
                    core.Arrangement?.SetTrackHeight(row.Machine.Name, null);
                    return;
                }
                resizing = row.Machine;
                resizeTop = timeline.YOf(row);
                e.Pointer.Capture(this);
            }, RoutingStrategies.Tunnel);
            AddHandler(PointerMovedEvent, (s, e) =>
            {
                var p = e.GetPosition(this);
                if (resizing != null)
                {
                    core.Arrangement?.SetTrackHeight(resizing.Name, (int)Math.Round(p.Y - resizeTop));
                    e.Handled = true;
                    return;
                }
                Cursor = EdgeAt(p.Y) != null ? EdgeCursor : Cursor.Default;
            }, RoutingStrategies.Tunnel);
            AddHandler(PointerReleasedEvent, (s, e) =>
            {
                if (resizing == null) return;
                resizing = null;
                e.Pointer.Capture(null);
                e.Handled = true;
            }, RoutingStrategies.Tunnel);
            PointerCaptureLost += (s, e) => resizing = null;
        }

        /// <summary>The track whose first lane's bottom edge is at a y, or null.</summary>
        ArrangementRow EdgeAt(double y) => y < SequenceGeometry.RulerHeight ? null : timeline.Rows.FirstOrDefault(r =>
            r.Kind == ArrangementRowKind.Lane && r.IsFirstLane && !r.Folded && Math.Abs(timeline.YOf(r) + r.Height - y) <= EdgeHit);

        // ------------------------------------------------------------------ Automation mode

        /// <summary>A track's row in Automation mode: the parameter its curve shows (a click chooses another) and the switch that writes knob moves into it.</summary>
        Control CurveRow(IMachine machine, AutoParam param, SequenceLook look)
        {
            var record = Toggle("●", $"Record {param.Name} of {machine.Name}", "Record: while the song plays, moves of this knob are written into the curve");
            Style(record, look);
            record.IsChecked = core.Arrangement?.Recorder.IsArmed(machine.Name, param.Key) == true;
            record.Click += (s, e) => { if (!building) core.Arrangement?.Recorder.SetArmed(machine.Name, param.Key, record.IsChecked == true); };
            recorders.Add((machine.Name, param.Key, record));
            var choose = new Button
            {
                Content = new TextBlock { Text = param.Name + " ▾", TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12 },
                Height = ButtonHeight, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(6, 0), Margin = new Thickness(0, 0, 2, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetName(choose, $"Automation parameter of {machine.Name}");
            ToolTip.SetTip(choose, $"{param.Name}\nThe curve over this track's clips. Click: choose another parameter");
            Style(choose, look);
            choose.Flyout = CurveFlyout(machine);
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 2, 0, 0), Children = { choose, record } };
            Grid.SetColumn(record, 1);
            return row;
        }

        // ------------------------------------------------------------------ the menu

        /// <summary>The menu a right click on a header opened last (tests click through it).</summary>
        public ContextMenu OpenedMenu { get; private set; }

        void OpenMenu(IMachine machine, Control at)
        {
            if (machine == null) return;
            var menu = new ContextMenu();
            foreach (var item in TrackItems(machine)) menu.Items.Add(item);
            OpenedMenu?.Close();
            OpenedMenu = menu;
            menu.Open(at);
        }

        static MenuItem Entry(string header, Action run, bool enabled = true)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled };
            item.Click += (s, e) => run();
            return item;
        }

        static MenuItem Check(string header, bool on, Action run)
        {
            var item = Entry(header, run);
            item.ToggleType = MenuItemToggleType.CheckBox;
            item.IsChecked = on;
            return item;
        }

        /// <summary>A track's commands: its header's menu, and the Arrangement menu's Track ▸ for the keyboard.</summary>
        public IEnumerable<object> TrackItems(IMachine machine)
        {
            var store = core.Arrangement;
            bool folded = store?.IsFolded(machine.Name) == true;
            yield return Entry("Open Device Window", () =>
            {
                StudioSelection.For(core).SelectMachine(machine, this);
                core.UiHost?.OpenGui(machine, null);
            });
            yield return Entry("Rename Machine…", () => machine.ShowDialog(MachineDialog.Rename, 0, 0));
            yield return new Separator();
            yield return Check("Fold Track", folded, () => store?.SetFolded(machine.Name, !folded));
            yield return Check("Level, Pan, Sends and Inputs", ReferenceEquals(timeline.OpenTrack, machine), () => timeline.OpenTrackHeader(ReferenceEquals(timeline.OpenTrack, machine) ? null : machine));
            var height = new MenuItem { Header = "Track Height" };
            int? now = store?.TrackHeight(machine.Name);
            foreach (var (text, points) in new (string, int?)[] { ("Small", null), ("Medium", 88), ("Large", 160), ("Extra Large", 260) })
                height.Items.Add(Check(text, now == points, () => store?.SetTrackHeight(machine.Name, points)));
            yield return height;
            yield return new Separator();
            yield return Entry("Add Lane", () => AddLaneRequested?.Invoke(machine));
            yield return Entry("Add Automation Lane…", () => ShowAtHeader(machine, AutomateFlyout(machine, null)));
            yield return Entry("Curve on Clips…", () => ShowAtHeader(machine, CurveFlyout(machine)));
            if (store != null && core.Song.Sequences.Any(s => s.Machine == machine && store.RoleOf(s) == LaneRole.Take))
                yield return Entry("Takes…", () => ShowAtHeader(machine, TakesMenu(machine)));
        }

        void ShowAtHeader(IMachine machine, FlyoutBase flyout)
        {
            // After the menu has closed, which would take the flyout with it.
            Avalonia.Threading.Dispatcher.UIThread.Post(() => flyout.ShowAt(cells.FirstOrDefault(c => c.Row.IsFirstLane && c.Row.Machine == machine).Cell ?? this));
        }
    }
}
