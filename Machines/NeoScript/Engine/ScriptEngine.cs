#nullable disable
// Neo Script's engine (docs/specs/neo-script.md §4): a note machine run by a compiled script. Pure C#: notes in (with the sample offsets they arrived at), notes
// out (the same), the values of the script's targets, one block at a time; no allocation, no locks. The machine (NeoScript.cs) turns note-wire events into
// ScriptEvents and back, and writes the targets.
//
// Time. A block says where it starts in the song (beats), how many samples a beat is (constant inside a block: the host never lets a block cross a tick, and the
// tempo changes at ticks), and whether the transport plays. Step k of the script's grid happens at k * grid beats and becomes the sample offset
// round((time - blockStart) * samplesPerBeat). A delayed note, a note's end and the bar lines are scheduled in the same domain (beats), so a tempo change never moves
// a step off the grid and never leaves a note out of its length. While the transport is stopped a free clock runs, so a note that arrives (on_note) still plays.
//
// Order at one sample: the notes that end, the notes that were delayed to here, the notes that arrive, the bar's handler, then the step's.
//
// A new script (SetScript, on the caller's thread: it is parsed and compiled there) waits in a slot; the audio thread takes it at the next step or bar line (Swap at),
// or at once while the transport is stopped. Notes already sounding keep their own ends, so none is left hanging.

using System;
using System.Threading;
using NeoBuzz.Dsp;

namespace NeoBuzz.Script
{
    /// <summary>Same numbering as BuzzGUI.Interfaces.NoteMessageKind (the machine casts).</summary>
    internal enum ScriptKind : byte { NoteOn, NoteOff, Controller, PitchBend, Pressure }

    /// <summary>One event in or out: Offset is samples from the start of the block.</summary>
    internal struct ScriptEvent
    {
        public int Offset;
        public ScriptKind Kind;
        public byte Channel;
        public byte Data1;
        public int Data2;

        public static ScriptEvent On(int offset, int channel, int note, int velocity) => new ScriptEvent { Offset = offset, Kind = ScriptKind.NoteOn, Channel = (byte)(channel & 15), Data1 = (byte)(note & 127), Data2 = Math.Clamp(velocity, 1, 127) };
        public static ScriptEvent Off(int offset, int channel, int note) => new ScriptEvent { Offset = offset, Kind = ScriptKind.NoteOff, Channel = (byte)(channel & 15), Data1 = (byte)(note & 127) };
    }

    /// <summary>What the host says about one block.</summary>
    internal struct ScriptBlock
    {
        public int Samples;
        /// <summary>The transport plays. While it does not, the steps and bars do not run.</summary>
        public bool Playing;
        /// <summary>The song position at the block's first sample, in beats (quarter notes).</summary>
        public double Beat;
        /// <summary>Samples in a beat at this block's tempo.</summary>
        public double SamplesPerBeat;
        /// <summary>Beats in a bar (4 unless the song says otherwise).</summary>
        public double BeatsPerBar;
    }

    internal enum ScriptStatus { NoScript, Running, Stopped }

    internal sealed class ScriptEngine : IScriptSink
    {
        public const int OutputCapacity = 4096;
        const int Reserve = 300;                    // room kept for the ends of everything that can be sounding (128) and the notes passed on
        const int PendingCapacity = 512;
        const double Eps = 1e-9;

        readonly ParamValues v;
        int rate = 48000;

        /// <summary>What the last <see cref="Process"/> sent: events in time order, offsets inside the block.</summary>
        public readonly ScriptEvent[] Out = new ScriptEvent[OutputCapacity];
        public int OutCount;

        // -------------------------------------------------------------------------------------------------------------- the program
        ScriptProgram active;
        ScriptProgram staged;           // taken from the slot, waiting for its boundary (audio thread)
        ScriptProgram slot;             // the slot SetScript fills (any thread); Interlocked
        readonly ScriptContext ctx = new ScriptContext();
        volatile ScriptErrorInfo lastError;
        volatile string activeText = "";
        volatile int overBudget = -1;
        int overBudgetCount;
        int resetRequest, panicRequest;

        sealed class ScriptErrorInfo { public ScriptDiagnostic Diagnostic; public string Text; }

