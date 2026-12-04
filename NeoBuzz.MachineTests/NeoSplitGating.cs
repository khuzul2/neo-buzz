using NeoBuzz.Dsp;
using NeoBuzz.Split;
using static NeoBuzz.MachineTests.SplitRig;

namespace NeoBuzz.MachineTests
{
    [TestFixture]
    public class NeoSplitGating
    {
        // Gate 1: no gating clicks. The pad alone through the gain curve that drums plus pad make, on both outputs, every Transient preset, three rates.
        [Test]
        public void TheGainMakesNoClicksInThePadAlone([Values(44100, 48000, 96000)] int rate, [Values(0, 1, 2)] int which)
        {
            var (c1, c2) = SplitGating.PadAloneClicks(SplitGating.TransientPresets[which], rate);
            TestContext.Out.WriteLine($"{SplitGating.TransientPresets[which]} at {rate}: pad alone, Out 1 {c1} clicks, Out 2 {c2} clicks");
            Assert.That(c1, Is.EqualTo(0), "Out 1");
            Assert.That(c2, Is.EqualTo(0), "Out 2");
        }

        // The same check with a detector that hears ten times fainter steps (floor 0.002 instead of 0.02): the gain is smooth, not just under the default threshold.
        [Test]
        public void TheGainMakesNoClicksInThePadAloneForAMoreSensitiveDetector([Values(0, 1, 2)] int which)
        {
            var (c1, c2) = SplitGating.PadAloneClicks(SplitGating.TransientPresets[which], Rate, floor: 0.002);
            TestContext.Out.WriteLine($"{SplitGating.TransientPresets[which]}: pad alone at floor 0.002, Out 1 {c1} clicks, Out 2 {c2} clicks");
            Assert.That(c1 + c2, Is.EqualTo(0));
        }

        // Gate 2: edge times, on a hit over a steady 220 Hz tone.
        static (double RiseMs, double FallMs, double Peak) Edges(double sens, double length, double smoothing, int rate = Rate)
        {
            var v = Values(p =>
            {
                Choose(p, SplitEngine.Mode.TransientBody);
                Set(p, P.Sensitivity, sens);
                Set(p, P.Length, length);
                Set(p, P.Smoothing, smoothing);
            });
            var e = Engine(v, rate);
            int n = rate;
            var x = new float[n];
            for (int i = 0; i < n; i++)
            {
                double t = (double)i / rate;
                double amp = t >= 0.30 && t < 0.34 ? 0.6 : 0.01;
                x[i] = (float)(amp * PortableMath.Sin(2 * Math.PI * 220 * i / rate));
            }
            var g = SplitGating.GainCurve(e, x, (float[])x.Clone());
            int pk = 0;
            for (int i = 0; i < n; i++) if (g[i] > g[pk]) pk = i;
            double peak = g[pk];
            int lo = pk, hi = pk;
            while (lo > 0 && g[lo - 1] > 0.1 * peak) lo--;
            while (hi > 0 && g[hi - 1] > 0.9 * peak) hi--;
            double rise = (hi - lo) * 1000.0 / rate;
            int a = pk, b = pk;
            while (a < n - 1 && g[a] > 0.9 * peak) a++;
            b = a;
            while (b < n - 1 && g[b] > 0.1 * peak) b++;
            Assert.That(b, Is.LessThan(n - 1), "the gain falls to 10 % inside the window");
            return (rise, (b - a) * 1000.0 / rate, peak);
        }

        [Test]
        public void TheEdgesTakeAtLeast1Point5MsUpAnd4MsDown([Values(0.0, 0.5, 1.0)] double sens, [Values(2.0, 10.0, 50.0, 100.0)] double length, [Values(0.0, 20.0, 100.0)] double smoothing)
        {
            var (rise, fall, peak) = Edges(sens, length, smoothing);
            TestContext.Out.WriteLine($"sensitivity {sens * 100:0} %, length {length} ms, smoothing {smoothing} ms: peak gain {peak:F2}, rise {rise:F2} ms, fall {fall:F2} ms");
            Assert.That(peak, Is.GreaterThan(0.5), "the hit makes a gain to measure");
            Assert.That(rise, Is.GreaterThanOrEqualTo(1.5), "10 to 90 % rise, ms");
            Assert.That(fall, Is.GreaterThanOrEqualTo(4.0), "90 to 10 % fall, ms");
        }

