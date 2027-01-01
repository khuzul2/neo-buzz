// Fork (docs/specs/ux-overhaul.md SU5, #372): the tracks that grow, and Automation mode. A track is a name over mute, solo and arm until
// its header is clicked or it is made taller; then its level, pan, sends and inputs show. In Automation mode (A) every track's first lane
// shows one parameter's curve over its clips, edited there as on a parameter lane (ArrangementCanvas.Automation.cs); a clip is still
// selected and moved by its name.

using System;
using System.Collections.Generic;
using System.Linq;
using BuzzGUI.Interfaces;
using ReBuzz.Core;

namespace ReBuzz.Studio.Views.Sequence
{
    internal sealed partial class ArrangementCanvas
    {
        bool automationMode;
        IMachine openTrack;

        /// <summary>Automation mode was turned on or off.</summary>
        public event Action AutomationModeChanged;

        /// <summary>Whether every track shows its parameter's curve over its clips (A).</summary>
        public bool AutomationMode
        {
            get => automationMode;
            set
            {
                if (automationMode == value) return;
                var (anchor, y) = Anchor(cursorLane?.Machine);
                automationMode = value;
                SelectPoint(null, -1);
                Changed();
                Hold(anchor, y);
                AutomationModeChanged?.Invoke();
            }
        }

        /// <summary>The track whose header shows everything (the one whose header was clicked last), or null.</summary>
        public IMachine OpenTrack => openTrack;

        /// <summary>Opens a track's header and lets the one before go back to its height. The track stays where it is on the screen where the scroll allows it.</summary>
        public void OpenTrackHeader(IMachine machine)
        {
            if (ReferenceEquals(openTrack, machine)) return;
            var (anchor, y) = Anchor(machine);
            openTrack = machine;
            Changed();
            Hold(anchor, y);
        }

        (IMachine Machine, double Y) Anchor(IMachine machine) =>
            rows.FirstOrDefault(r => r.IsFirstLane && ReferenceEquals(r.Machine, machine)) is { } row ? (machine, YOf(row)) : (null, 0);

        void Hold(IMachine machine, double y)
        {
            if (machine == null || rows.FirstOrDefault(r => r.IsFirstLane && ReferenceEquals(r.Machine, machine)) is not { } row) return;
            double moved = YOf(row) - y;
            if (Math.Abs(moved) > 0.5) ScrollTo(geo.ScrollX, geo.ScrollY + moved);
        }

        List<ArrangementRow> BuildRows()
        {
            if (openTrack != null && !Song.Machines.Contains(openTrack)) openTrack = null;
            return ArrangementLayout.Build(Song, core.Arrangement, openTrack, automationMode ? CurveParamOf : null, core.MarkerStore?.All.Any() == true);
        }

        /// <summary>The parameter a track's curve shows in Automation mode: the one its header chose, else the first that is automated, else one that is often drawn (a volume, a filter's cutoff, a level), else the machine's first.</summary>
        internal AutoParam CurveParamOf(IMachine machine)
        {
            if (CurveKeyOf(machine) is { } key && AutomationParams.Find(machine, key) is { } param) return param;
            var all = AutomationParams.List(machine);
            return all.FirstOrDefault(p => p.Name.Equals("Volume", StringComparison.OrdinalIgnoreCase))
                ?? new[] { "cutoff", "volume", "level" }.Select(word => all.FirstOrDefault(p => p.Name.Contains(word, StringComparison.OrdinalIgnoreCase))).FirstOrDefault(p => p != null)
                ?? all.FirstOrDefault();
        }

        /// <summary>
        /// What a click on a track in Automation mode draws where its parameter has no curve yet: a line across the clip there, up to a curve
        /// that is there already; null where there is no clip.
        /// </summary>
        (int From, int Length)? CurveRoomAt(ArrangementRow row, int tick)
        {
            if (row.Kind != ArrangementRowKind.Lane || ItemsOf(row.Lane).FirstOrDefault(i => i.Time <= tick && tick < i.End) is not { } item) return null;
            int from = item.Time, to = item.End;
            foreach (var s in LaneOf(row)?.Segments ?? new List<AutoSegment>())
            {
                int start = s.Start / Unit, end = (s.End + Unit - 1) / Unit;
                if (end <= tick) from = Math.Max(from, end);
                else if (start > tick) to = Math.Min(to, start);
            }
            return to > from ? (from, to - from) : null;
        }

        /// <summary>The value the row's parameter has now, or null when it has none to show.</summary>
        static int? ValueNow(ArrangementRow row)
        {
            var p = row.Param.Parameter;
            int value = p.GetValue(row.Param.Key.Track);
            return value == p.NoValue || value < p.MinValue || value > p.MaxValue ? null : value;
        }

        /// <summary>One zoom step in or out, around the play cursor's side of the view.</summary>
        public void ZoomBy(int steps) => SetZoom(geo.TickWidth + steps * SequenceGeometry.TickWidthStep, null);
    }
}