        // -------------------------------------------------------------------------------------------------------------- notes
        readonly bool[] genOn = new bool[128];
        readonly int[] genId = new int[128];
        readonly bool[] passed = new bool[16 * 128];
        int nextId;

        readonly double[] penDue = new double[PendingCapacity];
        readonly double[] penLen = new double[PendingCapacity];       // beats (for an on: how long the note lasts)
        readonly byte[] penKind = new byte[PendingCapacity];          // 0 off, 1 on
        readonly byte[] penPitch = new byte[PendingCapacity];
        readonly byte[] penVel = new byte[PendingCapacity];
        readonly int[] penId = new int[PendingCapacity];
        readonly long[] penSeq = new long[PendingCapacity];
        int penCount;
        long seq;
        public int Dropped;

        // -------------------------------------------------------------------------------------------------------------- targets
        public const int Targets = ScriptProgram.MaxTargets;
        readonly double[] goal = new double[Targets];
        readonly double[] cur = new double[Targets];
        readonly bool[] has = new bool[Targets];
        string[] drivenNames = new string[Targets];

        // -------------------------------------------------------------------------------------------------------------- the clock
        bool wasPlaying, wasRun, started;
        double freeBeat, expectedBeat;
        long nextK, nextBar;
        double grid = 0.25, bpb = 4, spb = 24000, beat0;
        int n;
        int curOffset;
        double curTime;
        long stepNow, barNow;

        public ScriptEngine(ParamValues values)
        {
            v = values;
            ctx.Sink = this;
        }

        public void SetSampleRate(int hz) { rate = Math.Max(8000, hz); }

        // ==================================================================================================================== the script (any thread)

        /// <summary>
        /// Parses and compiles a script on the caller's thread and, when it compiles, stages it: it takes over at the next step or bar line (or at once while
        /// the transport is stopped). A script that does not compile changes nothing: the last good one keeps running, and the problem is kept for the editor.
        /// </summary>
        public ScriptCompileResult SetScript(string text)
        {
            var r = ScriptCompiler.Compile(text);
            if (r.Ok)
            {
                lastError = null;
                overBudget = -1;
                activeText = text ?? "";
                Interlocked.Exchange(ref slot, r.Program);
            }
            else lastError = new ScriptErrorInfo { Diagnostic = r.Error.Value, Text = text ?? "" };
            return r;
        }

        /// <summary>The text of the script that last compiled (what is running, or about to).</summary>
        public string Text => activeText;

        /// <summary>The problem of the last script that did not compile, or null (after a script that compiled).</summary>
        public ScriptDiagnostic? Error => lastError?.Diagnostic;

        /// <summary>The text that has the problem (for the editor to tell whether it still applies).</summary>
        public string ErrorText => lastError?.Text;

        /// <summary>Names of the targets of the script that runs (or is about to).</summary>
        public string[] TargetNames => (slot ?? staged ?? active)?.TargetNames ?? Array.Empty<string>();

        public ScriptProgram Program => active;

        /// <summary>The handler that went over its budget since the script was set or reset: its name, or null.</summary>
        public string OverBudgetIn => overBudget >= 0 ? Handler.Names[overBudget] : null;

        public int OverBudgetCount => Volatile.Read(ref overBudgetCount);

        /// <summary>Puts the variables, the seed and the notes back as at the start; on_start runs again (at the next block).</summary>
        public void RequestReset() => Volatile.Write(ref resetRequest, 1);

        /// <summary>Every note the script sounds ends at the next block.</summary>
        public void RequestPanic() => Volatile.Write(ref panicRequest, 1);

        /// <summary>Compiles a text without taking it (the editor's live check): the problem, or null.</summary>
        public static ScriptDiagnostic? Check(string text) => ScriptCompiler.Compile(text).Error;

        public long CurrentStep => Volatile.Read(ref stepNow);
        public long CurrentBar => Volatile.Read(ref barNow);

        /// <summary>The notes sounding now.</summary>
        public int SoundingCount
        {
            get
            {
                int c = 0;
                for (int i = 0; i < 128; i++) if (genOn[i]) c++;
                for (int i = 0; i < passed.Length; i++) if (passed[i]) c++;
                return c;
            }
        }

