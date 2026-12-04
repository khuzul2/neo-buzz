#nullable disable
// Neo Mutate's editor (docs/specs/neo-mutate.md): the register as a ring of sixteen lights (the loop length marked, the newest bit lit as the current step) beside a small
// piano roll of the last notes played, the five buttons and Lock under the ring, and the controls in groups: Clock, Loop, Pitch, Rhythm, Output.
// The editor lays out in Layout.Rows (UX29): every row ends where the widest does, and the piano roll takes the slack of the top row.
// One source for WPF and Avalonia (the Neo editor kit); everything draws through INeoCanvas, light and dark theme safe.

using System;
using System.Globalization;
#if !AVALONIA   // the studio's flavour takes these names from its kit (NeoBuzz.Editor.Avalonia/WpfNames.cs)
using System.Windows;
#endif
using NeoBuzz.Dsp;
using NeoBuzz.Editor;

namespace NeoBuzz.Mutate
{
    internal sealed class NeoMutateEditor : NeoEditor
    {
        static readonly NeoColor AccentColor = Tokens.Identity(MachineCategory.Control, NeoColor.FromRgb(0xE0, 0x8A, 0x4F));
        static readonly bool[] IsBlack = { false, true, false, true, false, false, true, false, true, false, true, false };

        const double D = 40;
        const double RingSize = 236, RollWidth = 400, RollHeight = 236;

        protected override string Title => "Neo Mutate";
        protected override NeoColor Accent => AccentColor;
        internal override ParamDef[] Table => Params.Table;

        static string NoteName(int midi) => NoteText.Name(midi);

        internal override UIElement BuildBody(EditorContext ctx)
        {
            var machine = ctx.Machine?.ManagedMachine as NeoMutateMachine;
            var engine = machine?.Engine;
            Section S(string title, UIElement content) => new Section(title, AccentColor, content);

            var ring = new GraphView(RingSize, RingSize, (g, r) => DrawRing(g, r, ctx, engine), animate: true);
            var roll = new GraphView(RollWidth, RollHeight, (g, r) => DrawRoll(g, r, ctx, engine), animate: true) { Stretch = true };

            UIElement Trigger(string text, int index) => Button(ctx, text, index);
            var keep = new ActionButton("Keep", AccentColor, 70);
            keep.Click += () =>
            {
                if (machine == null) return;
                StateEdit.Run(ctx, "Keep loop", machine, m => m.MachineState, (m, s) => m.MachineState = s, () => machine.KeepNow());
            };
            var buttons = Layout.Row(
                Trigger("Mutate", P.Mutate), Layout.Gap(4), Trigger("Reset", P.Reset), Layout.Gap(4),
                Trigger("Write 1", P.Write1), Layout.Gap(4), Trigger("Write 0", P.Write0), Layout.Gap(4), keep);

            var loopSection = S("Register", Layout.Column(ring, Layout.Gap(1, 4), buttons));
            var rollSection = new Section("Last notes", AccentColor, roll) { Stretch = true };

            var clock = S("Clock", ParamTempoTime.Create(ctx, new TempoTimeSpec { Mode = P.Sync, Division = P.Rate, Feel = P.Feel, Rate = P.FreeMs, KnobDiameter = D, Wide = true, MaxSeconds = 2 }));
            var loop = S("Loop", Layout.Row(
                new ParamKnob(ctx, P.Loop, diameter: D), new ParamKnob(ctx, P.Change, diameter: D), Layout.Gap(8),
                new ParamChoice(ctx, P.Lock, "Lock")));
            var pitch = S("Pitch", Layout.Row(
                new ParamDropdown(ctx, P.Key, "Key", 60), Layout.Gap(6),
                new ParamDropdown(ctx, P.Scale, "Scale", 132), Layout.Gap(6),
                new ParamKnob(ctx, P.Range, diameter: D), new ParamKnob(ctx, P.Octave, diameter: D)));
            var rhythm = S("Rhythm", Layout.Row(
                new ParamKnob(ctx, P.Density, diameter: D), new ParamKnob(ctx, P.Gate, diameter: D),
                new ParamKnob(ctx, P.Velocity, diameter: D), new ParamKnob(ctx, P.Accent, diameter: D)));
            var output = S("Output", Layout.Row(new ParamKnob(ctx, P.Channel, diameter: D), new ParamKnob(ctx, P.Seed, diameter: D)));

            rhythm.Stretch = output.Stretch = true;                       // the last row's two panels share its width
            return Layout.Rows(
                Layout.Row(loopSection, rollSection),
                Layout.Row(clock, loop, pitch),
                Layout.Row(rhythm, output));
        }

