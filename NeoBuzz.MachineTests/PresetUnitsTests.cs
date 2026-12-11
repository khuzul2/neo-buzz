using NeoBuzz.Dsp;

namespace NeoBuzz.MachineTests
{
    /// <summary>One factory-preset value that was typed in the wrong unit (CR36, issue 341): milliseconds typed into a parameter whose range is in seconds.</summary>
    /// <param name="TypedMs">What Presets.txt held before: the number as typed (milliseconds).</param>
    /// <param name="Old">What sounded until now, in the parameter's unit: the typed number clamped to the range end by the old generator (or itself when it was in range).</param>
    /// <param name="New">What the preset meant, in the parameter's unit (seconds, except where the row says otherwise).</param>
    /// <param name="MeansTheEnd">The preset's value is the range end on purpose: the parameter cannot go further.</param>
    internal sealed record UnitFix(string Machine, string Preset, string Param, double TypedMs, double Old, double New, bool MeansTheEnd = false);

    /// <summary>The values CR36 corrected, and the helpers the gate tests and the listening pack share.</summary>
    internal static class PresetUnitsRig
    {
        public const int Rate = Measure.Rate;
        public const string Gate = "Neo Gate", DeEsser = "Neo De-esser", Spectral = "Neo Spectral", Dye = "Dye Essence";

        static UnitFix F(string m, string p, string a, double typed, double old, double now, bool end = false) => new(m, p, a, typed, old, now, end);

        public static readonly UnitFix[] Fixes =
        {
            // Neo Gate: Attack, Hold and Release are in seconds (0.1 ms to 0.5 s; 1 ms to 2 s; 1 ms to 2 s).
            F(Gate, "Drums — Snare, Tight", "Attack", 0.2, 0.2, 0.0002), F(Gate, "Drums — Snare, Tight", "Hold", 60, 2, 0.06), F(Gate, "Drums — Snare, Tight", "Release", 120, 2, 0.12),
            F(Gate, "Drums — Kick, Clean the Spill", "Attack", 0.3, 0.3, 0.0003), F(Gate, "Drums — Kick, Clean the Spill", "Hold", 80, 2, 0.08), F(Gate, "Drums — Kick, Clean the Spill", "Release", 150, 2, 0.15),
            F(Gate, "Drums — Toms, Gentle Expander", "Attack", 1, 0.5, 0.001), F(Gate, "Drums — Toms, Gentle Expander", "Hold", 120, 2, 0.12), F(Gate, "Drums — Toms, Gentle Expander", "Release", 250, 2, 0.25),
            F(Gate, "Vocals — Soft Gate Between Phrases", "Attack", 5, 0.5, 0.005), F(Gate, "Vocals — Soft Gate Between Phrases", "Hold", 200, 2, 0.2), F(Gate, "Vocals — Soft Gate Between Phrases", "Release", 400, 2, 0.4),
            F(Gate, "Bass — Tighten the Tail", "Attack", 2, 0.5, 0.002), F(Gate, "Bass — Tighten the Tail", "Hold", 40, 2, 0.04), F(Gate, "Bass — Tighten the Tail", "Release", 80, 2, 0.08),
            F(Gate, "Noise — Hiss Between Takes", "Attack", 5, 0.5, 0.005), F(Gate, "Noise — Hiss Between Takes", "Hold", 100, 2, 0.1), F(Gate, "Noise — Hiss Between Takes", "Release", 300, 2, 0.3),
            // Neo De-esser: Attack 0.1 ms to 20 ms, Release 10 ms to 0.5 s (in seconds).
            F(DeEsser, "Mastering — Tame a Bright Master", "Attack", 2, 0.02, 0.002), F(DeEsser, "Mastering — Tame a Bright Master", "Release", 120, 0.5, 0.12),
            F(DeEsser, "Drums — Harsh Hats and Cymbals", "Attack", 0.5, 0.02, 0.0005), F(DeEsser, "Drums — Harsh Hats and Cymbals", "Release", 60, 0.5, 0.06),
            // Neo Spectral: Attack 2 ms to 0.2 s, Release 20 ms to 2 s (in seconds); High limit 2 to 20 kHz.
            F(Spectral, "Vocal — Tame Harshness (2 - 8 kHz)", "Attack", 10, 0.2, 0.01), F(Spectral, "Vocal — Tame Harshness (2 - 8 kHz)", "Release", 120, 2, 0.12),
            F(Spectral, "Guitar — Tame Boxiness", "Release", 250, 2, 0.25),
            // Typed 900 Hz: the High limit starts at 2 kHz, so the lowest it can be is the preset's meaning (a decision for the owner: see the report).
            F(Spectral, "Guitar — Tame Boxiness", "High limit", 900, 2000, 2000, end: true),
            F(Spectral, "Drums — Ringing Toms and Snare", "Attack", 5, 0.2, 0.005), F(Spectral, "Drums — Ringing Toms and Snare", "Release", 80, 2, 0.08),
            F(Spectral, "Mix Bus — Subtle Smoothing", "Release", 300, 2, 0.3),
            F(Spectral, "Master — Gentle Balance", "Attack", 50, 0.2, 0.05), F(Spectral, "Master — Gentle Balance", "Release", 400, 2, 0.4),
            F(Spectral, "Master — Brighter Balance", "Attack", 50, 0.2, 0.05), F(Spectral, "Master — Brighter Balance", "Release", 400, 2, 0.4),
            F(Spectral, "Master — Warmer Balance", "Attack", 50, 0.2, 0.05), F(Spectral, "Master — Warmer Balance", "Release", 400, 2, 0.4),
            F(Spectral, "Mix Bus — Stabilize the Tone", "Attack", 30, 0.2, 0.03), F(Spectral, "Mix Bus — Stabilize the Tone", "Release", 300, 2, 0.3),
            // Dye Essence: A grain size is 5 ms to 0.5 s (in seconds).
            F(Dye, "Texture — Bell Shimmer Bed", "A grain size", 140, 0.5, 0.14),
        };