        /// <summary>The value (0 to 1) a target has now (smoothed), and whether the script has set it.</summary>
        public double TargetValue(int i) => cur[i];
        public bool TargetDriven(int i) => has[i];

        /// <summary>The names of the variables and their values, for the agent (allocates: not the audio thread).</summary>
        public ScriptProgram Active => active;

        // ==================================================================================================================== the block (audio thread)

        /// <summary>Whether the instant <paramref name="t"/> (beats) falls inside this block, and the sample offset it falls on (not before the offset we are at).</summary>
        bool Due(double t, out int offset)
        {
            double o = Math.Round((t - beat0) * spb);
            if (o >= n) { offset = n; return false; }
            offset = o < curOffset ? curOffset : (int)o;
            return true;
        }

        public void Process(in ScriptBlock block, ReadOnlySpan<ScriptEvent> input)
        {
            OutCount = 0;
            n = Math.Max(1, block.Samples);
            spb = block.SamplesPerBeat > 0 ? block.SamplesPerBeat : rate * 0.5;
            bpb = block.BeatsPerBar >= 1 ? block.BeatsPerBar : 4;
            curOffset = 0;
            bool playing = block.Playing;
            beat0 = playing ? block.Beat : freeBeat;
            bool run = v.On(P.Run);
            ctx.Tempo = 60.0 * rate / spb;
            for (int i = 0; i < 8; i++) ctx.Knobs[i] = v.Value(P.MacroA + i);

            // A new script while the script is not playing takes over at once.
            if (!(playing && run) && Volatile.Read(ref slot) != null)
            {
                var s = Interlocked.Exchange(ref slot, null);
                if (s != null) Adopt(s, false);
            }

            if (Interlocked.Exchange(ref panicRequest, 0) != 0) Release();

            if (!run)
            {
                // Off: the machine is transparent. What the script had sounding ends, what arrives goes through.
                if (wasRun) Release();
                for (int i = 0; i < input.Length; i++) AddRaw(input[i].Offset, input[i]);
                wasRun = false;
                wasPlaying = playing;
                started = false;
                Finish();
                return;
            }

            bool startNow = false;
            if (playing)
            {
                if (!wasPlaying || !wasRun || !started) startNow = true;
                else if (Math.Abs(beat0 - expectedBeat) > 0.05)
                {
                    // The song jumped (a loop, a locate): the notes end, the grid is found again where the position says.
                    Release();
                    nextK = (long)Math.Ceiling(beat0 / grid - Eps);
                    nextBar = (long)Math.Ceiling(beat0 / bpb - Eps);
                }
            }
            else if (wasPlaying)
            {
                Release();
                started = false;
            }

            bool resetNow = Interlocked.Exchange(ref resetRequest, 0) != 0;

            if (startNow)
            {
                Release();
                var s = Interlocked.Exchange(ref slot, null);
                if (s != null) staged = s;
                if (staged != null) { Adopt(staged, false); staged = null; }
                else if (active != null && v.On(P.ResetOnStart)) ResetProgram();
                SetGrid();
                nextK = (long)Math.Ceiling(beat0 / grid - Eps);
                nextBar = (long)Math.Ceiling(beat0 / bpb - Eps);
                started = true;
                RunHandler(Handler.OnStart, beat0);
            }
            else if (resetNow && active != null)
            {
                Release();
                ResetProgram();
                RunHandler(Handler.OnStart, beat0);
            }
            else SetGrid();

            int inPos = 0;
            bool swapAtBar = v.Choice(P.SwapAt) == 1;
            for (int guard = 0; guard < 200000; guard++)
            {
                // The earliest thing that happens in this block (ties: the notes that end, those delayed, a note that arrives, the bar, the step).
                int best = -1;
                int bestOffset = int.MaxValue;
                int bestPending = PendingBest(out double due);
                if (bestPending >= 0 && Due(due, out int po)) { best = penKind[bestPending] == 0 ? 0 : 1; bestOffset = po; }
                if (inPos < input.Length)
                {
                    int o = Math.Max(curOffset, input[inPos].Offset);
                    if (o < n && o < bestOffset) { best = 2; bestOffset = o; }
                }
                if (playing && started && (active != null || Volatile.Read(ref slot) != null || staged != null))
                {
                    if (Due(nextBar * bpb, out int ob) && ob < bestOffset) { best = 3; bestOffset = ob; }
                    if (Due(nextK * grid, out int os) && os < bestOffset) { best = 4; bestOffset = os; }
                }
                if (best < 0) break;
                curOffset = bestOffset;
                switch (best)
                {
                    case 0:
                    {
                        int p = penPitch[bestPending];
                        if (genOn[p] && genId[p] == penId[bestPending]) { Add(ScriptEvent.Off(curOffset, 0, p), true); genOn[p] = false; }
                        RemovePending(bestPending);
                        break;
                    }
                    case 1:
                    {
                        double d = penDue[bestPending], len = penLen[bestPending];
                        int p = penPitch[bestPending], vel = penVel[bestPending];
                        RemovePending(bestPending);
                        curTime = d;
                        EmitOn(p, vel, d, len);
                        break;
                    }
                    case 2:
                        Arrive(in input[inPos++]);
                        break;
                    case 3:
                    {
                        double t = nextBar * bpb;
                        double oldGrid = grid;
                        TakeSwap(swapAtBar, true, t);
                        if (grid != oldGrid) nextK = (long)Math.Ceiling(t / grid - Eps);
                        RunHandler(Handler.OnBar, t, nextBar);
                        nextBar++;
                        break;
                    }
                    case 4:
                    {
                        double t = nextK * grid;
                        double oldGrid = grid;
                        long k = nextK;
                        TakeSwap(swapAtBar, false, t);
                        if (grid != oldGrid)
                        {
                            // A new grid: the step in hand counts only where it is a step of the new one.
                            nextK = (long)Math.Ceiling(t / grid - Eps);
                            if (Math.Abs(nextK * grid - t) > 1e-9) break;
                            k = nextK;
                        }
                        RunHandler(Handler.OnStep, t, -1, k);
                        Volatile.Write(ref stepNow, k);
                        nextK = k + 1;
                        break;
                    }
                }
            }

            wasRun = true;
            wasPlaying = playing;
            Finish();
        }

