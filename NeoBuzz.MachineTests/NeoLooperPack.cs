using System.Globalization;
using System.Text;
using NeoBuzz.Dsp;
using NeoBuzz.Looper;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// The Neo Looper listening pack, round 2 (docs/specs/neo-looper.md, issue #198). Round 1 looped the very music that kept playing through the monitor, so
    /// nothing the looper did could be heard. Round 2 plays distinct parts, each into the looper once: a one-bar chord riff (layer 1) while recording, then the
    /// input stops and the loop carries the riff alone; a bass line (layer 2) and a lead (layer 3) overdubbed once each; undo takes the lead away and redo
    /// brings it back; multiply, then a drum fill overdubbed on the second bar only; stop. A quiet metronome goes to the output only (never into the
    /// looper). The presses are those of a player: a beat and a half before the line, a few tens of ms early or late, the same in every take.
    /// Eight 16-bit 48 kHz stereo files (each levelled to a -3 dBFS peak), a README and a timeline.json. Local only, never committed: run it by hand with
    /// NEO_LOOPER_PACK set to the output folder.
    ///   NEO_LOOPER_PACK=/some/folder dotnet test NeoBuzz.MachineTests --filter "FullyQualifiedName~NeoLooperPack"
    /// </summary>
    [TestFixture]
    public class NeoLooperPack
    {
        const int Rate = LooperRig.Rate;
        const int Bpm = 160;
        const int Beat = 18000;                  // 160 BPM at 48 kHz
        const int Bar = Beat * 4;                // 1.5 s
        const int Step = Beat / 4;               // a 16th
        const int Length = Rate * 20;            // 20 s
        const int Ahead = Beat * 7 / 5;          // the player presses 1.4 beats before the line it means
        const double PeakDb = -3.0;

        static string Fmt(double x, string f = "0.0") => x.ToString(f, CultureInfo.InvariantCulture);

        // ------------------------------------------------------------------------------------------------------------------ files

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

        static string Slug(string s) =>
            new string(s.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Replace("--", "-").Trim('-');

        // ------------------------------------------------------------------------------------------------------------------ the parts

        readonly struct Ev
        {
            public readonly int At, Len, Key;
            public readonly int[] Notes;
            public readonly float Vel;
            public Ev(int step, int len, float vel, params int[] notes) { At = step * Step; Len = len * Step; Key = 0; Vel = vel; Notes = notes; }
            Ev(int at, int len, float vel, int[] notes, bool raw) { At = at; Len = len; Key = 0; Vel = vel; Notes = notes; }
            /// <summary>The same event, moved by <paramref name="by"/> samples (a player's timing).</summary>
            public Ev Moved(int by) => new Ev(At + by, Len, Vel, Notes, true);
        }

        static class Human
        {
            /// <summary>A phrase played by a person: every 16th step has its own small slip (the first step none), in samples (up to 31 ms).</summary>
            static readonly int[] Slip = { 0, 1100, -900, 1500, -600, 1200, -1300, 800, -400, 1400, -1000, 700, -1200, 1000, -700, 900 };
            public static Ev[] Play(Ev[] events) => events.Select(e => e.Moved(Slip[e.At / Step % 16])).ToArray();
            public static (int First, int End) Span(Ev[] events) => (events.Min(e => e.At), events.Max(e => e.At + e.Len));
        }

        /// <summary>A Neo Poly part: the events played by the preset, <paramref name="bars"/> bars and a tail, balanced by loudness.</summary>
        static (float[], float[]) Poly(string preset, int bars, params Ev[] events)
        {
            var v = LooperRig.PresetValues(NeoBuzz.Poly.Params.Table, "Neo Poly", preset);
            var e = new NeoBuzz.Poly.PolyEngine(v);
            e.SetSampleRate(Rate);
            return Normalise(RunSynth(bars * Bar + Beat, events, (key, note, vel) => e.NoteOn(key, note, vel), key => e.NoteOff(key), (l, r, n) => e.Process(l, r, n)), bars);
        }

        /// <summary>The drum fill: Neo Drums "Classic — Punchy Kit", lanes 0 to 3 (kick, snare, closed hat, open hat).</summary>
        static (float[], float[]) Fill(bool human = false)
        {
            var v = LooperRig.PresetValues(NeoBuzz.Drums.Params.Table, "Neo Drums", "Classic — Punchy Kit");
            var e = new NeoBuzz.Drums.DrumsEngine(v);
            e.SetSampleRate(Rate);
            int[] lane = { 36, 38, 42, 46 };
            var ev = new List<Ev>();
            void Hit(int step, int l, float vel) => ev.Add(new Ev(step, 1, vel, lane[l]));
            Hit(0, 0, 0.95f); Hit(0, 2, 0.6f); Hit(2, 2, 0.5f); Hit(4, 1, 0.9f); Hit(4, 2, 0.6f); Hit(6, 0, 0.8f); Hit(6, 3, 0.6f);
            Hit(8, 1, 0.65f); Hit(10, 1, 0.7f); Hit(11, 1, 0.75f); Hit(12, 1, 0.8f); Hit(13, 1, 0.85f); Hit(14, 1, 0.95f); Hit(15, 1, 1.0f); Hit(14, 0, 0.95f);
            var played = human ? Human.Play(ev.ToArray()) : ev.ToArray();
            FillSpan = Human.Span(played);
            var y = RunSynth(Bar + Beat, played, (key, note, vel) => e.NoteOn(Array.IndexOf(lane, note), note, vel), key => { }, (l, r, n) => e.Process(l, r, n));
            return Normalise(y, 1);
        }

        static (int First, int End) FillSpan;

        static (float[], float[]) RunSynth(int length, Ev[] events, Action<int, int, float> on, Action<int> off, Action<float[], float[], int> process)
        {
            var ol = new float[length];
            var or = new float[length];
            var l = new float[256];
            var r = new float[256];
            for (int pos = 0; pos < length; pos += 256)
            {
                foreach (var e in events)
                    foreach (int note in e.Notes)
                        if (e.At + e.Len >= pos && e.At + e.Len < pos + 256) off(note);
                foreach (var e in events)
                    foreach (int note in e.Notes)
                        if (e.At >= pos && e.At < pos + 256) on(note, note, e.Vel);
                int n = Math.Min(256, length - pos);
                Array.Clear(l, 0, 256);
                Array.Clear(r, 0, 256);
                process(l, r, n);
                Array.Copy(l, 0, ol, pos, n);
                Array.Copy(r, 0, or, pos, n);
            }
            return (ol, or);
        }

        /// <summary>Parts are balanced by loudness (RMS -24 dBFS over their bars, peak never above -6 dBFS), so the quiet riff is as clear as the fill.</summary>
        static (float[], float[]) Normalise((float[] L, float[] R) x, int bars)
        {
            double pk = 1e-9, sum = 0;
            int n = Math.Min(x.L.Length, bars * Bar);
            for (int i = 0; i < x.L.Length; i++) pk = Math.Max(pk, Math.Max(Math.Abs(x.L[i]), Math.Abs(x.R[i])));
            for (int i = 0; i < n; i++) sum += (double)x.L[i] * x.L[i] + (double)x.R[i] * x.R[i];
            double rms = Math.Sqrt(sum / (2.0 * n)) + 1e-12;
            float g = (float)Math.Min(Math.Pow(10, -24.0 / 20) / rms, Math.Pow(10, -6.0 / 20) / pk);
            for (int i = 0; i < x.L.Length; i++) { x.L[i] *= g; x.R[i] *= g; }
            return x;
        }

        sealed class Parts
        {
            public readonly Dictionary<string, (float[] L, float[] R)> Audio = new();
            /// <summary>For the parts played by a person (Free Sketch): where the first note starts and the last one ends, in samples from the part's start.</summary>
            public readonly Dictionary<string, (int First, int End)> Span = new();
            /// <summary>How many notes (onsets) each of the riff's parts has.</summary>
            public int RiffNotes;

            public Parts()
            {
                // Layer 1: a one-bar chord riff, off the beat (Neo Poly "Keys — Chord Stab Bright"): Am and G.
                int[] am = { 57, 60, 64 }, g = { 55, 59, 62 };
                var riff = new[] { new Ev(0, 2, 0.8f, am), new Ev(3, 2, 0.7f, am), new Ev(6, 1, 0.75f, g), new Ev(8, 2, 0.8f, am), new Ev(11, 2, 0.7f, g), new Ev(14, 1, 0.75f, am) };
                RiffNotes = riff.Length;
                Audio["riff"] = Poly("Keys — Chord Stab Bright", 1, riff);
                // Layer 2: a bass line (Neo Poly "Bass — Classic Sub"), eighths with a push.
                var bass = new[] { new Ev(0, 2, 0.9f, 33), new Ev(3, 2, 0.8f, 33), new Ev(6, 1, 0.85f, 31), new Ev(8, 2, 0.9f, 33), new Ev(10, 1, 0.8f, 36), new Ev(12, 2, 0.85f, 31), new Ev(14, 1, 0.8f, 28) };
                Audio["bass"] = Poly("Bass — Classic Sub", 1, bass);
                // Layer 3: a short lead phrase (Neo Poly "Lead — Smooth Saw").
                var lead = new[] { new Ev(0, 1, 0.8f, 76), new Ev(2, 1, 0.75f, 72), new Ev(4, 3, 0.8f, 69), new Ev(9, 1, 0.75f, 72), new Ev(11, 1, 0.75f, 74), new Ev(12, 3, 0.8f, 76) };
                Audio["lead"] = Poly("Lead — Smooth Saw", 1, lead);
                // A second, different lead figure (Fading Layers' last pass).
                Audio["lead2"] = Poly("Lead — Square Chip", 1,
                    new Ev(0, 2, 0.8f, 81), new Ev(3, 1, 0.75f, 79), new Ev(5, 2, 0.75f, 76), new Ev(8, 1, 0.8f, 74), new Ev(10, 2, 0.8f, 72), new Ev(14, 1, 0.75f, 76));
                // The live lead over Slow Decay Bed: four bars, long notes with room, played after the overdubs, never recorded.
                Audio["live"] = Poly("Lead — Smooth Saw", 4,
                    new Ev(4, 6, 0.8f, 76), new Ev(11, 4, 0.75f, 74),
                    new Ev(16, 8, 0.8f, 72), new Ev(26, 4, 0.75f, 69),
                    new Ev(32, 6, 0.8f, 67), new Ev(40, 4, 0.75f, 69), new Ev(46, 2, 0.75f, 72),
                    new Ev(48, 10, 0.85f, 76), new Ev(60, 3, 0.75f, 72));
                Audio["fill"] = Fill();
                // The same four parts as a person plays them (Free Sketch): every note a little off the grid, the phrase as long as it is.
                foreach (var (name, preset, ev) in new[] { ("riffF", "Keys — Chord Stab Bright", riff), ("bassF", "Bass — Classic Sub", bass), ("leadF", "Lead — Smooth Saw", lead) })
                {
                    var played = Human.Play(ev);
                    Audio[name] = Poly(preset, 1, played);
                    Span[name] = Human.Span(played);
                }
                Audio["fillF"] = Fill(true);
                Span["fillF"] = FillSpan;
            }
        }

        // ------------------------------------------------------------------------------------------------------------------ the performance

        sealed class Press
        {
            public int Param;
            public int Sample;          // when the player presses
            public bool Quantised;      // waits for the grid in a Sync preset
            public string What;         // what is heard when it lands
            public string Name;
        }

        sealed class Take
        {
            public string Preset;
            public bool Metronome = true, Human;
            public List<(string Part, int Start, string What)> Played = new();
            public List<Press> Presses = new();
            /// <summary>The start of slot k (the k-th bar, or the k-th pass of a loop that is not a bar), and the slot's length.</summary>
            public Func<int, int> At;
            public int Slot = Bar;
            public int RiffFrom;        // where the riff's recording starts (the press that opens it lands here)
            public string RiffPart = "riff";
        }

        /// <summary>The same small set of timings in every take: each press comes 21 to 44 ms before the moment it is meant for.</summary>
        static readonly Dictionary<string, int> Early = new()
        {
            ["Record 1"] = 34, ["Record 2"] = 27, ["Record 3"] = 41, ["Record 4"] = 22, ["Record 5"] = 38, ["Record 6"] = 30,
            ["Multiply"] = 25, ["Record 7"] = 44, ["Record 8"] = 36, ["Record 9"] = 28, ["Record 10"] = 21, ["Stop"] = 31,
        };

        static Take MakeTake(string preset, Parts parts)
        {
            string kind = preset.Contains("Fading") ? "fading" : preset.Contains("Endless") ? "stack" : preset.Contains("Slow Decay") ? "bed" : "plain";
            bool human = preset.Contains("Free Sketch");
            var t = new Take { Preset = preset, Metronome = !human, Human = human };
            // Bar and the other synced presets: phrases start on the bar line. Beat Catcher: a pickup, a bar long, starting on beat 3.
            int shift = preset.Contains("Beat Catcher") ? 2 * Beat : 0;
            int off0 = 0, L = Bar;
            string rf = human ? "riffF" : "riff", bs = human ? "bassF" : "bass", ld = human ? "leadF" : "lead", fl = human ? "fillF" : "fill";
            t.RiffPart = rf;
            if (human)
            {
                // Free: a phrase a little off any grid, from 1.29 s; the press 30 ms before its first note, the closing one right after its last note ends.
                int t0 = 62000, p1 = t0 - 30 * Rate / 1000, ls = BlockStart(p1);
                int p2 = t0 + parts.Span[rf].End + 15 * Rate / 1000;
                L = BlockStart(p2) - ls;
                off0 = t0 - ls;
                t.At = k => ls + (k - 1) * L + off0;
                t.Slot = L;
            }
            else t.At = k => k * Bar + shift;
            Press Q(int param, int line, string name, string what) =>
                new Press { Param = param, Sample = t.At(line) - Early[name] * Rate / 1000, Quantised = true, Name = name, What = what };
            Press I(int param, int bar, int lateMs, string name, string what) =>
                new Press { Param = param, Sample = t.At(bar) + lateMs * Rate / 1000, Quantised = false, Name = name, What = what };
            // A record press that opens a pass (before the phrase) and one that closes it (before the line; right after the last note for Free).
            Press Open(int line, string name, string what) => Q(P.Record, line, name, what);
            Press Close(int line, string name, string what, string part) => human
                ? new Press { Param = P.Record, Sample = t.At(line - 1) + parts.Span[part].End + 15 * Rate / 1000, Quantised = true, Name = name, What = what }
                : Q(P.Record, line, name, what);

            t.Played.Add((rf, t.At(1), "You play a chord riff, once (layer 1)"));
            t.Presses.Add(human
                ? new Press { Param = P.Record, Sample = 62000 - 30 * Rate / 1000, Quantised = true, Name = "Record 1", What = "Recording starts: the loop listens to the chord riff" }
                : Open(1, "Record 1", "Recording starts: the loop listens to the chord riff"));
            t.Presses.Add(human
                ? new Press { Param = P.Record, Sample = 62000 + parts.Span[rf].End + 15 * Rate / 1000, Quantised = true, Name = "Record 2", What = "The take closes and the loop plays. You stop playing: the riff now repeats by itself" }
                : Q(P.Record, 2, "Record 2", "The take closes and the loop plays. You stop playing: the riff now repeats by itself"));
            t.Played.Add((bs, t.At(3), "You play a bass line over the loop, once (layer 2)"));
            t.Presses.Add(Open(3, "Record 3", "Overdub starts: the loop records the bass line"));
            t.Presses.Add(Close(3 + 1, "Record 4", "Overdub ends. You stop playing: riff and bass repeat", bs));
            switch (kind)
            {
                case "fading":
                    t.Played.Add((ld, t.At(5), "You play a lead phrase over the loop, once"));
                    t.Presses.Add(Open(5, "Record 5", "Overdub 2 starts: the riff drops to 55 % as it goes round, the lead is recorded"));
                    t.Presses.Add(Close(6, "Record 6", "Overdub 2 ends. You stop playing: the riff is now 30 %", ld));
                    t.Played.Add((fl, t.At(7), "You play a drum fill over the loop, once"));
                    t.Presses.Add(Open(7, "Record 7", "Overdub 3 starts: the drum fill is recorded, everything older falls to 55 % again"));
                    t.Presses.Add(Close(8, "Record 8", "Overdub 3 ends. You stop playing: the riff is now 17 %", fl));
                    t.Played.Add(("lead2", t.At(9), "You play a second lead figure over the loop, once"));
                    t.Presses.Add(Open(9, "Record 9", "Overdub 4 starts: the second lead is recorded, the riff falls to 9 %"));
                    t.Presses.Add(Close(10, "Record 10", "Overdub 4 ends. You stop playing: the riff is nearly gone, the newest layers carry the loop", "lead2"));
                    t.Presses.Add(Q(P.Stop, 12, "Stop", "Stop: the loop fades out"));
                    break;
                case "bed":
                    t.Played.Add((ld, t.At(5), "You play a lead phrase over the loop, once"));
                    t.Presses.Add(Open(5, "Record 5", "Overdub 2 starts: the older layers fall to 25 %, the lead is recorded"));
                    t.Presses.Add(Close(6, "Record 6", "Overdub 2 ends. You stop playing: a quiet bed (riff 6 %, bass 25 %, lead)", ld));
                    t.Played.Add(("live", t.At(6), "You play a live lead over the quiet bed (not recorded)"));
                    t.Presses.Add(Q(P.Stop, 11, "Stop", "Stop: the bed fades out"));
                    break;
                case "stack":
                    t.Played.Add((ld, t.At(5), "You play a lead phrase over the loop, once (layer 3)"));
                    t.Presses.Add(Open(5, "Record 5", "Overdub starts: the loop records the lead (layer 3), nothing older fades"));
                    t.Presses.Add(Close(6, "Record 6", "Overdub ends. You stop playing: riff, bass and lead repeat", ld));
                    t.Presses.Add(MultiplyPress(7, "Multiply x4: the loop is now four bars, the same bar four times"));
                    t.Played.Add((fl, t.At(8), "You play a drum fill over the loop, once"));
                    t.Presses.Add(Open(8, "Record 7", "Overdub starts: the drum fill is recorded on the second bar of the four"));
                    t.Presses.Add(Close(9, "Record 8", "Overdub ends. You stop playing: the fill will come back once every four bars", fl));
                    t.Presses.Add(Q(P.Stop, 13, "Stop", "Stop: the loop fades out"));
                    break;
                default:
                    t.Played.Add((ld, t.At(5), "You play a short lead phrase over the loop, once (layer 3)"));
                    t.Presses.Add(Open(5, "Record 5", "Overdub starts: the loop records the lead (layer 3)"));
                    t.Presses.Add(Close(6, "Record 6", "Overdub ends. You stop playing: riff, bass and lead repeat", ld));
                    t.Presses.Add(I(P.Undo, 6, 20, "Undo", "Undo: the lead is gone, riff and bass stay"));
                    t.Presses.Add(I(P.Redo, 7, 35, "Redo", "Redo: the lead is back"));
                    t.Presses.Add(MultiplyPress(8, "Multiply x2: the loop is now two bars, the same bar twice"));
                    t.Played.Add((fl, t.At(9), "You play a drum fill over the loop, once"));
                    t.Presses.Add(Open(9, "Record 7", "Overdub starts: the drum fill is recorded on one bar of the two"));
                    t.Presses.Add(Close(10, "Record 8", "Overdub ends. You stop playing: the fill comes back every second bar", fl));
                    t.Presses.Add(Q(P.Stop, 12, "Stop", "Stop: the loop fades out"));
                    break;
            }
            return t;

            // Multiply: synced takes press just before the line; Free (immediate, wherever the head is) just after the loop's start, so the new cycle starts there.
            Press MultiplyPress(int line, string what) => human
                ? new Press { Param = P.Multiply, Sample = t.At(line) - off0 + 2000, Quantised = true, Name = "Multiply", What = what }
                : Q(P.Multiply, line, "Multiply", what);
        }

        // ------------------------------------------------------------------------------------------------------------------ rendering and measuring

        sealed class RunResult
        {
            public float[] L, R;
            public List<(int Pos, LooperState State, int Frames)> States = new();
            public float[] LoopL, LoopR;     // the loop's first pass: a copy taken just after the take closed (once the loop-point blend is done)
        }

        static ParamValues PresetValues(string preset)
        {
            var p = PresetTests.AllPresets().First(q => q.Machine == "Neo Looper" && q.Preset == preset);
            var v = new ParamValues(Params.Table);
            foreach (var kv in p.Values) if (kv.Key >= 0) v.Set(kv.Key, kv.Value);
            return v;
        }

        static RunResult Run(string preset, float[] inL, float[] inR, IList<LooperRig.Trig> trigs)
        {
            var v = PresetValues(preset);
            var e = LooperRig.Engine(v);
            var res = new RunResult();
            LooperState last = (LooperState)(-1);
            var (ol, or) = LooperRig.Render(e, v, inL, inR, ChopRig.Constant(Bpm), 256, trigs, 4, pos =>
            {
                if (e.State != last) { last = e.State; res.States.Add((pos, e.State, e.LoopFrames)); }
                var first = res.States.FirstOrDefault(x => x.State == LooperState.Playing);
                if (res.LoopL == null && first.State == LooperState.Playing && pos >= first.Pos + 8192 && e.Snapshot(out var sl, out var sr, out _, out _)) { res.LoopL = sl; res.LoopR = sr; }
            });
            res.L = ol; res.R = or;
            return res;
        }

        static (float[] L, float[] R) Place(Parts parts, Take t, string only = null)
        {
            var l = new float[Length];
            var r = new float[Length];
            foreach (var (name, start, _) in t.Played)
            {
                if (only != null && only != name) continue;
                var (pl, pr) = parts.Audio[name];
                int at = start;
                for (int i = 0; i < pl.Length && at + i < Length; i++) { l[at + i] += pl[i]; r[at + i] += pr[i]; }
            }
            return (l, r);
        }

        static float[] Ticks()
        {
            var x = new float[Length];
            for (int k = 0; k * Beat < Length; k++)
            {
                bool accent = k % 4 == 0;
                double f = accent ? 1500 : 1000, amp = Math.Pow(10, (accent ? -24.0 : -30.0) / 20);
                for (int i = 0; i < 1200 && k * Beat + i < Length; i++)
                    x[k * Beat + i] = (float)(amp * Math.Sin(2 * Math.PI * f * i / Rate) * Math.Exp(-i / 240.0) * Math.Min(1.0, i / 24.0));
            }
            return x;
        }

        static double Rms(float[] l, float[] r, int from, int to, double scale = 1)
        {
            from = Math.Max(0, from); to = Math.Min(l.Length, to);
            double s = 0;
            for (int i = from; i < to; i++) s += (double)l[i] * l[i] + (double)r[i] * r[i];
            return scale * Math.Sqrt(s / (2.0 * Math.Max(1, to - from)));
        }

        /// <summary>Note onsets (sample positions from <paramref name="from"/>): where the 2 ms level jumps to 2.5 times what it was over the 12 ms before, at least 4 % of the loudest.</summary>
        static List<int> Onsets(float[] l, float[] r, int from, int count)
        {
            const int hop = 96;
            int nh = count / hop;
            var e = new double[nh];
            for (int h = 0; h < nh; h++)
            {
                double sum = 0;
                for (int i = 0; i < hop; i++)
                {
                    int k = from + h * hop + i;
                    if (k >= 0 && k < l.Length) { double x = l[k] + r[k]; sum += x * x; }
                }
                e[h] = Math.Sqrt(sum / hop);
            }
            double max = e.Length == 0 ? 0 : e.Max();
            var found = new List<int>();
            int lastHop = -100;
            for (int h = 0; h < nh; h++)
            {
                double prev = 0;
                int c = 0;
                for (int j = Math.Max(0, h - 6); j < h; j++) { prev += e[j]; c++; }
                prev = c == 0 ? 0 : prev / c;
                if (e[h] > 0.04 * max && e[h] > 2.5 * Math.Max(prev, 0.01 * max) && h - lastHop > 8) { found.Add(h * hop); lastHop = h; }
                else if (e[h] > 0.04 * max && h - lastHop <= 8 && e[h] > 2.5 * Math.Max(prev, 0.01 * max)) lastHop = h;
            }
            return found;
        }

        static float[] Sub(float[] a, float[] b)
        {
            var x = new float[a.Length];
            for (int i = 0; i < x.Length; i++) x[i] = a[i] - b[i];
            return x;
        }

        static double Db(double x) => 20 * Math.Log10(Math.Max(x, 1e-9));

        /// <summary>The block-start of the sample's block, which is where a trigger pressed in it acts (Free), or lands from.</summary>
        static int BlockStart(int sample) => sample / 256 * 256;

        /// <summary>The sample a press lands on in the preset: the next bar or beat line (Sync), or its own block (Free).</summary>
        static int Landing(Press p, ParamValues v)
        {
            if (!p.Quantised || v.Choice(P.Sync) != 1) return BlockStart(p.Sample);
            double unit = v.Choice(P.Quantise) == 1 ? 1.0 : 4.0;
            double beat = BlockStart(p.Sample) / (double)Beat;
            return (int)Math.Round(Math.Ceiling(beat / unit - 1e-9) * unit * Beat);
        }

        static string Row(string a, string b, string c, string d) => $"| {a} | {b} | {c} | {d} |";

        static readonly Dictionary<string, string> Shows = new()
        {
            ["Bar"] = "The everyday looper. Recording, closing and every overdub wait for the bar line, so the riff, bass and lead sit exactly on the metronome. Undo, redo, multiply and the fill are all heard.",
            ["Beat"] = "Catching a phrase that does not start on a bar line: every phrase here is a bar-long pickup that starts on beat 3. The presses come about 30 ms before beat 3, the loop catches that beat, holds the whole riff and every layer sits on the beat. (Bar Looper would have waited for the next bar line, two beats later.)",
            ["Layers"] = "Every overdub lets the older layers fall to 55 %. Four passes: the chord riff is heard fading away from full to nearly nothing while newer layers carry the loop.",
            ["Stack"] = "Everything stays (100 %). Riff, bass and lead pile up, Multiply x4 makes a four-bar loop, a drum fill is overdubbed on the second bar of the four and comes back once every four bars.",
            ["Sketch"] = "No grid, no metronome: a phrase played a little off any grid, with small timing slips. The presses come 30 ms before its first note and right after its last note ends, and the loop is exactly that long (not a bar), holding the whole phrase. Every layer is played to the loop's own length.",
            ["Octave"] = "The loop plays an octave down at half speed and you hear only the loop (the input is not monitored): the riff, bass and lead come back low and slow.",
            ["Tape"] = "The loop runs backwards: the riff, bass and lead come back reversed, soft turns, with the live input on top.",
            ["Bed"] = "Only 25 % of the old loop stays at each pass and the loop sits 9 dB down: a quiet bed (riff, bass, lead), and a live lead played over it in bars 6 to 9.",
        };

        [Test, Explicit("writes the listening pack: set NEO_LOOPER_PACK to an output folder")]
        public void WriteTheListeningPack()
        {
            string dir = Environment.GetEnvironmentVariable("NEO_LOOPER_PACK");
            if (string.IsNullOrEmpty(dir)) Assert.Inconclusive("set NEO_LOOPER_PACK");
            Directory.CreateDirectory(dir);
            var parts = new Parts();
            var ticks = Ticks();
            var presets = PresetTests.AllPresets().Where(p => p.Machine == "Neo Looper").Select(p => p.Preset).ToList();
            Assert.That(presets.Count, Is.EqualTo(8));

            var table = new StringBuilder();
            var gates = new StringBuilder();
            var timeline = new StringBuilder("{\n");
            var presses = new StringBuilder();
            int index = 0, clicksTotal = 0;
            var startTimes = new Dictionary<string, double>();
            string freeNote = "";
            var clickWhere = new StringBuilder();
            var noteCounts = new StringBuilder();
            foreach (var preset in presets)
            {
                index++;
                var t = MakeTake(preset, parts);
                string key = Shows.Keys.First(k => preset.StartsWith(k + " "));
                var v0 = PresetValues(preset);
                bool monitor = v0.On(P.Monitor);
                var trigs = t.Presses.Select(p => new LooperRig.Trig(p.Sample, p.Param)).OrderBy(p => p.Sample).ToList();

                // The full performance, and every part on its own (the looper is linear, so each part's share of the output can be measured).
                var (fl, fr) = Place(parts, t);
                var full = Run(preset, fl, fr, trigs);
                var layerRun = new Dictionary<string, (RunResult Run, float[] L, float[] R)>();
                foreach (var name in t.Played.Select(p => p.Part).Distinct())
                {
                    var (pl, pr) = Place(parts, t, name);
                    layerRun[name] = (Run(preset, pl, pr, trigs), pl, pr);
                }

                // Level: the file peaks at -3 dBFS with the metronome on top of the looper's output (the metronome is at -24 dBFS in the file).
                double pk0 = 1e-9;
                for (int i = 0; i < Length; i++) pk0 = Math.Max(pk0, Math.Max(Math.Abs(full.L[i]), Math.Abs(full.R[i])));
                double g0 = Math.Pow(10, PeakDb / 20) / pk0;
                var ol = new float[Length];
                var or = new float[Length];
                var dl = new float[Length];
                var dr = new float[Length];
                double pk1 = 1e-9;
                for (int i = 0; i < Length; i++)
                {
                    float tk = t.Metronome ? ticks[i] : 0f;
                    ol[i] = (float)(full.L[i] * g0) + tk; or[i] = (float)(full.R[i] * g0) + tk;
                    dl[i] = (float)(fl[i] * g0) + tk; dr[i] = (float)(fr[i] * g0) + tk;
                    pk1 = Math.Max(pk1, Math.Max(Math.Abs(ol[i]), Math.Abs(or[i])));
                }
                double g1 = Math.Pow(10, PeakDb / 20) / pk1;
                for (int i = 0; i < Length; i++) { ol[i] *= (float)g1; or[i] *= (float)g1; dl[i] *= (float)g1; dr[i] *= (float)g1; }
                double scale = g0 * g1;

                string file = $"{index:00}-{Slug(preset)}.wav";
                WriteWav(Path.Combine(dir, file), ol, or);

                double pk = 0, sum = 0;
                for (int i = 0; i < Length; i++)
                {
                    pk = Math.Max(pk, Math.Max(Math.Abs(ol[i]), Math.Abs(or[i])));
                    sum += (double)ol[i] * ol[i] + (double)or[i] * or[i];
                }
                double rms = Math.Sqrt(sum / (2.0 * Length));

                // Clicks the take has that its own parts (and metronome) do not: the output's, less those of the dry performance within 10 ms.
                var ownL = ClickDetector.Find(dl); var ownR = ClickDetector.Find(dr);
                var outClicks = ClickDetector.Find(ol).Concat(ClickDetector.Find(or)).ToList();
                var own = ownL.Concat(ownR).ToList();
                var fresh = outClicks.Where(c => !own.Any(o => Math.Abs(o - c) < 480)).ToList();
                clicksTotal += fresh.Count;
                foreach (var c in fresh) clickWhere.AppendLine($"{file}: {c / (double)Rate:0.000} s");

                // ---- landings, and a check against the engine's own states
                var landing = t.Presses.ToDictionary(p => p, p => Landing(p, v0));
                var rec = full.States.FirstOrDefault(s => s.State == LooperState.Recording);
                var play = full.States.FirstOrDefault(s => s.State == LooperState.Playing);
                var r1 = landing[t.Presses[0]];
                var r2 = landing[t.Presses[1]];
                Assert.That(Math.Abs(rec.Pos - BlockStart(r1)), Is.LessThanOrEqualTo(256), $"{preset}: recording starts where the press lands");
                Assert.That(Math.Abs(play.Pos - BlockStart(r2)), Is.LessThanOrEqualTo(256), $"{preset}: the loop plays where the take closes");
                startTimes[key] = r2 / (double)Rate;

                // ---- gate 0: the loop's first pass holds every note of the riff (no note cut at either end)
                {
                    var rr = layerRun[t.RiffPart];
                    Assert.That(rr.Run.LoopL, Is.Not.Null, $"{preset}: a copy of the loop's first pass");
                    int n = rr.Run.LoopL.Length;
                    var whole = Onsets(rr.L, rr.R, 0, Length);
                    var slice = Onsets(rr.L, rr.R, r1, n);
                    var inLoop = Onsets(rr.Run.LoopL, rr.Run.LoopR, 0, n);
                    Assert.That(whole.Count, Is.EqualTo(parts.RiffNotes), $"{preset}: the detector finds the riff's notes");
                    Assert.That(slice.Count, Is.EqualTo(whole.Count), $"{preset}: the recorded window holds every note of the riff");
                    Assert.That(inLoop.Count, Is.EqualTo(whole.Count), $"{preset}: the loop's first pass holds every note");
                    for (int k = 0; k < slice.Count; k++)
                        Assert.That(Math.Abs(inLoop[k] - slice[k]), Is.LessThanOrEqualTo(480), $"{preset}: note {k} sits where it was played (within 10 ms)");
                    double worstMs = Enumerable.Range(0, slice.Count).Max(k => Math.Abs(inLoop[k] - slice[k])) / 48.0;
                    gates.AppendLine($"| {file} | {preset} | the loop's first pass holds every note of the riff | notes played {whole.Count}; in the recorded window {slice.Count}; in the loop {inLoop.Count}; the loop is {Fmt(n / (double)Rate, "0.000")} s, first note {Fmt(inLoop[0] / 48.0)} ms after its start, last note {Fmt((n - inLoop[^1]) / 48.0)} ms before its end; every note within {Fmt(worstMs)} ms of where it was played |");
                    noteCounts.AppendLine($"| {file} | {preset} | {whole.Count} | {slice.Count} | {inLoop.Count} |");
                }

                // ---- gate 1: after layer 1 is recorded and the input stops, the loop alone carries the riff
                var riff = layerRun[t.RiffPart];
                double LayerLoop(string name, int from, int to)
                {
                    var (run, il, ir) = layerRun[name];
                    var rl = new float[Length]; var rr = new float[Length];
                    for (int i = 0; i < Length; i++) { rl[i] = run.L[i] - (monitor ? il[i] : 0f); rr[i] = run.R[i] - (monitor ? ir[i] : 0f); }
                    return Rms(rl, rr, from, to, scale);
                }
                double loopRiff(int from, int to) => LayerLoop(t.RiffPart, from, to);
                int w2a = t.At(2) + Rate / 10 * 3, w2b = t.At(2) + t.Slot - Rate * 6 / 10;
                double riffAlone = Db(loopRiff(w2a, w2b));
                double inputThere = Db(Rms(riff.L, riff.R, w2a, w2b, scale));
                double riffLive = Db(Rms(riff.L, riff.R, t.At(1), t.At(1) + t.Slot, scale));
                Assert.That(riffAlone, Is.GreaterThan(-40), $"{preset}: the loop alone carries the riff");
                gates.AppendLine($"| {file} | {preset} | the loop starts playing (engine state change, block of 256) | at {Fmt(play.Pos / (double)Rate, "0.000")} s; the closing press lands at {Fmt(r2 / (double)Rate, "0.000")} s |");
                gates.AppendLine($"| {file} | {preset} | the riff from the loop alone, input silent (bar 2) | {Fmt(riffAlone)} dBFS from the loop; the input in that window: {Fmt(inputThere)} dBFS (silence); the riff as you played it in bar 1: {Fmt(riffLive)} dBFS over the whole bar |");

                // ---- gate 2: undo takes the lead's energy away, redo brings it back (takes that undo)
                if (t.Presses.Any(p => p.Param == P.Undo))
                {
                    var noUndo = t.Presses.Where(p => p.Param != P.Undo && p.Param != P.Redo).Select(p => new LooperRig.Trig(p.Sample, p.Param)).OrderBy(p => p.Sample).ToList();
                    var lead = layerRun[t.Human ? "leadF" : "lead"];
                    var refRun = Run(preset, lead.L, lead.R, noUndo);
                    double LeadLoop(RunResult rr, int from, int to)
                    {
                        var xl = new float[Length]; var xr = new float[Length];
                        for (int i = 0; i < Length; i++) { xl[i] = rr.L[i] - (monitor ? lead.L[i] : 0f); xr[i] = rr.R[i] - (monitor ? lead.R[i] : 0f); }
                        return Rms(xl, xr, from, to, scale);
                    }
                    int ua = t.At(6) + Rate * 15 / 100, ub = t.At(7), ra = t.At(7) + Rate * 15 / 100, rb = t.At(8) - 1000;
                    double lead0 = Db(LeadLoop(refRun, ua, ub)), lead1 = Db(LeadLoop(lead.Run, ua, ub));
                    double lead2 = Db(LeadLoop(refRun, ra, rb)), lead3 = Db(LeadLoop(lead.Run, ra, rb));
                    Assert.That(lead1, Is.LessThan(lead0 - 30), $"{preset}: undo removes the lead");
                    Assert.That(lead3, Is.EqualTo(lead2).Within(0.5), $"{preset}: redo brings the lead back");
                    gates.AppendLine($"| {file} | {preset} | lead in the loop, after undo (bar 6) | {Fmt(lead1)} dBFS, against {Fmt(lead0)} dBFS without the undo: {Fmt(lead0 - lead1)} dB lower |");
                    gates.AppendLine($"| {file} | {preset} | lead in the loop, after redo (bar 7) | {Fmt(lead3)} dBFS, against {Fmt(lead2)} dBFS without the undo: {Fmt(lead3 - lead2)} dB |");
                }

                // ---- gate 3: Fading Layers: the riff falls by 55 % on each pass
                if (key == "Layers")
                {
                    double first = 0;
                    var ratios = new StringBuilder();
                    for (int k = 0; k < 5; k++)
                    {
                        int b = 2 + 2 * k;
                        double d = Db(loopRiff(t.At(b) + Rate / 10 * 3, t.At(b) + t.Slot - Rate * 6 / 10));
                        if (k == 0) first = d;
                        double want = 20 * Math.Log10(Math.Pow(0.55, k));
                        Assert.That(d - first, Is.EqualTo(want).Within(1.0), $"{preset}: the riff after {k} passes");
                        ratios.Append($"bar {b}: {Fmt(d - first)} dB (expected {Fmt(want)}); ");
                    }
                    gates.AppendLine($"| {file} | {preset} | the riff after 0, 1, 2, 3, 4 passes | {ratios} |");
                }

                // ---- gate: Multiply and the fill. The fill comes back from the loop on one bar of the cycle only.
                if (key == "Stack")
                {
                    var fl4 = new StringBuilder();
                    var ds = new List<double>();
                    for (int b = 9; b <= 12; b++) { double d = Db(LayerLoop(t.Human ? "fillF" : "fill", t.At(b) + Rate / 10, t.At(b) + t.Slot - 1000)); ds.Add(d); fl4.Append($"bar {b}: {Fmt(d)} dBFS; "); }
                    Assert.That(ds[3], Is.GreaterThan(ds.Take(3).Max() + 30), $"{preset}: the fill comes round once in four bars: {fl4}");
                    gates.AppendLine($"| {file} | {preset} | the drum fill from the loop, bars 9 to 12 of a four-bar cycle (it was played in bar 8) | {fl4}it returns only in bar 12 |");
                    gates.AppendLine($"| {file} | {preset} | the loop's length after Multiply x4 | {Fmt(play.Frames / (double)Rate, "0.000")} s as recorded, x4 = {Fmt(4 * play.Frames / (double)Rate, "0.000")} s |");
                }
                else if (key == "Bed")
                {
                    var bl = new StringBuilder();
                    for (int b = 6; b <= 9; b++)
                    {
                        double bed = Db(Rms(Sub(full.L, layerRun["live"].L), Sub(full.R, layerRun["live"].R), t.At(b), t.At(b) + t.Slot, scale));
                        double live = Db(Rms(layerRun["live"].L, layerRun["live"].R, t.At(b), t.At(b) + t.Slot, scale));
                        bl.Append($"bar {b}: bed {Fmt(bed)} dBFS, live lead {Fmt(live)} dBFS; ");
                    }
                    gates.AppendLine($"| {file} | {preset} | the quiet bed (everything but the live lead) against the live lead | {bl}|");
                    for (int k = 0; k < 3; k++)
                    {
                        int b = 2 + 2 * k;
                        gates.AppendLine($"| {file} | {preset} | the riff in the bed after {k} passes (bar {b}) | {Fmt(Db(loopRiff(t.At(b) + Rate / 10 * 3, t.At(b) + t.Slot - Rate * 6 / 10)))} dBFS |");
                    }
                }
                else if (key != "Layers")
                {
                    var fl4 = new StringBuilder();
                    var ds = new List<double>();
                    for (int b = 10; b <= 11; b++) { double d = Db(LayerLoop(t.Human ? "fillF" : "fill", t.At(b) + Rate / 10, t.At(b) + t.Slot - 1000)); ds.Add(d); fl4.Append($"bar {b}: {Fmt(d)} dBFS; "); }
                    gates.AppendLine($"| {file} | {preset} | the drum fill from the loop, bars 10 and 11 of the two-bar cycle | {fl4}|");
                }

                // ---- gate 4: Free Sketch's loop length
                string extra = "";
                if (key == "Sketch")
                {
                    int frames = play.Frames;
                    freeNote = $"Free Sketch's first take is {frames} frames = {Fmt(frames / (double)Rate, "0.000")} s: exactly the time between the two presses (30 ms before the riff's first note, 15 ms after its last note ended), not a whole bar ({Fmt(Bar / (double)Rate, "0.000")} s). Every other pass of this take is played to that length, so nothing slips against what you play.";
                    extra = $" Loop length {frames} frames = {Fmt(frames / (double)Rate, "0.000")} s (a bar would be {Fmt(Bar / (double)Rate, "0.000")} s).";
                }
                table.AppendLine($"| {file} | {preset} | {Shows[key]}{extra} | {Fmt(Db(pk), "0.0")} dBFS | {Fmt(Db(rms), "0.0")} dBFS | {fresh.Count} (the dry performance itself has {own.Count}) |");

                // ---- the presses of this take
                presses.AppendLine($"| {file} | " + string.Join("; ", t.Presses.Select(p => $"{p.Name} pressed {Fmt(p.Sample / (double)Rate, "0.000")} s, lands {Fmt(landing[p] / (double)Rate, "0.000")} s")) + " |");

                // ---- timeline
                var events = new List<(double T, string What)>();
                events.Add((0, t.Metronome ? "Count-in: the metronome alone" : "Count-in: silence (no metronome in this take)"));
                foreach (var (_, start, what) in t.Played) events.Add((start / (double)Rate, what));
                foreach (var p in t.Presses) events.Add((landing[p] / (double)Rate, p.What));
                events = events.Select((e, i) => (e, i)).OrderBy(x => x.e.T).ThenBy(x => x.i).Select(x => x.e).ToList();
                timeline.Append($"  \"{file}\": [\n");
                for (int k = 0; k < events.Count; k++)
                    timeline.Append($"    {{ \"t\": {Fmt(events[k].T, "0.000")}, \"what\": \"{events[k].What.Replace("\"", "'")}\" }}{(k + 1 < events.Count ? "," : "")}\n");
                timeline.Append(index < presets.Count ? "  ],\n" : "  ]\n");
            }
            timeline.Append("}\n");
            File.WriteAllText(Path.Combine(dir, "timeline.json"), timeline.ToString());

            // ---- the three start times
            double tBar = startTimes["Bar"], tBeat = startTimes["Beat"], tFree = startTimes["Sketch"];
            Assert.That(new[] { tBar, tBeat, tFree }.Distinct().Count(), Is.EqualTo(3), "Bar, Beat and Free start their loops at different times");

            var log = new StringBuilder();
            log.AppendLine("# Neo Looper listening pack, round 2");
            log.AppendLine();
            log.AppendLine("Round 1 looped the same drums and chords that kept playing through the monitor, so nothing the looper did could be heard. This pack plays distinct parts, each into the looper once, so every action is audible. Eight files, one factory preset each, 48 kHz, 16-bit, stereo, 20 s, 160 BPM in 4/4 (a bar is 1.5 s). Every file is levelled to a -3 dBFS peak.");
            log.AppendLine();
            log.AppendLine("## The performance (the same in every file; the Fading, Stack and Bed takes change the middle, as noted)");
            log.AppendLine();
            log.AppendLine("A quiet metronome (a tick on every beat, the downbeat higher and louder, -24 dBFS on the downbeat) goes to the output only, never into the looper, so you can hear the grid. Free Sketch has no metronome. In the Bar, Fading, Stack, Octave, Tape and Bed takes every phrase starts on a bar line (bars 1 to 12 below). **Beat Catcher** plays the same performance as a pickup: every phrase starts on beat 3 (0.75 s later than the bar line). **Free Sketch** plays the same four parts with small timing slips (up to 31 ms), in passes of the loop's own length instead of bars.");
            log.AppendLine();
            log.AppendLine("| Bar | What you hear |");
            log.AppendLine("|---|---|");
            log.AppendLine("| 0 | Count-in: the metronome only (Free Sketch: silence) |");
            log.AppendLine("| 1 | Record: you play a chord riff once (layer 1; Neo Poly) |");
            log.AppendLine("| 2 | The take closes and the loop plays. **You stop playing: the riff comes back from the loop alone** |");
            log.AppendLine("| 3 | Overdub: you play a bass line once (layer 2; a second Neo Poly voice) |");
            log.AppendLine("| 4 | You stop playing: riff and bass |");
            log.AppendLine("| 5 | Overdub: you play a short lead once (layer 3) |");
            log.AppendLine("| 6 | Undo: **the lead is gone** (riff and bass stay) |");
            log.AppendLine("| 7 | Redo: **the lead is back** |");
            log.AppendLine("| 8 | Multiply x2: the loop is two bars (the same bar twice) |");
            log.AppendLine("| 9 | Overdub: a drum fill (Neo Drums), played once, lands on one bar of the two |");
            log.AppendLine("| 10 to 11 | The loop alone: the plain bar, then the bar with the fill |");
            log.AppendLine("| 12 | Stop: the loop fades out |");
            log.AppendLine();
            log.AppendLine("Differences: **Fading Layers** does four overdub passes (bass, lead, drum fill, a second lead) and runs on until the chord riff is nearly gone. **Endless Stack** multiplies x4 (no undo and redo), overdubs the fill on the second of the four bars and lets it come round once. **Slow Decay Bed** records the bass and the lead, then you play a live lead (bars 6 to 9, not recorded) over the quiet bed.");
            log.AppendLine();
            log.AppendLine("The presses are those of a player: each Record, Multiply and Stop is pressed 21 to 44 ms before the moment it is meant for (the phrase's first note, or the line where it should stop; the same small set of timings in every take), and Undo and Redo a few tens of ms after the bar line. In Free Sketch the closing press comes 15 ms after the last note has ended, and Multiply just after the loop's start. What the preset does with them is the difference between the takes:");
            log.AppendLine();
            log.AppendLine($"* **Bar** snaps the press to the bar line: the loop starts playing at {Fmt(tBar, "0.000")} s.");
            log.AppendLine($"* **Beat** snaps it to the beat, here beat 3: the loop starts playing at {Fmt(tBeat, "0.000")} s, a bar long, starting on beat 3.");
            log.AppendLine($"* **Free** acts at the press itself: the loop starts at {Fmt(tFree, "0.000")} s and its length is exactly what you pressed, not a whole bar.");
            log.AppendLine();
            log.AppendLine("## Files");
            log.AppendLine();
            log.AppendLine("Peak: every file is levelled to -3 dBFS (the parts are separate, so nothing stacks to clipping). RMS: of the whole file. Clicks: the click detector (second difference against its local mean) on left and right, counting only clicks that the dry performance (the parts and the metronome, without the looper) does not have at the same place.");
            log.AppendLine();
            log.AppendLine("| File | Preset | What it shows | Peak | RMS | Clicks |");
            log.AppendLine("|---|---|---|---|---|---|");
            log.Append(table);
            log.AppendLine();
            log.AppendLine($"Click detector, all files: {clicksTotal} clicks.");
            log.AppendLine();
            log.AppendLine("## Notes in the loop's first pass");
            log.AppendLine();
            log.AppendLine("Note onsets of the riff (a 2 ms level jump), counted in the riff as played, in the part of it the take records, and in the loop's first pass (a copy of the loop taken after the loop-point blend). Every count is the riff's six notes, and each note in the loop sits within 10 ms of where it was played: no note is cut at either end.");
            log.AppendLine();
            log.AppendLine("| File | Preset | Notes played | In the recorded window | In the loop's first pass |");
            log.AppendLine("|---|---|---|---|---|");
            log.Append(noteCounts);
            log.AppendLine();
            log.AppendLine("## Checks made on the audio (each part rendered alone through the same presses, so its share of the loop can be measured)");
            log.AppendLine();
            log.AppendLine("| File | Preset | Check | Result |");
            log.AppendLine("|---|---|---|---|");
            log.Append(gates);
            log.AppendLine();
            log.AppendLine("## When each press lands");
            log.AppendLine();
            log.AppendLine("| File | Presses (when pressed, when it takes effect) |");
            log.AppendLine("|---|---|");
            log.Append(presses);
            log.AppendLine();
            log.AppendLine("## Free Sketch");
            log.AppendLine();
            log.AppendLine(freeNote);
            log.AppendLine();
            log.AppendLine("Round 1's Free Sketch (the same presses as the other takes, a little before each bar line, at 120 BPM): the first take was 94,976 frames, 1,024 frames (21.3 ms) short of the 96,000-frame bar, because Free takes exactly the time between the two presses (rounded down to the start of the block each lands in). The loop therefore restarted 21 ms earlier against the drums on every pass (21, 43, 64 ms ...): the stutter. The engine did what Free is for; the presses made a loop that was not a bar. Round 2 plays Free Sketch to its own loop length, with no metronome and no other music to flam against.");
            log.AppendLine();
            log.AppendLine("## What building this pack found in the engine (fixed in this round, with tests)");
            log.AppendLine();
            log.AppendLine("* **Multiply at an odd bar.** The loop's phase is the song position from where the take began. Multiply made the loop longer but left the head where it was, so at the first wrap of the longer loop the head jumped back to the song's old phase and the first cycle was one bar short: with x4 the drum fill came back in bar 11 instead of bar 12. Multiply now moves the loop's origin with the head. Test `MultiplyKeepsTheLoopsPlaceInTheSongsCycle`.");
            log.AppendLine("* **A step at half speed.** The blend that joins the end of the loop to its start lands after 12 ms of input, but at half speed the head had played only half of the frames it changes, so Octave Down Wash stepped 12 ms after its loop started (a click at 3.012 s). The blend now waits until the head is past them. Test `HalfSpeedDoesNotStepWhenTheLoopPointBlendLands`.");
            File.WriteAllText(Path.Combine(dir, "README.md"), log.ToString());
            Assert.That(clicksTotal, Is.EqualTo(0), clickWhere.ToString());
        }
    }
}
