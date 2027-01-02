// Fork (docs/specs/daw-modes.md AR1, §4.1): the arrangement's rows. The Master's tempo row and
// markers row on top, then a track for each machine with a sequence, its lanes (its sequences)
// one under the other; a folded track is one short row. Heights are in pixels, tops from the top
// of the tracks area.

using System;
using System.Collections.Generic;
using System.Linq;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Core.Session;

namespace ReBuzz.Studio.Views.Sequence
{
    internal enum ArrangementRowKind { Tempo, Markers, Lane, Parameter }

    internal sealed class ArrangementRow
    {
        public ArrangementRowKind Kind { get; init; }
        public IMachine Machine { get; init; }
        /// <summary>The lane's sequence (null for the Master's rows and for a folded track's row).</summary>
        public ISequence Lane { get; init; }
        /// <summary>The track's lanes (a folded track's row shows all of them).</summary>
        public IReadOnlyList<ISequence> Lanes { get; init; } = Array.Empty<ISequence>();
        /// <summary>1-based place among the machine's lanes.</summary>
        public int LaneNumber { get; init; }
        public bool Folded { get; init; }
        public double Top { get; set; }
        public double Height { get; init; }
        public double Bottom => Top + Height;
        public bool IsFirstLane => LaneNumber == 1;
        /// <summary>For a parameter row (AR4): the state parameter whose automation it shows. In Automation mode (#372) a track's first lane has one too: its curve lies over the clips.</summary>
        public AutoParam Param { get; init; }
    }

    internal static class ArrangementLayout
    {
        public const double TempoHeight = 44, MarkersHeight = 22, FoldedHeight = 28, ParameterHeight = 72;

        /// <summary>#372: a track as it is until it is opened or made taller: its name over mute, solo and arm.</summary>
        public const double LaneHeight = ArrangementStore.MinTrackHeight;

        /// <summary>#372: Automation mode gives each track's header a row for its parameter, and the curve room over the clips.</summary>
        public const double AutomationRowHeight = 26;

        /// <summary>Fork (docs/specs/neo-audio.md "Inputs and arm"): the room the expanded header of a machine that can be armed gives its inputs and meter.</summary>
        public const double InputRowHeight = 44;

        /// <summary>Fork (ux-overhaul.md §11, MX1): the row of the mixer's header density (fader, meter, pan, sends) under a track's first lane's buttons.</summary>
        public const double MixerRowHeight = 24;

        /// <summary>#372: an opened header's name row is this much higher on a track with takes, for their button.</summary>
        public const double TakesRowExtra = 8;

        /// <summary>#372: the height at which a track's header shows everything it has: the mixer row, and the inputs of a track that can be armed.</summary>
        public static double FullHeight(IMachine machine, bool automation, bool takes) =>
            LaneHeight + (takes ? TakesRowExtra : 0) + (automation ? AutomationRowHeight : 0) + MixerRowHeight + (SessionLayout.CanArm(machine) ? InputRowHeight : 0);

        /// <summary>#372: a track's first lane's height: what the person gave it, and never less than an opened track or Automation mode needs.</summary>
        public static double HeightOf(IMachine machine, ArrangementStore store, bool open, bool automation, bool takes)
        {
            double least = open ? FullHeight(machine, automation, takes) : LaneHeight + (automation ? AutomationRowHeight : 0);
            return Math.Max(least, store?.TrackHeight(machine.Name) ?? 0);
        }