        [Test]
        public void TheEdgesTakeTheSameTimeAtEveryRate([Values(44100, 96000)] int rate)
        {
            var (rise, fall, _) = Edges(0.5, 20, 0, rate);
            TestContext.Out.WriteLine($"{rate}: rise {rise:F2} ms, fall {fall:F2} ms");
            Assert.That(rise, Is.GreaterThanOrEqualTo(1.5));
            Assert.That(fall, Is.GreaterThanOrEqualTo(4.0));
        }

        // Gate 3 (round 2; Punchy Hits replaced Sharp Hits in round 3, so only the two presets that stayed): the hit stays on Out 1: its first 5 ms, hit for hit, within 1 dB of what abcd17809 gave (the numbers below were measured on that commit).
        public static readonly Dictionary<string, double[]> Before = new Dictionary<string, double[]>
        {
            ["Transient — Long Body"] = new[] { 14.81, 6.19, 9.49, 6.08, 7.48, 4.30, 4.00, 9.50, 8.73, 15.05, 7.71, 0.62, 9.02 },
            ["Transient — Sharp Hits"] = new[] { 14.68, -4.74, 6.27, 3.89, 6.49, -1.33, 2.17, 3.56, 6.95, 12.61, 2.67, -7.38, 8.15 },
            ["Transient — Soft Attacks"] = new[] { 14.81, 9.39, 14.20, 10.03, 11.69, 8.08, 8.87, 13.66, 11.49, 16.41, 11.00, 8.63, 12.28 },
        };

        [Test]
        public void TheHitsStayOnOutOne([Values("Transient — Soft Attacks", "Transient — Long Body")] string preset)
        {
            var before = Before[preset];
            var after = SplitBaseline.HitEnergyDb(preset);
            Assert.That(after.Length, Is.EqualTo(before.Length));
            double worst = 99, sumBefore = 0, sumAfter = 0;
            for (int i = 0; i < after.Length; i++)
            {
                worst = Math.Min(worst, after[i] - before[i]);
                sumBefore += Math.Pow(10, before[i] / 10);
                sumAfter += Math.Pow(10, after[i] / 10);
            }
            TestContext.Out.WriteLine($"{preset}: {after.Length} hits, the first 5 ms on Out 1: worst hit {worst:+0.00;-0.00} dB against before, all hits together {10 * Math.Log10(sumAfter / sumBefore):+0.00;-0.00} dB");
            Assert.That(worst, Is.GreaterThanOrEqualTo(-1.0), "no hit loses more than 1 dB of its first 5 ms on Out 1");
        }

        // Gate 4: exact sum (TransientBody_And_MidSide_SumToTheInputWithin120Db, presets in Presets_AllOfThemSumToTheInput) and latency reported = measured.
        [Test]
        public void TheReportedLatencyIsTheMeasuredOne([Values(44100, 48000, 96000)] int rate)
        {
            var v = Values(p => Choose(p, SplitEngine.Mode.TransientBody));
            var e = Engine(v, rate);
            var x = new float[rate / 2];
            x[1000] = 0.5f;
            var (ol, or) = Run(e, x, (float[])x.Clone());
            var sum = Sum(ol);
            int at = 0;
            for (int i = 0; i < sum.Length; i++) if (Math.Abs(sum[i]) > Math.Abs(sum[at])) at = i;
            TestContext.Out.WriteLine($"{rate}: reported {e.Latency} samples ({e.Latency * 1000.0 / rate:F2} ms), measured {at - 1000}");
            Assert.That(Math.Abs(at - 1000 - e.Latency), Is.LessThanOrEqualTo(1));
            Assert.That(e.Latency, Is.EqualTo((int)Math.Round(0.003 * rate)), "3 ms");
        }

        // Gate 5: Bands and Mid / Side untouched: their five presets render bit for bit what abcd17809 rendered (a hash of all eight output channels).
        public static readonly Dictionary<string, string> Hashes = new Dictionary<string, string>
        {
            ["Bands — Four-Way Master"] = "CC54B1D31CFAFEB2",
            ["Bands — Sub Under 60 Hz"] = "A70CF7B379AFCE02",
            ["Bands — Three-Way Mix"] = "9B7C440C69099B98",
            ["Bands — Two-Way Bass and Top"] = "8079EAEA7001F5A3",
            ["Mid / Side — Mid and Side"] = "80B43B6B1A0F5AAE",
        };

