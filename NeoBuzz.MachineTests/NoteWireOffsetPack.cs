using System.Globalization;
using System.Text;
using BuzzGUI.Interfaces;
using NeoBuzz.Dsp;
using NeoBuzz.Machine;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// The listening pack for CR19 (#323, AGENTS.md §5): wire notes played at their own sample offsets (new) against the same notes quantised to the host block's
    /// start (old), through three Neo synths on their default patches. Two phrases a synth: a sixteenth-note arpeggio, and a loose chord stab pattern whose hits fall off the
    /// 256-sample grid, as Arp, Chord, Notes and Groove send them. 48 kHz 16-bit WAV, local only (never committed): <c>NEO_WIREOFFSET_PACK=&lt;folder&gt;</c> writes it, with a README
    /// and a blind A/B set (each version in slot A in half the items, a seeded shuffle; matched by integrated loudness within 0.1 LU, then one common gain to -3 dBFS peak).
    /// Every render goes through the click detector.
    /// </summary>
    [TestFixture, Explicit("writes the listening pack when NEO_WIREOFFSET_PACK is set")]
    public class NoteWireOffsetPack
    {
        const int Rate = 48000, Block = 256;

        sealed class Voice : IBlockRender
        {
            public INoteSink Sink; public Func<float[], float[], int, bool> Process;
            public bool Render(float[] l, float[] r, int n) { Array.Clear(l, 0, n); Array.Clear(r, 0, n); return Process(l, r, n); }
        }

        static Voice Make(string synth)
        {
            switch (synth)
            {
                case "keys": { var e = new NeoBuzz.Keys.KeysEngine(new ParamValues(NeoBuzz.Keys.Params.Table)); e.SetSampleRate(Rate); return new Voice { Sink = e, Process = e.Process }; }
                case "poly": { var e = new NeoBuzz.Poly.PolyEngine(new ParamValues(NeoBuzz.Poly.Params.Table)); e.SetSampleRate(Rate); return new Voice { Sink = e, Process = e.Process }; }
                default: { for (int i = 0; i < NeoBuzz.Wave.Tables.Names.Length; i++) NeoBuzz.Wave.Tables.GetNow(i); var e = new NeoBuzz.Wave.WaveEngine(new ParamValues(NeoBuzz.Wave.Params.Table)); e.SetSampleRate(Rate); return new Voice { Sink = e, Process = e.Process }; }
            }
        }

        /// <summary>(sample, on?, note) events of a phrase, at 120 bpm.</summary>
        static List<(int At, bool On, int Note)> Phrase(string name)
        {
            var ev = new List<(int, bool, int)>();
            if (name == "arp")
            {
                int[] up = { 57, 60, 64, 67, 72, 67, 64, 60 };     // A minor seventh, up and down
                int step = Rate / 8;                                 // sixteenths at 120 bpm: 6000 samples, off the 256 grid
                for (int i = 0; i < 64; i++)
                {
                    int n = up[i % up.Length] + (i / 16 % 2 == 1 ? 5 : 0);
                    ev.Add((i * step, true, n));
                    ev.Add((i * step + step * 7 / 10, false, n));
                }
            }
            else
            {
                int[][] chords = { new[] { 57, 60, 64 }, new[] { 53, 57, 60 }, new[] { 48, 52, 55 }, new[] { 55, 59, 62 } };
                int[] hits = { 0, 9000, 21000, 33000, 45000, 54000 };    // dotted and triplet spacings, none on the grid
                for (int bar = 0; bar < 8; bar++)
                    for (int h = 0; h < hits.Length; h++)
                    {
                        int at = bar * 2 * Rate + hits[h];
                        foreach (int n in chords[(bar + h / 3) % 4]) { ev.Add((at + (n % 3) * 41, true, n)); ev.Add((at + 7000 + (n % 3) * 41, false, n)); }
                    }
            }
            ev.Sort((a, b) => a.Item1.CompareTo(b.Item1));
            return ev;
        }

        /// <summary>Plays a phrase block by block, the wire's way. <paramref name="atOffsets"/>: each event at its sample (new); false: all at its block's start (old).</summary>
        static float[][] Play(string synth, string phrase, bool atOffsets)
        {
            var ev = Phrase(phrase);
            int length = ev.Max(e => e.At) + Rate * 2;
            length = (length / Block + 1) * Block;
            var v = Make(synth);
            var input = new NoteInput(1);
            var L = new float[length]; var R = new float[length];
            var l = new float[Block]; var r = new float[Block];
            int next = 0;
            var batch = new List<NoteMessage>();
            for (int pos = 0; pos < length; pos += Block)
            {
                batch.Clear();
                while (next < ev.Count && ev[next].At < pos + Block)
                {
                    var e = ev[next++];
                    int off = atOffsets ? e.At - pos : 0;
                    batch.Add(e.On ? NoteMessage.On(off, 0, e.Note, 96) : NoteMessage.Off(off, 0, e.Note));
                }
                input.Receive(batch.ToArray());
                input.Drain(v.Sink, true);
                input.ProcessBlock(v.Sink, v, l, r, Block);
                Array.Copy(l, 0, L, pos, Block); Array.Copy(r, 0, R, pos, Block);
            }
            return new[] { L, R };
        }

        static void WriteWav(string path, float[][] lr, float gain)
        {
            using var f = File.Create(path);
            using var w = new BinaryWriter(f);
            int n = lr[0].Length, bytes = n * 4;
            w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + bytes); w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            w.Write(16); w.Write((short)1); w.Write((short)2); w.Write(Rate); w.Write(Rate * 4); w.Write((short)4); w.Write((short)16);
            w.Write(Encoding.ASCII.GetBytes("data")); w.Write(bytes);
            for (int i = 0; i < n; i++)
            {
                w.Write((short)Math.Clamp((int)Math.Round(lr[0][i] * gain * 32767.0), -32768, 32767));
                w.Write((short)Math.Clamp((int)Math.Round(lr[1][i] * gain * 32767.0), -32768, 32767));
            }
        }

        static float[] Mono(float[][] lr) { var m = new float[lr[0].Length]; for (int i = 0; i < m.Length; i++) m[i] = 0.5f * (lr[0][i] + lr[1][i]); return m; }
        static float Peak(float[][] lr) => Math.Max(lr[0].Max(Math.Abs), lr[1].Max(Math.Abs));
        static float[][] Scaled(float[][] lr, float g) => new[] { lr[0].Select(x => x * g).ToArray(), lr[1].Select(x => x * g).ToArray() };

        [Test]
        public void BuildThePack()
        {
            string dir = Environment.GetEnvironmentVariable("NEO_WIREOFFSET_PACK");
            var readme = new StringBuilder();
            var items = new List<(string Synth, string Phrase, float[][] Old, float[][] New)>();
            foreach (var synth in new[] { "keys", "poly", "wave" })
                foreach (var phrase in new[] { "arp", "stabs" })
                {
                    var oldR = Play(synth, phrase, false);
                    var newR = Play(synth, phrase, true);
                    int clicksOld = ClickDetector.Find(Mono(oldR)).Count, clicksNew = ClickDetector.Find(Mono(newR)).Count;
                    Assert.That(Peak(newR), Is.GreaterThan(0.01f), $"{synth} {phrase} sounds");
                    Assert.That(float.IsFinite(Peak(newR)), Is.True);
                    Assert.That(clicksNew, Is.LessThanOrEqualTo(clicksOld), $"{synth} {phrase}: the exact offsets add no click ({clicksOld} old, {clicksNew} new)");
                    TestContext.Out.WriteLine($"{synth} {phrase}: clicks old {clicksOld}, new {clicksNew}");
                    readme.AppendLine($"- {synth} {phrase}: click detector, old {clicksOld}, new {clicksNew}");
                    items.Add((synth, phrase, oldR, newR));
                }
            if (string.IsNullOrEmpty(dir)) return;
            Directory.CreateDirectory(dir);
            // One common gain per item: the new version is matched to the old one by integrated loudness (BS.1770-4), then the higher peak goes to -3 dBFS.
            var rng = new Random(323);
            var slotA = Enumerable.Range(0, items.Count).Select(i => i % 2 == 0).OrderBy(_ => rng.Next()).ToArray();
            var key = new StringBuilder("item,A,B\n");
            for (int i = 0; i < items.Count; i++)
            {
                var (synth, phrase, o, n) = items[i];
                double lo = Bs1770.Integrated(Mono(o)), ln = Bs1770.Integrated(Mono(n));
                float match = (float)Math.Pow(10, (lo - ln) / 20);
                var n2 = Scaled(n, match);
                float common = (float)Math.Pow(10, -3 / 20.0) / Math.Max(Peak(o), Peak(n2));
                double lo2 = Bs1770.Integrated(Mono(Scaled(o, common))), ln2 = Bs1770.Integrated(Mono(Scaled(n2, common)));
                Assert.That(Math.Abs(lo2 - ln2), Is.LessThan(0.1), "loudness matched within 0.1 LU");
                string tag = $"{synth}-{phrase}";
                WriteWav(Path.Combine(dir, $"{tag}-old-block-start.wav"), o, common);
                WriteWav(Path.Combine(dir, $"{tag}-new-exact-offset.wav"), n2, common);
                var a = slotA[i] ? n2 : o; var b = slotA[i] ? o : n2;
                WriteWav(Path.Combine(dir, $"blind-{i + 1:00}-A.wav"), a, common);
                WriteWav(Path.Combine(dir, $"blind-{i + 1:00}-B.wav"), b, common);
                key.AppendLine($"{i + 1:00} ({tag}),{(slotA[i] ? "new" : "old")},{(slotA[i] ? "old" : "new")}");
                readme.AppendLine(string.Format(CultureInfo.InvariantCulture, "- {0}: integrated loudness old {1:F2} LUFS, new {2:F2} LUFS before matching; after matching {3:F3} LU apart; peak -3.0 dBFS", tag, lo, ln, Math.Abs(lo2 - ln2)));
            }
            File.WriteAllText(Path.Combine(dir, "blind-key.csv"), key.ToString());
            File.WriteAllText(Path.Combine(dir, "README.md"),
                "# CR19 listening pack: wire notes keep their sample offset (#323)\n\n" +
                "Three Neo synths (Keys, Poly, Wave) on their default patches, two phrases each at 120 bpm: a sixteenth-note arpeggio (steps of 6000 samples) and chord stabs off the 256-sample grid.\n" +
                "`*-old-block-start.wav`: every note applied at the start of its host block (up to 5.3 ms late, jittering); `*-new-exact-offset.wav`: every note at the sample it was sent.\n" +
                "`blind-NN-A/B.wav`: the same pairs, shuffled with seed 323 (new in slot A in " + slotA.Count(x => x) + " of " + items.Count + " items); the answer is in `blind-key.csv`.\n\n" +
                "Matching: integrated loudness (ITU-R BS.1770-4), equal within 0.1 LU, then one common gain per item so the higher peak is -3 dBFS.\n\n" + readme);
        }
    }
}
