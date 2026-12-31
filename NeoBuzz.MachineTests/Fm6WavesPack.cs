using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using NeoBuzz.Dsp;
using NeoBuzz.Fm6;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// Listening pack of Neo FM6's added operator waves and the presets that use them (issue #356, AGENTS.md §5): 48 kHz WAVs in listening-packs/356/
    /// (git-ignored), the click detector on every file, and a README.
    ///
    ///   dotnet test NeoBuzz.MachineTests --filter FullyQualifiedName~Fm6WavesPack
    /// </summary>
    [TestFixture]
    [Explicit("Generates a local listening pack in listening-packs/356/ (never committed).")]
    public class Fm6WavesPack
    {
        const double Bpm = 110;

        internal static List<(string Name, ParamValues Values)> Presets()
        {
            var doc = XDocument.Load(Path.Combine(NeoChipPack.RepoRoot(), "Machines", "NeoFm6", "Neo FM6.prs.xml"));
            var list = new List<(string, ParamValues)>();
            foreach (var item in doc.Root!.Elements("Item"))
            {
                var v = new ParamValues(Params.Table);
                foreach (var x in item.Descendants("Parameter")) v.Set((int)x.Attribute("Index")!, (int)x.Attribute("Value")!);
                list.Add(((string)item.Attribute("Key")!, v));
            }
            return list;
        }

        static (float[] L, float[] R) Play(ParamValues v, (double At, double Length, int Note, float Velocity)[] line, double beats)
            => Play(new FmEngine(v), line, beats);

        /// <param name="live">Called before each 64 samples with the time in seconds.</param>
        internal static (float[] L, float[] R) Play(FmEngine e, (double At, double Length, int Note, float Velocity)[] line, double beats, Action<double> live = null)
        {
            e.SetSampleRate(48000);
            e.Tempo = Bpm;
            double beat = 60 / Bpm * 48000;
            var events = line.SelectMany(n => new[] { (Pos: (int)(n.At * beat), On: true, n.Note, n.Velocity), (Pos: (int)((n.At + n.Length) * beat), On: false, n.Note, n.Velocity) })
                             .OrderBy(x => x.Pos).ThenBy(x => x.On).ToArray();
            int total = (int)(beats * beat), at = 0;
            var l = new float[total];
            var r = new float[total];
            var bl = new float[FmEngine.MaxBlock];
            var br = new float[FmEngine.MaxBlock];
            for (int pos = 0; pos < total; pos += 64)
            {
                live?.Invoke(pos / 48000.0);
                for (; at < events.Length && events[at].Pos < pos + 64; at++)
                    if (events[at].On) e.NoteOn(events[at].Note, events[at].Note, events[at].Velocity);
                    else e.NoteOff(events[at].Note);
                int n = Math.Min(64, total - pos);
                Array.Clear(bl); Array.Clear(br);
                e.Process(bl, br, n);
                Array.Copy(bl, 0, l, pos, n);
                Array.Copy(br, 0, r, pos, n);
            }
            return (l, r);
        }

        internal static readonly (double, double, int, float)[] Bass =
        {
            (0, 0.9, 33, 0.9f), (1, 0.4, 33, 0.7f), (1.5, 0.4, 45, 0.8f), (2, 0.9, 36, 0.9f), (3, 0.4, 38, 0.8f), (3.5, 0.4, 40, 0.8f),
            (4, 0.9, 29, 0.9f), (5, 0.4, 29, 0.7f), (5.5, 0.4, 41, 0.8f), (6, 1.7, 31, 1f),
        };
        internal static readonly (double, double, int, float)[] Melody =
        {
            (0, 0.9, 64, 0.8f), (1, 0.4, 67, 0.7f), (1.5, 0.4, 71, 0.8f), (2, 1.8, 72, 1f), (4, 0.9, 69, 0.8f), (5, 0.4, 67, 0.6f), (5.5, 0.4, 64, 0.7f), (6, 1.8, 60, 0.9f),
        };
        internal static readonly (double, double, int, float)[] Chords =
            new[] { (0, new[] { 45, 57, 60, 64, 67 }), (4, new[] { 41, 57, 60, 65, 69 }) }
            .SelectMany(c => c.Item2.Select(n => ((double)c.Item1, 3.6, n, 0.75f))).ToArray();

        internal static readonly (double, double, int, float)[] Runs = Enumerable.Range(0, 16).Select(i => (i * 0.5, 0.45, new[] { 57, 64, 69, 72, 76, 72, 69, 64 }[i % 8] - (i >= 8 ? 4 : 0), 0.6f + 0.1f * (i % 4)))
            .Concat(new[] { (0.0, 3.6, 45, 0.7f), (4.0, 3.6, 41, 0.7f) }).ToArray();

        static (double, double, int, float)[] LineFor(string name) =>
            name.StartsWith("Bass") ? Bass : name.StartsWith("Lead") || name.StartsWith("Texture") ? Melody : name.StartsWith("Pad") || name.StartsWith("Organ") ? Chords : Runs;

        /// <summary>For the proof that the older presets did not change: the same run on two builds must print the same lines.</summary>
        [Test]
        public void HashTheFirst27Presets()
        {
            foreach (var (name, v) in Presets().Take(27))
            {
                var (l, r) = Play(v, Melody.Concat(Bass).ToArray(), 12);
                var bytes = l.Concat(r).SelectMany(BitConverter.GetBytes).ToArray();
                Measure.Report("HASH " + Convert.ToHexString(SHA256.HashData(bytes))[..24] + " " + name);
            }
        }

        /// <summary>
        /// The detector compares short frames, and a low saw or square has one edge in 15 to 35 ms: it marks ordinary edges. A click would be a jump
        /// larger than the edges around it, so a mark counts as the wave's own when two or more places within 0.2 s have at least 60% of its size (two saws that start a note together make an edge larger than the ones after it).
        /// </summary>
        internal static bool IsTheWavesOwnEdge(float[] x, double seconds)
        {
            int at = (int)(seconds * 48000), from = Math.Max(1, at - 9600), to = Math.Min(x.Length - 1, at + 9600);
            double D2(int i) => Math.Abs(x[i + 1] - 2.0 * x[i] + x[i - 1]);
            double here = 0;
            for (int i = Math.Max(1, at - 200); i < Math.Min(x.Length - 1, at + 200); i++) here = Math.Max(here, D2(i));
            int same = 0;
            for (int i = from; i < to; i++)
                if (Math.Abs(i - at) > 240 && D2(i) >= 0.6 * here) { same++; i += 240; }
            return here > 0 && same >= 2;
        }

        [Test]
        public void Render()
        {
            string dir = Path.Combine(NeoChipPack.RepoRoot(), "listening-packs", "356");
            Directory.CreateDirectory(dir);
            var readme = new StringBuilder("# Neo FM6: the added waves\n\n48 kHz, 24 files, 110 BPM.\n\n| File | Peak | RMS | Clicks | Marked, but the wave's own edges |\n|---|---|---|---|---|\n");
            int clicks = 0;
            void Save(string file, float[] l, float[] r)
            {
                double peak = l.Concat(r).Max(x => Math.Abs(x)), rms = Math.Sqrt(l.Concat(r).Average(x => (double)x * x));
                var (count, times) = NeoChipPack.DetectClicks(l, r);
                int own = times.Count(at => IsTheWavesOwnEdge(l, at) || IsTheWavesOwnEdge(r, at));
                clicks += count - own;
                string row = $"| {file} | {Measure.Db(peak):F1} dBFS | {Measure.Db(rms):F1} dBFS | {count - own} | {own} |";
                readme.Append(row + "\n");
                Measure.Report("PACK " + row);
                Assert.That(peak, Is.LessThan(1), file + " clips");
                File.WriteAllBytes(Path.Combine(dir, file + ".wav"), NeoChipPack.WavBytes(l, r));
            }
            int k = 1;
            foreach (var (name, v) in Presets().Skip(27))
            {
                var (l, r) = Play(v, LineFor(name), 11);
                Save($"{k++:00} {name.Replace("—", "-")}", l, r);
            }
            foreach (var (name, v) in Presets().Take(27))
            {
                var (l, r) = Play(v, LineFor(name), 11);
                Measure.Report($"OLD {name}: peak {Measure.Db(l.Concat(r).Max(x => Math.Abs(x))):F1}, RMS {Measure.Db(Math.Sqrt(l.Concat(r).Average(x => (double)x * x))):F1} dBFS");
            }
            // The bare waves: one operator, then the same wave as a modulator of a sine.
            var names = Params.Table[P.O1Wave].Names;
            for (int w = 4; w < names.Length; w++)
            {
                var v = new ParamValues(Params.Table);
                v.Set(P.O1Wave, w);
                var (l, r) = Play(v, Melody, 8.5);
                var m = new ParamValues(Params.Table);
                m.Set(FmEngine.OpParam(1, P.O1Wave - P.O1On), w);
                m.Set(FmEngine.OpParam(1, P.O1Level - P.O1On), 76);
                var (ml, mr) = Play(m, Melody, 8.5);
                Save($"wave {w - 3:00} {names[w].Replace("%", "")} - alone, then modulating a sine", l.Concat(ml).ToArray(), r.Concat(mr).ToArray());
            }
            File.WriteAllText(Path.Combine(dir, "README.md"), readme.ToString());
            Assert.That(clicks, Is.EqualTo(0));
        }
    }
}