        [Test]
        public void BandsAndMidSideRenderBitForBitAsBefore([ValueSource(typeof(SplitBaseline), nameof(SplitBaseline.OtherPresets))] string preset)
        {
            Assert.That(SplitBaseline.Hash(preset), Is.EqualTo(Hashes[preset]));
        }

        // Gate 6: nothing in the new state is subnormal after a hit and a long silence, and the block size does not change the sound.
        [Test]
        public void TheGainStateDiesOutWithoutDenormals([Values(0.0, 100.0)] double smoothing)
        {
            var v = Values(p => { Choose(p, SplitEngine.Mode.TransientBody); Set(p, P.Smoothing, smoothing); });
            var e = Engine(v);
            var hit = Measure.PinkNoise(Rate / 10, 0.5);
            var x = hit.Concat(new float[Rate * 8]).ToArray();
            bool state = false;
            var (l, r) = Run(e, x, x, Block, b => state |= e.HoldsSubnormals());
            Assert.That(state, Is.False);
            for (int o = 0; o < 2; o++)
                Assert.That(l[o].Concat(r[o]).Any(float.IsSubnormal), Is.False);
        }

        [Test]
        public void TheGainDoesNotDependOnTheBlockSize([Values(1, 37, 256)] int block)
        {
            var (l, r) = DrumsAndPad(Rate * 2);
            var a = SplitGating.GainCurve(Engine(Values(p => Choose(p, SplitEngine.Mode.TransientBody))), l, r);
            var e = Engine(Values(p => Choose(p, SplitEngine.Mode.TransientBody)));
            var g = new float[l.Length];
            var bl = new float[block];
            var br = new float[block];
            for (int pos = 0; pos < l.Length; pos += block)
            {
                int n = Math.Min(block, l.Length - pos);
                Array.Copy(l, pos, bl, 0, n);
                Array.Copy(r, pos, br, 0, n);
                e.Process(bl, br, n);
                Array.Copy(e.SplitGain, 0, g, pos, n);
            }
            Assert.That(g, Is.EqualTo(a));
        }

        // SPL1c: Out 1 of Punchy Hits keeps the punch: each kick's energy below 150 Hz over its first 40 ms, each snare's from 150 Hz to 1 kHz over its first 30 ms, within 6 dB of the input's.
        [Test]
        public void PunchyHitsKeepThePunchOnOutOne()
        {
            var (kicks, snares) = SplitPunch.Ratios(SplitBaseline.Preset(SplitPunch.Preset));
            TestContext.Out.WriteLine($"Punchy Hits: {kicks.Length} kicks below 150 Hz over 40 ms, worst {kicks.Min():F2} dB; {snares.Length} snares 150 Hz to 1 kHz over 30 ms, worst {snares.Min():F2} dB");
            Assert.That(kicks.Length, Is.GreaterThanOrEqualTo(6));
            Assert.That(snares.Length, Is.GreaterThanOrEqualTo(5));
            Assert.That(kicks.Min(), Is.GreaterThanOrEqualTo(-6.0), "kicks");
            Assert.That(snares.Min(), Is.GreaterThanOrEqualTo(-6.0), "snares");
            var lb = SplitPunch.Ratios(SplitBaseline.Preset("Transient — Long Body"));
            TestContext.Out.WriteLine($"for comparison, Long Body: kicks worst {lb.Kicks.Min():F2} dB, snares worst {lb.Snares.Min():F2} dB");
        }

        [Test]
        public void PunchyHitsHoldsMoreOfThePunchThanLongBody()
        {
            var punchy = SplitPunch.Ratios(SplitBaseline.Preset(SplitPunch.Preset));
            var longBody = SplitPunch.Ratios(SplitBaseline.Preset("Transient — Long Body"));
            TestContext.Out.WriteLine($"worst kick: Punchy Hits {punchy.Kicks.Min():F1} dB, Long Body {longBody.Kicks.Min():F1} dB; worst snare: {punchy.Snares.Min():F1} against {longBody.Snares.Min():F1} dB");
            Assert.That(punchy.Kicks.Min(), Is.GreaterThan(longBody.Kicks.Min() + 3));
            Assert.That(punchy.Snares.Min(), Is.GreaterThan(longBody.Snares.Min() + 3));
        }
    }
}