        void Finish()
        {
            expectedBeat = beat0 + n / spb;
            freeBeat = expectedBeat;
            Volatile.Write(ref barNow, (long)Math.Floor(beat0 / bpb));
            AdvanceTargets();
        }

        void SetGrid()
        {
            var p = active;
            grid = p != null ? p.GridBeats : 0.25;
        }

        // ==================================================================================================================== swapping

        /// <summary>Makes <paramref name="p"/> the running program. <paramref name="runStart"/>: run its on_start now.</summary>
        void Adopt(ScriptProgram p, bool runStart)
        {
            // A target keeps its place while the new script names the same target there; else it is let go.
            for (int i = 0; i < Targets; i++)
            {
                string name = i < p.TargetNames.Length ? p.TargetNames[i] : null;
                if (name == null || name != drivenNames[i]) { has[i] = false; goal[i] = 0; cur[i] = 0; }
                drivenNames[i] = name;
            }
            active = p;
            grid = p.GridBeats;
            p.ResetMemory();
            ctx.SeedRandom(p.Seed);
            overBudget = -1;
            if (runStart) RunHandler(Handler.OnStart, curTime);
        }

        void ResetProgram()
        {
            var p = active;
            if (p == null) return;
            p.ResetMemory();
            ctx.SeedRandom(p.Seed);
            overBudget = -1;
        }

        /// <summary>At a step or a bar line: a script that is waiting takes over, if this is its boundary.</summary>
        void TakeSwap(bool atBar, bool isBar, double t)
        {
            var s = Volatile.Read(ref slot) != null ? Interlocked.Exchange(ref slot, null) : null;
            if (s != null) staged = s;
            if (staged == null) return;
            // Swap at Bar waits for a bar line; at Step the first boundary of any kind will do.
            if (atBar && !isBar) return;
            var p = staged;
            staged = null;
            curTime = t;
            Adopt(p, true);
        }

        // ==================================================================================================================== handlers