        public static ParamDef[] Table(string machine) => PresetTests.Machines[machine].Table;

        public static int Index(string machine, string param)
        {
            int i = Array.FindIndex(Table(machine), d => d.Name == param);
            Assert.That(i, Is.GreaterThanOrEqualTo(0), $"{machine}: parameter {param}");
            return i;
        }

        /// <summary>The preset as it ships now (read from the generated .prs.xml).</summary>
        public static ParamValues Shipped(string machine, string preset)
        {
            var found = PresetTests.AllPresets().FirstOrDefault(p => p.Machine == machine && p.Preset == preset);
            Assert.That(found.Preset, Is.EqualTo(preset), $"{machine} has the preset {preset}");
            var v = new ParamValues(Table(machine));
            foreach (var kv in found.Values) if (kv.Key >= 0) v.Set(kv.Key, kv.Value);
            return v;
        }

        /// <summary>The preset as it sounded before CR36: every corrected value back at what the old generator made of it.</summary>
        public static ParamValues Before(string machine, string preset)
        {
            var v = Shipped(machine, preset);
            foreach (var f in Fixes.Where(f => f.Machine == machine && f.Preset == preset))
            {
                int i = Index(machine, f.Param);
                v.Set(i, Table(machine)[i].Raw(f.Old));
            }
            return v;
        }

        public static IEnumerable<string> Presets(string machine) => Fixes.Where(f => f.Machine == machine).Select(f => f.Preset).Distinct();

        // ---- sources ------------------------------------------------------------------------------------

        /// <summary>Samples per beat at <paramref name="bpm"/>.</summary>
        public static int Beat(double bpm) => (int)Math.Round(60.0 * Rate / bpm);

        static bool In(int at, int pos) => at >= pos && at < pos + 256;

        static ParamValues DrumKit()
        {
            var v = new ParamValues(NeoBuzz.Drums.Params.Table);
            var found = PresetTests.AllPresets().First(p => p.Machine == "Neo Drums" && p.Preset == "Classic — Punchy Kit");
            foreach (var kv in found.Values) if (kv.Key >= 0) v.Set(kv.Key, kv.Value);
            return v;
        }

