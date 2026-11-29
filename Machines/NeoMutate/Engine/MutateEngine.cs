#nullable disable
// Neo Mutate engine (docs/specs/neo-mutate.md): a looping melody that changes bit by bit, on note events.
// A 16-bit shift register whose low Loop bits turn once a step; the bit that leaves the end comes back at the start, flipped with probability Change.
// The register sets the pitch (its top bits, spread over Range octaves of a key and scale), whether the step plays (Density) and the velocity (Accent).
// Pure C#, portable, integer maths only, zero heap allocation per block, zero locks. Steps are scheduled in the song's beat domain, so every NoteOn and
// NoteOff lands within 1 sample at any tempo or block size (as Neo Pulse does).

using System;
using System.Threading;
using NeoBuzz.Dsp;

namespace NeoBuzz.Mutate
{
    /// <summary>One outgoing note event: Offset is samples from the start of the block. Kind matches BuzzGUI.Interfaces.NoteMessageKind (0 on, 1 off).</summary>
    internal struct MutateEvent
    {
        public int Offset;
        public byte Kind;
        public byte Channel;
        public byte Data1;
        public int Data2;
    }

    /// <summary>Host clock snapshot for one block.</summary>
    internal struct MutateBlock
    {
        public int Samples;
        public bool Playing;
        /// <summary>Song position at the block's first sample, in quarter-note beats.</summary>
        public double Beat;
        /// <summary>Samples per quarter-note beat at this block's tempo.</summary>
        public double SamplesPerBeat;
    }

    /// <summary>The stored loop as the song keeps it: the seed it belongs to, the register and the random generator's state. Immutable (a state edit holds two of them).</summary>
    internal sealed class MutateStored
    {
        public int Seed;
        public int Register;
        public ulong Rng;
    }

    internal sealed class MutateEngine
    {
        public const int MaxLoop = 16;
        public const int LastCount = 16;
        public const int OutputCapacity = 256;
        public const int PitchBase = 48;   // the key's first note in the octave of C3 (Octave 0)

        /// <summary>Step lengths in quarter-note beats for the Rate list's entries.</summary>
        public static readonly double[] RateBeats = TempoSync.BeatsTable(Params.Table[P.Rate].Names);

        readonly ParamValues v;
        int sampleRate = 48000;

        public readonly MutateEvent[] Out = new MutateEvent[OutputCapacity];
        public int OutCount;

        // ---- the stored loop (written on the audio thread, read by the UI through the version)
        int storedVer;
        int storedSeed = -1, storedReg;
        ulong storedRng;
        int lastSeedParam = -1;
        object pending;

        // ---- the working loop
        int reg;
        ulong rng;

        // ---- triggers
        bool primed;
        bool prevMutate, prevReset, prevWrite1, prevWrite0, prevKeep;
        bool latchMutate, latchReset, latchWrite1, latchWrite0, latchKeep;

        // ---- the clock
        bool wasPlaying;
        double expectedBeat;
        double lastStepBeats = -1;
        double anchor;
        long stepNo;
        double lastStepBeat;
        bool haveLastStep;
        int panicRequested;

        // ---- the held note
        bool active;
        byte activeChannel, activeNote;
        double offBeat;

        // ---- for the editor (written on the audio thread; torn reads only draw one wrong frame)
        int workVer;
        int uiReg, uiLoop = 8;
        long uiSteps;
        readonly int[] last = new int[LastCount];
        int lastPos;

        public MutateEngine(ParamValues values)
        {
            v = values;
            for (int i = 0; i < LastCount; i++) last[i] = -1;
        }

        public void SetSampleRate(int rate) { if (rate > 0) sampleRate = rate; }

        /// <summary>The Panic command: every held note ends at the next block.</summary>
        public void RequestPanic() => Volatile.Write(ref panicRequested, 1);

        // ------------------------------------------------------------------------------------------------ the stored loop