        /// <summary>The rows for the song's sequences, grouped by machine in the order of each machine's first sequence (the Master's first).</summary>
        public static List<ArrangementRow> Build(ISong song, ArrangementStore store, IMachine open = null, Func<IMachine, AutoParam> curveOf = null, bool anyMarkers = false)
        {
            bool automation = curveOf != null;
            var rows = new List<ArrangementRow>();
            if (store?.TempoRow ?? TempoLane.Changes(song).Count > 0) rows.Add(new ArrangementRow { Kind = ArrangementRowKind.Tempo, Height = TempoHeight });
            if (store?.MarkersRow ?? anyMarkers) rows.Add(new ArrangementRow { Kind = ArrangementRowKind.Markers, Height = MarkersHeight });
            var groups = song.Sequences.Where(s => s.Machine != null).GroupBy(s => s.Machine).ToList();
            groups = groups.Where(g => IsMaster(g.Key)).Concat(groups.Where(g => !IsMaster(g.Key))).ToList();
            foreach (var g in groups)
            {
                var lanes = g.ToList();
                bool folded = store?.IsFolded(g.Key.Name) == true;
                if (folded)
                {
                    rows.Add(new ArrangementRow { Kind = ArrangementRowKind.Lane, Machine = g.Key, Lanes = lanes, LaneNumber = 1, Folded = true, Height = FoldedHeight });
                    continue;
                }
                bool hideTakes = store?.AreTakesHidden(g.Key.Name) == true;
                bool takes = store != null && lanes.Any(l => store.RoleOf(l) == LaneRole.Take);
                for (int i = 0; i < lanes.Count; i++)
                {
                    // NA4b: collapsed take lanes have no row (their numbers stay: LaneNumber counts all the machine's lanes).
                    if (hideTakes && i > 0 && store.RoleOf(lanes[i]) == LaneRole.Take) continue;
                    // #372: in Automation mode the track's curve shows what its automation clips hold, so their lanes wait until the mode is left.
                    if (automation && i > 0 && store?.RoleOf(lanes[i]) == LaneRole.Automation) continue;
                    rows.Add(new ArrangementRow
                    {
                        Kind = ArrangementRowKind.Lane, Machine = g.Key, Lane = lanes[i], Lanes = lanes, LaneNumber = i + 1, Param = i == 0 ? curveOf?.Invoke(g.Key) : null,
                        Height = i == 0 ? HeightOf(g.Key, store, ReferenceEquals(open, g.Key), automation, takes) : Math.Max(LaneHeight, store?.TrackHeight(g.Key.Name) ?? 0),
                    });
                }
                // AR4: the parameters chosen for this track, under its lanes.
                if (store != null)
                    foreach (var (machine, key) in store.ParameterLanes)
                        if (machine == g.Key.Name && AutomationParams.Find(g.Key, key) is { } param)
                            rows.Add(new ArrangementRow { Kind = ArrangementRowKind.Parameter, Machine = g.Key, Lanes = lanes, Param = param, Height = ParameterHeight });
            }
            double top = 0;
            foreach (var r in rows)
            {
                r.Top = top;
                top += r.Height;
            }
            return rows;
        }

        static bool IsMaster(IMachine m) => m.DLL?.Info.Type == MachineType.Master;

        public static double TotalHeight(IReadOnlyList<ArrangementRow> rows) => rows.Count == 0 ? 0 : rows[^1].Bottom;
    }

    /// <summary>The tempo changes the Master's clips make, for the tempo row: where (song ticks) and the BPM from there on.</summary>
    internal static class TempoLane
    {
        public static List<(int Tick, int Bpm)> Changes(ISong song)
        {
            var list = new List<(int, int)>();
            try
            {
                foreach (var seq in song.Sequences.Where(s => s.Machine?.DLL?.Info.Type == MachineType.Master))
                    foreach (var (time, e) in seq.Events)
                    {
                        if (e.Type != SequenceEventType.PlayClip || e.Clip == null) continue;
                        int from = e.PlayedOffset, to = e.PlayedOffset + e.PlayedLength;
                        foreach (var (tick, bpm) in BpmEvents(e.Clip))
                            if (tick >= from && tick < to) list.Add((time + tick - from, bpm));
                    }
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException || ex is NullReferenceException || ex is KeyNotFoundException)
            {
                // A clip that can't be read has no tempo to show.
            }
            return list.OrderBy(x => x.Item1).ToList();
        }

        static IEnumerable<(int Tick, int Bpm)> BpmEvents(IClip clip)
        {
            foreach (var column in clip.Columns.Where(c => c.Type == ClipColumnType.Parameter && c.Parameter?.Name == "BPM"))
                foreach (var e in column.GetEvents(0, clip.Length * ClipEvent.TimeBase))
                    if (e.Value != column.Parameter.NoValue) yield return (e.Time / ClipEvent.TimeBase, e.Value);
            foreach (var column in clip.ClipEditorMachineEvents ?? Enumerable.Empty<IClipEditorColumn>())
                if (column.Parameter?.Name == "BPM")
                    foreach (var e in column.Events)
                        if (e.Value != column.Parameter.NoValue) yield return (e.Time / ClipEvent.TimeBase, e.Value);
        }
    }
}