        void RunHandler(int handler, double t, long barIndex = -1, long stepIndexOverride = -1)
        {
            var p = active;
            if (p == null || !p.Has(handler)) return;
            curTime = t;
            double stepIndex = stepIndexOverride >= 0 ? stepIndexOverride : Math.Floor(t / grid + Eps);
            double bar = barIndex >= 0 ? barIndex : Math.Floor(t / bpb + Eps);
            ctx.Step = stepIndex;
            ctx.Bar = bar;
            ctx.Beat = Math.Floor(t - bar * bpb + Eps);
            if (ctx.Beat < 0) ctx.Beat = 0;
            ctx.InPitch = 0;
            ctx.InVel = 0;
            if (!ScriptVm.Run(p, handler, ctx))
            {
                overBudget = handler;
                Interlocked.Increment(ref overBudgetCount);
            }
        }

        // ==================================================================================================================== notes in

        void Arrive(in ScriptEvent e)
        {
            int p = e.Data1;
            int ch = e.Channel & 15;
            switch (e.Kind)
            {
                case ScriptKind.NoteOn:
                {
                    var prog = active;
                    bool pass = false;
                    if (prog != null && prog.Has(Handler.OnNote))
                    {
                        curTime = beat0 + curOffset / spb;
                        ctx.Step = Math.Floor(curTime / grid + Eps);
                        ctx.Bar = Math.Floor(curTime / bpb + Eps);
                        ctx.Beat = Math.Max(0, Math.Floor(curTime - ctx.Bar * bpb + Eps));
                        ctx.InPitch = p;
                        ctx.InVel = e.Data2;
                        ctx.Pass = false;
                        if (!ScriptVm.Run(prog, Handler.OnNote, ctx))
                        {
                            overBudget = Handler.OnNote;
                            Interlocked.Increment(ref overBudgetCount);
                        }
                        pass = ctx.Pass;
                        ctx.InPitch = 0;
                        ctx.InVel = 0;
                    }
                    if (pass)
                    {
                        int idx = ch * 128 + p;
                        if (passed[idx]) Add(ScriptEvent.Off(curOffset, ch, p), true);
                        Add(ScriptEvent.On(curOffset, ch, p, e.Data2), false);
                        passed[idx] = true;
                    }
                    break;
                }
                case ScriptKind.NoteOff:
                {
                    int idx = ch * 128 + p;
                    if (passed[idx])
                    {
                        passed[idx] = false;
                        Add(ScriptEvent.Off(curOffset, ch, p), true);
                    }
                    break;
                }
                default:
                    Add(new ScriptEvent { Offset = curOffset, Kind = e.Kind, Channel = e.Channel, Data1 = e.Data1, Data2 = e.Data2 }, false);
                    break;
            }
        }

        void AddRaw(int offset, in ScriptEvent e)
        {
            var x = e;
            x.Offset = Math.Max(curOffset, Math.Min(n - 1, offset));
            curOffset = x.Offset;
            if (OutCount < OutputCapacity) Out[OutCount++] = x;
        }

        /// <summary>Appends an event. An end (<paramref name="mustFit"/>) may use the room kept in reserve.</summary>
        void Add(in ScriptEvent e, bool mustFit)
        {
            int limit = mustFit ? OutputCapacity : OutputCapacity - Reserve;
            if (OutCount >= limit) { Dropped++; return; }
            Out[OutCount++] = e;
        }

        // ==================================================================================================================== notes out (the sink)

        void IScriptSink.Note(double pitch, double vel, double len, double delay)
        {
            if (!double.IsFinite(pitch)) return;
            int p = (int)Math.Round(Math.Clamp(pitch, 0, 127));
            int vl = (int)Math.Round(Math.Clamp(double.IsFinite(vel) ? vel : 100, 1, 127));
            double l = double.IsFinite(len) ? Math.Clamp(len, 0.001, 1024) : 1;
            double d = double.IsFinite(delay) ? Math.Clamp(delay, 0, 1024) : 0;
            double lenBeats = l * grid;
            if (d <= 0) { EmitOn(p, vl, curTime, lenBeats); return; }
            if (penCount + 2 > PendingCapacity) { Dropped++; return; }
            AddPending(1, curTime + d * grid, lenBeats, p, vl, 0);
        }