        /// <summary>The loop a Seed starts from: a register and a random generator state, the same on every platform.</summary>
        public static void Generate(int seed, out int register, out ulong rngState)
        {
            ulong s = (ulong)seed * 0x9E3779B97F4A7C15ul + 0xD1B54A32D192ED03ul;
            ulong a = SplitMix(ref s), b = SplitMix(ref s);
            register = (int)(a >> 48) & 0xFFFF;
            rngState = b == 0 ? 0x2545F4914F6CDD1Dul : b;
        }

        static ulong SplitMix(ref ulong state)
        {
            ulong z = state += 0x9E3779B97F4A7C15ul;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9ul;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBul;
            return z ^ (z >> 31);
        }

        /// <summary>The stored loop now (any thread). Before the first block it is the loop of the Seed parameter.</summary>
        public MutateStored Stored
        {
            get
            {
                if (Volatile.Read(ref pending) is MutateStored waiting) return waiting;
                for (int tries = 0; tries < 1000; tries++)
                {
                    int a = Volatile.Read(ref storedVer);
                    if ((a & 1) != 0) continue;
                    int seed = storedSeed, r = storedReg;
                    ulong g = storedRng;
                    Thread.MemoryBarrier();
                    if (a != Volatile.Read(ref storedVer)) continue;
                    if (seed < 0)
                    {
                        seed = Math.Clamp((int)v.Value(P.Seed), 1, 9999);
                        Generate(seed, out r, out g);
                    }
                    return new MutateStored { Seed = seed, Register = r, Rng = g };
                }
                return new MutateStored { Seed = 1, Register = 0, Rng = 1 };
            }
        }

        /// <summary>The song's stored loop, set from the UI thread (a song loading, an undo): taken at the next block.</summary>
        public void LoadStored(MutateStored s)
        {
            if (s == null || s.Seed < 1) return;
            Volatile.Write(ref pending, new MutateStored { Seed = Math.Clamp(s.Seed, 1, 9999), Register = s.Register & 0xFFFF, Rng = s.Rng == 0 ? 1ul : s.Rng });
        }

        /// <summary>The loop as it plays now (register and generator state), for Keep from the editor. While the song is stopped it is the stored loop.</summary>
        public MutateStored Working
        {
            get
            {
                for (int tries = 0; tries < 1000; tries++)
                {
                    int a = Volatile.Read(ref workVer);
                    if ((a & 1) != 0) continue;
                    int r = uiReg;
                    ulong g = uiRng;
                    Thread.MemoryBarrier();
                    if (a != Volatile.Read(ref workVer)) continue;
                    var st = Stored;
                    if (!uiValid) return st;
                    return new MutateStored { Seed = st.Seed, Register = r, Rng = g };
                }
                return Stored;
            }
        }

        ulong uiRng;
        bool uiValid;

        void SetStored(int seed, int r, ulong g)
        {
            Interlocked.Increment(ref storedVer);
            storedSeed = seed;
            storedReg = r & 0xFFFF;
            storedRng = g == 0 ? 1ul : g;
            Interlocked.Increment(ref storedVer);
        }

        void Publish(bool valid)
        {
            Interlocked.Increment(ref workVer);
            uiReg = reg;
            uiRng = rng;
            uiValid = valid;
            Interlocked.Increment(ref workVer);
        }

        /// <summary>Offline render: starts from nothing, as a new machine does (the stored loop stays).</summary>
        public void Restart()
        {
            wasPlaying = false;
            active = false;
            primed = false;
            latchMutate = latchReset = latchWrite1 = latchWrite0 = latchKeep = false;
            lastStepBeats = -1;
            haveLastStep = false;
            Volatile.Write(ref panicRequested, 0);
            for (int i = 0; i < LastCount; i++) last[i] = -1;
            lastPos = 0;
        }

        // ------------------------------------------------------------------------------------------------ for the editor

