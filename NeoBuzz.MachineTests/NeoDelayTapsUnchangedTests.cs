using System.Security.Cryptography;
using NeoBuzz.Delay;
using NeoBuzz.Dsp;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// EXT2 (docs/specs/neo-delay.md): Neo Delay with no track is bit for bit what it was. Every preset that existed before the taps renders to
    /// the hash it had on the base branch (integrate/wave-73), at 120 and 174 BPM, on a drum loop under a chord with a silent tail.
    /// NEO_WRITE_FROZEN=1 prints the table (run it on the base build to make it).
    /// </summary>
    [TestFixture]
    public class NeoDelayTapsUnchangedTests
    {
        static (float[] L, float[] R) Material()
        {
            int n = Measure.Rate * 3;
            var l = new float[n];
            var r = new float[n];
            var drums = FxGoldenTests.DrumLoop(Measure.Rate, 1.0);
            var chord = FxGoldenTests.Chord(Measure.Rate, 1.0);
            for (int i = 0; i < Math.Min(n, drums.Length); i++)
            {
                l[i] = drums[i] * 0.8f + chord[i] * 0.4f;
                r[i] = drums[i] * 0.6f + chord[i] * 0.5f;
            }
            return (l, r);
        }

        internal static string Render(Dictionary<int, int> values)
        {
            var (l, r) = Material();
            using var sha = SHA256.Create();
            var bytes = new List<byte>();
            foreach (double tempo in new[] { 120.0, 174.0 })
            {
                var v = new ParamValues(Params.Table);
                foreach (var kv in values) if (kv.Key >= 0 && kv.Key < Params.Table.Length) v.Set(kv.Key, kv.Value);
                var e = new DelayEngine(v) { Tempo = tempo };
                e.SetSampleRate(Measure.Rate);
                var bl = new float[DelayEngine.MaxBlock];
                var br = new float[DelayEngine.MaxBlock];
                for (int pos = 0; pos < l.Length; pos += DelayEngine.MaxBlock)
                {
                    int n = Math.Min(DelayEngine.MaxBlock, l.Length - pos);
                    Array.Copy(l, pos, bl, 0, n);
                    Array.Copy(r, pos, br, 0, n);
                    e.Process(bl, br, n);
                    for (int i = 0; i < n; i++)
                    {
                        bytes.AddRange(BitConverter.GetBytes(bl[i]));
                        bytes.AddRange(BitConverter.GetBytes(br[i]));
                    }
                }
            }
            return Convert.ToHexString(sha.ComputeHash(bytes.ToArray())).Substring(0, 32);
        }

        static IEnumerable<(string Preset, Dictionary<int, int> Values)> Existing() =>
            PresetTests.AllPresets().Where(p => p.Machine == "Neo Delay" && !p.Preset.StartsWith("Taps — ")).Select(p => (p.Preset, p.Values));

        [Test]
        public void EveryPresetThatExistedBeforeTheTapsRendersBitExactWithNoTrack()
        {
            if (Environment.GetEnvironmentVariable("NEO_WRITE_FROZEN") is { Length: > 0 } path)
            {
                File.WriteAllLines(path, Existing().Select(p => $"            [\"{p.Preset}\"] = \"{Render(p.Values)}\","));
                Assert.Inconclusive("written to " + path);
            }
            var problems = new List<string>();
            int count = 0;
            foreach (var (name, values) in Existing())
            {
                count++;
                if (!Frozen.TryGetValue(name, out var hash)) { problems.Add(name + ": no frozen hash"); continue; }
                string now = Render(values);
                if (now != hash) problems.Add($"{name}: {now} (base {hash})");
            }
            Assert.That(count, Is.EqualTo(Frozen.Count), "every frozen preset still exists");
            Assert.That(problems, Is.Empty, string.Join("\n", problems));
        }

        // Rendered on origin/integrate/wave-73 (before the taps).
        static readonly Dictionary<string, string> Frozen = new()
        {
            ["Mix — Dotted Eighth Throw"] = "5903878131A9D6B5D8C6F9B742195CD7",
            ["Mix — Quarter Note Echo"] = "EA151DCD795FE3211B7C0D8ACF2A6DB9",
            ["Mix — Slapback"] = "4FAAFD15D691F762C621E2BDFB0E5408",
            ["Mix — Vocal Echo (Ducked)"] = "F8242C85D09F0F0A409145BB871C2206",
            ["Mix — Doubler (Wide)"] = "63175D57C35DF517313FB87488C64603",
            ["Mix — Mono Echo (Narrow)"] = "5259F704D493BE489F3A41E34BB894C0",
            ["Send — Ping-Pong Eighths"] = "154969DE1D75609B630E71CBA0FACA15",
            ["Send — Long Ambient Wash"] = "36B178E1053E4E6756B71E181119AC77",
            ["Ping-Pong — Wide Dotted Quarter"] = "9D782735403B394783DC4E0AA561E853",
            ["Cross — Triplet Bounce"] = "B5BD455ABEB5505E6E42478CCAFF51F3",
            ["Dub — Tape Echo (Saturated)"] = "02740DD50F1C936D83F0C38A08D1258A",
            ["Dub — Runaway Feedback (Ducked)"] = "942D05D8CD0CB0B678ACE5E498360637",
            ["Tape — Analog Wobble (Dark)"] = "A21B573AA7FB71B2B5D449F662E5B830",
            ["Rhythm — Sixteenth Stutter"] = "35BE6EEF0A157494F778B5489039D226",
            ["Texture — Comb Resonator"] = "2390A1313FC1AE9E7508A1AEDD9DB574",
            ["Texture — Lo-Fi Telephone Echo"] = "E339A31131E8937D2E83B50E9289043C",
        };
    }
}
