using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NeoBuzz.Dsp;
using NeoBuzz.Fm6;
using NUnit.Framework;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// Listening pack of Neo FM6's drawn envelopes (issue #360, AGENTS.md §5): factory presets as they are and with drawn envelopes, 48 kHz WAVs in
    /// listening-packs/360/ (git-ignored), the click detector on every file, and a README.
    ///
    ///   dotnet test NeoBuzz.MachineTests --filter FullyQualifiedName~Fm6DrawnPack
    /// </summary>
    [TestFixture]
    [Explicit("Generates a local listening pack in listening-packs/360/ (never committed).")]
    public class Fm6DrawnPack
    {
        const int Pitch = FmEngine.PitchEnvelope;

        static ParamValues Preset(string name) => Fm6WavesPack.Presets().Single(p => p.Name == name).Values;

        static bool Carrier(ParamValues v, int op) => Algorithms.Get(v[P.Algorithm] + 1).IsCarrier(op);

        static string Shape(string name) => DrawnShapes.Operator.Concat(DrawnShapes.Pitch).Single(s => s.Name == name).Text;

        /// <summary>A preset's classic envelope as a drawn one (what the editor's NeoFm6Machine.ClassicDrawn gives).</summary>
        static string Same(ParamValues v, int i)
        {
            int[] Four(int at) => new[] { v[at], v[at + 1], v[at + 2], v[at + 3] };
            if (i == Pitch) return EnvelopeConversion.FromClassicPitch(Four(P.PegR1), Four(P.PegL1)).ToString();
            int At(int p) => v[FmEngine.OpParam(i, p - P.O1On)];
            int level = SixOp.OutLevel(At(P.O1Level), 60, 100, At(P.O1Break), At(P.O1LDepth), At(P.O1RDepth), At(P.O1LCurve), At(P.O1RCurve), At(P.O1VelSens));
            return EnvelopeConversion.FromClassic(Four(FmEngine.OpParam(i, P.O1R1 - P.O1On)), Four(FmEngine.OpParam(i, P.O1L1 - P.O1On)), level, SixOp.ScaleRate(60, At(P.O1RateSc))).ToString();
        }

        /// <summary>A preset with some envelopes drawn; <paramref name="live"/>: what happens to the engine at a time (seconds) while it plays.</summary>
        static (float[] L, float[] R) Play(string preset, Func<ParamValues, int, string> draw, (double, double, int, float)[] line, double beats, Action<FmEngine, ParamValues, double> live = null)
        {
            var v = Preset(preset);
            var e = new FmEngine(v);
            for (int i = 0; draw != null && i < FmEngine.Envelopes; i++)
            {
                if (draw(v, i) is not { } text) continue;
                Assert.That(DrawnEnvelope.TryParse(text, i == Pitch, out var shape, out string error), Is.True, error);
                e.SetDrawn(i, shape);
                v.Set(FmEngine.EnvelopeParam(i), 1);
            }
            return Fm6WavesPack.Play(e, line, beats, live == null ? null : at => live(e, v, at));
        }

        [Test]
        public void Render()
        {
            string dir = Path.Combine(NeoChipPack.RepoRoot(), "listening-packs", "360");
            Directory.CreateDirectory(dir);
            var readme = new StringBuilder("# Neo FM6: drawn envelopes\n\n48 kHz, 110 BPM. Each number is one factory preset: `a` as it is, `b` with drawn envelopes, the same notes.\n\n| File | What is drawn | Peak | RMS | Clicks | Marked, but the wave's own edges |\n|---|---|---|---|---|---|\n");
            int clicks = 0;
            void Save(string file, string what, (float[] L, float[] R) x)
            {
                var (l, r) = x;
                double peak = l.Concat(r).Max(s => Math.Abs(s)), rms = Math.Sqrt(l.Concat(r).Average(s => (double)s * s));
                var (count, times) = NeoChipPack.DetectClicks(l, r);
                int own = times.Count(at => Fm6WavesPack.IsTheWavesOwnEdge(l, at) || Fm6WavesPack.IsTheWavesOwnEdge(r, at));
                clicks += count - own;
                string row = $"| {file} | {what} | {Measure.Db(peak):F1} dBFS | {Measure.Db(rms):F1} dBFS | {count - own} | {own} |";
                readme.Append(row + "\n");
                Measure.Report("PACK " + row + (count > own ? " at " + string.Join(" ", times.Select(t => t.ToString("F3"))) : ""));
                Assert.That(peak, Is.LessThan(1), file + " clips");
                File.WriteAllBytes(Path.Combine(dir, file + ".wav"), NeoChipPack.WavBytes(l, r));
            }
            int k = 0;
            void Pair(string preset, string title, string what, (double, double, int, float)[] line, Func<ParamValues, int, string> draw, Action<FmEngine, ParamValues, double> live = null)
            {
                k++;
                string name = preset.Replace("—", "-");
                Save($"{k:00}a {name}", "nothing (the preset)", Play(preset, null, line, 10));
                Save($"{k:00}b {name}, {title}", what, Play(preset, draw, line, 10, live));
            }
            // 110 BPM: a sixteenth is 0.13636 s.
            const string Sixteenths = "0,-96 0.004,0 0.1,-4 0.115,-40 0.13236,-40 0.13636,0 0.4,-96 hold:5 loop:1";
            const string Wobble = "0,-30 0.13636,0,0.3 0.27273,-30,-0.3 0.40909,-8,0.3 0.54545,-30 0.8,-96 hold:4 loop:0";

            Pair("Keys — Tine Piano", "the same drawn", "every envelope, turned into a drawn one and not changed: it should sound like 01a", Fm6WavesPack.Runs, Same);
            Pair("Pad — FM Strings", "sixteenths", "the carriers: a looping gate in sixteenths", Fm6WavesPack.Chords, (v, i) => i < 6 && Carrier(v, i) ? Sixteenths : null);
            Pair("Bass — Solid", "wobble", "the modulators: a loop over a half note opens and closes the tone", Fm6WavesPack.Bass, (v, i) => i < 6 && !Carrier(v, i) ? Wobble : null);
            Pair("Keys — FM Electric Stab", "echoes", "all operators: the Echoes shape", Fm6WavesPack.Runs, (v, i) => i < 6 ? Shape("Echoes") : null);
            Pair("Bell — Glass Bell", "swell", "the carriers: the Swell shape, half as long (Time 50%)", Fm6WavesPack.Chords, (v, i) => { if (i >= 6 || !Carrier(v, i)) return null; v.Set(FmEngine.EnvelopeParam(i) + 1, Params.Table[P.O1Time].Raw(50)); return Shape("Swell"); });
            Pair("Organ — Drawbars", "pluck", "the carriers: the Pluck shape", Fm6WavesPack.Runs, (v, i) => i < 6 && Carrier(v, i) ? Shape("Pluck") : null);
            Pair("Lead — Saw Lead", "vibrato", "the pitch: the Vibrato shape, which comes in late", Fm6WavesPack.Melody, (v, i) => i == Pitch ? Shape("Vibrato (Loop)") : null);
            Pair("Brass — Bright Section", "rise in", "the pitch: the Rise In shape", Fm6WavesPack.Melody, (v, i) => i == Pitch ? Shape("Rise In") : null);
            Pair("Keys — Pulse Harpsichord", "steps", "the pitch: the Steps shape, an arpeggio", Fm6WavesPack.Bass, (v, i) => i == Pitch ? Shape("Steps (Loop)") : null);
            Pair("Bass — Rubber Square", "drop in", "the pitch: the Drop In shape", Fm6WavesPack.Bass, (v, i) => i == Pitch ? Shape("Drop In") : null);
            int step = -1;
            Pair("Pad — Saw Orchestra", "edited while it plays", "the carriers: the envelope is redrawn four times a second under held chords, as when points are dragged; no clicks", Fm6WavesPack.Chords, (v, i) => i < 6 && Carrier(v, i) ? Shape("Pad") : null, (e, v, at) =>
            {
                int now = (int)(at * 4);
                if (now == step) return;
                step = now;
                string[] shapes = { "0,-96 0.03,0 1,-6 3,-96 hold:2", "0,-96 0.03,-12 1,-20 3,-96 hold:2", "0,-96 0.2,-3 0.5,-24 0.7,0 2,-96 hold:3 loop:1", "0,-96 0.01,-6 1.5,-2 2,-96 hold:2" };
                for (int i = 0; i < 6; i++) if (Carrier(v, i)) e.SetDrawn(i, DrawnEnvelope.Parse(shapes[now % 4], false));
            });
            File.WriteAllText(Path.Combine(dir, "README.md"), readme.ToString());
            Assert.That(clicks, Is.EqualTo(0));
        }
    }
}
