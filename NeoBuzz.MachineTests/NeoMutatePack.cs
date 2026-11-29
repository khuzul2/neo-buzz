using System.Text;
using System.Xml.Linq;
using NeoBuzz.Dsp;
using NeoBuzz.Mutate;
using NeoBuzz.TestSupport;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// The Neo Mutate listening pack (docs/specs/neo-mutate.md, issue #204): every factory preset driving a Neo Poly lead (the "Bass" preset a Neo Poly bass) at 120 BPM
    /// over a Neo Drums loop, 15 s, 16-bit 48 kHz WAV, with a README (what each preset does, each file's peak and RMS, the click detector's result).
    /// Local only, never committed: run it by hand with NEO_MUTATE_PACK set to the output folder.
    ///   NEO_MUTATE_PACK=/some/folder dotnet test NeoBuzz.MachineTests --filter "FullyQualifiedName~NeoMutatePack"
    /// </summary>
    [TestFixture]
    [Explicit("Writes the Neo Mutate listening pack: set NEO_MUTATE_PACK to an output folder (never committed).")]
    public class NeoMutatePack
    {
        const int Rate = 48000;
        const double Seconds = 15.0, Bpm = 120.0;
        static readonly int Length = (int)(Seconds * Rate);
        static readonly double Spb = Rate * 60.0 / Bpm;

        static ParamValues PresetValues(ParamDef[] table, string machine, string preset)
        {
            var found = PresetTests.AllPresets().First(p => p.Machine == machine && p.Preset == preset);
            var v = new ParamValues(table);
            foreach (var kv in found.Values) if (kv.Key >= 0) v.Set(kv.Key, kv.Value);
            return v;
        }

        /// <summary>Neo Drums: a straight four-on-the-floor loop with a backbeat, closed hats and an open hat, the whole 15 s.</summary>
        static (float[] L, float[] R) Drums()
        {
            var v = PresetValues(NeoBuzz.Drums.Params.Table, "Neo Drums", "Classic — Punchy Kit");
            var e = new NeoBuzz.Drums.DrumsEngine(v);
            e.SetSampleRate(Rate);
            var ol = new float[Length];
            var or = new float[Length];
            var l = new float[256];
            var r = new float[256];
            int step = (int)(Spb / 4);
            for (int pos = 0; pos < Length; pos += 256)
            {
                for (int s = 0; s * step < Length; s++)
                {
                    int at = s * step;
                    if (at < pos || at >= pos + 256) continue;
                    int b = s % 16;
                    if (b % 4 == 0) e.NoteOn(0, 36, b == 0 ? 0.95f : 0.85f);
                    if (b == 4 || b == 12) e.NoteOn(1, 38, 0.9f);
                    if (b % 2 == 0) e.NoteOn(2, 42, b % 4 == 0 ? 0.8f : 0.5f);
                    if (b == 14) e.NoteOn(3, 46, 0.6f);
                }
                int n = Math.Min(256, Length - pos);
                Array.Clear(l); Array.Clear(r);
                e.Process(l, r, n);
                Array.Copy(l, 0, ol, pos, n);
                Array.Copy(r, 0, or, pos, n);
            }
            return (ol, or);
        }

        /// <summary>Neo Mutate at a preset, played by a Neo Poly preset, for the whole pack length.</summary>
        static (float[] L, float[] R, int Notes) Melody(ParamValues mutateValues, string polyPreset)
        {
            var mutate = new MutateEngine(mutateValues);
            mutate.SetSampleRate(Rate);
            var poly = new NeoBuzz.Poly.PolyEngine(PresetValues(NeoBuzz.Poly.Params.Table, "Neo Poly", polyPreset));
            poly.SetSampleRate(Rate);
            var ol = new float[Length];
            var or = new float[Length];
            var l = new float[64];
            var r = new float[64];
            double beat = 0;
            int notes = 0;
            for (int pos = 0; pos < Length; pos += 64)
            {
                int n = Math.Min(64, Length - pos);
                mutate.Process(new MutateBlock { Samples = n, Playing = true, Beat = beat, SamplesPerBeat = Spb });
                // Sample-placed events are delivered at the start of the 64-sample block, as the Neo synths take them (docs/specs/note-wires.md).
                for (int i = 0; i < mutate.OutCount; i++)
                {
                    var ev = mutate.Out[i];
                    if (ev.Kind == 0) { poly.NoteOn(ev.Data1, ev.Data1, ev.Data2 / 127f); notes++; }
                    else poly.NoteOff(ev.Data1);
                }
                Array.Clear(l); Array.Clear(r);
                poly.Process(l, r, n);
                Array.Copy(l, 0, ol, pos, n);
                Array.Copy(r, 0, or, pos, n);
                beat += n / Spb;
            }
            return (ol, or, notes);
        }

        static void WriteWav(string path, float[] l, float[] r)
        {
            using var f = File.Create(path);
            using var w = new BinaryWriter(f);
            int n = l.Length, bytes = n * 4;
            w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + bytes); w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            w.Write(16); w.Write((short)1); w.Write((short)2); w.Write(Rate); w.Write(Rate * 4); w.Write((short)4); w.Write((short)16);
            w.Write(Encoding.ASCII.GetBytes("data")); w.Write(bytes);
            for (int i = 0; i < n; i++)
            {
                w.Write((short)Math.Clamp((int)Math.Round(l[i] * 32767.0), -32768, 32767));
                w.Write((short)Math.Clamp((int)Math.Round(r[i] * 32767.0), -32768, 32767));
            }
        }

        /// <summary>The click detector (AGENTS.md section 5): the second difference of each 128-sample frame's peak against the mean of its neighbours.</summary>
        static int Clicks(float[] l, float[] r)
        {
            const int Frame = 128, Neigh = 8;
            int frames = l.Length / Frame;
            var fmax = new double[frames];
            for (int f = 0; f < frames; f++)
            {
                double m = 0;
                for (int i = Math.Max(1, f * Frame); i < Math.Min(l.Length - 1, (f + 1) * Frame); i++)
                    m = Math.Max(m, Math.Max(Math.Abs(l[i + 1] - 2.0 * l[i] + l[i - 1]), Math.Abs(r[i + 1] - 2.0 * r[i] + r[i - 1])));
                fmax[f] = m;
            }
            int refractory = Math.Max(1, (int)(0.020 * Rate / Frame)), last = -refractory, count = 0;
            for (int f = Neigh; f < frames - Neigh; f++)
            {
                double sum = 0; int c = 0;
                for (int k = f - Neigh; k <= f + Neigh; k++) { if (Math.Abs(k - f) <= 1) continue; sum += fmax[k]; c++; }
                double mean = sum / c;
                if (mean < 0.02) continue;
                if (fmax[f] > 4.5 * mean && fmax[f] > 0.15 && f - last >= refractory) { count++; last = f; }
            }
            return count;
        }

        static string Slug(string s) => new string(s.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Replace("--", "-").Trim('-');

        [Test]
        public void WriteTheListeningPack()
        {
            string dir = Environment.GetEnvironmentVariable("NEO_MUTATE_PACK");
            if (string.IsNullOrEmpty(dir)) Assert.Inconclusive("set NEO_MUTATE_PACK");
            Directory.CreateDirectory(dir);
            foreach (var old in Directory.GetFiles(dir, "*.wav")) File.Delete(old);

            var comments = new Dictionary<string, string>();
            string root = PulseChainRig.RepoRoot(), name0 = null;
            foreach (var line in File.ReadAllLines(Path.Combine(root, "Machines", "NeoMutate", "Presets.txt")))
            {
                if (line.StartsWith("preset \"")) name0 = line.Substring(8).TrimEnd('"');
                else if (name0 != null && line.StartsWith("comment \"")) comments[name0] = line.Substring(9).TrimEnd('"');
            }

            var (dl, dr) = Drums();
            var log = new StringBuilder();
            log.AppendLine("# Neo Mutate listening pack (TUR1, issue #204)");
            log.AppendLine();
            log.AppendLine($"Each file: Neo Mutate at one factory preset, 120 BPM, {Seconds:0} s, playing a Neo Poly lead (\"Lead — Smooth Saw\"; the Bass preset plays \"Bass — Classic Sub\") over a Neo Drums loop (\"Classic — Punchy Kit\": four on the floor, backbeat, hats), 48 kHz 16-bit stereo WAV, the mix turned to -3 dBFS peak. The song runs from beat 0, and every preset's melody is the same on every render (the Seed and the stored loop). Local only, never committed.");
            log.AppendLine();
            log.AppendLine("Click detector (second difference of each 128-sample frame's peak against the mean of its neighbours): the drum loop alone gives the baseline; a file should add no clicks to it.");
            log.AppendLine();
            var (bl, br) = (dl, dr);
            int baseline = Clicks(bl, br);
            log.AppendLine($"Baseline (the drum loop alone): {baseline} clicks.");
            log.AppendLine();
            log.AppendLine("| File | Preset | Instrument | What it does | Notes | Peak | RMS | Clicks |");
            log.AppendLine("|---|---|---|---|---:|---:|---:|---:|");
            int index = 0, worst = 0;
            foreach (var item in XDocument.Load(Path.Combine(root, "Machines", "NeoMutate", "Neo Mutate.prs.xml")).Root!.Elements("Item"))
            {
                string name = (string)item.Attribute("Key")!;
                var v = new ParamValues(Params.Table);
                foreach (var p in item.Element("Preset")!.Element("Parameters")!.Elements("Parameter")) v.Set((int)p.Attribute("Index")!, (int)p.Attribute("Value")!);
                bool bass = name.StartsWith("Bass");
                string poly = bass ? "Bass — Classic Sub" : "Lead — Smooth Saw";
                var (ml, mr, notes) = Melody(v, poly);
                var l = new float[Length];
                var r = new float[Length];
                double peak = 1e-9;
                for (int i = 0; i < Length; i++)
                {
                    l[i] = 0.8f * dl[i] + ml[i]; r[i] = 0.8f * dr[i] + mr[i];
                    peak = Math.Max(peak, Math.Max(Math.Abs(l[i]), Math.Abs(r[i])));
                }
                float g = (float)(Math.Pow(10, -3.0 / 20) / peak);
                double sq = 0;
                for (int i = 0; i < Length; i++) { l[i] *= g; r[i] *= g; sq += (double)l[i] * l[i] + (double)r[i] * r[i]; }
                int fade = 240;
                for (int i = 0; i < fade; i++) { float k = (fade - 1 - i) / (float)fade; l[Length - fade + i] *= k; r[Length - fade + i] *= k; }
                string file = $"{++index:00}-{Slug(name)}.wav";
                WriteWav(Path.Combine(dir, file), l, r);
                int clicks = Clicks(l, r);
                worst = Math.Max(worst, clicks - baseline);
                double pk = 20 * Math.Log10(peak * g), rms = 10 * Math.Log10(sq / (2.0 * Length));
                log.AppendLine($"| `{file}` | {name} | {poly} | {comments.GetValueOrDefault(name, "")} | {notes} | {pk:0.0} dBFS | {rms:0.0} dBFS | {clicks} |");
            }
            log.AppendLine();
            log.AppendLine($"Clicks above the baseline, worst file: {worst}.");
            File.WriteAllText(Path.Combine(dir, "README.md"), log.ToString(), new UTF8Encoding(false));
            TestContext.Out.WriteLine(log.ToString());
            Assert.That(worst, Is.LessThanOrEqualTo(0), "no file adds a click to the drum loop");
        }
    }
}