        /// <summary>Neo Drums, "Classic — Punchy Kit": kick on beats 1 and 3, snare on 2 and 4 (and a closed hat on the off-beats when <paramref name="hats"/>), for <paramref name="bars"/> bars at <paramref name="bpm"/>, with a tail of one more beat.</summary>
        public static (float[] L, float[] R) DrumLoop(int bars, double bpm, bool hats, out List<int> hits)
        {
            int beat = Beat(bpm), length = beat * (bars * 4 + 1);
            var e = new NeoBuzz.Drums.DrumsEngine(DrumKit());
            e.SetSampleRate(Rate);
            var onsets = new List<int>();
            for (int b = 0; b < bars * 4; b++) onsets.Add(b * beat);
            hits = onsets;
            var ol = new float[length]; var or = new float[length];
            var l = new float[256]; var r = new float[256];
            for (int pos = 0; pos < length; pos += 256)
            {
                for (int b = 0; b < bars * 4; b++)
                {
                    if (In(b * beat, pos)) e.NoteOn(b % 2 == 0 ? 0 : 1, b % 2 == 0 ? 36 : 38, 0.95f);
                    if (hats && In(b * beat + beat / 2, pos)) e.NoteOn(2, 42, 0.5f);
                }
                int n = Math.Min(256, length - pos);
                Array.Clear(l, 0, 256); Array.Clear(r, 0, 256);
                e.Process(l, r, n);
                Array.Copy(l, 0, ol, pos, n); Array.Copy(r, 0, or, pos, n);
            }
            return (ol, or);
        }

        /// <summary>The input's level in dB over 5 ms windows (RMS of both channels).</summary>
        public static double[] Envelope(float[] l, float[] r, int window = 240)
        {
            var env = new double[l.Length / window];
            for (int w = 0; w < env.Length; w++)
            {
                double e = 0;
                for (int i = w * window; i < (w + 1) * window; i++) e += 0.5 * ((double)l[i] * l[i] + (double)r[i] * r[i]);
                env[w] = 10 * Math.Log10(e / window + 1e-20);
            }
            return env;
        }

        /// <summary>Neo Gate's gain (dB) every 64 samples, rendering the preset's values over a source.</summary>
        public static double[] GateGain(ParamValues v, float[] l, float[] r, out float[] outL)
        {
            var e = new NeoBuzz.Gate.GateEngine(v);
            e.SetSampleRate(Rate);
            const int Step = 64;
            var gain = new double[l.Length / Step];
            var bl = new float[Step]; var br = new float[Step];
            outL = new float[l.Length];
            for (int k = 0; k < gain.Length; k++)
            {
                Array.Copy(l, k * Step, bl, 0, Step); Array.Copy(r, k * Step, br, 0, Step);
                e.Process(bl, br, null, null, Step);
                gain[k] = e.GainDb;
                Array.Copy(bl, 0, outL, k * Step, Step);
            }
            return gain;
        }
    }

    /// <summary>
    /// CR36 (issue 341): factory preset values that were typed in milliseconds into parameters in seconds (the generator used to clamp them to the range end, so every Neo Gate
    /// preset held and released for 2 s). Each is now what the preset meant; the gates check the values, the range ends and that Neo Gate closes between hits.
    /// </summary>
    [TestFixture]
    public class PresetUnitsTests
    {
        [Test]
        public void EveryCorrectedValueIsWhatThePresetMeant()
        {
            foreach (var f in PresetUnitsRig.Fixes)
            {
                var table = PresetUnitsRig.Table(f.Machine);
                int i = PresetUnitsRig.Index(f.Machine, f.Param);
                var v = PresetUnitsRig.Shipped(f.Machine, f.Preset);
                double now = table[i].Value(v[i]);
                // the parameter's own steps: 1000 raw steps over the range, so a log range of 5000:1 moves 0.85 % a step
                Assert.That(now, Is.EqualTo(f.New).Within(0.01 * f.New), $"{f.Machine} / {f.Preset} / {f.Param} = {now}");
            }
            TestContext.Out.WriteLine($"{PresetUnitsRig.Fixes.Length} corrected values read back as what they meant");
        }

        [Test]
        public void TheOldMillisecondNumbersWereReadAsSecondsAndNowAreNot()
        {
            // The typed number, read in the parameter's unit, was never what the preset meant: the new value is the typed milliseconds in seconds (a High limit in Hz is the exception).
            foreach (var f in PresetUnitsRig.Fixes.Where(f => !f.MeansTheEnd))
                Assert.That(f.New, Is.EqualTo(f.TypedMs / 1000.0).Within(1e-12), $"{f.Preset} / {f.Param}");
        }

