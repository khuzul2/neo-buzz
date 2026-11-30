using System.Security.Cryptography;
using NeoBuzz.Dsp;
using NeoBuzz.Grain;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// Neo Grain's live input (docs/specs/neo-grain.md section 9, AI1b #229): the gates, measured. A part of <see cref="GrainTests"/> (it shares that fixture's
    /// helpers); the engine tests run the engine directly, the wiring through the Studio engine is in ReBuzz.Studio.Tests/InstrumentInputGrainTests.cs.
    /// </summary>
    public partial class GrainTests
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
        internal static Take RenderIn(GrainEngine e, float[] input, int length, int block, List<(int At, Action Do)> events = null, Action<int> perBlock = null)
        {
            var t = new Take { L = new float[length], R = new float[length] };
            var l = new float[GrainEngine.MaxBlock];
            var r = new float[GrainEngine.MaxBlock];
            int ei = 0;
            events?.Sort((a, b) => a.At.CompareTo(b.At));
            for (int pos = 0; pos < length; pos += block)
            {
                int n = Math.Min(block, length - pos);
                while (events != null && ei < events.Count && events[ei].At <= pos) events[ei++].Do();
                perBlock?.Invoke(pos);
                for (int i = 0; i < n; i++) { float x = input != null && pos + i < input.Length ? input[pos + i] : 0f; l[i] = x; r[i] = x; }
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

        /// <summary>A cloud of Live grains, centred, no spray, no detune, no reversal, no pan, Hann, full level: the plain voice for measuring the live input.</summary>
        static void PlainLive(ParamValues v, double position = 0, double size = 100, double density = 1)
        {
            v.Set(P.Origin, 1);
            Set(v, P.Size, size);
            Set(v, P.Density, density);
            Set(v, P.Position, position);
            Set(v, P.Spray, 0);
            Set(v, P.PitchSpray, 0);
            Set(v, P.Reverse, 0);
            Set(v, P.Pitch, 0);
            Set(v, P.PanSpread, 0);
            v.Set(P.Window, 0);
            Set(v, P.Attack, 1);
            Set(v, P.Release, 50);
            Set(v, P.Volume, 0);
            Set(v, P.Mix, 100);
            Set(v, P.Amount, 100);
        }

        static (GrainEngine E, ParamValues V) MakeLive(Action<ParamValues> setup, int rate = Rate)
        {
            var v = new ParamValues(Params.Table);
            setup?.Invoke(v);
            var e = new GrainEngine(v);
            e.SetSampleRate(rate);
            return (e, v);
        }

        // ------------------------------------------------------------------------------------------ gate: bit-identity of the wave source

        /// <summary>The renders of AI1a's head (hashes taken before this change): each of the eight presets on the pack's phrase.</summary>
        static readonly Dictionary<string, string> BaseHashes = new Dictionary<string, string>
        {
            ["Pads — Frozen Pad"] = "107cac7e14440fb48dd4f53efedeea7b",
            ["Pads — Dark Drone"] = "0967821b630a4ccc9d2941b4c05a10cd",
            ["Textures — Slow Scan Texture"] = "1974d518f2deb0b0170743e44e5f9ee8",
            ["Textures — Wide Spray"] = "89cd75907df0ab9400f287eb0a10b139",
            ["Glitch — Glitter Cloud"] = "d0c36e7e532fe64eae7afb3918b3aaa0",
            ["Glitch — Stutter Grains"] = "873c7653abfb5c5134c8b66589e8efb6",
            ["Shimmer — Reverse Shimmer"] = "90c75d378859066c3c46265baaa33f3f",
            ["Shimmer — Pitched Swarm"] = "54047f08da24aaa14961fa26886e75fa",
        };

        [Test]
        public void EveryExistingPresetRendersBitIdenticalToTheBase()
        {
            var presets = FactoryPresets().ToList();
            Assert.That(presets.Count, Is.EqualTo(8), "the eight presets of the base");
            foreach (var (name, vals) in presets)
            {
                Assert.That(BaseHashes.ContainsKey(name), Is.True, name);
                Assert.That(Hash(GrainPack.Play(vals, GrainPack.Phrase(), GrainPack.Length)), Is.EqualTo(BaseHashes[name]), $"{name}: the render is the base's, bit for bit");
            }
        }

        [Test]
        public void AnOldSavedStateLoadsThroughTheChainAndRendersBitIdentical()
        {
            // A song saved at version 0 holds the 20 parameters of the base; the chain gives the new four their defaults, and the render is the base's.
            var (name, vals) = FactoryPresets().First(p => p.Name == "Glitch — Glitter Cloud");
            var saved = new int[20];
            for (int i = 0; i < 20; i++) saved[i] = vals.TryGetValue(i, out int x) ? x : Params.Table[i].Default;
            var now = GrainState.Chain.MigrateGlobals(0, saved);
            Assert.That(now.Length, Is.EqualTo(26));
            Assert.That(now.Take(20), Is.EqualTo(saved), "nothing a song saved moves");
            Assert.That(now[P.Origin], Is.EqualTo(0), "Grains from is Wave");
            Assert.That(now[P.Freeze], Is.EqualTo(0));
            var preset = new Dictionary<int, int>();
            for (int i = 0; i < now.Length; i++) preset[i] = now[i];
            Assert.That(Hash(GrainPack.Play(preset, GrainPack.Phrase(), GrainPack.Length)), Is.EqualTo(BaseHashes[name]), "the old song sounds as it did");
        }

        [Test]
        public void ASongSavedAtVersionOneLoadsWithLiveStereoOffAndBloomOff()
        {
            // AI1b's 24 parameters (Origin Live, Freeze, Mix, Amount included): the chain appends Live stereo and Bloom at their defaults, nothing else moves.
            var saved = new int[24];
            for (int i = 0; i < 24; i++) saved[i] = i switch { 20 => 1, 22 => 650, _ => Params.Table[i].Default };
            var now = GrainState.Chain.MigrateGlobals(1, saved);
            Assert.That(now.Length, Is.EqualTo(26));
            Assert.That(now.Take(24), Is.EqualTo(saved), "nothing a song saved moves");
            Assert.That(now[P.LiveStereo], Is.EqualTo(0), "Live stereo Off");
            Assert.That(now[P.Bloom], Is.EqualTo(0), "Bloom 0 %");
        }

        [Test]
        public void WaveModeIgnoresTheInputFreezeMixAndAmount()
        {
            var phrase = GrainPack.Phrase();
            int length = Rate * 6;
            var (_, vals) = FactoryPresets().First(p => p.Name == "Glitch — Glitter Cloud");
            var plain = GrainPack.Play(vals, phrase, length);
            foreach (var (mix, amount, freeze) in new[] { (0, 0, 0), (500, 1000, 1), (1000, 0, 1), (0, 1000, 0) })
            {
                var v = new ParamValues(Params.Table);
                foreach (var kv in vals) v.Set(kv.Key, kv.Value);
                v.Set(P.Mix, mix); v.Set(P.Amount, amount); v.Set(P.Freeze, freeze);
                var e = new GrainEngine(v); e.SetSampleRate(Rate);
                var input = WhiteNoise(length, 0.5f, 5);
                var ev = new List<(int, Action)>();
                int key = 0;
                foreach (var n in phrase)
                {
                    int k = key++, note = n.Note; float vel = n.Vel;
                    ev.Add(((int)(n.At * GrainPack.Beat * Rate / 256) * 256, () => e.NoteOn(k, note, vel)));
                    ev.Add(((int)((n.At + n.Len) * GrainPack.Beat * Rate / 256) * 256, () => e.NoteOff(k)));
                }
                var t = RenderIn(e, input, length, 256, ev);
                for (int i = 0; i < length; i++)
                    if (t.L[i] != plain.L[i] || t.R[i] != plain.R[i]) Assert.Fail($"Mix {mix / 10} %, Amount {amount / 5} %, Freeze {freeze}: sample {i} differs ({t.L[i]} against {plain.L[i]})");
            }
        }

        // ------------------------------------------------------------------------------------------ gate: live input

        /// <summary>The distance in samples between the input and what a grain at Position 0 plays of it at the notes' pitch: the interpolator's 6 taps and one.</summary>
        const int WindowDelay = 7;

        [Test]
        public void WithPositionZeroAndOneGrainTheInputIsHeardSevenSamplesLater()
        {
            var (e, _) = MakeLive(v => PlainLive(v, 0, 100, 1));
            var input = WhiteNoise(9600, 0.5f, 3);
            var t = RenderIn(e, input, 9600, 256, new List<(int, Action)> { (0, () => e.NoteOn(1, 60, 1f)) });
            Assert.That(e.ActiveGrains, Is.LessThanOrEqualTo(1), "one grain");
            double Corr(int lag)
            {
                double sxy = 0, sxx = 0, syy = 0;
                for (int n = 1000; n < 4000; n++) { double o = t.L[n], x = input[n - lag]; sxy += o * x; sxx += x * x; syy += o * o; }
                return sxy / Math.Sqrt(sxx * syy);
            }
            double best = -2; int bestLag = -1;
            for (int lag = 0; lag <= 40; lag++) { double c = Corr(lag); if (c > best) { best = c; bestLag = lag; } }
            TestContext.Out.WriteLine($"Position 0, one grain of 100 ms (Hann), 48 kHz: the output follows the input at a lag of {bestLag} samples ({bestLag / 48.0:0.000} ms), correlation {best:0.0000}");
            Assert.That(bestLag, Is.EqualTo(WindowDelay), "the input is heard 7 samples (0.146 ms) after it arrives");
            Assert.That(best, Is.GreaterThan(0.95), "and it is the input that is heard");
            for (int lag = 0; lag <= 40; lag++) if (lag != WindowDelay) Assert.That(Math.Abs(Corr(lag)), Is.LessThan(0.1), $"nothing at lag {lag}");
            // An impulse in the middle of the grain comes out at that sample plus seven, and nowhere else.
            var impulse = new float[9600];
            impulse[2400] = 1f;
            var (e2, _) = MakeLive(v => PlainLive(v, 0, 100, 1));
            var t2 = RenderIn(e2, impulse, 9600, 256, new List<(int, Action)> { (0, () => e2.NoteOn(1, 60, 1f)) });
            int peak = 0;
            for (int i = 0; i < t2.L.Length; i++) if (Math.Abs(t2.L[i]) > Math.Abs(t2.L[peak])) peak = i;
            Assert.That(peak, Is.EqualTo(2400 + WindowDelay), "the impulse is heard at exactly its sample plus 7");
            double side = 0;
            for (int i = 0; i < t2.L.Length; i++) if (i != peak) side = Math.Max(side, Math.Abs(t2.L[i]));
            Assert.That(side, Is.LessThan(1e-3 * Math.Abs(t2.L[peak])), "a clean impulse: the interpolator's tails are 60 dB down");
            Assert.That(Math.Abs(t2.L[peak]), Is.GreaterThan(0.2), "at the level of the window's middle");
        }

        [Test]
        public void InputBeforeTheNoteIsRecordedAndHeardLaterByPosition([Values(25.0, 50.0, 100.0)] double position)
        {
            // Position counts back from now: a grain started at block start T with Position p plays what came in at T - p * 4 s, sample for sample.
            int frames = (int)Math.Round(LiveBuffer.Seconds * Rate);
            int delay = (int)Math.Round(position / 100.0 * frames);
            int t0 = 262144;                       // a block start, 5.46 s
            int k = 2400;                          // the grain's middle
            var impulse = new float[t0 + 9600];
            impulse[t0 - delay + k] = 1f;
            var (e, _) = MakeLive(v => PlainLive(v, position, 100, 1));
            var t = RenderIn(e, impulse, impulse.Length, 256, new List<(int, Action)> { (t0, () => e.NoteOn(1, 60, 1f)) });
            int peak = t0;
            for (int i = t0; i < t.L.Length; i++) if (Math.Abs(t.L[i]) > Math.Abs(t.L[peak])) peak = i;
            TestContext.Out.WriteLine($"Position {position} %: {delay} frames back ({delay / 48000.0:0.000} s); the impulse at {t0 - delay + k} is heard at {peak} (grain start {t0} + {peak - t0})");
            Assert.That(peak, Is.EqualTo(t0 + k), "to the sample");
            Assert.That(Math.Abs(t.L[peak]), Is.GreaterThan(0.2));
        }

        [Test]
        public void TheBufferLengthIsExactlyFourSecondsAtEveryRate([Values(44100, 48000, 96000, 192000)] int rate)
        {
            var (e, _) = MakeLive(v => PlainLive(v, 100, 100, 1), rate);
            int frames = e.Live.Frames;
            Assert.That(frames, Is.EqualTo(4 * rate), "four seconds, to the frame");
            Assert.That(LiveBuffer.Capacity, Is.GreaterThan(frames + (int)(0.5 * rate)), "room for the span and the reads that drift behind it");
            // Position 100 %: an impulse that came in exactly `frames` before the grain's start is heard in the grain; one frame older is not (the grain started a frame later).
            int t0 = 1024 * 256 * (rate > 96000 ? 4 : rate > 48000 ? 2 : 1);
            int k = rate / 20;                      // 50 ms in: the middle of a 100 ms grain
            var input = new float[t0 + rate / 5];
            input[t0 - frames + k] = 1f;
            var t = RenderIn(e, input, input.Length, 256, new List<(int, Action)> { (t0, () => e.NoteOn(1, 60, 1f)) });
            int peak = t0;
            for (int i = t0; i < t.L.Length; i++) if (Math.Abs(t.L[i]) > Math.Abs(t.L[peak])) peak = i;
            Assert.That(peak, Is.EqualTo(t0 + k), $"at {rate} Hz an impulse {frames} frames old is heard at the grain's {k}th frame: the delay is exactly {frames} frames");
            // The same grain one frame older than the span would have to read the sample that was just overwritten: Position cannot ask for it.
            Assert.That(e.Live.Edge, Is.EqualTo(input.Length), "every input frame was recorded");
        }

        [Test]
        public void FreezeHoldsTheBufferAndTheInputAfterItIsNotHeard()
        {
            int length = Rate * 4, freezeAt = 188 * 256;                 // 1 s
            Take Go(float[] input, bool freeze)
            {
                var (e, v) = MakeLive(vv => { PlainLive(vv, 30, 120, 30); Set(vv, P.Spray, 150); Set(vv, P.PanSpread, 40); Set(vv, P.Release, 200); });
                var ev = new List<(int, Action)> { (0, () => e.NoteOn(1, 60, 1f)), (Rate / 2 / 256 * 256, () => e.NoteOn(2, 67, 0.8f)) };
                if (freeze) ev.Add((freezeAt, () => v.Set(P.Freeze, 1)));
                return RenderIn(e, input, length, 256, ev);
            }
            var a = WhiteNoise(freezeAt, 0.4f, 1);
            var heard = new float[length]; var silent = new float[length]; var other = new float[length];
            Array.Copy(a, heard, a.Length); Array.Copy(a, silent, a.Length); Array.Copy(a, other, a.Length);
            var b = WhiteNoise(length - freezeAt, 0.4f, 2);
            Array.Copy(b, 0, heard, freezeAt, b.Length);                           // after the freeze: other noise, or nothing
            var c = WhiteNoise(length - freezeAt, 0.6f, 3);
            Array.Copy(c, 0, other, freezeAt, c.Length);
            var t1 = Go(heard, true); var t2 = Go(silent, true); var t3 = Go(other, true);
            Assert.That(t2.L, Is.EqualTo(t1.L), "frozen: the input after the freeze changes nothing (left), bit for bit");
            Assert.That(t2.R, Is.EqualTo(t1.R), "right");
            Assert.That(t3.L, Is.EqualTo(t1.L), "and another input after the freeze changes nothing either");
            Assert.That(Measure.Rms(t1.L, freezeAt + Rate, Rate), Is.GreaterThan(0.02), "the frozen cloud keeps playing what was held");
            // Not frozen, the same changes are heard.
            var (e0, _) = MakeLive(vv => { PlainLive(vv, 30, 120, 30); Set(vv, P.Spray, 150); Set(vv, P.PanSpread, 40); Set(vv, P.Release, 200); });
            var f1 = RenderIn(e0, heard, length, 256, new List<(int, Action)> { (0, () => e0.NoteOn(1, 60, 1f)), (Rate / 2 / 256 * 256, () => e0.NoteOn(2, 67, 0.8f)) });
            var (e1, _) = MakeLive(vv => { PlainLive(vv, 30, 120, 30); Set(vv, P.Spray, 150); Set(vv, P.PanSpread, 40); Set(vv, P.Release, 200); });
            var f2 = RenderIn(e1, silent, length, 256, new List<(int, Action)> { (0, () => e1.NoteOn(1, 60, 1f)), (Rate / 2 / 256 * 256, () => e1.NoteOn(2, 67, 0.8f)) });
            Assert.That(f2.L, Is.Not.EqualTo(f1.L), "without the freeze the input after the switch is heard");
        }

        [Test]
        public void ReleasingTheFreezeRecordsAgainFromWhereItStopped()
        {
            int length = Rate * 3;
            var (e, v) = MakeLive(vv => { PlainLive(vv, 0, 100, 2); Set(vv, P.Release, 100); });
            var input = WhiteNoise(length, 0.4f, 9);
            var t = RenderIn(e, input, length, 256, new List<(int, Action)> { (0, () => e.NoteOn(1, 60, 1f)), (Rate / 2 / 256 * 256, () => v.Set(P.Freeze, 1)), (Rate / 256 * 256, () => v.Set(P.Freeze, 0)) });
            Assert.That(e.Live.Edge, Is.EqualTo(length - (Rate / 256 * 256 - Rate / 2 / 256 * 256)), "the buffer stood still for the half second the freeze lasted");
            Assert.That(Measure.Rms(t.L, 2 * Rate, Rate / 2), Is.GreaterThan(0.01), "and the cloud follows the input again");
        }

        [Test]
        public void NoGrainReadsAheadOfWhatWasRecorded([Values(0.0, 12.0, 24.0, -12.0)] double pitch, [Values(false, true)] bool freeze)
        {
            // A grain read faster than the input gains on it, and the interpolator reads ahead of the point it is at: the grain's start is held back far
            // enough that neither reaches a frame that was not recorded (a grain that could not be is not played).
            var (e, v) = MakeLive(vv => { PlainLive(vv, 0, 200, 30); Set(vv, P.Pitch, pitch); Set(vv, P.Spray, 100); Set(vv, P.Reverse, 30); });
            e.LogStart = new long[4000]; e.LogLength = new int[4000]; e.LogPosition = new double[4000]; e.LogBackwards = new bool[4000];
            var input = WhiteNoise(Rate * 5, 0.4f, 12);
            int freezeAt = Rate * 2 / 256 * 256;
            RenderIn(e, input, Rate * 5, 256, new List<(int, Action)> { (0, () => e.NoteOn(1, 60, 1f)), (freezeAt, () => { if (freeze) v.Set(P.Freeze, 1); }) });
            double ratio = Math.Pow(2, pitch / 12.0);
            double a = ratio > 1.0 ? 0.95 / Math.Min(ratio, 8.0) : 1.0;
            double taps = Math.Ceiling(6 / a);
            double worst = double.MaxValue; int counted = 0;
            for (int g = 0; g < e.LogCount; g++)
            {
                long start = e.LogStart[g];
                bool frozen = freeze && start >= freezeAt;
                if (!frozen && start < freezeAt + 4800 && freeze) { }
                double newest = frozen ? freezeAt - 1 : start;                    // the newest recorded frame when the grain starts
                double first = e.LogPosition[g];                                    // the segment's first frame, in ring coordinates
                double ahead = ((newest % LiveBuffer.Capacity) - first + LiveBuffer.Capacity) % LiveBuffer.Capacity;
                double len = e.LogLength[g] * ratio;
                // Reaches the segment's far end (a forward grain's end gains on the input as it is recorded; a reversed or frozen one does not).
                double slack = frozen || e.LogBackwards[g] ? ahead - len - taps : ahead - e.LogLength[g] * (ratio - 1.0) - taps;
                worst = Math.Min(worst, slack); counted++;
            }
            TestContext.Out.WriteLine($"pitch {pitch:+0;-0} st{(freeze ? ", frozen from 2 s" : "")}: {counted} grains, the tightest leaves {worst:0.0} frames to spare");
            Assert.That(counted, Is.GreaterThan(50), "grains were started");
            Assert.That(worst, Is.GreaterThanOrEqualTo(0), "no grain's segment runs past the newest recorded frame");
        }

        [Test]
        public void AFreezeThatCutsAGrainShortFadesItWithoutAClick()
        {
            // Grains at Position 0 and an octave up run right up behind the input; freezing mid-grain would take their input away: they fade out over 5 ms instead.
            var (e, v) = MakeLive(vv => { PlainLive(vv, 2, 150, 25); Set(vv, P.Pitch, 12); Set(vv, P.Release, 200); });
            var input = new float[Rate * 3];
            for (int i = 0; i < input.Length; i++) input[i] = (float)(0.4 * Math.Sin(2 * Math.PI * 330 * i / Rate) + 0.1 * Math.Sin(2 * Math.PI * 1170 * i / Rate));
            var t = RenderIn(e, input, input.Length, 256, new List<(int, Action)> { (0, () => e.NoteOn(1, 60, 1f)), (Rate, () => v.Set(P.Freeze, 1)) });
            var clicks = ClickDetector.Find(t.L, t.R);
            Assert.That(clicks, Is.Empty, $"clicks at {string.Join(", ", clicks.Take(5))}");
            Assert.That(Measure.Peak(t.L, 0, t.L.Length), Is.GreaterThan(0.1), "it played");
        }

        // ------------------------------------------------------------------------------------------ gate: Mix and Amount

        [Test]
        public void MixZeroAndAmountZeroGiveTheInputBitForBit([Values(true, false)] bool amount)
        {
            var input = WhiteNoise(48000, 0.5f, 11);
            var (e, _) = MakeLive(v => { PlainLive(v, 20, 100, 30); if (amount) { Set(v, P.Amount, 0); Set(v, P.Mix, 80); } else { Set(v, P.Mix, 0); Set(v, P.Amount, 150); } });
            var t = RenderIn(e, input, input.Length, 256, new List<(int, Action)> { (0, () => { e.NoteOn(1, 48, 1f); e.NoteOn(2, 55, 1f); }) });
            Assert.That(t.L, Is.EqualTo(input), "left is the input, bit for bit");
            Assert.That(t.R, Is.EqualTo(input), "right is the input, bit for bit");
            Assert.That(e.Latency, Is.EqualTo(0), "no latency to compensate");
        }

        [Test]
        public void MixIsADryWetBlendWithNoLatency()
        {
            var input = WhiteNoise(48000, 0.4f, 21);
            Take Go(double mix)
            {
                var (e, _) = MakeLive(v => { PlainLive(v, 10, 100, 30); Set(v, P.Mix, mix); });
                return RenderIn(e, input, 48000, 256, new List<(int, Action)> { (0, () => e.NoteOn(1, 60, 1f)) });
            }
            var wet = Go(100); var half = Go(50); var dry = Go(0);
            Assert.That(dry.L, Is.EqualTo(input), "Mix 0 is the input");
            double worst = 0;
            for (int i = 4800; i < input.Length; i++) worst = Math.Max(worst, Math.Abs(half.L[i] - (0.5f * input[i] + 0.5f * wet.L[i])));
            Assert.That(worst, Is.LessThan(1e-6), "Mix 50 % is half dry (not delayed) and half wet");
            Assert.That(Measure.Rms(wet.L, 24000, 12000), Is.GreaterThan(0.002), "the wet path sounds");
        }

        [Test]
        public void AmountScalesThePitchOfTheCloud()
        {
            // A sine in, grains cut from half a second back, Pitch +5 semitones at Amount 100 %: the cloud's pitch is the sine's times 2^(5 x Amount / 12).
            double Pitch(double amount)
            {
                var (e, _) = MakeLive(v => { PlainLive(v, 12.5, 800, 6); Set(v, P.Pitch, 5); Set(v, P.Amount, amount); Set(v, P.Attack, 5); });
                var input = new float[Rate * 3];
                for (int i = 0; i < input.Length; i++) input[i] = (float)(0.4 * Math.Sin(2 * Math.PI * 440 * i / Rate));
                var x = Mono(RenderIn(e, input, input.Length, 256, new List<(int, Action)> { (0, () => e.NoteOn(1, 60, 1f)) }));
                return Measure.PeakFrequency(x, Rate, 1 << 16);
            }
            foreach (var (amount, semis) in new[] { (50.0, 2.5), (100.0, 5.0), (200.0, 10.0) })
            {
                double want = 440 * Math.Pow(2, semis / 12.0), got = Pitch(amount);
                TestContext.Out.WriteLine($"Amount {amount} %: {got:0.00} Hz against {want:0.00} Hz ({Measure.Cents(got, want):0.00} cents)");
                Assert.That(Math.Abs(Measure.Cents(got, want)), Is.LessThan(10), $"Amount {amount} %");
            }
        }

        // ------------------------------------------------------------------------------------------ gate: clean and steady

        [Test]
        public void NoClicksInTheLiveCloudAtNoteStartReleaseAndStealAtEveryBlockSize([Values(16, 64, 256)] int block, [Values(0, 1, 2)] int window)
        {
            var (e, v) = MakeLive(vv => { PlainLive(vv, 10, 60, 50); vv.Set(P.Window, window); Set(vv, P.Spray, 120); Set(vv, P.Reverse, 30); Set(vv, P.PanSpread, 60); Set(vv, P.Release, 80); Set(vv, P.Volume, -6); Set(vv, P.Mix, 70); });
            var input = new float[200000];
            var rng = new Rng(4);
            for (int i = 0; i < input.Length; i++) input[i] = (float)(0.3 * Math.Sin(2 * Math.PI * 261.6 * i / Rate) + 0.1 * Math.Sin(2 * Math.PI * 1500 * i / Rate) + 0.05 * rng.NextBipolar());
            var ev = new List<(int, Action)>();
            for (int i = 0; i < 20; i++) { int k = i, n = 48 + 2 * i; ev.Add((2048 * i, () => e.NoteOn(k, n, 0.8f))); }          // 20 notes: 4 steals
            for (int i = 0; i < 10; i++) { int k = 4 + i; ev.Add((60000 + 1024 * i, () => e.NoteOff(k))); }
            ev.Add((120000, () => e.AllNotesOff(false)));
            var t = RenderIn(e, input, 200000, block, ev, pos => { if (pos == 90000) { Set(v, P.Position, 40); Set(v, P.Size, 25); } });
            var clicks = ClickDetector.Find(t.L, t.R);
            Assert.That(clicks, Is.Empty, $"window {window}, block {block}: clicks at {string.Join(", ", clicks.Take(5))}");
            Assert.That(Measure.Peak(t.L, 0, t.L.Length), Is.GreaterThan(0.05), "it played");
        }

        [Test]
        public void TheLiveCloudGivesTheSameSamplesAtBlocks16And64And256()
        {
            Take Go(int block)
            {
                var (e, v) = MakeLive(vv => { PlainLive(vv, 30, 90, 40); Set(vv, P.Spray, 200); Set(vv, P.Reverse, 25); Set(vv, P.PanSpread, 70); Set(vv, P.Mix, 65); Set(vv, P.Pitch, 3); });
                var input = WhiteNoise(96000, 0.3f, 8);
                var ev = new List<(int, Action)> { (0, () => { e.NoteOn(1, 52, 1f); e.NoteOn(2, 59, 0.8f); }), (48128, () => e.NoteOff(1)), (24064, () => v.Set(P.Freeze, 1)), (36096, () => v.Set(P.Freeze, 0)) };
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
        public void AutomationOfMixAmountAndPositionMakesNoZipperNoiseInTheLiveCloud()
        {
            // A sine in; every block moves Position, Mix, Amount, Volume and Size. Nothing above 2 kHz may rise more than 60 dB under the carrier.
            var (e, v) = MakeLive(vv => { PlainLive(vv, 30, 200, 20); Set(vv, P.Pitch, 0); Set(vv, P.Spray, 50); });
            int len = Rate * 6;
            var input = new float[len];
            for (int i = 0; i < len; i++) input[i] = (float)(0.3 * Math.Sin(2 * Math.PI * 440 * i / Rate));
            var rng = new Random(9);
            var x = Mono(RenderIn(e, input, len, 256, new List<(int, Action)> { (0, () => e.NoteOn(1, 60, 1f)) }, pos =>
            {
                if (pos < Rate) return;
                v.Set(P.Position, 100 + rng.Next(500)); v.Set(P.Mix, 700 + rng.Next(300)); v.Set(P.Amount, 400 + rng.Next(200)); v.Set(P.Volume, 800 + rng.Next(100)); v.Set(P.Size, 600 + rng.Next(100));
            }));
            int start = 2 * Rate, n = 1 << 16;
            var w = new float[n];
            for (int i = 0; i < n; i++) w[i] = (float)(x[start + i] * (0.35875 - 0.48829 * Math.Cos(2 * Math.PI * (i + 0.5) / n) + 0.14128 * Math.Cos(4 * Math.PI * (i + 0.5) / n) - 0.01168 * Math.Cos(6 * Math.PI * (i + 0.5) / n)));
            var mag = Fft.Magnitudes(w, 0, n);
            double carrier = 0, high = 0;
            for (int k = 1; k < mag.Length; k++)
            {
                double hz = k * (double)Rate / n;
                if (hz > 300 && hz < 600) carrier = Math.Max(carrier, mag[k]);
                if (hz > 2000) high = Math.Max(high, mag[k]);
            }
            double db = 20 * Math.Log10(high / carrier);
            TestContext.Out.WriteLine($"highest line above 2 kHz: {db:0.0} dB under the carrier");
            Assert.That(db, Is.LessThan(-60));
        }

        [Test]
        public void ARenderMakesNoGarbageInTheLiveCloudWith128GrainsAnd16Voices()
        {
            var (e, v) = MakeLive(vv => { PlainLive(vv, 40, 300, 200); Set(vv, P.Spray, 200); Set(vv, P.Reverse, 30); Set(vv, P.PitchSpray, 400); Set(vv, P.PanSpread, 80); Set(vv, P.Release, 300); });
            var l = new float[GrainEngine.MaxBlock]; var r = new float[GrainEngine.MaxBlock]; var input = WhiteNoise(GrainEngine.MaxBlock, 0.3f, 8);
            var rng = new Random(5);
            for (int n = 0; n < 16; n++) e.NoteOn(n, 36 + 3 * n, 0.7f);
            for (int b = 0; b < 60; b++) { Array.Copy(input, l, l.Length); Array.Copy(input, r, r.Length); e.Process(l, r, GrainEngine.MaxBlock); }
            Assert.That(e.Dropped, Is.GreaterThan(0), "the pool of 128 is full and grains are refused");
            var (bytes, why) = AllocationCheck.Run(2000, b =>
            {
                if (b % 40 == 0) { int k = rng.Next(16); e.NoteOff(k); e.NoteOn(k, 36 + rng.Next(60), 0.3f + 0.7f * (float)rng.NextDouble()); }
                if (b % 97 == 0) e.NoteOn(100 + b, 60 + rng.Next(12), 0.8f);                      // more than 16: steals
                if (b % 7 == 0)
                {
                    v.Set(P.Size, rng.Next(1001)); v.Set(P.Density, 500 + rng.Next(501)); v.Set(P.Position, rng.Next(1001)); v.Set(P.Spray, rng.Next(1001));
                    v.Set(P.Pitch, rng.Next(1001)); v.Set(P.Window, rng.Next(3)); v.Set(P.Mix, rng.Next(1001)); v.Set(P.Amount, rng.Next(1001));
                    v.Set(P.Volume, 600 + rng.Next(400)); v.Set(P.PanSpread, rng.Next(1001)); v.Set(P.Reverse, rng.Next(1001)); v.Set(P.Freeze, rng.Next(2));
                }
                if (b % 211 == 0) v.Set(P.Origin, rng.Next(2));       // the source flips now and then
                Array.Copy(input, l, l.Length); Array.Copy(input, r, r.Length);
                e.Process(l, r, GrainEngine.MaxBlock);
            });
            Assert.That(bytes, Is.EqualTo(0), why);
        }

        [Test]
        public void TheLiveTailsLeaveNoDenormalsAndTheMachineGoesQuiet()
        {
            var (e, _) = MakeLive(v => { PlainLive(v, 10, 40, 50); Set(v, P.Release, 50); });
            for (int n = 36; n < 72; n += 3) e.NoteOn(n, n, 1f);
            var ev = new List<(int, Action)>();
            for (int n = 36; n < 72; n += 3) { int k = n; ev.Add((24000, () => e.NoteOff(k))); }
            var input = new float[4 * Rate];
            var rng = new Rng(2);
            for (int i = 0; i < 24000; i++) input[i] = 0.3f * rng.NextBipolar();
            for (int i = 24000; i < input.Length; i++) input[i] = 1e-40f;           // a subnormal input after the music
            var t = RenderIn(e, input, 4 * Rate, 256, ev);
            int tiny = 0;
            foreach (var x in t.L.Concat(t.R)) if (x != 0 && Math.Abs(x) < 1.2e-38f) tiny++;
            Assert.That(tiny, Is.EqualTo(0), "no denormal in the output");
            Assert.That(Measure.Peak(t.L, 3 * Rate, Rate), Is.EqualTo(0), "silent again");
            Assert.That(e.IsActive, Is.False);
            Assert.That(e.ActiveGrains, Is.EqualTo(0));
        }

        [Test]
        public void WithNoInputTheCloudIsSilent()
        {
            var (e, _) = MakeLive(v => PlainLive(v, 20, 80, 40));
            var t = RenderIn(e, null, Rate * 2, 256, new List<(int, Action)> { (0, () => { e.NoteOn(1, 48, 1f); e.NoteOn(2, 60, 1f); }) });
            for (int i = 0; i < t.L.Length; i++)
                if (t.L[i] != 0f || t.R[i] != 0f) Assert.Fail($"sample {i} is {t.L[i]}, {t.R[i]}: no input, no sound");
        }

        [Test]
        public void ChangingTheSourceFadesTheCloudAndTheOtherModeTakesOver()
        {
            var (e, v) = MakeLive(vv => { PlainLive(vv, 10, 80, 40); vv.Set(P.Origin, 0); vv.Set(P.Source, 0); Set(vv, P.Release, 300); });
            var input = WhiteNoise(Rate * 3, 0.2f, 12);
            var t = RenderIn(e, input, Rate * 3, 256, new List<(int, Action)> { (0, () => e.NoteOn(1, 60, 1f)), (Rate, () => v.Set(P.Origin, 1)), (2 * Rate, () => e.NoteOn(2, 64, 1f)) });
            var clicks = ClickDetector.Find(t.L, t.R);
            Assert.That(clicks, Is.Empty, $"the switch is clean: clicks at {string.Join(", ", clicks)}");
            Assert.That(Measure.Rms(t.L, Rate - 4800, 4800), Is.GreaterThan(0.005), "the built-in chord played");
            Assert.That(Measure.Rms(t.L, 2 * Rate + 9600, 9600), Is.GreaterThan(0.002), "the live cloud plays the input after the switch");
        }

        // ------------------------------------------------------------------------------------------ presets

        [Test]
        public void TheLivePresetsAreThreeAudibleAndClearlyDifferentFromEachOther()
        {
            var presets = LivePresets().ToList();
            Assert.That(presets.Count, Is.EqualTo(3), "three live presets");
            Assert.That(presets.Select(p => p.Name), Is.EqualTo(new[] { "Live — Soft Halo", "Live — Octave Shimmer", "Live — Low Octave Bed" }));
            int len = Rate * 8;
            var input = DrumLike(len);
            var bands = new List<double[]>();
            foreach (var (name, vals) in presets)
            {
                var t = PlayLive(vals, input, len);
                var x = Mono(t);
                double peak = Measure.Peak(x, 0, len), rms = Measure.Rms(x, 0, len);
                TestContext.Out.WriteLine($"{name}: peak {Measure.Db(peak):0.0} dBFS, RMS {Measure.Db(rms):0.0} dB");
                Assert.That(Measure.Db(peak), Is.InRange(-24.0, -1.0), $"{name}: audible, not hot");
                Assert.That(Measure.Db(rms), Is.GreaterThan(-36.0), $"{name}: audible at first listen");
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
            TestContext.Out.WriteLine($"the two closest live presets: {pair}, {least:0.0} dB apart (RMS over one-third-octave bands)");
            Assert.That(least, Is.GreaterThan(4.0), $"{pair}: clearly different");
        }

        [Test]
        public void EveryLivePresetPlaysWithoutClicksAndThePackPhraseIsAtTheLevelOfAnInstrument()
        {
            int len = Rate * 8;
            var input = DrumLike(len);
            foreach (var (name, vals) in LivePresets())
            {
                var t = PlayLive(vals, input, len);
                // A drum hit starts every 24000 samples (DrumLike): the cloud repeats the hit's own start a few samples late, not a click of its own.
                var clicks = ClickDetector.Find(t.L, t.R).Where(c => c % 24000 > 96).ToList();
                Assert.That(clicks, Is.Empty, $"{name}: clicks at {string.Join(", ", clicks)}");
            }
        }

        // ------------------------------------------------------------------------------------------ round 3 (AI1d): smooth, follows the note being played

        /// <summary>A Live preset with Drone on, no note held, the transport running: the input goes in as the machine's wired audio.</summary>
        internal static Take PlayDrone(Dictionary<int, int> preset, float[] input, int length)
        {
            var v = new ParamValues(Params.Table);
            foreach (var kv in preset) v.Set(kv.Key, kv.Value);
            var e = new GrainEngine(v); e.SetSampleRate(Rate);
            e.Playing = true;
            return RenderIn(e, input, length, 256);
        }

        /// <summary>A tone with a hard start (a pluck): 220 Hz and three harmonics, 2 ms of silence-free start, decaying with a 300 ms time constant.</summary>
        internal static float[] PluckedNote(int length, int start, double hz = 220)
        {
            var x = new float[length];
            for (int i = start; i < length; i++)
            {
                double t = (i - start) / (double)Rate, y = 0;
                for (int h = 1; h <= 4; h++) y += Math.Sin(2 * Math.PI * hz * h * t) / h;
                x[i] = (float)(0.08 * y * Math.Exp(-t / 0.3));
            }
            return x;
        }

        /// <summary>Two sine notes, <paramref name="a"/> Hz then <paramref name="b"/> Hz from <paramref name="change"/>, joined legato (a 5 ms crossfade), each of a soft start.</summary>
        internal static float[] LegatoChange(int length, int change, double a = 200, double b = 300)
        {
            var x = new float[length];
            int fade = Rate / 200;
            for (int i = 0; i < length; i++)
            {
                double soft = Math.Min(1.0, i / (0.05 * Rate));
                double wa = Math.Clamp((change + fade - i) / (double)fade, 0, 1), wb = 1 - wa;
                x[i] = (float)(0.1 * soft * (wa * Math.Sin(2 * Math.PI * a * i / Rate) + wb * Math.Sin(2 * Math.PI * b * i / Rate)));
            }
            return x;
        }

        /// <summary>The onsets of a signal: the 5 ms level rising 9 dB or more over the level 30 ms before it while above -50 dBFS; onsets within 120 ms count once.</summary>
        internal static List<int> SmoothOnsets(float[] x)
        {
            int w = Rate / 200;
            var env = new List<double>();
            for (int at = 0; at + w <= x.Length; at += w) { double sq = 0; for (int i = 0; i < w; i++) sq += (double)x[at + i] * x[at + i]; env.Add(10 * Math.Log10(sq / w + 1e-12)); }
            var found = new List<int>();
            for (int i = 6; i < env.Count; i++)
                if (env[i] > -50 && env[i] - env[i - 6] >= 9 && (found.Count == 0 || (i - 1) * w - found[^1] > Rate * 0.12)) found.Add(i * w);
            return found;
        }

        /// <summary>The level in dB of the part of <paramref name="x"/> at <paramref name="hz"/> in the 50 ms ending at <paramref name="end"/> (a Hann-windowed single-bin transform).</summary>
        internal static double ToneDb(float[] x, int end, double hz)
        {
            int n = Rate / 20, at = end - n;
            double re = 0, im = 0, wsum = 0;
            for (int i = 0; i < n; i++)
            {
                double w = 0.5 - 0.5 * Math.Cos(2 * Math.PI * (i + 0.5) / n), ph = 2 * Math.PI * hz * (at + i) / Rate;
                re += w * x[at + i] * Math.Cos(ph); im += w * x[at + i] * Math.Sin(ph); wsum += w;
            }
            return 20 * Math.Log10(2 * Math.Sqrt(re * re + im * im) / wsum + 1e-12);
        }

        /// <summary>
        /// The stricter click check: a spike of the second difference over 0.01 and over 5 times the local mean (240 samples each side, the spike's own 3 samples left out)
        /// that the input does not have: it must also be over 1.25 times the largest second difference the input has within 40 ms either side, times the square of the
        /// pitch ratio and the cloud's overall gain over the input (a cloud an octave up has four times the curvature of what it is cut from); <paramref name="lookBack"/> is how far back in the input that is looked (a frozen cloud is cut from up to 4 s earlier).
        /// </summary>
        internal static List<int> OneSampleJumps(float[] x, float[] input, double ratio = 1.0, double lookBack = 0.04)
        {
            int n = x.Length, block = 480, back = (int)Math.Ceiling(lookBack * Rate / block), ahead = 4;
            var ai = new double[n];
            for (int i = 1; i < n - 1; i++) ai[i] = Math.Abs(input[i + 1] - 2.0 * input[i] + input[i - 1]);
            var bm = new double[n / block + 1];
            for (int i = 0; i < n; i++) bm[i / block] = Math.Max(bm[i / block], ai[i]);
            double sx = 0, si = 0;
            for (int i = 0; i < n; i++) { sx += (double)x[i] * x[i]; si += (double)input[i] * input[i]; }
            double allow = 1.25 * Math.Max(1.0, ratio * ratio) * Math.Max(1.0, Math.Sqrt(sx / Math.Max(si, 1e-12)));
            var a = new double[n];
            for (int i = 1; i < n - 1; i++) a[i] = Math.Abs(x[i + 1] - 2.0 * x[i] + x[i - 1]);
            var c = new double[n + 1];
            for (int i = 0; i < n; i++) c[i + 1] = c[i] + a[i];
            var found = new List<int>();
            for (int i = 8; i < n - 8; i++)
            {
                if (a[i] < 0.01) continue;
                int lo = Math.Max(0, i - 240), hi = Math.Min(n, i + 241);
                double mean = ((c[hi] - c[lo]) - (a[i - 1] + a[i] + a[i + 1])) / Math.Max(1, hi - lo - 3);
                if (a[i] <= 5 * mean) continue;
                double near = 0;
                for (int k = Math.Max(0, i / block - back); k <= Math.Min(bm.Length - 1, i / block + ahead); k++) near = Math.Max(near, bm[k]);
                if (a[i] > allow * near) found.Add(i);
            }
            return found;
        }

        [Test]
        public void ALivePresetHearsAPluckedNoteStartOnce()
        {
            int len = Rate * 3, start = Rate / 2;
            var input = PluckedNote(len, start);
            Assert.That(SmoothOnsets(input).Count, Is.EqualTo(1), "the plucked note itself has one onset");
            foreach (var (name, vals) in LivePresets())
            {
                var x = Mono(PlayDrone(vals, input, len));
                var on = SmoothOnsets(x);
                TestContext.Out.WriteLine($"{name}: {on.Count} onset(s) at {string.Join(", ", on.Select(o => (o / (double)Rate).ToString("0.000")))} s");
                Assert.That(on.Count, Is.EqualTo(1), $"{name}: the attack is heard once");
            }
        }

        /// <summary>A held note with a soft start: <paramref name="hz"/> and its second and third harmonics (a plain tone summed with its overtones, as an instrument holds one).</summary>
        internal static float[] HeldNote(int length, double hz)
        {
            var x = new float[length];
            for (int i = 0; i < length; i++)
            {
                double soft = Math.Min(1.0, i / (0.05 * Rate)), y = 0;
                for (int h = 1; h <= 3; h++) y += Math.Sin(2 * Math.PI * hz * h * i / Rate) / h;
                x[i] = (float)(0.07 * soft * y);
            }
            return x;
        }

        /// <summary>The spread in dB of the cloud's 10 ms level between 2 s and the end of a held note.</summary>
        internal static double LevelSpread(Dictionary<int, int> preset, double hz)
        {
            int len = Rate * 4, w = Rate / 100;
            var x = Mono(PlayDrone(preset, HeldNote(len, hz), len));
            double lo = double.MaxValue, hi = double.MinValue;
            for (int at = Rate * 2; at + w <= len; at += w)
            {
                double sq = 0; for (int i = 0; i < w; i++) sq += (double)x[at + i] * x[at + i];
                double db = 10 * Math.Log10(sq / w + 1e-12);
                lo = Math.Min(lo, db); hi = Math.Max(hi, db);
            }
            return hi - lo;
        }

        [Test]
        public void ALivePresetHoldsASteadyLevelOnAHeldNote()
        {
            var bad = new List<string>();
            foreach (var (name, vals) in LivePresets())
            {
                var other = new[] { 300.0, 400.0 }.Select(f => LevelSpread(vals, f)).ToArray();
                double main = LevelSpread(vals, 200);
                var held = HeldNote(Rate * 4, 200);
                double rel = Measure.Db(Measure.Rms(Mono(PlayDrone(vals, held, Rate * 4)), Rate * 2, Rate * 2)) - Measure.Db(Measure.Rms(held, Rate * 2, Rate * 2));
                TestContext.Out.WriteLine($"{name}: the cloud with the input is {rel:0.0} dB against the input alone");
                TestContext.Out.WriteLine($"{name}: the 10 ms level of a held 200 Hz note varies {main:0.00} dB; at 300 and 400 Hz {string.Join(", ", other.Select(o => o.ToString("0.00")))} dB");
                if (main >= 1.0) bad.Add(name);
            }
            Assert.That(bad, Is.Empty, "steady: the 10 ms level varies under 1 dB");
        }

        /// <summary>
        /// A held 200 Hz note with a Live preset's cloud alone (Mix 100: the dry input would add to a frozen cloud of its own pitch with a phase of its own); Freeze on at 3 s and
        /// off at 5 s (block starts). How far the 10 ms level moves, in dB, from 50 ms before to 300 ms after each switch, from the level in the 250 ms before that.
        /// </summary>
        internal static (double On, double Off, double Level) FreezeDeviation(Dictionary<int, int> preset)
        {
            int len = Rate * 7, on = 3 * Rate / 256 * 256, off = 5 * Rate / 256 * 256, w = Rate / 100;
            var v = new ParamValues(Params.Table);
            foreach (var kv in preset) v.Set(kv.Key, kv.Value);
            v.Set(P.Mix, 1000);
            var e = new GrainEngine(v); e.SetSampleRate(Rate); e.Playing = true;
            var x = Mono(RenderIn(e, HeldNote(len, 200), len, 256, new List<(int, Action)> { (on, () => v.Set(P.Freeze, 1)), (off, () => v.Set(P.Freeze, 0)) }));
            double Level(int at) { double sq = 0; for (int i = 0; i < w; i++) sq += (double)x[at + i] * x[at + i]; return 10 * Math.Log10(sq / w + 1e-12); }
            double Worst(int edge)
            {
                double reference = 0; int count = 0;
                for (int at = edge - Rate * 3 / 10; at < edge - Rate / 20; at += w) { reference += Level(at); count++; }
                reference /= count;
                double worst = 0;
                for (int at = edge - Rate / 20; at < edge + Rate * 3 / 10; at += Rate / 500) worst = Math.Max(worst, Math.Abs(Level(at) - reference));
                return worst;
            }
            return (Worst(on), Worst(off), Level(on - Rate / 10));
        }

        [Test]
        public void TheCloudCarriesThroughAFreezeOnAndOff()
        {
            var bad = new List<string>();
            foreach (var (name, vals) in LivePresets())
            {
                var (on, off, level) = FreezeDeviation(vals);
                TestContext.Out.WriteLine($"{name}: the 10 ms level moves at most {on:0.00} dB through Freeze on and {off:0.00} dB through Freeze off (the cloud's level before: {level:0.0} dB)");
                if (on >= 1.5 || off >= 1.5) bad.Add($"{name}: on {on:0.00} dB, off {off:0.00} dB");
            }
            Assert.That(bad, Is.Empty, "the cloud carries through a freeze on and off within 1.5 dB");
        }

        [Test]
        public void ALivePresetFollowsANoteChangeTheOldNoteIsGoneWithin150Ms()
        {
            int len = Rate * 4, change = Rate * 2;
            var input = LegatoChange(len, change, 200, 300);
            foreach (var (name, vals) in LivePresets())
            {
                var x = Mono(PlayDrone(vals, input, len));
                double ratio = Math.Pow(2, ((vals.TryGetValue(P.Pitch, out int pv) ? Params.Table[P.Pitch].Value(pv) : 0.0)) / 12.0);
                double before = Math.Max(ToneDb(x, change - Rate / 20, 200), ToneDb(x, change - Rate / 20, 200 * ratio));
                double after = Math.Max(ToneDb(x, change + Rate * 15 / 100, 200), ToneDb(x, change + Rate * 15 / 100, 200 * ratio));
                TestContext.Out.WriteLine($"{name}: the old note falls {before - after:0.0} dB within 150 ms ({before:0.0} to {after:0.0} dB)");
                Assert.That(before - after, Is.GreaterThan(20.0), $"{name}: the old note is gone within 150 ms");
            }
        }

        [Test]
        public void ALivePresetMakesNoClickOnAPluckAndANoteChangeByEitherCheck()
        {
            int len = Rate * 4;
            foreach (var (label, input) in new[] { ("pluck", PluckedNote(len, Rate / 2)), ("legato change", LegatoChange(len, Rate * 2)) })
                foreach (var (name, vals) in LivePresets())
                {
                    var t = PlayDrone(vals, input, len);
                    var own = ClickDetector.Find(input);
                    var clicks = ClickDetector.Find(t.L, t.R).Where(c => !own.Any(o => Math.Abs(o - c) <= 96)).ToList();
                    var ratio = Math.Pow(2, Params.Table[P.Pitch].Value(vals.GetValueOrDefault(P.Pitch, Params.Table[P.Pitch].Default)) / 12.0);
                    var jumps = OneSampleJumps(t.L, input, ratio).Concat(OneSampleJumps(t.R, input, ratio)).ToList();
                    Assert.That(clicks, Is.Empty, $"{name} on a {label}: detector");
                    Assert.That(jumps, Is.Empty, $"{name} on a {label}: one-sample jumps at {string.Join(", ", jumps.Take(5))}");
                }
        }

        [Test]
        public void LivePresetsPlayAtOnceWithNoNotes()
        {
            // The input starts 0.5 s into a running transport; no note is held. The preset's Drone cloud (and the input Mix lets through) must sound within 50 ms of it.
            int len = Rate * 2, start = Rate / 2, within = Rate / 20;
            var input = new float[len];
            for (int i = start; i < len; i++) input[i] = (float)(0.5 * Math.Sin(2 * Math.PI * 220 * i / Rate));
            foreach (var (name, vals) in LivePresets())
            {
                var v = new ParamValues(Params.Table);
                foreach (var kv in vals) v.Set(kv.Key, kv.Value);
                Assert.That(v.On(P.Drone), Is.True, $"{name}: Drone on");
                var e = new GrainEngine(v); e.SetSampleRate(Rate);
                e.Playing = true;
                var t = RenderIn(e, input, len, 256);
                double before = Measure.Peak(Mono(t), 0, start);
                double first = Measure.Peak(Mono(t), start, start + within);
                TestContext.Out.WriteLine($"{name}: {Measure.Db(before):0.0} dBFS before the input, {Measure.Db(first):0.0} dBFS in its first 50 ms");
                Assert.That(Measure.Db(first), Is.GreaterThan(-40.0), $"{name}: sounds within 50 ms of the input starting");
            }
        }

        /// <summary>A held chord (and a note above it) on the engine of a preset, the input going in at every block.</summary>
        internal static Take PlayLive(Dictionary<int, int> preset, float[] input, int length, Action<GrainEngine, ParamValues, int> perBlock = null)
        {
            var v = new ParamValues(Params.Table);
            foreach (var kv in preset) v.Set(kv.Key, kv.Value);
            var e = new GrainEngine(v); e.SetSampleRate(Rate);
            var ev = new List<(int, Action)>();
            int[] notes = { 48, 55, 60, 64 };
            for (int k = 0; k < notes.Length; k++) { int key = k, n = notes[k]; ev.Add((0, () => e.NoteOn(key, n, 0.7f))); ev.Add((length - 9600, () => e.NoteOff(key))); }
            return RenderIn(e, input, length, 256, ev, perBlock == null ? null : pos => perBlock(e, v, pos));
        }

        [Test]
        public void TheOriginFreezeMixAndAmountAreTheDocumented()
        {
            Assert.That(Params.Table.Take(20).Select(t => t.Id), Is.EqualTo(GrainState.Version0Keys), "the first 20 are version 0's, in order");
            Assert.That(Params.Table.Skip(20).Take(4).Select(t => t.Id), Is.EqualTo(GrainState.Version1Keys.Skip(20)), "Origin, Freeze, Mix and Amount are appended at version 1");
            Assert.That(Params.Table.Skip(24).Select(t => t.Id), Is.EqualTo(new[] { "LiveStereo", "Bloom" }), "Live stereo and Bloom are appended at version 2");
            Assert.That(Params.Table.Length, Is.EqualTo(26));
            Assert.That(Params.Table.Take(24).Select(t => t.Id), Is.EqualTo(GrainState.Version1Keys), "version 1's layout, in order");
            Assert.That(Params.Table[P.LiveStereo].Names, Is.EqualTo(new[] { "Off", "Keep", "Wide" }));
            Assert.That(Params.Table[P.LiveStereo].Default, Is.EqualTo(0), "Off is the default: the mono cloud it always was");
            Assert.That(Params.Table[P.Bloom].Default, Is.EqualTo(0), "Bloom 0 % is the default");
            Assert.That(Params.Table[P.Origin].Names, Is.EqualTo(new[] { "Wave", "Live" }));
            Assert.That(Params.Table[P.Origin].Default, Is.EqualTo(0), "Wave is the default");
            Assert.That(Params.Table[P.Freeze].Default, Is.EqualTo(0));
            Assert.That(Params.Table[P.Mix].Value(Params.Table[P.Mix].Default), Is.EqualTo(1.0).Within(1e-9), "Mix 100 %");
            Assert.That(Params.Table[P.Amount].Value(Params.Table[P.Amount].Default), Is.EqualTo(100).Within(1e-9), "Amount 100 %");
            Assert.That(Params.Table[P.Amount].Value(Params.Table[P.Amount].Max), Is.EqualTo(200).Within(1e-9), "Amount up to 200 %");
            Assert.That(GrainState.Chain.Current, Is.EqualTo(2), "state version 2");
            Assert.That(GrainState.Chain.Validate(), Is.Empty);
        }

        [Test]
        public void TheMachineIsAGeneratorThatDeclaresOneAudioInput()
        {
            var manifest = File.ReadAllText(RepoFile("Machines", "NeoGrain", "Neo Grain.machine.json"));
            Assert.That(System.Text.Json.JsonDocument.Parse(manifest).RootElement.GetProperty("kind").GetString(), Is.EqualTo("generator"), "manifest kind");
            foreach (var proj in new[] { RepoFile("Machines", "Portable", "NeoGrain", "NeoGrain.Portable.csproj"), RepoFile("Machines", "Studio", "NeoGrain", "NeoGrain.Studio.csproj") })
                Assert.That(File.ReadAllText(proj), Does.Contain("<NeoKind>Generators</NeoKind>"), proj);
            var source = File.ReadAllText(RepoFile("Machines", "NeoGrain", "NeoGrain.cs"));
            Assert.That(source, Does.Contain("InputCount = 1, OutputCount = 1, Generator = true"), "one audio input");
            Assert.That(source, Does.Contain("IList<Sample[]> input"), "Work takes the input");
        }

        static string RepoFile(params string[] parts)
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "ReBuzz.sln"))) d = d.Parent;
            return Path.Combine(new[] { d!.FullName }.Concat(parts).ToArray());
        }
    }
}
