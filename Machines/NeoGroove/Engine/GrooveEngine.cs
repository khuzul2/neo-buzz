#nullable disable
// Neo Groove (docs/specs/neo-groove.md): the note engine. Notes in (sorted by sample offset within the block), the same notes out, moved in time and
// velocity to a groove template.
//
//  * Where a note is: the song's beat at the start of the block (the machine sets it) plus the note's offset in the block at the tempo of the moment. The nearest
//    step of the template takes it. Its groove position is that step's line plus the step's offset; Timing says how far the note moves toward it (0 %: not at all,
//    100 %: onto it, 150 %: past it). Its velocity is scaled by the step's level in dB, times Velocity.
//  * Every note leaves Lookahead samples after it arrives, plus its shift; a shift earlier than the lookahead is cut to it. So early notes are possible, and the
//    machine reports the lookahead as its latency (the engine compensates the instrument's track by it, docs/specs/note-wires.md).
//  * Everything that is sent goes through ONE timeline (a heap ordered by sample, then by the order it was queued), as in Neo Notes. A note off is placed with its
//    note on: As played by the same delay, Follow groove by the groove position of the step it falls on; never before its note on; per key never before the last
//    thing sent for that key, so a retrigger never lets an old note off silence the new note.
//  * Every note on that goes out has its note off. A stop, a transport stop or a panic drops what has not been sent (a note on and its note off together) and
//    sends a note off for each note that is sounding.
//  * While the transport does not play there is no grid: notes pass, delayed by the lookahead, unchanged.
// No allocation after the constructor; no locks (the audio thread owns it).

using System;
using NeoBuzz.Dsp;

namespace NeoBuzz.Groove
{
    /// <summary>A note event as the engine sees it (the machine converts to and from the host's NoteMessage). Kind is the host's: 0 on, 1 off, 2 controller, 3 pitch bend, 4 pressure.</summary>
    internal struct GrooveEvent
    {
        public int Offset;
        public byte Kind;
        public byte Channel;
        public byte Data1;
        public int Data2;
        public const byte On = 0, Off = 1;
    }

    internal sealed class GrooveEngine
    {
        public const int QueueCapacity = 16384, QueueReserve = 2048;
        public const int InputCapacity = 4096, InputReserve = 256;
        public const int WireLimit = 1024;
        const int OutputCapacity = 4096;
        const int Fifo = 16;                       // note ons of one key that wait for their note off

        struct Timed
        {
            public long Time, Seq;
            public int Arg;
            public byte Type, Channel, Data1, Vel;
        }

        const byte TOn = 0, TOff = 1, TPass = 2;

        readonly ParamValues v;
        readonly Timed[] heap = new Timed[QueueCapacity];
        int qCount;
        long qSeq;

        // Per key (channel x pitch): the note ons that wait for a note off (their delay and their out time), the last time sent, the notes sounding.
        readonly long[] fifoDelay = new long[16 * 128 * Fifo];
        readonly long[] fifoOut = new long[16 * 128 * Fifo];
        readonly byte[] fifoHead = new byte[16 * 128], fifoCount = new byte[16 * 128];
        readonly long[] lastOut = new long[16 * 128];
        readonly byte[] sounding = new byte[16 * 128];

        readonly GrooveEvent[] input = new GrooveEvent[InputCapacity];
        int inputCount;
        readonly GrooveEvent[] output = new GrooveEvent[OutputCapacity];
        int outputCount;

        long now;
        int rate = 48000;
        double samplesPerBeat = 24000;
        bool panic;
        GrooveTemplate stored;

        public GrooveEngine(ParamValues values)
        {
            v = values;
            BuiltInGrooves.Warm();
            ResetKeys();
        }

        public void SetSampleRate(int sampleRate) => rate = Math.Max(8000, sampleRate);

        public double SamplesPerBeat
        {
            get => samplesPerBeat;
            set => samplesPerBeat = value > 1 ? value : rate * 0.5;
        }

        /// <summary>The song's beat at the start of the next block (set by the machine each block), and whether the song plays.</summary>
        public double Beat { get; set; }
        public bool Playing { get; set; }

        /// <summary>The template analysed from a wave and saved in the song (null before there is one). Set between blocks; the engine only reads it.</summary>
        public GrooveTemplate Stored
        {
            get => stored;
            set => stored = value;
        }

        /// <summary>The template that applies now: the built-in groove, or the stored one when Source is Wave (a straight groove while there is none).</summary>
        public GrooveTemplate Active
        {
            get
            {
                if (v.Choice(P.Source) == 1 && stored != null) return stored;
                return BuiltInGrooves.Get(v.Choice(P.Source) == 1 ? 0 : v.Choice(P.Groove), v.Choice(P.Grid), v.Choice(P.Feel), v.Choice(P.Bars));
            }
        }

