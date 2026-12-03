using Buzz.MachineInterface;
using NeoBuzz.Plug;
using NeoBuzz.Dsp;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// Neo Plug FX's host-side Mix (UX52, docs/specs/machines.md "Mix and Amount"): the dry input against the hosted plug-in's output, the dry
    /// delayed by the latency the plug-in reports. No plug-in library runs here (the native host is not on the Linux runner): the stage is the
    /// machine's own PlugMixStage, driven as PlugCore drives it (Keep before the plug-in, Apply after) with a fake plug-in that delays its
    /// input by a latency it reports and scales it by a gain.
    /// </summary>
    [TestFixture]
    public class PlugMixTests
    {
        const int Rate = 48000;

        /// <summary>A plug-in that reports <see cref="Latency"/> and returns its input delayed by that many samples, times <see cref="Gain"/>.</summary>
        sealed class FakePlug
        {
            public int Latency;
            public float Gain = 1f;
            readonly Sample[] ring = new Sample[1 << 14];
            int pos;

            public void Process(Sample[] input, Sample[] output, int n)
            {
                for (int i = 0; i < n; i++)
                {
                    pos = (pos + 1) & (ring.Length - 1);
                    ring[pos] = input[i];
                    var d = ring[(pos - Latency) & (ring.Length - 1)];
                    output[i] = new Sample { L = d.L * Gain, R = d.R * Gain };
                }
            }
        }

        /// <summary>The effect as PlugCore runs it: keep the dry, run the plug-in, mix.</summary>
        sealed class Host
        {
            public readonly FakePlug Plug = new FakePlug();
            public readonly PlugMixStage Stage = new PlugMixStage();
            public int MixRaw = 1000;
            readonly Sample[] input;
            readonly Sample[] output;
            public Host(int block) { input = new Sample[block]; output = new Sample[block]; }

            public Sample[] Block(Sample[] source, int at, int n, bool withStage = true)
            {
                Array.Copy(source, at, input, 0, n);
                if (withStage) Stage.Keep(input, n);
                Plug.Process(input, output, n);
                if (withStage) Stage.Apply(output, n, Plug.Latency, MixRaw, Rate);
                return output;
            }
        }

        static Sample[] Tone(int n, double hz = 1000, double amp = 9000)
        {
            var r = new Sample[n];
            for (int i = 0; i < n; i++)
            {
                float v = (float)(amp * Math.Sin(2 * Math.PI * hz * i / Rate));
                r[i] = new Sample { L = v, R = -v * 0.5f };
            }
            return r;
        }

        /// <summary>Drums-like material: noise bursts with a decay, so every sample is distinct and the null tests are not fooled by a periodic signal.</summary>
        static Sample[] Bursts(int n)
        {
            var rng = new Random(52);
            var r = new Sample[n];
            for (int i = 0; i < n; i++)
            {
                double env = Math.Exp(-(i % 12000) / 1500.0);
                r[i] = new Sample { L = (float)((rng.NextDouble() * 2 - 1) * 12000 * env), R = (float)((rng.NextDouble() * 2 - 1) * 12000 * env) };
            }
            return r;
        }

        static Sample[] Render(Sample[] source, int block, Action<Host, int> before, int latency, float gain, bool withStage = true)
        {
            var host = new Host(block) { };
            host.Plug.Latency = latency;
            host.Plug.Gain = gain;
            var all = new Sample[source.Length];
            int b = 0;
            for (int at = 0; at + block <= source.Length; at += block, b++)
            {
                before?.Invoke(host, b);
                Array.Copy(host.Block(source, at, block, withStage), 0, all, at, block);
            }
            return all;
        }

        static int[] Latencies => new[] { 0, 64, 2047, 4096 };
        static int[] Blocks => new[] { 64, 117, 256 };

        [Test]
        public void MixAt100PercentIsBitExactTheOutputOfThePlugIn([ValueSource(nameof(Latencies))] int latency, [ValueSource(nameof(Blocks))] int block)
        {
            var src = Bursts(Rate);
            var plain = Render(src, block, null, latency, 0.7f, withStage: false);
            var mixed = Render(src, block, null, latency, 0.7f);
            int bad = 0;
            for (int i = 0; i < plain.Length / block * block; i++)
                if (BitConverter.SingleToInt32Bits(plain[i].L) != BitConverter.SingleToInt32Bits(mixed[i].L) || BitConverter.SingleToInt32Bits(plain[i].R) != BitConverter.SingleToInt32Bits(mixed[i].R)) bad++;
            Assert.That(bad, Is.EqualTo(0), "Mix 100 % must leave the plug-in's output untouched");
        }

        [Test]
        public void MixAt0PercentIsBitExactTheInputDelayedByTheReportedLatency([ValueSource(nameof(Latencies))] int latency, [ValueSource(nameof(Blocks))] int block)
        {
            var src = Bursts(Rate);
            var glide = (int)(0.02 * Rate);
            var mixed = Render(src, block, (h, b) => h.MixRaw = 0, latency, 0.3f);
            int bad = 0, start = glide + block + latency + 1;
            for (int i = start; i < mixed.Length / block * block; i++)
            {
                var d = src[i - latency];
                if (mixed[i].L != d.L || mixed[i].R != d.R) bad++;
            }
            Assert.That(bad, Is.EqualTo(0), "Mix 0 % is the input, delayed by what the plug-in reports");
        }

        [Test]
        public void MixAt0PercentWithNoLatencyIsTheInputItself()
        {
            var src = Bursts(Rate / 2);
            var mixed = Render(src, 256, (h, b) => h.MixRaw = 0, 0, 0f);
            for (int i = (int)(0.02 * Rate) + 256; i < mixed.Length / 256 * 256; i++)
                if (mixed[i].L != src[i].L || mixed[i].R != src[i].R) Assert.Fail("sample " + i);
        }

        [Test]
        public void MixAt50PercentOfALatencyReportingPlugInDoesNotComb([ValueSource(nameof(Latencies))] int latency)
        {
            // A plug-in that only delays: with the dry delayed by the same latency, any Mix gives exactly the plug-in's output (no comb).
            // The same render with the latency not compensated is the control: it must differ (so the test can see a comb).
            var src = Bursts(Rate);
            int block = 256, start = (int)(0.02 * Rate) + block + latency + 1;
            var mixed = Render(src, block, (h, b) => h.MixRaw = 500, latency, 1f);
            var wet = Render(src, block, null, latency, 1f, withStage: false);
            int bad = 0;
            for (int i = start; i < mixed.Length / block * block; i++)
                if (mixed[i].L != wet[i].L || mixed[i].R != wet[i].R) bad++;
            Assert.That(bad, Is.EqualTo(0), "the dry is aligned with the plug-in's output");

            if (latency == 0) return;
            var host = new Host(block);
            host.Plug.Latency = latency;
            var lying = new PlugMixStage();
            var plug = new FakePlug { Latency = latency };
            var inp = new Sample[block];
            var outp = new Sample[block];
            int differ = 0;
            for (int at = 0, b = 0; at + block <= src.Length; at += block, b++)
            {
                Array.Copy(src, at, inp, 0, block);
                lying.Keep(inp, block);
                plug.Process(inp, outp, block);
                lying.Apply(outp, block, 0, 500, Rate);   // a latency not passed on
                for (int i = 0; i < block; i++) if (at + i >= start && outp[i].L != wet[at + i].L) differ++;
            }
            Assert.That(differ, Is.GreaterThan(1000), "control: with no compensation the dry combs against the wet");
        }

        [Test]
        public void MixFollowsALatencyThePlugInChangesAndDoesNotClick()
        {
            var src = Tone(Rate * 2);
            int block = 128;
            var mixed = Render(src, block, (h, b) =>
            {
                h.MixRaw = 0;
                h.Plug.Latency = b < 300 ? 100 : 700;   // at 0.8 s the plug-in reports a new latency
            }, 100, 0f);
            // Settled again after the 20 ms glide: the input delayed by 700.
            for (int i = 300 * block + (int)(0.02 * Rate) + block; i < mixed.Length / block * block; i++)
                if (mixed[i].L != src[i - 700].L) Assert.Fail("not delayed by the new latency at " + i);
            // The change itself crossfades: no second difference beyond what the tone has.
            double toneMax = 0, mixMax = 0;
            for (int i = 2; i < src.Length; i++) toneMax = Math.Max(toneMax, Math.Abs(src[i].L - 2 * src[i - 1].L + src[i - 2].L));
            for (int i = 4800; i < mixed.Length / block * block; i++) mixMax = Math.Max(mixMax, Math.Abs(mixed[i].L - 2 * mixed[i - 1].L + mixed[i - 2].L));
            // a crossfade between two delays of the same tone dips in level but never steps: stays within the tone's own curvature
            Assert.That(mixMax, Is.LessThanOrEqualTo(toneMax * 1.05), "a click at the latency change");
        }

        [Test]
        public void MixAutomationHasNoZipperAbove60dBBelowTheTone([ValueSource(nameof(Latencies))] int latency)
        {
            const int N = 32768;
            int block = 256, blocks = (N + 8192) / block + 1;
            var src = Tone(blocks * block, 1000, 9000);
            // Mix sweeps 0 … 100 % once a second, set every block (the way automation arrives).
            var mixed = Render(src, block, (h, b) => h.MixRaw = (int)(500 + 500 * Math.Sin(2 * Math.PI * 1.0 * b * block / Rate)), latency, 0.5f);
            // The plug-in's gain differs from the dry's (0.5 against 1), so the sweep is an amplitude modulation of the tone: its sidebands lie
            // within a few Hz of 1 kHz; anything a step in the weight makes lies elsewhere. Hann-windowed spectrum, everything beyond 200 Hz from the tone.
            var re = new double[N];
            var im = new double[N];
            for (int i = 0; i < N; i++) re[i] = mixed[8192 + i].L * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / N));
            Fft.Transform(re, im, false);
            double carrier = 0, far = 0;
            int tone = (int)(1000.0 * N / Rate), guard = (int)(200.0 * N / Rate);
            for (int k = 1; k < N / 2; k++)
            {
                double m = re[k] * re[k] + im[k] * im[k];
                if (Math.Abs(k - tone) <= 3) carrier = Math.Max(carrier, m);
                if (Math.Abs(k - tone) > guard) far = Math.Max(far, m);
            }
            double db = 10 * Math.Log10(far / carrier);
            TestContext.Out.WriteLine($"latency {latency}: strongest line beyond 200 Hz of the tone {db:F1} dB below it");
            Assert.That(db, Is.LessThan(-60), "zipper noise from the Mix automation");
        }

        [Test]
        public void AutomatingMixAndTheLatencyAllocatesNothing()
        {
            var src = Bursts(Rate);
            int block = 256, blocks = src.Length / block - 1;
            var host = new Host(block);
            host.Plug.Latency = 512;
            var (bytes, why) = AllocationCheck.Run(blocks, b =>
            {
                host.MixRaw = (b * 37) % 1001;
                host.Plug.Latency = 100 + (b * 53) % 3000;
                host.Block(src, b * block, block);
            });
            Assert.That(bytes, Is.EqualTo(0), why);
        }

        [Test]
        public void PlugInAbsentBlocksKeepTheDryHistoryCurrent()
        {
            // A block with no plug-in loaded (Skip) passes the input on and keeps it: when a plug-in loads, Mix 0 % is the input delayed, with no stale samples.
            var src = Bursts(Rate / 4);
            int block = 256, lat = 300;
            var host = new Host(block);
            host.Plug.Latency = lat;
            host.MixRaw = 0;
            int skipped = 20;
            var all = new Sample[src.Length];
            for (int at = 0, b = 0; at + block <= src.Length; at += block, b++)
            {
                if (b < skipped)
                {
                    var tmp = new Sample[block];
                    Array.Copy(src, at, tmp, 0, block);
                    host.Stage.Skip(tmp, block);
                    continue;
                }
                Array.Copy(host.Block(src, at, block), 0, all, at, block);
            }
            for (int i = skipped * block + (int)(0.02 * Rate) + block; i < all.Length / block * block; i++)
                if (all[i].L != src[i - lat].L) Assert.Fail("sample " + i);
        }

        // ---- the saved layout (machines.md §3.4)

        const int Slots = 64;

        [Test]
        public void TheEffectAppendsMixAtVersion1AndTheInstrumentIsUnchanged()
        {
            var fx = new PlugStateLayout(Slots, true);
            var inst = new PlugStateLayout(Slots, false);
            Assert.That(fx.Version, Is.EqualTo(1));
            Assert.That(inst.Version, Is.EqualTo(0), "the instrument has no Mix: its state is unchanged");
            Assert.That(inst.Keys.Length, Is.EqualTo(Slots + 1));
            Assert.That(fx.Keys.Take(Slots + 1), Is.EqualTo(inst.Keys), "everything before Mix is the same, in the same order");
            Assert.That(fx.Keys[Slots + 1], Is.EqualTo("mix"));
            Assert.That(fx.Keys.Length, Is.EqualTo(Slots + 2));
        }

        [Test]
        public void ASongSavedBeforeMixLoadsWithMixAt100PercentAndEverythingElseUnchanged()
        {
            var fx = new PlugStateLayout(Slots, true);
            var saved = Enumerable.Range(0, Slots + 1).Select(i => 1000 + i).ToArray();   // 64 slots and Output, as version 0 saved them
            var now = fx.MigrateGlobals(0, saved);
            Assert.That(now.Length, Is.EqualTo(Slots + 2));
            Assert.That(now.Take(Slots + 1), Is.EqualTo(saved));
            Assert.That(now[Slots + 1], Is.EqualTo(1000), "Mix 100 %: only the plug-in, the sound the effect always had");
            // A song from before Output too (64 globals): Output 0, Mix 100 %.
            var older = fx.MigrateGlobals(0, saved.Take(Slots).ToArray());
            Assert.That(older[Slots], Is.EqualTo(0));
            Assert.That(older[Slots + 1], Is.EqualTo(1000));
            // The keyed form (a .nbl) without "mix".
            var keyed = Enumerable.Range(1, Slots).ToDictionary(i => "slot" + i, i => i * 3);
            keyed["output"] = 2;
            var migrated = fx.MigrateKeyed(0, keyed);
            Assert.That(migrated["mix"], Is.EqualTo(1000));
            Assert.That(migrated["output"], Is.EqualTo(2));
            Assert.That(migrated["slot7"], Is.EqualTo(21));
            // The current version reads itself back, Mix included.
            var v1 = fx.MigrateGlobals(1, now.Select((x, i) => i == Slots + 1 ? 250 : x).ToArray());
            Assert.That(v1[Slots + 1], Is.EqualTo(250));
            Assert.That(fx.MigrateGlobals(2, now), Is.Null, "a version from the future is not guessed at");
        }

        [Test]
        public void ParameterIndicesOfAnOldSongMapToThemselves()
        {
            var fx = new PlugStateLayout(Slots, true);
            for (int i = 0; i < Slots + 2; i++) Assert.That(fx.MapParameterIndex(0, i), Is.EqualTo(i));
            Assert.That(fx.MapParameterIndex(0, Slots + 2), Is.EqualTo(-1));
            var inst = new PlugStateLayout(Slots, false);
            Assert.That(inst.MapParameterIndex(0, Slots + 1), Is.EqualTo(-1), "the instrument has no Mix");
        }
    }
}
