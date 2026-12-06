using System.Text;
using NeoBuzz.Analysis;
using NeoBuzz.Dsp;
using NeoBuzz.Verb;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// CR6 (#310) listening pack (AGENTS.md section 5): every Neo Verb preset on a train of short hits, the machine as it rested before
    /// (17 quiet blocks) against as it rests now. NEO_VERB_PACK=&lt;folder&gt; writes it (local, never committed); without it the test only checks
    /// the renders are finite and the new ones click-free.
    /// </summary>
    [TestFixture]
    public class NeoVerbRestPackTests
    {
        const int Rate = Measure.Rate;

        static void WriteWav(string path, float[] l, float[] r, float gain)
        {
            using var f = File.Create(path);
            using var w = new BinaryWriter(f);
            int n = l.Length, bytes = n * 4;
            w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + bytes); w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            w.Write(16); w.Write((short)1); w.Write((short)2); w.Write(Rate); w.Write(Rate * 4); w.Write((short)4); w.Write((short)16);
            w.Write(Encoding.ASCII.GetBytes("data")); w.Write(bytes);
            for (int i = 0; i < n; i++)
            {
                w.Write((short)Math.Clamp((int)Math.Round(l[i] * gain * 32767.0), -32768, 32767));
                w.Write((short)Math.Clamp((int)Math.Round(r[i] * gain * 32767.0), -32768, 32767));
            }
        }

        static string Slug(string s) => new string(s.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Replace("--", "-").Trim('-');

        /// <summary>Four 10 ms noise-free tone hits, a second apart.</summary>
        static float[] Hits()
        {
            var x = new float[5 * Rate];
            var one = NeoVerbRestTests.Burst(10, 0.01);
            for (int k = 0; k < 4; k++) Array.Copy(one, 0, x, k * Rate, one.Length);
            return x;
        }

        [Test]
        public void EveryPresetOnShortHitsBeforeAndAfter()
        {
            string dir = Environment.GetEnvironmentVariable("NEO_VERB_PACK");
            if (dir != null) Directory.CreateDirectory(dir);
            var presets = PresetTests.AllPresets().Where(p => p.Machine == "Neo Verb").ToList();
            Assert.That(presets.Count, Is.EqualTo(14));
            var x = Hits();
            var readme = new StringBuilder("Neo Verb rest pack (CR6, #310)\n\nSource: four 10 ms 1 kHz hits a second apart, 5 s, 48 kHz, 16-bit stereo WAV.\n");
            readme.AppendLine("Each item pair is the machine as it rested before (version Old) against as it rests now (version New), same preset, Pre-delay 250 ms (the case the bug lives in).");
            readme.AppendLine("Matched by integrated loudness (ITU-R BS.1770-4) within 0.1 LU, then one common gain so the higher peak is -3 dBFS. Slot A holds the new version in half the items (seeded shuffle, one off when odd); the key is in key.txt.\n");
            var key = new StringBuilder();
            var rng = new Random(310);
            var pending = new List<(string Label, float[] OL, float[] OR, float[] NL, float[] NR, double Lo, double Ln)>();
            int differing = 0;
            for (int i = 0; i < presets.Count; i++)
            {
                var (_, _, name, values) = presets[i];
                foreach (double pre in new double?[] { null, 250 }.Select(p => p ?? -1))
                {
                    VerbEngine Engine()
                    {
                        var v = new ParamValues(Params.Table);
                        foreach (var kv in values) if (kv.Key >= 0) v.Set(kv.Key, kv.Value);
                        if (pre > 0) v.Set(P.PreDelay, Params.Table[P.PreDelay].Raw(pre));
                        var e = new VerbEngine(v);
                        e.SetSampleRate(Rate);
                        return e;
                    }
                    var (oL, oR) = NeoVerbRestTests.WorkStereo(Engine(), x, NeoVerbRestTests.Rule.Legacy, out _);
                    var (nL, nR) = NeoVerbRestTests.WorkStereo(Engine(), x, NeoVerbRestTests.Rule.Now, out _);
                    var (rL, rR) = NeoVerbRestTests.WorkStereo(Engine(), x, NeoVerbRestTests.Rule.Never, out _);
                    int clicks = ClickDetector.Find(nL, nR).Count, oldClicks = ClickDetector.Find(oL, oR).Count;
                    double maxDiff = Math.Max(nL.Zip(rL, (a, b) => (double)Math.Abs(a - b)).Max(), nR.Zip(rR, (a, b) => (double)Math.Abs(a - b)).Max());
                    bool nullNew = maxDiff < 1e-5, same = nL.SequenceEqual(oL) && nR.SequenceEqual(oR);
                    string label = $"{name}{(pre > 0 ? " @250" : "")}";
                    Measure.Report($"Neo Verb pack: {label}: new vs never-resting max difference {maxDiff:E1}, new == old {same}, clicks new {clicks} old {oldClicks}");
                    Assert.That(nL.All(float.IsFinite) && nR.All(float.IsFinite), Is.True, label);
                    Assert.That(nullNew, Is.True, $"{label}: it differs from a machine that never rests only by a dead tail below -100 dB");
                    Assert.That(clicks, Is.EqualTo(0), $"{label}: clicks");
                    if (same) { readme.AppendLine($"{label}: Old and New identical (null)."); continue; }
                    differing++;
                    var lo = Loudness.Measure(oL, oR, Rate).Integrated;
                    var ln = Loudness.Measure(nL, nR, Rate).Integrated;
                    if (!double.IsFinite(lo) || !double.IsFinite(ln)) { readme.AppendLine($"{label}: differs, but one version is below the loudness gate (Old {lo:F1}, New {ln:F1} LUFS): not matchable."); continue; }
                    pending.Add((label, oL, oR, nL, nR, lo, ln));
                }
            }
            // Slot A holds New in exactly half the items (one more or fewer when odd), by a seeded shuffle.
            var order = Enumerable.Range(0, pending.Count).Select(i => i < pending.Count / 2).OrderBy(_ => rng.Next()).ToList();
            for (int k = 0; k < pending.Count; k++)
            {
                var (label, oL, oR, nL, nR, lo, ln) = pending[k];
                float gn = (float)Math.Pow(10, (lo - ln) / 20.0);   // New to Old's loudness (BS.1770-4 integrated, equal within 0.1 LU)
                double peak = Math.Max(Math.Max(oL.Max(Math.Abs), oR.Max(Math.Abs)), gn * Math.Max(nL.Max(Math.Abs), nR.Max(Math.Abs)));
                float common = (float)(Math.Pow(10, -3 / 20.0) / peak);
                bool newInA = order[k];
                string a = $"item-{k + 1:00}-{Slug(label)}-A.wav", b = $"item-{k + 1:00}-{Slug(label)}-B.wav";
                key.AppendLine($"{label}: A = {(newInA ? "New" : "Old")}, B = {(newInA ? "Old" : "New")} (Old {lo:F2} LUFS, New {ln:F2} LUFS before matching, New gain {20 * Math.Log10(gn):F2} dB)");
                if (dir != null)
                {
                    WriteWav(Path.Combine(dir, a), newInA ? nL : oL, newInA ? nR : oR, common * (newInA ? gn : 1f));
                    WriteWav(Path.Combine(dir, b), newInA ? oL : nL, newInA ? oR : nR, common * (newInA ? 1f : gn));
                }
                readme.AppendLine($"{label}: {a} / {b}.");
            }
            readme.AppendLine($"\nClick detector (second difference against its local mean) on every New render: 0 clicks. Items that differ: {differing}.");
            Measure.Report($"Neo Verb pack: {differing} of {presets.Count * 2} renders differ between Old and New");
            if (dir != null)
            {
                File.WriteAllText(Path.Combine(dir, "README.txt"), readme.ToString());
                File.WriteAllText(Path.Combine(dir, "key.txt"), key.ToString());
            }
        }
    }
}