        /// <summary>The register as it is now (bit 0 is the newest, bit Loop - 1 the next to leave).</summary>
        public int Register => Volatile.Read(ref uiReg);
        public int Loop => Volatile.Read(ref uiLoop);
        /// <summary>How many steps have turned since the song started.</summary>
        public long Steps => Volatile.Read(ref uiSteps);

        /// <summary>The last notes played, oldest first: note | velocity &lt;&lt; 8 | gate &lt;&lt; 16, or -1 for a rest; -2 for none yet.</summary>
        public int LastNote(int i) => i < 0 || i >= LastCount ? -2 : Volatile.Read(ref last[(lastPos + i) % LastCount]);

        // ------------------------------------------------------------------------------------------------ random

        static uint Next(ref ulong x)
        {
            x ^= x >> 12;
            x ^= x << 25;
            x ^= x >> 27;
            return (uint)((x * 0x2545F4914F6CDD1Dul) >> 32);
        }

        /// <summary>A 16-bit reading of the register through a fixed integer mix: the same loop gives the same reading, whatever the loop length.</summary>
        static int Mix(int register, ulong salt)
        {
            ulong z = ((ulong)register + 1ul) * 0x9E3779B97F4A7C15ul + salt;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9ul;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBul;
            z ^= z >> 31;
            return (int)(z >> 48);
        }

        const ulong SaltPlay = 0xA076_1D64_78BD_642Ful, SaltVel = 0xE703_7ED1_A0B4_28DBul;

        // ------------------------------------------------------------------------------------------------ one block

        public void Process(in MutateBlock b)
        {
            OutCount = 0;
            int n = Math.Max(0, b.Samples);
            if (n == 0) return;

            // the stored loop: a song's (taken now), or the Seed's when the Seed parameter has just changed
            int seedNow = Math.Clamp((int)v.Value(P.Seed), 1, 9999);
            var pend = Interlocked.Exchange(ref pending, null) as MutateStored;
            if (pend != null)
            {
                SetStored(pend.Seed, pend.Register, pend.Rng);
                lastSeedParam = seedNow;
                if (wasPlaying) { /* the loop in the song changes under a playing song: it takes effect at Reset or the next start */ }
            }
            else if (seedNow != storedSeed && seedNow != lastSeedParam)
            {
                Generate(seedNow, out int r, out ulong g);
                SetStored(seedNow, r, g);
            }
            lastSeedParam = seedNow;

            ReadTriggers();

            if (Interlocked.Exchange(ref panicRequested, 0) != 0) Flush(0);

            if (!b.Playing)
            {
                if (wasPlaying)
                {
                    Flush(0);
                    wasPlaying = false;
                }
                latchMutate = latchReset = latchWrite1 = latchWrite0 = latchKeep = false;
                reg = storedReg;
                rng = storedRng;
                Publish(false);
                Volatile.Write(ref uiLoop, Math.Clamp((int)v.Value(P.Loop), 2, MaxLoop));
                return;
            }

            double spb = b.SamplesPerBeat > 1.0 ? b.SamplesPerBeat : sampleRate * 0.5;
            double beat0 = b.Beat;
            double endBeat = beat0 + n / spb;
            double half = 0.5 / spb;

            bool free = v.Choice(P.Sync) == 1;
            double stepBeats = free
                ? Math.Clamp(v.Value(P.FreeMs), 20.0, 2000.0) * 0.001 * sampleRate / spb
                : TempoSync.Beats(RateBeats[Math.Clamp(v.Choice(P.Rate), 0, RateBeats.Length - 1)], Math.Clamp(v.Choice(P.Feel), 0, TempoSync.FeelFactors.Length - 1));

            bool started = !wasPlaying;
            bool jumped = wasPlaying && Math.Abs(beat0 - expectedBeat) > Math.Max(1e-4, 2.0 / spb);
            if (started || jumped)
            {
                if (wasPlaying) Flush(0);
                wasPlaying = true;
                reg = storedReg;
                rng = storedRng;
                Volatile.Write(ref uiSteps, 0);
                latchMutate = latchReset = latchWrite1 = latchWrite0 = false;
                anchor = 0;
                stepNo = FirstAtOrAfter(beat0 - half, stepBeats);
                lastStepBeats = stepBeats;
                haveLastStep = false;
            }
            else if (stepBeats != lastStepBeats)
            {
                // The step changed length (Rate, Feel, Free time, or the tempo in Free time): the held note ends, the next step follows the last one.
                Flush(0);
                lastStepBeats = stepBeats;
                if (haveLastStep) { anchor = lastStepBeat; stepNo = 1; }
                else { anchor = 0; stepNo = FirstAtOrAfter(beat0 - half, stepBeats); }
            }
            expectedBeat = endBeat;

            for (int guard = 0; guard < 4096; guard++)
            {
                double nextBeat = anchor + stepNo * stepBeats;
                bool stepDue = nextBeat < endBeat - half;
                bool offDue = active && offBeat < endBeat - half;
                if (offDue && (!stepDue || offBeat <= nextBeat))
                {
                    Emit(1, activeChannel, activeNote, 0, Offset(offBeat, beat0, spb, n));
                    active = false;
                    continue;
                }
                if (!stepDue) break;
                Step(nextBeat, stepBeats, Offset(nextBeat, beat0, spb, n));
                lastStepBeat = nextBeat;
                haveLastStep = true;
                stepNo++;
            }
        }

