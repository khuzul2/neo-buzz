#nullable disable
// Neo Groove (docs/specs/neo-groove.md §5, §6): everything of the machine that needs no host: the engine, the template the song saves, and the analysis that runs
// on a worker thread when a wave has been read. The machine class (NeoGroove.cs) is the glue to the host's parameters, waves and note queues; the tests drive this.

using System;
using System.Threading;
using System.Threading.Tasks;
using NeoBuzz.Dsp;

namespace NeoBuzz.Groove
{
    /// <summary>What the analysis is doing, for the editor.</summary>
    internal enum GrooveStatus { Idle, Reading, Analysing, Done, Failed }

    /// <summary>What a song saves for a Neo Groove machine, besides its parameters (XML through ReBuzz's MachineState): the template taken from a wave. Version 1; fields are only appended.</summary>
    public class GrooveState
    {
        public int Version { get; set; } = 1;
        /// <summary>The wave slot (1 to 200) the template was taken from, 0 for none.</summary>
        public int Slot { get; set; }
        /// <summary>The wave's name when it was analysed.</summary>
        public string WaveName { get; set; }
        /// <summary>The wave's fingerprint: length, rate and a hash of 64 frames ("frames:rate:hash").</summary>
        public string Fingerprint { get; set; }
        /// <summary>How the grid was found: 0 Loop, 1 Beats.</summary>
        public int GridFrom { get; set; }
        /// <summary>The template (GrooveTemplate.ToBytes), base64; empty for none.</summary>
        public string Template { get; set; }

        public GrooveState Copy() => (GrooveState)MemberwiseClone();
    }

    /// <summary>A wave read for the analysis: mono, at its own rate.</summary>
    internal sealed class GrooveClip
    {
        public readonly string Name;
        public readonly float[] Samples;
        public readonly int Rate, Slot;
        public readonly string Fingerprint;

        public GrooveClip(string name, float[] samples, int rate, int slot, string fingerprint = null)
        {
            Name = name ?? ""; Samples = samples; Rate = rate; Slot = slot; Fingerprint = fingerprint ?? FingerprintOf(samples, rate);
        }

        /// <summary>The wave's fingerprint: its length, its rate and a hash of 64 frames spread over it, so the editor can say the wave is not the one the template came from.</summary>
        public static string FingerprintOf(float[] x, int rate)
        {
            ulong h = 1469598103934665603UL;
            int n = x?.Length ?? 0;
            for (int i = 0; i < 64 && n > 0; i++)
            {
                int bits = BitConverter.SingleToInt32Bits(x[(int)((long)i * (n - 1) / 63)]);
                h = (h ^ (uint)bits) * 1099511628211UL;
            }
            return n.ToString() + ":" + rate.ToString() + ":" + h.ToString("x16");
        }
    }

    internal sealed class GrooveCore
    {
        public readonly GrooveEngine Engine;
        readonly ParamValues v;
        readonly object gate = new object();
        GrooveState state = new GrooveState();
        GrooveTemplate fresh;                       // a template just made: the audio thread takes it at the start of a block
        volatile int status;
        volatile string reason;
        long analysisThreadId;
        int analysisRuns;

        /// <summary>"Grid from: Beats": the beat model's analysis (the machine links it as source); null where there is none.</summary>
        public delegate GrooveTemplate BeatsAnalyser(float[] x, int count, int rate, int grid, int feel, int bars, out string reason);
        public BeatsAnalyser Beats { get; set; }

        public GrooveCore(ParamValues values)
        {
            v = values;
            Engine = new GrooveEngine(values);
        }

        public GrooveStatus Status { get => (GrooveStatus)status; set => status = (int)value; }
        public string Reason => reason;
        /// <summary>The thread the last analysis ran on, and how many have run (the tests check that none ran on the audio thread).</summary>
        public long AnalysisThreadId => Interlocked.Read(ref analysisThreadId);
        public int AnalysisRuns => Volatile.Read(ref analysisRuns);
        public bool Fresh => Volatile.Read(ref fresh) != null;

        /// <summary>The song's saved state: the template taken from a wave.</summary>
        public GrooveState Save()
        {
            lock (gate)
            {
                var t = Engine.Stored;
                var s = state.Copy();
                s.Template = t == null ? "" : Convert.ToBase64String(t.ToBytes());
                return s;
            }
        }

        public void Load(GrooveState value)
        {
            lock (gate)
            {
                state = value?.Copy() ?? new GrooveState();
                GrooveTemplate t = null;
                if (!string.IsNullOrEmpty(state.Template))
                {
                    try { t = GrooveTemplate.FromBytes(Convert.FromBase64String(state.Template)); } catch (FormatException) { }
                }
                Engine.Stored = t;
            }
        }

        public GrooveState Origin { get { lock (gate) return state; } }

        /// <summary>The audio thread, at the start of a block: takes the template the analysis made.</summary>
        public void TakeFresh()
        {
            var made = Interlocked.Exchange(ref fresh, null);
            if (made != null) Engine.Stored = made;
        }

        /// <summary>Makes the template of a wave on a worker thread (the grid and how it was found are those of the parameters now); returns the task.</summary>
        public Task Analyse(GrooveClip clip)
        {
            status = (int)GrooveStatus.Analysing;
            int grid = v.Choice(P.Grid), feel = v.Choice(P.Feel), bars = v.Choice(P.Bars), from = v.Choice(P.GridFrom);
            return Task.Run(() =>
            {
                Interlocked.Exchange(ref analysisThreadId, Environment.CurrentManagedThreadId);
                Interlocked.Increment(ref analysisRuns);
                try
                {
                    string why;
                    GrooveTemplate t;
                    if (from == 1)
                        t = Beats != null ? Beats(clip.Samples, clip.Samples.Length, clip.Rate, grid, feel, bars, out why) : Unavailable(out why);
                    else t = GrooveAnalysis.FromLoop(clip.Samples, clip.Samples.Length, clip.Rate, grid, feel, bars, out why);
                    if (t == null) { reason = why ?? "no groove was found"; status = (int)GrooveStatus.Failed; return; }
                    lock (gate)
                    {
                        state.Slot = clip.Slot; state.WaveName = clip.Name; state.Fingerprint = clip.Fingerprint; state.GridFrom = from;
                    }
                    Volatile.Write(ref fresh, t);
                    status = (int)GrooveStatus.Done;
                }
                catch (Exception ex)
                {
                    reason = ex.Message;
                    status = (int)GrooveStatus.Failed;
                }
            });
        }

        static GrooveTemplate Unavailable(out string why) { why = "the beat model is not available here"; return null; }
    }
}