        /// <summary>The lookahead in samples: what the machine reports as its latency.</summary>
        public int LookaheadSamples => (int)Math.Floor(v.Value(P.Lookahead) * rate / 1000.0 + 0.5);

        public long Dropped { get; private set; }
        public long SentOn { get; private set; }
        public long SentOff { get; private set; }
        public int Pending => qCount;
        public int PeakPending { get; private set; }
        public long Position => now;

        public int SoundingKeys
        {
            get
            {
                int n = 0;
                for (int i = 0; i < sounding.Length; i++) if (sounding[i] > 0) n++;
                return n;
            }
        }

        public void Input(in GrooveEvent e)
        {
            if (inputCount >= InputCapacity || (e.Kind != GrooveEvent.Off && inputCount >= InputCapacity - InputReserve)) { Dropped++; return; }
            input[inputCount++] = e;
        }

        public void Panic() => panic = true;

        /// <summary>Forgets everything without sending anything (a render starts from nothing).</summary>
        public void Reset()
        {
            qCount = 0; inputCount = 0; outputCount = 0; now = 0; panic = false; Beat = 0; Playing = false;
            ResetKeys();
        }

        void ResetKeys()
        {
            Array.Clear(fifoHead); Array.Clear(fifoCount); Array.Clear(sounding);
            Array.Fill(lastOut, long.MinValue);
        }

        // ---------------------------------------------------------------------------------------------------------------- the block

        public ReadOnlySpan<GrooveEvent> Process(int n)
        {
            outputCount = 0;
            SortInput();
            long end = now + n;
            if (panic)
            {
                panic = false;
                PanicAll(now);
            }
            var tpl = Active;
            double timing = v.Value(P.Timing) / 100.0, velocity = v.Value(P.Velocity) / 100.0;
            bool follow = v.Choice(P.LengthMode) == 1;
            long look = LookaheadSamples;
            for (int i = 0; i < inputCount; i++)
            {
                ref var e = ref input[i];
                long t = now + Math.Clamp(e.Offset, 0, Math.Max(0, n - 1));
                Flush(t);
                switch (e.Kind)
                {
                    case GrooveEvent.On: Begin(e.Channel, e.Data1, e.Data2, t, e.Offset, tpl, timing, velocity, look); break;
                    case GrooveEvent.Off: End(e.Channel, e.Data1, t, e.Offset, tpl, timing, follow, look); break;
                    default:
                        if (e.Kind == 2 && (e.Data1 == 123 || e.Data1 == 120)) PanicAll(t);
                        PushPass(e.Kind, e.Channel, e.Data1, e.Data2, t + look);
                        break;
                }
            }
            inputCount = 0;
            Flush(end - 1);
            now = end;
            return new ReadOnlySpan<GrooveEvent>(output, 0, outputCount);
        }

        void SortInput()
        {
            for (int i = 1; i < inputCount; i++)
                if (input[i].Offset < input[i - 1].Offset)
                {
                    for (int a = 1; a < inputCount; a++)
                    {
                        var x = input[a];
                        int b = a - 1;
                        while (b >= 0 && input[b].Offset > x.Offset) { input[b + 1] = input[b]; b--; }
                        input[b + 1] = x;
                    }
                    return;
                }
        }

        /// <summary>
        /// The shift of a note at block offset <paramref name="offset"/> in samples (positive: later), and its step's level in dB. 0 and 0 while the song does not play.
        /// </summary>
        void Place(GrooveTemplate tpl, int offset, double timing, long look, out long shift, out double levelDb)
        {
            shift = 0; levelDb = 0;
            if (!Playing || tpl == null) return;
            int spb = tpl.StepsPerBeat;
            double stepSamples = samplesPerBeat / spb;
            double p = (Beat + offset / samplesPerBeat) * spb;
            double s = Math.Floor(p + 0.5);
            int idx = (int)(((long)s % tpl.Steps + tpl.Steps) % tpl.Steps);
            double toLine = (s - p) * stepSamples;
            double groove = toLine + tpl.Offset[idx] / 10000.0 * stepSamples;
            levelDb = tpl.Level[idx] / 100.0;
            if (timing > 0)
            {
                shift = (long)Math.Floor(timing * groove + 0.5);
                if (shift < -look) shift = -look;
            }
        }