        static int Offset(double beat, double beat0, double spb, int n)
        {
            int o = (int)Math.Floor((beat - beat0) * spb + 0.5);
            return o < 0 ? 0 : o >= n ? n - 1 : o;
        }

        static long FirstAtOrAfter(double beat, double stepBeats)
        {
            if (beat <= 0) return 0;
            return (long)Math.Ceiling(beat / stepBeats - 1e-9);
        }

        void Emit(byte kind, int channel, int note, int velocity, int offset)
        {
            if (OutCount >= Out.Length) return;
            ref var e = ref Out[OutCount++];
            e.Offset = offset;
            e.Kind = kind;
            e.Channel = (byte)(channel & 15);
            e.Data1 = (byte)(note & 127);
            e.Data2 = velocity;
        }

        /// <summary>The held note ends now.</summary>
        void Flush(int offset)
        {
            if (!active) return;
            Emit(1, activeChannel, activeNote, 0, offset);
            active = false;
        }

        void ReadTriggers()
        {
            bool m = v.On(P.Mutate), r = v.On(P.Reset), w1 = v.On(P.Write1), w0 = v.On(P.Write0), k = v.On(P.Keep);
            if (!primed)
            {
                primed = true;
            }
            else
            {
                // A rising edge, or a press and release between two blocks (the value is off again but was written).
                latchMutate |= (m && !prevMutate) || (!m && !prevMutate && v.IsDirty(P.Mutate));
                latchReset |= (r && !prevReset) || (!r && !prevReset && v.IsDirty(P.Reset));
                latchWrite1 |= (w1 && !prevWrite1) || (!w1 && !prevWrite1 && v.IsDirty(P.Write1));
                latchWrite0 |= (w0 && !prevWrite0) || (!w0 && !prevWrite0 && v.IsDirty(P.Write0));
                latchKeep |= (k && !prevKeep) || (!k && !prevKeep && v.IsDirty(P.Keep));
            }
            prevMutate = m; prevReset = r; prevWrite1 = w1; prevWrite0 = w0; prevKeep = k;
            v.Clean();
        }

