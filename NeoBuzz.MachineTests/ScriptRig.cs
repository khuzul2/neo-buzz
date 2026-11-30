// A stand-in for the host, for Neo Script's tests (docs/specs/neo-script.md §9): ticks of whole samples (the carry of the fraction as the engine's work loop does),
// blocks that never cross a tick, the transport, tempo changes at ticks and jumps in the song position. It feeds the engine the way the machine does and logs
// everything the engine sends with the sample it falls on and the song position (in beats) it falls at.
using NeoBuzz.Dsp;
using NeoBuzz.Script;

namespace NeoBuzz.MachineTests
{
    internal sealed class ScriptRig
    {
        internal struct Rec
        {
            public long At;               // absolute sample
            public ScriptKind Kind;
            public int Note, Vel, Channel;
            public double Beat;           // the song position it falls at
            public bool Playing;
        }

        public readonly ParamValues V = new ParamValues(Params.Table);
        public readonly ScriptEngine E;
        public int Rate = 48000, Tpb = 4, Block = 64;
        /// <summary>The tempo of a tick (read when the tick starts).</summary>
        public Func<long, double> Bpm = _ => 120.0;
        public bool Playing = true;
        public long Tick;
        public long Abs;
        public readonly List<Rec> Log = new();
        public readonly Dictionary<long, (long Start, int Length)> TickInfo = new();
        /// <summary>Called before every block (to change parameters or the script the way a person does).</summary>
        public Action BeforeBlock;
        /// <summary>Called after every block with the block's first sample (absolute).</summary>
        public Action<long> AfterBlock;

        readonly List<(long At, ScriptEvent Event)> inputs = new();
        int pos, spt;
        double rem;

        public ScriptRig(string script = null, int rate = 48000)
        {
            Rate = rate;
            E = new ScriptEngine(V);
            E.SetSampleRate(rate);
            if (script != null) Load(script);
        }

        public ScriptCompileResult Load(string script)
        {
            var r = E.SetScript(script);
            return r;
        }

        public ScriptRig Set(int p, double value)
        {
            V.Set(p, Params.Table[p].Raw(value));
            return this;
        }

        public ScriptRig SetRaw(int p, int raw)
        {
            V.Set(p, raw);
            return this;
        }

        public void NoteOn(long at, int note, int vel = 100, int channel = 0) => inputs.Add((at, ScriptEvent.On(0, channel, note, vel)));
        public void NoteOff(long at, int note, int channel = 0) => inputs.Add((at, ScriptEvent.Off(0, channel, note)));

        public void Jump(long tick)
        {
            Tick = tick;
            pos = 0;
        }

        /// <summary>The absolute sample a song position (beats) falls at, while no jump has happened.</summary>
        public double BeatToAbs(double beat)
        {
            long tick = (long)Math.Floor(beat * Tpb + 1e-9);
            var info = TickInfo[tick];
            return info.Start + (beat * Tpb - tick) * info.Length;
        }

        public void Run(long samples) => RunCore(Abs + samples, long.MaxValue);

        /// <summary>Runs until the song position reaches this tick.</summary>
        public void RunTo(long tick) => RunCore(long.MaxValue, tick);

        /// <summary>Runs this many bars of four beats from where it is.</summary>
        public void RunBars(double bars) => RunTo(Tick + (long)(bars * 4 * Tpb));

        void RunCore(long end, long endTick)
        {
            inputs.Sort((a, b) => a.At.CompareTo(b.At));
            while (Abs < end && Tick < endTick)
            {
                if (pos == 0)
                {
                    double exact = 60.0 * Rate / (Bpm(Tick) * Tpb) + rem;
                    spt = Math.Max(1, (int)Math.Floor(exact));
                    rem = Math.Clamp(exact - spt, 0, 0.999999);
                    if (Playing) TickInfo[Tick] = (Abs, spt);
                }
                int n = (int)Math.Min(Math.Min(Block, spt - pos), end - Abs);
                BeforeBlock?.Invoke();
                var evs = new List<ScriptEvent>();
                int taken = 0;
                while (taken < inputs.Count && inputs[taken].At < Abs + n)
                {
                    var e = inputs[taken].Event;
                    e.Offset = (int)Math.Max(0, inputs[taken].At - Abs);
                    evs.Add(e);
                    taken++;
                }
                inputs.RemoveRange(0, taken);
                var block = new ScriptBlock { Samples = n, Playing = Playing, Beat = (Tick + pos / (double)spt) / Tpb, SamplesPerBeat = (double)spt * Tpb, BeatsPerBar = 4 };
                E.Process(in block, evs.ToArray());
                int last = 0;
                for (int i = 0; i < E.OutCount; i++)
                {
                    var o = E.Out[i];
                    Assert.That(o.Offset, Is.InRange(0, n - 1), "an event's offset lies inside its block");
                    Assert.That(o.Offset, Is.GreaterThanOrEqualTo(last), "events leave in time order");
                    last = o.Offset;
                    Log.Add(new Rec { At = Abs + o.Offset, Kind = o.Kind, Note = o.Data1, Vel = o.Data2, Channel = o.Channel, Beat = (Tick + (pos + o.Offset) / (double)spt) / Tpb, Playing = Playing });
                }
                AfterBlock?.Invoke(Abs);
                Abs += n;
                pos += n;
                if (pos >= spt)
                {
                    pos = 0;
                    if (Playing) Tick++;
                }
            }
        }

        public IEnumerable<Rec> Ons => Log.Where(r => r.Kind == ScriptKind.NoteOn);
        public IEnumerable<Rec> Offs => Log.Where(r => r.Kind == ScriptKind.NoteOff);

        /// <summary>The notes played, in order.</summary>
        public int[] OnNotes() => Ons.Select(r => r.Note).ToArray();

        /// <summary>A hash of the note events (sample, kind, note, velocity, channel): the same on every platform when the engine is.</summary>
        public ulong Hash()
        {
            ulong h = 14695981039346656037UL;
            foreach (var r in Log)
            {
                foreach (long x in new[] { r.At, (long)r.Kind, r.Note, r.Vel, r.Channel })
                {
                    h ^= (ulong)x;
                    h *= 1099511628211UL;
                }
            }
            return h;
        }

        /// <summary>Every note-on matched by exactly one note-off after it, nothing left sounding: returns the problems.</summary>
        public static List<string> Balance(IEnumerable<Rec> log)
        {
            var problems = new List<string>();
            var on = new Dictionary<(int, int), long>();
            foreach (var r in log)
            {
                var key = (r.Channel, r.Note);
                if (r.Kind == ScriptKind.NoteOn)
                {
                    if (on.ContainsKey(key)) problems.Add($"note {r.Note} on at {r.At} while already on since {on[key]}");
                    on[key] = r.At;
                }
                else if (r.Kind == ScriptKind.NoteOff)
                {
                    if (!on.Remove(key)) problems.Add($"note {r.Note} off at {r.At} without an on");
                }
            }
            foreach (var kv in on) problems.Add($"note {kv.Key.Item2} on at {kv.Value} never released");
            return problems;
        }
    }
}