        void Begin(int ch, int note, int vel, long t, int offset, GrooveTemplate tpl, double timing, double velocity, long look)
        {
            int key = ch * 128 + note;
            if (fifoCount[key] >= Fifo || !Room(1, false)) { Dropped++; return; }
            Place(tpl, offset, timing, look, out long shift, out double db);
            long outT = t + look + shift;
            if (outT < lastOut[key]) outT = lastOut[key];
            int vOut = vel;
            if (velocity > 0 && db != 0)
            {
                double g = PortableMath.Exp10(db * velocity / 20.0);
                vOut = Math.Clamp((int)Math.Floor(vel * g + 0.5), 1, 127);
            }
            lastOut[key] = outT;
            int slot = key * Fifo + (fifoHead[key] + fifoCount[key]) % Fifo;
            fifoDelay[slot] = outT - t;
            fifoOut[slot] = outT;
            fifoCount[key]++;
            Push(new Timed { Time = outT, Type = TOn, Channel = (byte)ch, Data1 = (byte)note, Arg = vOut });
        }

        void End(int ch, int note, long t, int offset, GrooveTemplate tpl, double timing, bool follow, long look)
        {
            int key = ch * 128 + note;
            if (fifoCount[key] == 0) return;             // an off for a note we did not start: nothing to end
            int slot = key * Fifo + fifoHead[key];
            fifoHead[key] = (byte)((fifoHead[key] + 1) % Fifo);
            fifoCount[key]--;
            long onOut = fifoOut[slot];
            long outT;
            if (follow)
            {
                Place(tpl, offset, timing, look, out long shift, out _);
                outT = t + look + shift;
            }
            else outT = t + fifoDelay[slot];
            if (outT < onOut) outT = onOut;
            if (outT < lastOut[key]) outT = lastOut[key];
            lastOut[key] = outT;
            Push(new Timed { Time = outT, Type = TOff, Channel = (byte)ch, Data1 = (byte)note });
        }

        void PanicAll(long t)
        {
            qCount = 0;
            for (int key = 0; key < sounding.Length; key++)
            {
                if (sounding[key] > 0 && outputCount < OutputCapacity)
                {
                    output[outputCount++] = new GrooveEvent { Offset = (int)Math.Max(0, t - now), Kind = GrooveEvent.Off, Channel = (byte)(key >> 7), Data1 = (byte)(key & 127) };
                    SentOff++;
                }
            }
            ResetKeys();
        }

        // ---------------------------------------------------------------------------------------------------------------- the timeline

        static bool Less(in Timed a, in Timed b) => a.Time < b.Time || (a.Time == b.Time && a.Seq < b.Seq);

        bool Room(int places, bool reserve) => qCount + places <= (reserve ? QueueCapacity : QueueCapacity - QueueReserve);

        void Push(Timed e)
        {
            if (qCount >= QueueCapacity) { Dropped++; return; }
            e.Seq = qSeq++;
            int i = qCount++;
            while (i > 0)
            {
                int p = (i - 1) >> 1;
                if (!Less(e, heap[p])) break;
                heap[i] = heap[p];
                i = p;
            }
            heap[i] = e;
            if (qCount > PeakPending) PeakPending = qCount;
        }

        Timed Pop()
        {
            var top = heap[0];
            var last = heap[--qCount];
            if (qCount == 0) return top;
            int i = 0;
            while (true)
            {
                int l = 2 * i + 1;
                if (l >= qCount) break;
                int r = l + 1;
                int m = r < qCount && Less(heap[r], heap[l]) ? r : l;
                if (!Less(heap[m], last)) break;
                heap[i] = heap[m];
                i = m;
            }
            heap[i] = last;
            return top;
        }

        void PushPass(byte kind, int channel, int data1, int data2, long t)
        {
            if (!Room(1, false)) { Dropped++; return; }
            Push(new Timed { Time = t, Type = TPass, Channel = (byte)channel, Data1 = (byte)data1, Vel = kind, Arg = data2 });
        }

        void Flush(long limit)
        {
            while (qCount > 0 && heap[0].Time <= limit)
            {
                if (outputCount + 1 > WireLimit) return;      // the rest waits for the next block
                var e = Pop();
                int off = (int)Math.Max(0, e.Time - now);
                int key = e.Channel * 128 + e.Data1;
                switch (e.Type)
                {
                    case TOn:
                        if (sounding[key] < 255) sounding[key]++;
                        output[outputCount++] = new GrooveEvent { Offset = off, Kind = GrooveEvent.On, Channel = e.Channel, Data1 = e.Data1, Data2 = e.Arg };
                        SentOn++;
                        break;
                    case TOff:
                        if (sounding[key] > 0) sounding[key]--;
                        output[outputCount++] = new GrooveEvent { Offset = off, Kind = GrooveEvent.Off, Channel = e.Channel, Data1 = e.Data1 };
                        SentOff++;
                        break;
                    default:
                        output[outputCount++] = new GrooveEvent { Offset = off, Kind = e.Vel, Channel = e.Channel, Data1 = e.Data1, Data2 = e.Arg };
                        break;
                }
            }
        }
    }
}
