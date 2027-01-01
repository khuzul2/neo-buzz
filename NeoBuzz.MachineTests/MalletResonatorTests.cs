using System.Security.Cryptography;
using NeoBuzz.Dsp;
using NeoBuzz.Mallet;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// Neo Mallet's resonator source (docs/specs/neo-mallet.md section 10, AI1b #229): the gates, measured. A part of <see cref="MalletTests"/>
    /// (it shares that fixture's helpers); the engine tests here run the engine directly, the wiring through the Studio engine is in
    /// ReBuzz.Studio.Tests/InstrumentInputResonatorTests.cs.
    /// </summary>
    public partial class MalletTests
    {
        // ------------------------------------------------------------------------------------------ helpers

        /// <summary>SHA-256 of the bits of a take's two channels (the first 32 hex digits).</summary>
        internal static string Hash(Take t)
        {
            using var sha = SHA256.Create();
            var bytes = new byte[(t.L.Length + t.R.Length) * 4];
            Buffer.BlockCopy(t.L, 0, bytes, 0, t.L.Length * 4);
            Buffer.BlockCopy(t.R, 0, bytes, t.L.Length * 4, t.R.Length * 4);
            return Convert.ToHexString(sha.ComputeHash(bytes)).Substring(0, 32).ToLowerInvariant();
        }

        /// <summary>Renders with <paramref name="input"/> (both channels) on entry to every block, as the machine hands the engine its wired audio.</summary>
        static Take RenderIn(MalletEngine e, float[] input, int length, int block, List<(int At, Action Do)> events = null, Action<int> perBlock = null)
        {
            var t = new Take { L = new float[length], R = new float[length] };
            var l = new float[MalletEngine.MaxBlock];
            var r = new float[MalletEngine.MaxBlock];
            int ei = 0;
            events?.Sort((a, b) => a.At.CompareTo(b.At));
            for (int pos = 0; pos < length; pos += block)
            {
                int n = Math.Min(block, length - pos);
                while (events != null && ei < events.Count && events[ei].At <= pos) events[ei++].Do();
                perBlock?.Invoke(pos);
                for (int i = 0; i < n; i++) { float x = input != null ? input[pos + i] : 0f; l[i] = x; r[i] = x; }
                e.Process(l, r, n);
                Array.Copy(l, 0, t.L, pos, n);
                Array.Copy(r, 0, t.R, pos, n);
            }
            return t;
        }

        static float[] WhiteNoise(int n, float level, uint seed)
        {
            var rng = new Rng(seed);
            var x = new float[n];
            for (int i = 0; i < n; i++) x[i] = level * rng.NextBipolar();
            return x;
        }

        /// <summary>A drum-like input of our own: a thump and noise bursts on a beat.</summary>
        internal static float[] DrumLike(int len)
        {
            var rng = new Rng(17);
            var input = new float[len];
            for (int b = 0; b < len / 24000 + 1; b++)
            {
                int at = b * 24000;
                for (int i = 0; i < 4800 && at + i < len; i++)
                    input[at + i] = (float)(0.7 * Math.Exp(-i / 900.0) * (b % 2 == 0 ? Math.Sin(2 * Math.PI * 60 * i / Rate) : rng.NextBipolar()));
            }
            return input;
        }

        static void Resonator(ParamValues v) => v.Set(P.Source, 1);

        // ------------------------------------------------------------------------------------------ gate: bit-identity of the mallet source

        /// <summary>The renders of AI1a's head (hashes taken before this change): each of the eight presets on the pack's tune.</summary>
        static readonly Dictionary<string, string> BaseHashes = new Dictionary<string, string>
        {
            ["Bars — Soft Wooden Bars"] = "ecc41964408fb5bdf90fc90892afabb2",
            ["Bars — Bright Metal Bars"] = "ad28a5d631fd1cee97624f299da7d9c1",
            ["Bars — Tremolo Bars"] = "0561d557e10a43f849bb180c6edd5620",
            ["Chimes — Hollow Tube Chimes"] = "56cc5ad8a6d40ac574a8c8fc106adf5c",
            ["Bells — Church Bell"] = "94b44cc4d29bee54bede9dfd9229467f",
            ["Plucked — Thumb Tines"] = "e667f9a861bf5c73fa3fef62fa30c7c0",
            ["Glass — Glass Harmonics"] = "019069fa622af251c53c610fed682d1b",
            ["Plates — Struck Steel Plate"] = "e9d0460e79c43e078ea794015f454498",
        };

        [Test]
        public void EveryExistingPresetRendersBitIdenticalToTheBase()
        {
            int length = (int)(Rate * (MalletPack.Beat * 24 + 1.8));
            var presets = FactoryPresets().ToList();
            Assert.That(presets.Count, Is.EqualTo(8), "the eight presets of the base");
            foreach (var (name, vals) in presets)
            {
                Assert.That(BaseHashes.ContainsKey(name), Is.True, name);
                Assert.That(Hash(MalletPack.Play(vals, MalletPack.Tune(), length)), Is.EqualTo(BaseHashes[name]), $"{name}: the render is the base's, bit for bit");
            }
        }

        [Test]
        public void AnOldSavedStateLoadsThroughTheChainAndRendersBitIdentical()
        {
            // A song saved at version 0 holds the 16 parameters of the base; the chain gives the two of the tempo-time control and the resonator's three their defaults, Built-in noise Off, and the render is the base's.
            int length = (int)(Rate * (MalletPack.Beat * 24 + 1.8));
            var (name, vals) = FactoryPresets().First(p => p.Name == "Bars — Tremolo Bars");
            var saved = new int[16];
            for (int i = 0; i < 16; i++) saved[i] = vals.TryGetValue(i, out int x) ? x : Params.Table[i].Default;
            var now = MalletMigrations.Chain.MigrateGlobals(0, saved);
            Assert.That(now.Length, Is.EqualTo(22));
            Assert.That(now.Take(16), Is.EqualTo(saved), "nothing a song saved moves");
            Assert.That(now[P.Source], Is.EqualTo(0), "Source is Mallet");
            Assert.That(now[P.SelfNoise], Is.EqualTo(0), "Built-in noise is Off");
            var v = new ParamValues(Params.Table);
            for (int i = 0; i < now.Length; i++) v.Set(i, now[i]);
            var e = new MalletEngine(v); e.SetSampleRate(Rate);
            var preset = new Dictionary<int, int>();
            for (int i = 0; i < now.Length; i++) preset[i] = now[i];
            Assert.That(Hash(MalletPack.Play(preset, MalletPack.Tune(), length)), Is.EqualTo(BaseHashes[name]), "the old song sounds as it did");
        }

        [Test]
        public void MalletModeIgnoresTheInputMixAndAmount()
        {
            var tune = MalletPack.Tune();
            int length = Rate * 6;
            var (_, vals) = FactoryPresets().First(p => p.Name == "Bars — Soft Wooden Bars");
            var plain = MalletPack.Play(vals, tune, length);
            // The same preset with a loud input, Mix at 0 and Amount at 0 and at 200 %: the machine in Mallet mode is the same bit for bit.
            foreach (var (mix, amount) in new[] { (0, 0), (500, 1000), (1000, 0), (0, 1000) })
            {
                var v = new ParamValues(Params.Table);
                foreach (var kv in vals) v.Set(kv.Key, kv.Value);
                v.Set(P.Mix, mix); v.Set(P.Amount, amount);
                var e = new MalletEngine(v); e.SetSampleRate(Rate);
                var input = WhiteNoise(length, 0.5f, 5);
                var ev = new List<(int, Action)>();
                int key = 0;
                foreach (var n in tune)
                {
                    int k = key++, note = n.Item3; float vel = n.Item4;
                    ev.Add(((int)(n.Item1 * MalletPack.Beat * Rate / 256) * 256, () => e.NoteOn(k, note, vel)));
                    ev.Add(((int)((n.Item1 + n.Item2) * MalletPack.Beat * Rate / 256) * 256, () => e.NoteOff(k)));
                }
                var t = RenderIn(e, input, length, 256, ev);
                for (int i = 0; i < length; i++)
                {
                    if (t.L[i] != plain.L[i] || t.R[i] != plain.R[i]) Assert.Fail($"Mix {mix / 10} %, Amount {amount / 5} %: sample {i} differs ({t.L[i]} against {plain.L[i]})");
                }
            }
        }

        // ------------------------------------------------------------------------------------------ gate: the resonator

        [Test]
        public void AHeldChordTunesWhiteNoiseIntoItsPitchesWithinOneCent()
        {
            var (e, _) = Make(v => { Plain(v, (int)MalletModel.Custom, 6, 20, 16); Resonator(v); Set(v, P.Position, 37); Set(v, P.Release, 300); });
            int len = Rate * 40;
            var input = WhiteNoise(len, 0.2f, 99);
            int[] chord = { 60, 64, 67 };
            var ev = new List<(int, Action)>();
            foreach (int n in chord) { int k = n; ev.Add((0, () => e.NoteOn(k, k, 1f))); }
            var x = Mono(RenderIn(e, input, len, 256, ev));
            // Welch: Hann windows of 2^17 (2.7 s) at half overlap over the last 32 s, averaged as power.
            const int N = 1 << 17;
            var power = new double[N / 2 + 1];
            int count = 0;
            for (int start = 8 * Rate; start + N <= len; start += N / 2)
            {
                var w = new float[N];
                for (int i = 0; i < N; i++) w[i] = (float)(x[start + i] * (0.5 - 0.5 * Math.Cos(2 * Math.PI * (i + 0.5) / N)));
                var mag = Fft.Magnitudes(w, 0, N);
                for (int k = 0; k < mag.Length; k++) power[k] += mag[k] * mag[k];
                count++;
            }
            Assert.That(count, Is.GreaterThan(20));
            double Bin(double hz) => hz * N / Rate;
            double Peak(double expected)
            {
                int lo = (int)Bin(expected * 0.99), hi = (int)Bin(expected * 1.01) + 1, best = lo;
                for (int k = lo; k <= hi; k++) if (power[k] > power[best]) best = k;
                double a = Math.Log(power[best - 1]), b = Math.Log(power[best]), c = Math.Log(power[best + 1]);
                return (best + 0.5 * (a - c) / (a - 2 * b + c)) * Rate / N;
            }
            double worst = 0;
            foreach (int n in chord)
                for (int h = 1; h <= 3; h++)
                {
                    double want = DspMath.NoteToHz(n) * h;
                    bool shared = chord.Any(m => m != n && Enumerable.Range(1, 3).Any(g => Math.Abs(Cents(DspMath.NoteToHz(m) * g, want)) < 25));
                    if (shared) continue;               // two partials of the chord within 25 cents of each other make one peak between them
                    double got = Peak(want);
                    double c = Cents(got, want);
                    worst = Math.Max(worst, Math.Abs(c));
                    Assert.That(Math.Abs(c), Is.LessThan(1.0), $"note {n}, harmonic {h}: {got:0.000} Hz against {want:0.000} Hz");
                    double peak = power[(int)Math.Round(Bin(got))];
                    double gap = new[] { 1.06, 0.94, 1.1, 0.9 }.First(k => chord.All(m => Enumerable.Range(1, 8).All(g => Math.Abs(Cents(DspMath.NoteToHz(m) * g, want * k)) > 60)));
                    double between = power[(int)Math.Round(Bin(want * gap))] + 1e-30;      // a gap away from every chord partial
                    Assert.That(10 * Math.Log10(peak / between), Is.GreaterThan(15), $"note {n}, harmonic {h} stands out of the noise floor");
                }
            TestContext.Out.WriteLine($"white noise through a held C major chord (Custom model, 16 modes): worst peak error {worst:0.000} cents over {count} averaged windows");
        }

        /// <summary>Every mode of every model, a single note: each mode's peak within 1 cent of the note times its table ratio (Welch on white noise).</summary>
        [Test]
        public void EveryModeOfASingleNoteIsTunedWithinOneCent([Values((int)MalletModel.SoftBar, (int)MalletModel.Tube, (int)MalletModel.Bell, (int)MalletModel.Custom)] int model)
        {
            var (e, _) = Make(v => { Plain(v, model, 8, 0, 12); Resonator(v); Set(v, P.Position, 37); Set(v, P.Release, 300); });
            int len = Rate * 30;
            var input = WhiteNoise(len, 0.2f, 7);
            var x = Mono(RenderIn(e, input, len, 256, new List<(int, Action)> { (0, () => e.NoteOn(1, 52, 1f)) }));
            const int N = 1 << 17;
            var power = new double[N / 2 + 1];
            for (int start = 6 * Rate; start + N <= len; start += N / 2)
            {
                var w = new float[N];
                for (int i = 0; i < N; i++) w[i] = (float)(x[start + i] * (0.5 - 0.5 * Math.Cos(2 * Math.PI * (i + 0.5) / N)));
                var mag = Fft.Magnitudes(w, 0, N);
                for (int k = 0; k < mag.Length; k++) power[k] += mag[k] * mag[k];
            }
            var set = new ModeSet();
            MalletModels.Fill(set, (MalletModel)model, 12, 0, 0);
            double f0 = DspMath.NoteToHz(52), refRatio = set.Ratio[set.Ref];
            double worst = 0; int checkedModes = 0;
            for (int m = 0; m < set.Count; m++)
            {
                double want = f0 * set.Ratio[m] / refRatio;
                if (want > 0.4 * Rate) continue;
                // A mode the strike position leaves nearly silent, or one with a neighbour within 40 cents, has no clean peak of its own.
                bool crowded = Enumerable.Range(0, set.Count).Any(k => k != m && Math.Abs(Cents(set.Ratio[k] / refRatio * f0, want)) < 40);
                if (crowded || Math.Abs(MalletModels.Weight(set, m, 0.37)) < 0.3) continue;
                int lo = (int)(want * 0.985 * N / Rate), hi = (int)(want * 1.015 * N / Rate) + 1, best = lo;
                for (int k = lo; k <= hi; k++) if (power[k] > power[best]) best = k;
                double a = Math.Log(power[best - 1]), b = Math.Log(power[best]), c = Math.Log(power[best + 1]);
                double got = (best + 0.5 * (a - c) / (a - 2 * b + c)) * Rate / N;
                worst = Math.Max(worst, Math.Abs(Cents(got, want)));
                Assert.That(Math.Abs(Cents(got, want)), Is.LessThan(1.0), $"{ModelNames[model]} mode {m}: {got:0.000} Hz against {want:0.000} Hz");
                checkedModes++;
            }
            Assert.That(checkedModes, Is.GreaterThan(2), "it checked modes");
            TestContext.Out.WriteLine($"{ModelNames[model]}: {checkedModes} modes within {worst:0.000} cents");
        }

        [Test]
        public void TheGateRisesOver5MsAndFallsWithReleaseDamping([Values(20.0, 200.0, 1500.0)] double release)
        {
            var (e, _) = Make(v => { Plain(v, 4, 2, 20, 12); Resonator(v); Set(v, P.Release, release); });
            var input = WhiteNoise(Rate * 4, 0.2f, 3);
            var l = new float[16]; var r = new float[16];
            e.NoteOn(1, 60, 1f);
            // The gate rises linearly: 0 at the start, 1 after 5 ms (240 samples at 48 kHz), no step, no overshoot.
            var gate = new List<float>();
            int pos = 0;
            for (; pos < 480; pos += 16)
            {
                Array.Copy(input, pos, l, 0, 16); Array.Copy(input, pos, r, 0, 16);
                e.Process(l, r, 16);
                gate.Add(e.Gate(1));
            }
            Assert.That(gate[0], Is.InRange(0.05f, 0.08f), "after the first 16 samples: 16/240");
            int reached = gate.FindIndex(g => g >= 1f);
            Assert.That(reached, Is.GreaterThanOrEqualTo(0), "it reaches 1");
            double riseMs = (reached + 1) * 16 / (Rate / 1000.0);
            Assert.That(riseMs, Is.InRange(4.9, 5.4), "the gate is fully open after 5 ms (to the 16-sample block)");
            for (int i = 1; i < gate.Count; i++) Assert.That(gate[i], Is.GreaterThanOrEqualTo(gate[i - 1]).And.LessThanOrEqualTo(1f));
            for (int i = 1; i < reached; i++) Assert.That(gate[i] - gate[i - 1], Is.EqualTo(16f / 240f).Within(1e-4), "a straight rise");
            // Released: 60 dB down after Release ms.
            e.NoteOff(1);
            double g0 = e.Gate(1);
            int blocks = (int)Math.Round(release * 0.001 * Rate / 16);
            for (int b = 0; b < blocks; b++)
            {
                Array.Copy(input, pos, l, 0, 16); Array.Copy(input, pos, r, 0, 16);
                pos += 16;
                e.Process(l, r, 16);
            }
            double g1 = e.Gate(1);
            double db = 20 * Math.Log10(Math.Max(g1, 1e-9) / g0);
            TestContext.Out.WriteLine($"Release {release} ms: the gate fell {db:0.0} dB in that time (rise {riseMs:0.0} ms)");
            Assert.That(db, Is.InRange(-61.5, -58.5), "60 dB in Release ms");
        }

        [Test]
        public void WithNoNoteHeldTheResonanceFallsSilentWithinRelease([Values(30.0, 300.0)] double release)
        {
            var (e, _) = Make(v => { Plain(v, 4, 3, 20, 16); Resonator(v); Set(v, P.Release, release); });
            int len = Rate * 4;
            var input = WhiteNoise(len, 0.3f, 4);
            int offAt = Rate * 2;
            var x = Mono(RenderIn(e, input, len, 256, new List<(int, Action)> { (4096, () => e.NoteOn(1, 55, 1f)), (offAt, () => e.NoteOff(1)) }));
            double held = Measure.Rms(x, offAt - 4800, 4800);
            Assert.That(held, Is.GreaterThan(0.01), "a held note rings the input");
            int at = offAt + (int)(release * 0.001 * Rate) + 256;
            double after = Measure.Rms(x, at, 2400);
            TestContext.Out.WriteLine($"Release {release} ms: {Measure.Db(after / held):0.0} dB under the held level one Release later");
            Assert.That(after, Is.LessThan(held * 0.0012), "60 dB (and a block) after the key went up it is silent");
            Assert.That(Measure.Peak(x, offAt + 2 * (int)(release * 0.001 * Rate) + 2400, 12000), Is.LessThan(1e-4), "and it stays silent");
        }

        [Test]
        public void WithNoInputAndTheBuiltInNoiseOffTheOutputIsSilent()
        {
            var (e, _) = Make(v => { Plain(v, 5, 4, 20, 16); Resonator(v); v.Set(P.SelfNoise, 0); });
            int len = Rate * 2;
            var ev = new List<(int, Action)> { (0, () => { e.NoteOn(1, 48, 1f); e.NoteOn(2, 60, 1f); e.NoteOn(3, 67, 1f); }), (Rate, () => e.NoteOff(2)) };
            var t = RenderIn(e, null, len, 256, ev);
            for (int i = 0; i < len; i++)
                if (t.L[i] != 0f || t.R[i] != 0f) Assert.Fail($"sample {i} is {t.L[i]}, {t.R[i]}: no input, no sound");
        }

        // ------------------------------------------------------------------------------------------ the built-in noise: a resonator with nothing coming in still plays

        static List<(int, Action)> HeldChord(MalletEngine e, int off, float vel = 0.8f)
        {
            var ev = new List<(int, Action)>();
            foreach (int n in new[] { 57, 60, 64 }) { int k = n; ev.Add((0, () => e.NoteOn(k, k, vel))); ev.Add((off, () => e.NoteOff(k))); }
            return ev;
        }

        [Test]
        public void EveryResonatorPresetPlaysWithNothingComingIn()
        {
            int len = Rate * 6, off = Rate * 2 / 256 * 256;
            foreach (var (name, vals) in ResonatorPresets())
            {
                var v = new ParamValues(Params.Table);
                foreach (var kv in vals) v.Set(kv.Key, kv.Value);
                var e = new MalletEngine(v); e.SetSampleRate(Rate);
                var t = RenderIn(e, null, len, 256, HeldChord(e, off));
                var x = Mono(t);
                double first = Measure.Rms(x, 0, Rate / 10), held = Measure.Rms(x, Rate, Rate), peak = Measure.Peak(x, 0, len);
                TestContext.Out.WriteLine($"{name}: the first 100 ms {Measure.Db(first):0.0} dB, held {Measure.Db(held):0.0} dB, peak {Measure.Db(peak):0.0} dBFS");
                Assert.That(Measure.Db(first), Is.GreaterThan(-36.0), $"{name}: heard as soon as the keys go down");
                Assert.That(Measure.Db(held), Is.GreaterThan(-36.0), $"{name}: and for as long as they are held");
                Assert.That(Measure.Db(peak), Is.LessThan(-1.0), $"{name}: not hot");
                Assert.That(Measure.Peak(x, off + (int)(Rate * 3.9), 1000), Is.LessThan(1e-4), $"{name}: silent once the keys are up and Release is over");
                Assert.That(ClickDetector.Find(t.L, t.R), Is.Empty, $"{name}: no clicks");
            }
        }

        [Test]
        public void TheBuiltInNoiseFollowsVelocity()
        {
            double Level(float vel)
            {
                var (e, _) = Make(v => { Plain(v, 4, 2, 20, 12); Resonator(v); });
                return Measure.Rms(Mono(RenderIn(e, null, Rate * 2, 256, HeldChord(e, Rate * 3, vel))), Rate / 2, Rate);
            }
            Assert.That(Measure.Db(Level(0.8f) / Level(0.4f)), Is.EqualTo(6.0).Within(0.1));
        }

        [Test]
        public void AudioFromTheStartLeavesNoTraceOfTheBuiltInNoise([Values(16, 64, 256)] int block)
        {
            var input = WhiteNoise(Rate, 0.3f, 8);
            Take Go(int on)
            {
                var (e, _) = Make(v => { Plain(v, 2, 1, 20, 12); Resonator(v); v.Set(P.SelfNoise, on); });
                return RenderIn(e, input, Rate, block, HeldChord(e, Rate * 2));
            }
            Assert.That(Hash(Go(1)), Is.EqualTo(Hash(Go(0))), "with audio in, the switch changes nothing, bit for bit");
        }

        [Test]
        public void AudioTakesOverFromTheBuiltInNoiseWithoutAClickAndItReturnsAfterALongSilence()
        {
            // Nothing for 1 s, a soft tone for 1 s, nothing again: the noise stops for the tone, stays out while the same and new notes are held, and a note after 10 s of silence has it back.
            int len = Rate * 16, a = Rate, b = 2 * Rate;
            var input = new float[len];
            for (int i = a; i < b; i++) input[i] = (float)(0.1 * Math.Sin(Math.PI * (i - a) / Rate) * Math.Sin(2 * Math.PI * 220 * (i - a) / Rate));
            var (e, _) = Make(v => { Plain(v, 4, 0.3, 20, 12); Resonator(v); Set(v, P.Release, 50); });
            int At(double s) => (int)(s * Rate) / 256 * 256;
            var ev = new List<(int, Action)>
            {
                (0, () => e.NoteOn(1, 57, 0.8f)), (At(5), () => e.NoteOff(1)), (At(6), () => e.NoteOn(2, 57, 0.8f)), (At(7), () => e.NoteOff(2)),
                (At(13), () => e.NoteOn(3, 57, 0.8f)),
            };
            var t = RenderIn(e, input, len, 256, ev);
            var x = Mono(t);
            Assert.That(Measure.Rms(x, Rate / 4, Rate / 2), Is.GreaterThan(0.01), "before the audio the noise rings");
            Assert.That(Measure.Peak(x, At(3.5), Rate), Is.LessThan(1e-4), "after it the held note is silent: the noise does not fill the gaps of a loop");
            Assert.That(Measure.Peak(x, At(6), Rate), Is.LessThan(1e-4), "and so is a new note");
            Assert.That(Measure.Rms(x, At(13.5), Rate), Is.GreaterThan(0.01), "a note after ten seconds of silence rings again");
            Assert.That(ClickDetector.Find(t.L, t.R), Is.Empty, "no clicks");
        }

        [Test]
        public void TheBuiltInNoiseGivesTheSameSamplesAtEveryBlockSizeAndIsNotInTheDry()
        {
            string Go(int block, double mix = 60)
            {
                var (e, _) = Make(v => { Plain(v, 2, 1, 20, 12); Resonator(v); Set(v, P.Mix, mix); });
                var t = RenderIn(e, null, Rate, block, HeldChord(e, Rate / 2 / 256 * 256));
                return mix == 0 ? Measure.Peak(t.L, 0, Rate).ToString() : Hash(t);
            }
            Assert.That(Go(16), Is.EqualTo(Go(256)));
            Assert.That(Go(64), Is.EqualTo(Go(256)));
            Assert.That(Go(256, 0), Is.EqualTo("0"), "Mix 0%: the input, which is silence");
        }

        [Test]
        public void TheResonatorSoundsOnlyWhileNotesAreHeld()
        {
            var input = WhiteNoise(96000, 0.3f, 4);
            var (e, _) = Make(v => { Plain(v, 4, 1, 20); Resonator(v); Set(v, P.Release, 30); Set(v, P.Mix, 100); });
            var ev = new List<(int, Action)> { (32000, () => e.NoteOn(1, 60, 1f)), (64000, () => e.NoteOff(1)) };
            var x = Mono(RenderIn(e, input, 96000, 256, ev));
            Assert.That(Measure.Peak(x, 0, 31000), Is.EqualTo(0), "no notes, no sound (Mix 100 %: no dry)");
            Assert.That(Measure.Rms(x, 40000, 20000), Is.GreaterThan(0.005), "a held note rings the input");
            Assert.That(Measure.Peak(x, 70000, 20000), Is.LessThan(1e-4), "released and damped");
        }

        // ------------------------------------------------------------------------------------------ gate: Mix and Amount

        [Test]
        public void AmountZeroAndMixZeroGiveTheInputBitForBit([Values(0, 5, 10)] int model, [Values(true, false)] bool amount)
        {
            var input = WhiteNoise(48000, 0.5f, 11);
            var (e, _) = Make(v => { Plain(v, model); Resonator(v); if (amount) { Set(v, P.Amount, 0); Set(v, P.Mix, 80); } else { Set(v, P.Mix, 0); Set(v, P.Amount, 150); } });
            var ev = new List<(int, Action)> { (0, () => { e.NoteOn(1, 48, 1f); e.NoteOn(2, 55, 1f); }) };
            var t = RenderIn(e, input, input.Length, 256, ev);
            Assert.That(t.L, Is.EqualTo(input), "left is the input, bit for bit");
            Assert.That(t.R, Is.EqualTo(input), "right is the input, bit for bit");
            Assert.That(e.Latency, Is.EqualTo(0), "no latency to compensate");
        }

        [Test]
        public void AmountFadesTheRingingInAndOutBitExactAtZero()
        {
            var input = WhiteNoise(96000, 0.3f, 2);
            var (e, v) = Make(vv => { Plain(vv, 4, 1.0, 20); Resonator(vv); Set(vv, P.Amount, 100); Set(vv, P.Mix, 60); });
            var ev = new List<(int, Action)> { (0, () => e.NoteOn(1, 60, 1f)), (48000, () => Set(v, P.Amount, 0)) };
            var t = RenderIn(e, input, 96000, 256, ev);
            Assert.That(Measure.Rms(t.L, 20000, 8000), Is.Not.EqualTo(Measure.Rms(input, 20000, 8000)).Within(0.02), "at 100 % the modes are in the sound");
            for (int i = 60000; i < 96000; i++) Assert.That(t.L[i], Is.EqualTo(input[i]), $"sample {i}: back to the dry input exactly");
        }

        [Test]
        public void MixIsADryWetBlendWithNoLatency()
        {
            var input = WhiteNoise(48000, 0.4f, 21);
            Take Go(double mix)
            {
                var (e, _) = Make(v => { Plain(v, 5, 2, 30); Resonator(v); Set(v, P.Mix, mix); });
                return RenderIn(e, input, 48000, 256, new List<(int, Action)> { (0, () => e.NoteOn(1, 52, 1f)) });
            }
            var wet = Go(100); var half = Go(50); var dry = Go(0);
            Assert.That(dry.L, Is.EqualTo(input), "Mix 0 is the input");
            double worst = 0;
            for (int i = 4800; i < input.Length; i++) worst = Math.Max(worst, Math.Abs(half.L[i] - (0.5f * input[i] + 0.5f * wet.L[i])));
            Assert.That(worst, Is.LessThan(1e-6), "Mix 50 % is half dry (not delayed) and half wet");
            Assert.That(Measure.Rms(wet.L, 24000, 12000), Is.GreaterThan(0.002), "the wet path sounds");
        }

        [Test]
        public void AmountScalesTheDecayAndNotTheTuning()
        {
            // The decay is Decay x 20^(Amount - 1) (in octaves of time from 50 ms): a ring at 50 % is shorter than at 100 %, which is shorter than at 150 %.
            double RingMs(double amount)
            {
                var input = new float[Rate * 4];
                for (int i = 0; i < 64; i++) input[1000 + i] = 0.5f * (float)Math.Sin(Math.PI * i / 64);
                var (e, _) = Make(v => { Plain(v, 4, 1.0, 0, 8); Resonator(v); Set(v, P.Mix, 100); Set(v, P.Amount, amount); Set(v, P.Release, 2000); });
                var x = Mono(RenderIn(e, input, input.Length, 256, new List<(int, Action)> { (0, () => e.NoteOn(1, 60, 1f)) }));
                double top = Measure.Peak(x, 1000, 4800);
                int last = x.Length - 1;
                while (last > 0 && Math.Abs(x[last]) < top * 0.001) last--;
                return (last - 1000) * 1000.0 / Rate;
            }
            double a50 = RingMs(50), a100 = RingMs(100), a150 = RingMs(150);
            TestContext.Out.WriteLine($"ring to -60 dB: Amount 50 % {a50:0} ms, 100 % {a100:0} ms, 150 % {a150:0} ms");
            Assert.That(a50, Is.LessThan(a100 * 0.8));
            Assert.That(a150, Is.GreaterThan(a100 * 1.25));
        }

        // ------------------------------------------------------------------------------------------ gate: clean and steady

        [Test]
        public void NoClicksInTheResonatorAtNoteStartReleaseAndStealAtEveryBlockSize([Values(4, 5, 10)] int model, [Values(16, 64, 256)] int block)
        {
            var (e, _) = Make(v => { Plain(v, model, 2, 40, 16); Resonator(v); Set(v, P.Release, 60); Set(v, P.Position, 30); Set(v, P.Spread, 50); Set(v, P.Volume, -12); Set(v, P.Mix, 70); });
            var input = WhiteNoise(144000, 0.3f, 77);
            var t = RenderIn(e, input, 144000, block, ClickScenario(e));
            var clicks = ClickDetector.Find(t.L, t.R);
            Assert.That(clicks, Is.Empty, $"{ModelNames[model]} resonator, block {block}: clicks at {string.Join(", ", clicks)}");
            Assert.That(Measure.Peak(t.L, 0, t.L.Length), Is.GreaterThan(0.02), "it played");
        }

        [Test]
        public void TheResonatorsFirstAndLast5MsHaveNoSharperEdgesThanTheMiddle([Values(4, 5, 10)] int model)
        {
            double pos = BestPosition((MalletModel)model, 16);
            foreach (bool kill in new[] { false, true })
            {
                var (e, _) = Make(v => { Plain(v, model, 20, 0, 16); Resonator(v); Set(v, P.Release, 80); Set(v, P.Position, pos * 100); });
                var input = WhiteNoise(96000, 0.3f, 3);
                var ev = new List<(int, Action)> { (0, () => e.NoteOn(1, 60, 1f)), (48000, () => { if (kill) e.AllNotesOff(true); else e.NoteOff(1); }) };
                var x = Mono(RenderIn(e, input, 96000, 256, ev));
                double peak = Measure.Peak(x, 0, x.Length);
                int end = x.Length - 1;
                while (end > 48000 && Math.Abs(x[end]) < 1e-4 * peak) end--;
                double first = MaxD2(x, 0, 240), last = MaxD2(x, end - 240, end + 1), middle = MaxD2(x, 240, 48000);
                Assert.That(first, Is.LessThanOrEqualTo(middle), $"{ModelNames[model]}: the first 5 ms ({first:0.00000}) against the middle ({middle:0.00000})");
                Assert.That(last, Is.LessThanOrEqualTo(middle), $"{ModelNames[model]} {(kill ? "killed" : "released")}: the last 5 ms ({last:0.00000}) against the middle ({middle:0.00000})");
            }
        }

        [Test]
        public void TheResonatorGivesTheSameSamplesAtBlocks16And64And256([Values(0, 5, 8)] int model)
        {
            Take Go(int block)
            {
                var (e, _) = Make(v => { Plain(v, model, 3, 40, 24); Resonator(v); Set(v, P.Spread, 60); Set(v, P.TremDepth, 40); Set(v, P.Mix, 65); });
                var input = WhiteNoise(96000, 0.3f, 8);
                var ev = new List<(int, Action)> { (0, () => { e.NoteOn(1, 52, 1f); e.NoteOn(2, 59, 0.8f); }), (48128, () => e.NoteOff(1)) };       // a block start whatever the block
                return RenderIn(e, input, 96000, block, ev);
            }
            var a = Go(256);
            foreach (int block in new[] { 16, 64 })
            {
                var b = Go(block);
                Assert.That(b.L, Is.EqualTo(a.L), $"left, block {block}");
                Assert.That(b.R, Is.EqualTo(a.R), $"right, block {block}");
            }
        }

        [Test]
        public void AutomationOfMixAmountAndPositionMakesNoZipperNoiseInTheResonator()
        {
            // A held bank (Custom, a harmonic series) driven by a sine half way between its first two modes; every block moves Volume, Brightness, Position, Decay, the spread,
            // the tremolo, Mix and Amount. Nothing above 2 kHz may rise above -60 dB of the carrier: the modes there have no input but what the changes make.
            double f0 = DspMath.NoteToHz(60);
            var (e, v) = Make(vv => { Plain(vv, (int)MalletModel.Custom, 2, 0, 16); Resonator(vv); Set(vv, P.Spread, 50); });
            int len = Rate * 6;
            var input = new float[len];
            for (int i = 0; i < len; i++) input[i] = (float)(0.2 * Math.Sin(2 * Math.PI * 1.5 * f0 * i / Rate));
            var rng = new Random(9);
            var x = Mono(RenderIn(e, input, len, 256, new List<(int, Action)> { (0, () => e.NoteOn(1, 60, 1f)) }, pos =>
            {
                if (pos < Rate) return;
                v.Set(P.Volume, 700 + rng.Next(300)); v.Set(P.Bright, rng.Next(1001)); v.Set(P.Position, 200 + rng.Next(700)); v.Set(P.Decay, 500 + rng.Next(400));
                v.Set(P.Spread, rng.Next(1001)); v.Set(P.TremDepth, rng.Next(400)); v.Set(P.Mix, 800 + rng.Next(200)); v.Set(P.Amount, 400 + rng.Next(200));
            }));
            // The dry sine at the same frequency is in the mix: look from 2 kHz up.
            int start = 2 * Rate, n = 1 << 16;
            var w = new float[n];
            for (int i = 0; i < n; i++) w[i] = (float)(x[start + i] * (0.35875 - 0.48829 * Math.Cos(2 * Math.PI * (i + 0.5) / n) + 0.14128 * Math.Cos(4 * Math.PI * (i + 0.5) / n) - 0.01168 * Math.Cos(6 * Math.PI * (i + 0.5) / n)));
            var mag = Fft.Magnitudes(w, 0, n);
            double carrier = 0, high = 0;
            for (int k = 1; k < mag.Length; k++)
            {
                double hz = k * (double)Rate / n;
                if (hz > 100 && hz < 600) carrier = Math.Max(carrier, mag[k]);
                if (hz > 2000) high = Math.Max(high, mag[k]);
            }
            double db = 20 * Math.Log10(high / carrier);
            TestContext.Out.WriteLine($"highest line above 2 kHz: {db:0.0} dB under the carrier");
            Assert.That(db, Is.LessThan(-60));
        }

        [Test]
        public void ARenderMakesNoGarbageInTheResonatorWith16VoicesAnd32Modes()
        {
            var (e, v) = Make(vv => { Plain(vv, (int)MalletModel.Custom, 5, 30, 32); Resonator(vv); Set(vv, P.TremDepth, 50); Set(vv, P.Spread, 80); });
            var l = new float[MalletEngine.MaxBlock]; var r = new float[MalletEngine.MaxBlock]; var input = WhiteNoise(MalletEngine.MaxBlock, 0.2f, 8);
            var rng = new Random(5);
            for (int n = 0; n < 16; n++) e.NoteOn(n, 36 + 3 * n, 0.7f);
            var (bytes, why) = AllocationCheck.Run(2000, b =>
            {
                if (b % 40 == 0) { int k = rng.Next(16); e.NoteOff(k); e.NoteOn(k, 36 + rng.Next(60), 0.3f + 0.7f * (float)rng.NextDouble()); }
                if (b % 97 == 0) { e.NoteOn(100 + b, 60 + rng.Next(12), 0.8f); }         // more than 16: steals
                if (b % 7 == 0)
                {
                    v.Set(P.Model, rng.Next(11)); v.Set(P.Decay, rng.Next(1001)); v.Set(P.Tilt, rng.Next(1001)); v.Set(P.Bright, rng.Next(1001)); v.Set(P.Position, rng.Next(1001));
                    v.Set(P.Volume, 600 + rng.Next(400)); v.Set(P.TremDepth, rng.Next(1001)); v.Set(P.TremRate, rng.Next(1001)); v.Set(P.Spread, rng.Next(1001));
                    v.Set(P.Modes, rng.Next(29)); v.Set(P.Stretch, rng.Next(1001)); v.Set(P.Mix, rng.Next(1001)); v.Set(P.Amount, rng.Next(1001));
                }
                if (b % 211 == 0) v.Set(P.Source, rng.Next(2));       // the source flips now and then
                Array.Copy(input, l, l.Length); Array.Copy(input, r, r.Length);
                e.Process(l, r, MalletEngine.MaxBlock);
            });
            Assert.That(bytes, Is.EqualTo(0), why);
        }

        [Test]
        public void TheResonatorsTailsLeaveNoDenormalsAndTheMachineGoesQuiet()
        {
            var (e, _) = Make(v => { Plain(v, (int)MalletModel.Custom, 0.4, 30, 32); Resonator(v); Set(v, P.Release, 50); Set(v, P.Mix, 100); });
            int len = Rate * 12;
            var input = WhiteNoise(Rate * 2, 0.3f, 6);
            var full = new float[len];
            Array.Copy(input, full, input.Length);                      // two seconds of noise, then nothing
            var ev = new List<(int, Action)> { (0, () => { e.NoteOn(1, 48, 1f); e.NoteOn(2, 60, 1f); e.NoteOn(3, 72, 1f); }), (Rate, () => { e.NoteOff(1); e.NoteOff(2); e.NoteOff(3); }) };
            var t = RenderIn(e, full, len, 256, ev);
            int denormals = 0;
            foreach (var ch in new[] { t.L, t.R })
                foreach (float s in ch)
                    if (s != 0f && Math.Abs(s) < 1.17549435e-38f) denormals++;
            Assert.That(denormals, Is.EqualTo(0), "no subnormal sample");
            Assert.That(Measure.Peak(t.L, len - Rate * 4, Rate * 4), Is.EqualTo(0), "silent at the end");
            Assert.That(e.IsActive, Is.False, "every voice is free");
        }

        [Test]
        public void ChangingTheSourceFadesTheSoundingVoicesAndTheOtherModeTakesOver()
        {
            var (e, v) = Make(vv => { Plain(vv, 0, 3, 20); Set(vv, P.Release, 400); });
            var input = WhiteNoise(Rate * 3, 0.2f, 12);
            var ev = new List<(int, Action)> { (0, () => e.NoteOn(1, 60, 1f)), (Rate, () => v.Set(P.Source, 1)), (2 * Rate, () => e.NoteOn(2, 64, 1f)) };
            var t = RenderIn(e, input, Rate * 3, 256, ev);
            var clicks = ClickDetector.Find(t.L, t.R);
            Assert.That(clicks, Is.Empty, $"the switch is clean: clicks at {string.Join(", ", clicks)}");
            Assert.That(Measure.Rms(t.L, Rate - 4800, 4800), Is.GreaterThan(0.005), "the struck note rang");
            Assert.That(Measure.Peak(t.L, Rate + 2400, 4800), Is.LessThan(0.2).And.GreaterThanOrEqualTo(0), "it is over");
            Assert.That(Measure.Rms(t.L, 2 * Rate + 9600, 9600), Is.GreaterThan(0.002), "the resonator rings the input after the switch");
        }

        // ------------------------------------------------------------------------------------------ presets

        [Test]
        public void TheResonatorPresetsAreThreeAudibleAndClearlyDifferentFromEachOther()
        {
            var presets = ResonatorPresets().ToList();
            Assert.That(presets.Count, Is.EqualTo(3), "three resonator presets");
            Assert.That(presets.Select(p => p.Name), Is.EqualTo(new[] { "Resonator — Tuned Drum Ring", "Resonator — Chord on Noise", "Resonator — Soft Resonant Bed" }));
            int len = Rate * 6;
            var input = DrumLike(len);
            var bands = new List<double[]>();
            foreach (var (name, vals) in presets)
            {
                var t = PlayChords(vals, input, len);
                var x = Mono(t);
                double peak = Measure.Peak(x, 0, len), rms = Measure.Rms(x, 0, len);
                TestContext.Out.WriteLine($"{name}: peak {Measure.Db(peak):0.0} dBFS, RMS {Measure.Db(rms):0.0} dB");
                Assert.That(Measure.Db(peak), Is.InRange(-24.0, -1.0), $"{name}: audible, not hot");
                Assert.That(Measure.Db(rms), Is.GreaterThan(-36.0), $"{name}: audible at first listen");
                // The resonator adds a pitched ring to the input: with the wet part alone (Mix 100 %) the take is the ring, with a share of dry the take still carries the bodies.
                int n = 1 << 17;
                var spec = Fft.Magnitudes(x, 0, n);
                var b = new List<double>();
                for (double c = 100; c < 12600; c *= Math.Pow(2, 1.0 / 3))
                {
                    int lo = (int)(c / Math.Pow(2, 1.0 / 6) * n / Rate), hi = (int)(c * Math.Pow(2, 1.0 / 6) * n / Rate);
                    double p = 0; for (int k = lo; k <= hi; k++) p += spec[k] * spec[k];
                    b.Add(10 * Math.Log10(p + 1e-20));
                }
                bands.Add(b.ToArray());
            }
            double least = double.MaxValue; string pair = "";
            for (int i = 0; i < bands.Count; i++)
                for (int j = i + 1; j < bands.Count; j++)
                {
                    double d = 0; int m = bands[i].Length;
                    for (int k = 0; k < m; k++) d += (bands[i][k] - bands[j][k]) * (bands[i][k] - bands[j][k]);
                    d = Math.Sqrt(d / m);
                    if (d < least) { least = d; pair = presets[i].Name + " / " + presets[j].Name; }
                }
            TestContext.Out.WriteLine($"the two closest resonator presets: {pair}, {least:0.0} dB apart (RMS over one-third-octave bands)");
            Assert.That(least, Is.GreaterThan(4.0), $"{pair}: clearly different");
        }

        [Test]
        public void EveryResonatorPresetPlaysWithoutClicks()
        {
            int len = Rate * 8;
            var input = DrumLike(len);
            foreach (var (name, vals) in ResonatorPresets())
            {
                var t = PlayChords(vals, input, len);
                var clicks = ClickDetector.Find(t.L, t.R);
                Assert.That(clicks, Is.Empty, $"{name}: clicks at {string.Join(", ", clicks)}");
            }
        }

        /// <summary>A chord progression held (Am, F, C, G, two seconds each) on the engine of a preset, the input going in at every block.</summary>
        internal static Take PlayChords(Dictionary<int, int> preset, float[] input, int length)
        {
            var v = new ParamValues(Params.Table);
            foreach (var kv in preset) v.Set(kv.Key, kv.Value);
            var e = new MalletEngine(v); e.SetSampleRate(Rate);
            int[][] chords = { new[] { 57, 60, 64 }, new[] { 53, 60, 65 }, new[] { 55, 60, 64 }, new[] { 55, 59, 62 } };
            var ev = new List<(int, Action)>();
            for (int c = 0; c * 2 * Rate < length; c++)
            {
                int at = c * 2 * Rate;
                for (int k = 0; k < 3; k++) { int key = c * 3 + k, note = chords[c % 4][k]; ev.Add((at, () => e.NoteOn(key, note, 0.8f))); ev.Add((at + (int)(1.9 * Rate) / 256 * 256, () => e.NoteOff(key))); }
            }
            return RenderIn(e, input, length, 256, ev);
        }

        [Test]
        public void TheSourceMixAndAmountAreTheDocumented()
        {
            Assert.That(Params.Table[P.Source].Names, Is.EqualTo(new[] { "Mallet", "Resonator" }));
            Assert.That(Params.Table[P.Source].Default, Is.EqualTo(0), "Mallet is the default");
            Assert.That(Params.Table[P.SelfNoise].Default, Is.EqualTo(1), "Built-in noise is On in a new machine");
            Assert.That(Params.Table[P.Mix].Value(Params.Table[P.Mix].Default), Is.EqualTo(1.0).Within(1e-9), "Mix 100 %");
            Assert.That(Params.Table[P.Amount].Value(Params.Table[P.Amount].Default), Is.EqualTo(100).Within(1e-9), "Amount 100 %");
            Assert.That(Params.Table[P.Amount].Value(Params.Table[P.Amount].Max), Is.EqualTo(200).Within(1e-9), "Amount up to 200 %");
        }
    }
}