        /// <summary>A button that presses a trigger parameter: on, then off a moment later (the machine acts on the edge, and the press is not an undo step).</summary>
        static UIElement Button(EditorContext ctx, string text, int index)
        {
            var b = new ActionButton(text, AccentColor, text.Length > 6 ? 74 : 70);
            b.Click += () =>
            {
                ctx.Edits?.Begin();
                ctx.Set(index, 1);
                ctx.Set(index, 0);
                ctx.Edits?.End();
            };
            return b;
        }

        // ------------------------------------------------------------------------------------------------ the ring

        static void DrawRing(INeoCanvas g, NeoRect r, EditorContext ctx, MutateEngine e)
        {
            int loop = Math.Clamp(ctx.Raw(P.Loop), 2, 16);
            int reg = e?.Register ?? 0;
            var c = new NeoPoint(r.X + r.Width / 2, r.Y + r.Height / 2 - 4);
            double radius = Math.Min(r.Width, r.Height) / 2 - 31;
            double lamp = 12;
            g.Ellipse(c, radius + 2, radius + 2, NeoFill.None, new NeoStroke(Palette.PanelEdge, 1));
            for (int i = 0; i < MutateEngine.MaxLoop; i++)
            {
                double deg = i * 360.0 / MutateEngine.MaxLoop;
                var p = NeoGeometry.Polar(c, radius, deg);
                bool inLoop = i < loop;
                bool on = inLoop && (reg >> i & 1) != 0;
                bool head = i == 0, tail = i == loop - 1;
                NeoColor fill = on ? (head ? AccentColor.Tint(0.45) : AccentColor) : inLoop ? Palette.Background : Palette.Panel;
                var stroke = head ? new NeoStroke(AccentColor.Tint(0.6), 2) : tail && inLoop ? new NeoStroke(Palette.Text, 1.5)
                    : new NeoStroke(inLoop ? Palette.Track : Palette.PanelEdge, 1);
                g.Ellipse(p, lamp, lamp, fill, stroke);
                g.Text((on ? "1" : "0"), p.X, p.Y - 5.5, 10, on ? Palette.Background : inLoop ? Palette.DimText : Palette.PanelEdge, false, NeoAlign.Center);
            }
            // the bit that leaves, marked outside the ring
            var q = NeoGeometry.Polar(c, radius + 23, (loop - 1) * 360.0 / MutateEngine.MaxLoop);
            g.Text("out", q.X, q.Y - 5, 9, Palette.DimText, false, NeoAlign.Center);
            var h = NeoGeometry.Polar(c, radius + 23, 0);
            g.Text("in", h.X, h.Y - 5, 9, AccentColor, false, NeoAlign.Center);

            g.Text(loop.ToString(CultureInfo.InvariantCulture) + " steps", c.X, c.Y - 18, 16, Palette.Text, true, NeoAlign.Center);
            int n = LastPlayed(e);
            g.Text(n >= 0 ? NoteName(n & 0xFF) : "-", c.X, c.Y + 4, 20, AccentColor, true, NeoAlign.Center);
            string bits = Convert.ToString(reg & ((1 << loop) - 1), 2).PadLeft(loop, '0');
            g.Text(bits, c.X, c.Y + 32, 10, Palette.DimText, false, NeoAlign.Center);
        }