        /// <summary>One step of the register at beat <paramref name="beat"/>: the triggers, the turn, then the three readings.</summary>
        void Step(double beat, double stepBeats, int offset)
        {
            int loop = Math.Clamp((int)v.Value(P.Loop), 2, MaxLoop);
            int mask = (1 << loop) - 1;
            bool locked = v.On(P.Lock);
            Volatile.Write(ref uiLoop, loop);

            if (latchKeep)
            {
                SetStored(storedSeed < 0 ? Math.Clamp((int)v.Value(P.Seed), 1, 9999) : storedSeed, reg, rng);
                latchKeep = false;
            }
            if (latchReset)
            {
                reg = storedReg;
                rng = storedRng;
                latchReset = false;
            }
            if (latchMutate)
            {
                if (!locked) Mutate(loop);
                latchMutate = false;
            }
            int forced = -1;
            if (latchWrite0) { if (!locked) forced = 0; latchWrite0 = false; }
            if (latchWrite1) { if (!locked) forced = 1; latchWrite1 = false; }

            // the turn: the bit leaving the end comes back at the start, flipped with probability Change
            int outBit = (reg >> (loop - 1)) & 1;
            int inBit = outBit;
            if (!locked)
            {
                int change = Math.Clamp((int)v.Value(P.Change), 0, 100);
                if (change >= 100) inBit ^= 1;
                else if (change > 0 && ((ulong)Next(ref rng) * 100ul >> 32) < (ulong)change) inBit ^= 1;
            }
            if (forced >= 0) inBit = forced;
            reg = (reg & ~mask & 0xFFFF) | ((((reg << 1) | inBit)) & mask);
            Volatile.Write(ref uiSteps, uiSteps + 1);

            // the readings
            int cur = reg & mask;
            int k = Math.Min(loop, 8);
            int x = (cur >> (loop - k)) & ((1 << k) - 1);
            int key = Math.Clamp(v.Choice(P.Key), 0, 11);
            int scale = Math.Clamp(v.Choice(P.Scale), 0, NoteScale.Names.Length - 1);
            int range = Math.Clamp((int)v.Value(P.Range), 1, 4);
            int low = PitchBase + 12 * (int)v.Value(P.Octave) + key;
            int span = 12 * range;
            int smask = NoteScale.Mask(key, scale);
            int count = NoteScale.CountIn(smask, low, span);
            int note = count > 0 ? NoteScale.Nth(smask, low, span, (x * count) >> k) : Math.Clamp(low, 0, 127);

            int density = Math.Clamp((int)v.Value(P.Density), 0, 100);
            int play = Mix(cur, SaltPlay);
            bool plays = ((2L * play + 1) * 100L) < (long)density * 131072L;

            int channel = Math.Clamp((int)v.Value(P.Channel), 1, 16) - 1;
            int gate = Math.Clamp((int)v.Value(P.Gate), 5, 100);
            int vmax = Math.Clamp((int)v.Value(P.Velocity), 1, 127);
            int accent = Math.Clamp((int)v.Value(P.Accent), 0, 100);
            int velocity = vmax - (int)((long)vmax * accent * (65535 - Mix(cur, SaltVel)) / (100L * 65535L));
            if (velocity < 1) velocity = 1;

            if (plays && note >= 0)
            {
                if (active) Emit(1, activeChannel, activeNote, 0, offset);
                Emit(0, channel, note, velocity, offset);
                active = true;
                activeChannel = (byte)channel;
                activeNote = (byte)note;
                offBeat = beat + gate * 0.01 * stepBeats;
                Record(note | velocity << 8 | gate << 16);
            }
            else Record(-1);
            Publish(true);
        }

        void Record(int value)
        {
            Volatile.Write(ref last[lastPos], value);
            lastPos = (lastPos + 1) % LastCount;
        }

        /// <summary>Flips one to three distinct bits of the loop (at least one, never more than the loop has).</summary>
        void Mutate(int loop)
        {
            int count = Math.Min(1 + (int)(Next(ref rng) % 3), loop);
            int flipped = 0;
            for (int i = 0; i < count; i++)
            {
                int p = (int)(Next(ref rng) % (uint)loop);
                while ((flipped >> p & 1) != 0) p = (p + 1) % loop;
                flipped |= 1 << p;
            }
            reg ^= flipped;
        }
    }
}