        [Test]
        public void NoCorrectedValueSitsAtItsRangeEndUnlessThePresetMeansIt()
        {
            int atEnd = 0;
            foreach (var f in PresetUnitsRig.Fixes)
            {
                var table = PresetUnitsRig.Table(f.Machine);
                int i = PresetUnitsRig.Index(f.Machine, f.Param);
                var v = PresetUnitsRig.Shipped(f.Machine, f.Preset);
                bool end = v[i] <= table[i].Min || v[i] >= table[i].Max;
                Assert.That(v[i], Is.InRange(table[i].Min, table[i].Max), $"{f.Preset} / {f.Param} inside its range");
                if (f.MeansTheEnd) { Assert.That(end, Is.True, $"{f.Preset} / {f.Param} is the range end it says it means"); atEnd++; }
                else Assert.That(end, Is.False, $"{f.Preset} / {f.Param} = raw {v[i]} of {table[i].Min}..{table[i].Max} sits at a range end");
            }
            Assert.That(atEnd, Is.EqualTo(1), "only Neo Spectral's Guitar High limit means its end: 2 kHz is the lowest the limit goes");
        }

        [Test]
        public void NoTimeInThreeNeoMachinesPresetsStillSitsAtTheTopOfItsRange()
        {
            // The clamp's signature: a Time parameter (attack, hold, release) at the maximum. None of the three machines' presets has one now.
            foreach (string machine in new[] { PresetUnitsRig.Gate, PresetUnitsRig.DeEsser, PresetUnitsRig.Spectral })
            {
                var table = PresetUnitsRig.Table(machine);
                foreach (var p in PresetTests.AllPresets().Where(p => p.Machine == machine))
                    foreach (var kv in p.Values.Where(kv => kv.Key >= 0 && table[kv.Key].Kind == MapKind.Time))
                        Assert.That(kv.Value, Is.LessThan(table[kv.Key].Max), $"{machine} / {p.Preset} / {table[kv.Key].Name}");
            }
        }

        [Test]
        public void TheOldValuesWereTheRangeEndOrTheTypedNumberInTheWrongUnit()
        {
            // What CR30 recorded as the old sound: each is the range end of its parameter (a clamp), or an in-range number (a Neo Gate attack of 0.2 or 0.3) that was milliseconds.
            foreach (var f in PresetUnitsRig.Fixes)
            {
                var table = PresetUnitsRig.Table(f.Machine);
                int i = PresetUnitsRig.Index(f.Machine, f.Param);
                double oldValue = table[i].Value(table[i].Raw(f.Old));
                bool clamped = f.TypedMs > table[i].Value(table[i].Max) || f.TypedMs < table[i].Value(table[i].Min);
                if (clamped) Assert.That(oldValue, Is.EqualTo(f.TypedMs > table[i].Value(table[i].Max) ? table[i].Value(table[i].Max) : table[i].Value(table[i].Min)).Within(1e-9), $"{f.Preset} / {f.Param}");
                else Assert.That(f.Old, Is.EqualTo(f.TypedMs).Within(1e-12), $"{f.Preset} / {f.Param}: typed {f.TypedMs}, in range, read as {f.Old}");
            }
        }

        // ---- Neo Gate closes between hits ------------------------------------------------------------------

