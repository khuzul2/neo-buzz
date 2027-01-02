// Fork (#373): vector icons and kind subtitles for the Machines view's boxes. Each icon is authored once
// in 28×28 coordinates and cached as a StreamGeometry so rendering allocates nothing per frame.

using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Media;
using BuzzGUI.Interfaces;
using NeoBuzz.Editor;
using ReBuzz.Agent.Guides;
using ReBuzz.Core;
using ReBuzz.Studio.Shell.Design;

namespace ReBuzz.Studio.Views.Machines
{
    internal enum MachineIconKind
    {
        Waveform,
        Drum,
        Keys,
        Sampler,
        Dial,
        NoteTool,
        Control,
        Output,
        Default,
    }

    internal static class MachineIcons
    {
        static readonly Dictionary<MachineIconKind, (StreamGeometry Stroke, StreamGeometry Fill)> Geometries = BuildGeometries();
        static readonly Dictionary<uint, IBrush> TileBrushes = new();
        static readonly Dictionary<(uint, int), IPen> IconPens = new();

        /// <summary>Chooses the icon kind from the machine's type, note ports, catalog tags and category (#373).</summary>
        public static MachineIconKind KindOf(IMachine machine, ReBuzzCore core = null)
        {
            var info = machine?.DLL?.Info;
            if (info == null) return MachineIconKind.Default;
            if (info.Type == MachineType.Master) return MachineIconKind.Output;
            if (machine.IsControlMachine || ModulationBoard.Of(machine) != null) return MachineIconKind.Control;

            if (core?.NoteWires?.PortsOf(machine.Name) is { Out: true, Control: false })
                return MachineIconKind.NoteTool;

            string dllName = machine.DLL.Name ?? "";
            if (MachineCatalog.Entry(dllName) is { } entry)
            {
                for (int i = 0; i < entry.Tags.Count; i++)
                {
                    string tag = entry.Tags[i];
                    if (tag is "keys" or "piano") return MachineIconKind.Keys;
                    if (tag is "arpeggio" or "chords" or "groove") return MachineIconKind.NoteTool;
                    if (tag is "sampler" or "audio-io" or "recording" or "looper") return MachineIconKind.Sampler;
                }
            }

            return MachineIdentity.CategoryOf(machine) switch
            {
                MachineCategory.Synth => MachineIconKind.Waveform,
                MachineCategory.Drums => MachineIconKind.Drum,
                MachineCategory.Sampler => MachineIconKind.Sampler,
                MachineCategory.Control => MachineIconKind.Control,
                MachineCategory.Dynamics or MachineCategory.EqFilter or MachineCategory.DelayReverb
                    or MachineCategory.Modulation or MachineCategory.Distortion or MachineCategory.Utility => MachineIconKind.Dial,
                _ => info.Type switch
                {
                    MachineType.Generator => MachineIconKind.Waveform,
                    MachineType.Effect => MachineIconKind.Dial,
                    _ => MachineIconKind.Default,
                },
            };
        }

        /// <summary>The quiet subtitle under a machine's name: its type display name, or "Output" for Master (#373).</summary>
        public static string SubtitleOf(IMachine machine)
        {
            if (machine?.DLL?.Info?.Type == MachineType.Master) return "Output";
            string name = machine?.DLL?.Name;
            if (!string.IsNullOrWhiteSpace(name)) return name;
            return machine?.DLL?.Info?.Name ?? "";
        }

        /// <summary>Draws the 28×28 rounded icon tile in the machine's identity color (#373).</summary>
        public static void DrawTile(DrawingContext ctx, Rect tile, MachineIconKind kind, Color colour, bool muted)
        {
            var tileBg = MachineIdentity.Mix(StudioTokens.SurfacePanel, colour, muted ? 0.08 : 0.16);
            var iconCol = muted ? MachineIdentity.Mix(StudioTokens.SurfacePanel, colour, 0.55) : colour;
            ctx.DrawRectangle(CachedBrush(tileBg), null, tile, 5, 5);
            var (stroke, fill) = Geometries[kind];
            var pen = CachedPen(iconCol, 1.6);
            var fillBrush = fill != null ? CachedBrush(iconCol) : null;
            using (ctx.PushTransform(Matrix.CreateTranslation(tile.X, tile.Y)))
            {
                if (fill != null) ctx.DrawGeometry(fillBrush, null, fill);
                if (stroke != null) ctx.DrawGeometry(null, pen, stroke);
            }
        }