        void IScriptSink.SetTarget(int slotIndex, double value)
        {
            if (slotIndex < 0 || slotIndex >= Targets || active == null || slotIndex >= active.TargetCount) return;
            double x = double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
            goal[slotIndex] = x;
            if (!has[slotIndex]) { has[slotIndex] = true; cur[slotIndex] = x; }
        }

        void EmitOn(int p, int vel, double tOn, double lenBeats)
        {
            if (OutCount >= OutputCapacity - Reserve || penCount >= PendingCapacity) { Dropped++; return; }
            if (genOn[p]) { Add(ScriptEvent.Off(curOffset, 0, p), true); genOn[p] = false; }
            Add(ScriptEvent.On(curOffset, 0, p, vel), false);
            genOn[p] = true;
            int id = ++nextId;
            genId[p] = id;
            AddPending(0, tOn + lenBeats, 0, p, 0, id);
        }

        void AddPending(byte kind, double due, double len, int pitch, int vel, int id)
        {
            int i = penCount++;
            penDue[i] = due;
            penLen[i] = len;
            penKind[i] = kind;
            penPitch[i] = (byte)pitch;
            penVel[i] = (byte)vel;
            penId[i] = id;
            penSeq[i] = ++seq;
        }

        void RemovePending(int i)
        {
            int last = --penCount;
            if (i != last)
            {
                penDue[i] = penDue[last]; penLen[i] = penLen[last]; penKind[i] = penKind[last]; penPitch[i] = penPitch[last];
                penVel[i] = penVel[last]; penId[i] = penId[last]; penSeq[i] = penSeq[last];
            }
        }

        /// <summary>The pending entry that happens first (by offset, then ends before starts, then in the order they were made).</summary>
        int PendingBest(out double due)
        {
            int best = -1;
            long bestOffset = long.MaxValue;
            due = double.MaxValue;
            for (int i = 0; i < penCount; i++)
            {
                double o = Math.Round((penDue[i] - beat0) * spb);
                long oi = o < curOffset ? curOffset : (long)o;
                if (best < 0 || oi < bestOffset || (oi == bestOffset && (penKind[i] < penKind[best] || (penKind[i] == penKind[best] && penSeq[i] < penSeq[best]))))
                {
                    best = i;
                    bestOffset = oi;
                    due = penDue[i];
                }
            }
            return best;
        }

        /// <summary>Every note that sounds ends at the current offset; nothing waits.</summary>
        void Release()
        {
            for (int p = 0; p < 128; p++)
                if (genOn[p]) { Add(ScriptEvent.Off(curOffset, 0, p), true); genOn[p] = false; }
            for (int i = 0; i < passed.Length; i++)
                if (passed[i]) { passed[i] = false; Add(ScriptEvent.Off(curOffset, i >> 7, i & 127), true); }
            penCount = 0;
        }

        // ==================================================================================================================== targets

        void AdvanceTargets()
        {
            var p = active;
            if (p == null) return;
            double seconds = n / (double)rate;
            for (int i = 0; i < Targets && i < p.TargetCount; i++)
            {
                if (!has[i]) continue;
                double ms = p.TargetSmoothMs[i];
                double d = goal[i] - cur[i];
                if (ms <= 0) { cur[i] = goal[i]; continue; }
                double step = seconds / (ms * 0.001);
                cur[i] += d > step ? step : d < -step ? -step : d;
            }
        }

        // ==================================================================================================================== state for the editor

        /// <summary>A line for the status strip: what the machine is doing (allocates; the UI thread).</summary>
        public string StatusText()
        {
            var err = lastError;
            if (err != null)
                return $"Error at line {err.Diagnostic.Line}: {err.Diagnostic.Message}" + (active != null ? " (the last good script keeps running)" : "");
            string over = OverBudgetIn;
            if (over != null) return $"Over budget in {over}: a script event may run {ScriptProgram.Budget} instructions";
            if (active == null && slot == null && staged == null) return "No script";
            return v.On(P.Run) ? "Running" : "Stopped";
        }

        public bool HasError => lastError != null;
    }
}