        /// <summary>
        /// A kick-and-snare loop (40 BPM, 8 bars): after a hit's tail falls under the gate's close threshold, the gate's gain must be down by 20 dB (or to the preset's own Range, where that is
        /// shallower than 20 dB) no later than the preset's Hold plus Release plus 100 ms later. Returns the gaps that qualified, how many met it, and the slowest time to get there.
        /// </summary>
        static (int Gaps, int Met, double SlowestMs) GateCloses(ParamValues v, float[] l, float[] r, ParamValues deadlineFrom = null)
        {
            var table = PresetUnitsRig.Table(PresetUnitsRig.Gate);
            double Real(string id) { int i = PresetUnitsRig.Index(PresetUnitsRig.Gate, id); return table[i].Value(v[i]); }
            double threshold = Real("Threshold"), close = threshold - Real("Hysteresis"), range = Real("Range");
            var d = deadlineFrom ?? v;
            double hold = table[PresetUnitsRig.Index(PresetUnitsRig.Gate, "Hold")].Value(d[PresetUnitsRig.Index(PresetUnitsRig.Gate, "Hold")]);
            double release = table[PresetUnitsRig.Index(PresetUnitsRig.Gate, "Release")].Value(d[PresetUnitsRig.Index(PresetUnitsRig.Gate, "Release")]);
            double target = Math.Min(20.0, -range - 1.0);   // dB of gain reduction that counts as closed
            var env = PresetUnitsRig.Envelope(l, r);
            var gain = PresetUnitsRig.GateGain(v, l, r, out _);
            const double WindowS = 240.0 / PresetUnitsRig.Rate, StepS = 64.0 / PresetUnitsRig.Rate;
            int deadlineWindows = (int)Math.Ceiling((hold + release + 0.1) / WindowS);
            int gaps = 0, met = 0;
            double slowest = 0;
            bool armed = false;
            for (int w = 0; w < env.Length - deadlineWindows; w++)
            {
                if (env[w] >= threshold) { armed = true; continue; }
                if (!armed || env[w] >= close) continue;
                // the tail is over at w; the gap qualifies when nothing opens the gate again before the deadline
                bool quiet = true;
                for (int k = w; k <= w + deadlineWindows && quiet; k++) quiet = env[k] < threshold;
                armed = false;
                if (!quiet) continue;
                gaps++;
                int from = (int)(w * WindowS / StepS), to = Math.Min(gain.Length - 1, (int)((w + deadlineWindows) * WindowS / StepS));
                int reached = -1;
                for (int k = from; k <= to; k++) if (gain[k] <= -target) { reached = k; break; }
                if (reached >= 0) { met++; slowest = Math.Max(slowest, (reached - from) * StepS * 1000); }
            }
            return (gaps, met, slowest);
        }

        [TestCase("Drums — Snare, Tight")]
        [TestCase("Drums — Kick, Clean the Spill")]
        [TestCase("Drums — Toms, Gentle Expander")]
        [TestCase("Vocals — Soft Gate Between Phrases")]
        [TestCase("Bass — Tighten the Tail")]
        [TestCase("Noise — Hiss Between Takes")]
        public void NeoGateClosesBetweenHitsOnADrumLoop(string preset)
        {
            var (l, r) = PresetUnitsRig.DrumLoop(8, 40, false, out _);
            var (gaps, met, slowest) = GateCloses(PresetUnitsRig.Shipped(PresetUnitsRig.Gate, preset), l, r);
            var shipped = PresetUnitsRig.Shipped(PresetUnitsRig.Gate, preset);
            var (oldGaps, oldMet, _) = GateCloses(PresetUnitsRig.Before(PresetUnitsRig.Gate, preset), l, r, shipped);   // the same gaps and deadline, the old values
            TestContext.Out.WriteLine($"{preset}: {met} of {gaps} gaps closed (slowest {slowest:0} ms after the tail); before: {oldMet} of {oldGaps}");
            Assert.That(gaps, Is.GreaterThanOrEqualTo(8), "enough gaps between hits to judge");
            Assert.That(met, Is.EqualTo(gaps), "the gate is closed (20 dB down, or at the preset's own Range) in every gap");
            Assert.That(oldGaps, Is.EqualTo(gaps), "the same gaps");
            Assert.That(oldMet, Is.LessThan(gaps), "with the old 2 s hold and release (and the old attack) it did not close in every gap: the test sees the bug");
            if (preset != "Noise — Hiss Between Takes") Assert.That(oldMet, Is.EqualTo(0), "…and in the other presets it closed in none");   // the Noise preset's old 0.5 s attack let half the hits through at a low gain
        }

        [Test]
        public void EveryChangedNeoGatePresetIsCoveredByTheClosingTest()
        {
            var cases = typeof(PresetUnitsTests).GetMethod(nameof(NeoGateClosesBetweenHitsOnADrumLoop))!
                .GetCustomAttributes(typeof(TestCaseAttribute), false).Cast<TestCaseAttribute>().Select(a => (string)a.Arguments[0]!).ToHashSet();
            Assert.That(cases, Is.EquivalentTo(PresetUnitsRig.Presets(PresetUnitsRig.Gate)));
        }
    }
}