        static IBrush CachedBrush(Color c)
        {
            uint key = c.ToUInt32();
            if (!TileBrushes.TryGetValue(key, out var b))
            {
                if (TileBrushes.Count > 256) TileBrushes.Clear();
                TileBrushes[key] = b = new SolidColorBrush(c).ToImmutable();
            }
            return b;
        }

        static IPen CachedPen(Color c, double thickness)
        {
            var key = (c.ToUInt32(), (int)Math.Round(thickness * 10));
            if (!IconPens.TryGetValue(key, out var p))
            {
                if (IconPens.Count > 256) IconPens.Clear();
                IconPens[key] = p = new Pen(CachedBrush(c), thickness, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round).ToImmutable();
            }
            return p;
        }

        static StreamGeometry Make(Action<StreamGeometryContext> draw)
        {
            var g = new StreamGeometry();
            using (var s = g.Open()) draw(s);
            return g;
        }

        static Dictionary<MachineIconKind, (StreamGeometry Stroke, StreamGeometry Fill)> BuildGeometries()
        {
            var map = new Dictionary<MachineIconKind, (StreamGeometry, StreamGeometry)>();

            // Synth waveform: a crisp single-cycle wave across 5..23.
            map[MachineIconKind.Waveform] = (Make(s =>
            {
                s.BeginFigure(new Point(5, 14), false);
                s.LineTo(new Point(8.5, 8));
                s.LineTo(new Point(14, 20));
                s.LineTo(new Point(19.5, 8));
                s.LineTo(new Point(23, 14));
                s.EndFigure(false);
            }), null);

            // Drum: oval drumhead with body and crossed sticks above.
            map[MachineIconKind.Drum] = (Make(s =>
            {
                // Drum body U-shape
                s.BeginFigure(new Point(7, 13), false);
                s.LineTo(new Point(7, 19));
                s.ArcTo(new Point(21, 19), new Size(7, 3), 0, false, SweepDirection.CounterClockwise);
                s.LineTo(new Point(21, 13));
                s.EndFigure(false);
                // Top rim ellipse (two arcs)
                s.BeginFigure(new Point(7, 13), false);
                s.ArcTo(new Point(21, 13), new Size(7, 2.8), 0, false, SweepDirection.Clockwise);
                s.ArcTo(new Point(7, 13), new Size(7, 2.8), 0, false, SweepDirection.Clockwise);
                s.EndFigure(false);
                // Two sticks
                s.BeginFigure(new Point(8, 6.5), false);
                s.LineTo(new Point(13, 12));
                s.EndFigure(false);
                s.BeginFigure(new Point(20, 6.5), false);
                s.LineTo(new Point(15, 12));
                s.EndFigure(false);
            }), null);

            // Keys: miniature keyboard with white key dividers and two black keys.
            map[MachineIconKind.Keys] = (Make(s =>
            {
                s.BeginFigure(new Point(6, 8), false);
                s.LineTo(new Point(22, 8));
                s.LineTo(new Point(22, 20));
                s.LineTo(new Point(6, 20));
                s.EndFigure(true);
                s.BeginFigure(new Point(11.3, 14.5), false);
                s.LineTo(new Point(11.3, 20));
                s.EndFigure(false);
                s.BeginFigure(new Point(16.7, 14.5), false);
                s.LineTo(new Point(16.7, 20));
                s.EndFigure(false);
            }), Make(s =>
            {
                // Two black keys
                s.BeginFigure(new Point(9.5, 8), true);
                s.LineTo(new Point(12.8, 8));
                s.LineTo(new Point(12.8, 14.8));
                s.LineTo(new Point(9.5, 14.8));
                s.EndFigure(true);
                s.BeginFigure(new Point(15.2, 8), true);
                s.LineTo(new Point(18.5, 8));
                s.LineTo(new Point(18.5, 14.8));
                s.LineTo(new Point(15.2, 14.8));
                s.EndFigure(true);
            }));

            // Sampler / Audio: symmetric audio waveform bars.
            map[MachineIconKind.Sampler] = (Make(s =>
            {
                double[] xs = { 7, 10.5, 14, 17.5, 21 };
                double[] hs = { 3, 6.5, 8.5, 5.5, 2.5 };
                for (int i = 0; i < xs.Length; i++)
                {
                    s.BeginFigure(new Point(xs[i], 14 - hs[i]), false);
                    s.LineTo(new Point(xs[i], 14 + hs[i]));
                    s.EndFigure(false);
                }
            }), null);

            // Effect dial: open circular arc with pointer from center.
            map[MachineIconKind.Dial] = (Make(s =>
            {
                // Arc from bottom-left (225 deg) clockwise to bottom-right (315 deg -> 270 deg sweep)
                double r = 7;
                double a0 = 135 * Math.PI / 180; // lower-left
                double a1 = 45 * Math.PI / 180;  // lower-right
                var p0 = new Point(14 + r * Math.Cos(a0), 14 + r * Math.Sin(a0));
                var p1 = new Point(14 + r * Math.Cos(a1), 14 + r * Math.Sin(a1));
                s.BeginFigure(p0, false);
                s.ArcTo(p1, new Size(r, r), 0, true, SweepDirection.Clockwise);
                s.EndFigure(false);
                // Pointer
                s.BeginFigure(new Point(14, 14), false);
                s.LineTo(new Point(18.5, 9.5));
                s.EndFigure(false);
            }), null);

            // Note tool: eighth note.
            map[MachineIconKind.NoteTool] = (Make(s =>
            {
                s.BeginFigure(new Point(14.5, 18.5), false);
                s.LineTo(new Point(14.5, 7.5));
                s.LineTo(new Point(20.5, 10.5));
                s.LineTo(new Point(20.5, 13.5));
                s.EndFigure(false);
            }), Make(s =>
            {
                // Note head
                s.BeginFigure(new Point(8.5, 18.5), true);
                s.ArcTo(new Point(15, 18.5), new Size(3.25, 2.4), 0, false, SweepDirection.Clockwise);
                s.ArcTo(new Point(8.5, 18.5), new Size(3.25, 2.4), 0, false, SweepDirection.Clockwise);
                s.EndFigure(true);
            }));

            // Control / modulator: two horizontal slider tracks with thumb circles.
            map[MachineIconKind.Control] = (Make(s =>
            {
                s.BeginFigure(new Point(6, 10.5), false);
                s.LineTo(new Point(22, 10.5));
                s.EndFigure(false);
                s.BeginFigure(new Point(6, 17.5), false);
                s.LineTo(new Point(22, 17.5));
                s.EndFigure(false);
            }), Make(s =>
            {
                void Circle(double cx, double cy, double r)
                {
                    s.BeginFigure(new Point(cx - r, cy), true);
                    s.ArcTo(new Point(cx + r, cy), new Size(r, r), 0, false, SweepDirection.Clockwise);
                    s.ArcTo(new Point(cx - r, cy), new Size(r, r), 0, false, SweepDirection.Clockwise);
                    s.EndFigure(true);
                }
                Circle(17, 10.5, 2.3);
                Circle(11, 17.5, 2.3);
            }));

            // Master output: speaker cone + two acoustic arcs.
            map[MachineIconKind.Output] = (Make(s =>
            {
                s.BeginFigure(new Point(6.5, 11.5), false);
                s.LineTo(new Point(10, 11.5));
                s.LineTo(new Point(14.5, 7.5));
                s.LineTo(new Point(14.5, 20.5));
                s.LineTo(new Point(10, 16.5));
                s.LineTo(new Point(6.5, 16.5));
                s.EndFigure(true);
                // Inner wave arc
                s.BeginFigure(new Point(17.8, 10.5), false);
                s.ArcTo(new Point(17.8, 17.5), new Size(4.2, 4.2), 0, false, SweepDirection.Clockwise);
                s.EndFigure(false);
                // Outer wave arc
                s.BeginFigure(new Point(20.5, 8.2), false);
                s.ArcTo(new Point(20.5, 19.8), new Size(7, 7), 0, false, SweepDirection.Clockwise);
                s.EndFigure(false);
            }), null);

            // Plain default: rounded diamond.
            map[MachineIconKind.Default] = (Make(s =>
            {
                s.BeginFigure(new Point(14, 7.5), false);
                s.LineTo(new Point(20.5, 14));
                s.LineTo(new Point(14, 20.5));
                s.LineTo(new Point(7.5, 14));
                s.EndFigure(true);
            }), null);

            return map;
        }
    }
}