        static int LastPlayed(MutateEngine e)
        {
            if (e == null) return -1;
            for (int i = MutateEngine.LastCount - 1; i >= 0; i--)
            {
                int v = e.LastNote(i);
                if (v >= 0) return v;
                if (v == -2) return -1;
            }
            return -1;
        }

        // ------------------------------------------------------------------------------------------------ the piano roll

        static void DrawRoll(INeoCanvas g, NeoRect r, EditorContext ctx, MutateEngine e)
        {
            int count = MutateEngine.LastCount;
            int lo = 127, hi = 0;
            for (int i = 0; i < count; i++)
            {
                int v = e?.LastNote(i) ?? -2;
                if (v < 0) continue;
                lo = Math.Min(lo, v & 0xFF);
                hi = Math.Max(hi, v & 0xFF);
            }
            int key = ctx.Raw(P.Key), scale = ctx.Raw(P.Scale);
            int low = MutateEngine.PitchBase + 12 * (ctx.Raw(P.Octave) - 3) + key;
            bool none = hi < lo;
            if (none) { lo = low; hi = low + 12 * Math.Max(1, ctx.Raw(P.Range)); }
            lo = Math.Max(0, lo - 2);
            hi = Math.Min(127, hi + 2);
            while (hi - lo < 12) { if (lo > 0) lo--; if (hi < 127) hi++; if (lo == 0 && hi == 127) break; }
            int rows = hi - lo + 1;
            double keyW = 30, x0 = r.X + keyW, w = r.Width - keyW - 4, rowH = (r.Height - 8) / rows, y0 = r.Y + 4;
            int smask = NoteScale.Mask(key, scale);
            for (int p = lo; p <= hi; p++)
            {
                double y = y0 + (hi - p) * rowH;
                bool inScale = (smask >> (p % 12) & 1) != 0;
                var rowFill = IsBlack[p % 12] ? Palette.Background : Palette.Panel;
                g.Rect(new NeoRect(x0, y, w, rowH), rowFill, NeoStroke.None);
                if (inScale && scale != 0) g.Rect(new NeoRect(x0, y, w, rowH), AccentColor.WithAlpha(0x18), NeoStroke.None);
                g.Rect(new NeoRect(r.X, y, keyW - 2, Math.Max(1, rowH - 0.5)), IsBlack[p % 12] ? Palette.Track : Palette.PanelEdge, NeoStroke.None);
                if (p % 12 == 0 && rowH >= 6) g.Text(NoteName(p), r.X + 2, y + Math.Max(0, (rowH - 9) / 2), 8, Palette.DimText, false, NeoAlign.Left);
            }
            if (none) g.Text("The last sixteen notes appear here while the song plays", x0 + w / 2, y0 + rows * rowH / 2 - 6, 11, Palette.DimText, false, NeoAlign.Center);
            double cw = w / count;
            for (int i = 0; i <= count; i += 4) g.Line(new NeoPoint(x0 + i * cw, y0), new NeoPoint(x0 + i * cw, y0 + rows * rowH), new NeoStroke(Palette.Grid, 1));
            for (int i = 0; i < count; i++)
            {
                int v = e?.LastNote(i) ?? -2;
                double x = x0 + i * cw;
                if (v == -1)
                {
                    g.Ellipse(new NeoPoint(x + cw / 2, y0 + rows * rowH - 3), 1.5, 1.5, Palette.DimText, NeoStroke.None);
                    continue;
                }
                if (v < 0) continue;
                int note = v & 0xFF, vel = v >> 8 & 0xFF, gate = v >> 16 & 0xFF;
                double y = y0 + (hi - note) * rowH;
                byte alpha = (byte)(0x70 + vel * 0x8F / 127);
                bool newest = i == count - 1;
                g.Rect(new NeoRect(x + 1, y + 0.5, Math.Max(2, (cw - 2) * gate / 100.0), Math.Max(2, rowH - 1)), newest ? AccentColor.Tint(0.35) : AccentColor.WithAlpha(alpha), NeoStroke.None, 2);
            }
        }
    }
}
