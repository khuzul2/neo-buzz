#nullable disable
// Neo machines' Buzz glue (docs/specs/machines.md §3): notes from pattern tracks and MIDI, queued
// where they arrive (ReBuzz's tick, the MIDI thread) and applied by the synth at its next block.

using System;
using System.Threading;
using BuzzGUI.Interfaces;
using NeoBuzz.Dsp;

namespace NeoBuzz.Machine
{
    /// <summary>What renders a block of audio (a synth's engine), for <see cref="NoteInput.ProcessBlock"/>.</summary>
    internal interface IBlockRender
    {
        /// <summary>Renders <paramref name="n"/> samples into the buffers (in place: what they hold goes in). True when anything sounds.</summary>
        bool Render(float[] left, float[] right, int n);
    }

    internal sealed class NoteInput
    {
        public const int MidiKeyBase = 1000;
        /// <summary>The key a sample preview (the picker's hover) plays on, apart from the tracks' (0 … 15) and the MIDI notes' (1000 …).</summary>
        public const int PreviewKey = 2000;
        /// <summary>The pitch a preview plays at: Buzz C-4, the tracker convention's own speed (Neo Sampler's TrackerRoot).</summary>
        public const int PreviewNote = 48;

        // What a track note can carry besides its pitch and velocity (a sample machine's Tracker mode): set by the machine's track parameters.
        public const int ExtraSample = 0, ExtraOffset = 1, ExtraOffsetHi = 2, ExtraTune = 3, ExtraCount = 4;
        /// <summary>The Tune parameter's value for the note's own pitch (cents are value − this).</summary>
        public const int TuneCentre = 2400;
        public const int OffsetStep = 32768;
        const int DefaultVelocity = 100;

        // Track notes: written by setters during ReBuzz's tick, read at the next Work (same thread
        // in practice; the lock covers the rare call from elsewhere).
        readonly byte[] pendingNote;
        readonly int[] pendingVelocity;
        readonly bool[] hasNote;
        readonly int[] pendingExtra;          // [track * ExtraCount + kind]; -1: not set on this row
        bool anyTrack;
        readonly object trackLock = new object();

        // MIDI events: (kind, a, b) ring buffer, multiple producers under a lock, one consumer.
        // 4096 events; the last Reserve slots are for note-offs only, so a flood of note-ons can never leave a note stuck (G5, notes.md). Drops are counted.
        const int RingSize = 4096, Reserve = 256;
        readonly int[] ringKind = new int[RingSize], ringA = new int[RingSize], ringB = new int[RingSize], ringC = new int[RingSize];
        int ringWrite, ringRead;
        readonly object midiLock = new object();

        // Note-wire events (docs/specs/note-wires.md): the audio thread writes them just before Work and reads them in Work, so the ring takes no lock
        // (a UI caller holding midiLock can't stall the audio thread) and each event keeps its sample offset inside the block.
        const int WireSize = 1024, WireReserve = 128;
        readonly int[] wireKind = new int[WireSize], wireA = new int[WireSize], wireB = new int[WireSize], wireC = new int[WireSize], wireAt = new int[WireSize];
        int wireWrite, wireRead;

        const int KindNoteOn = 1, KindNoteOff = 2, KindControl = 3, KindSample = 4, KindSlide = 5;

        public NoteInput(int tracks)
        {
            Tracks = Math.Max(1, tracks);
            pendingNote = new byte[Tracks];
            pendingVelocity = new int[Tracks];
            hasNote = new bool[Tracks];
            pendingExtra = new int[Tracks * ExtraCount];
            for (int t = 0; t < Tracks; t++) pendingVelocity[t] = -1;
            Array.Fill(pendingExtra, -1);
        }

        public int Tracks { get; }

        long dropped;
        /// <summary>MIDI events dropped because the queue was full (a note-off only when it was completely full), for tests and diagnosis.</summary>
        public long Dropped => Interlocked.Read(ref dropped);

        /// <summary>A Buzz note on a track (setter). 255 is note off.</summary>
        public void SetNote(int track, byte value)
        {
            if ((uint)track >= (uint)Tracks || value == 0) return;
            lock (trackLock)
            {
                pendingNote[track] = value;
                hasNote[track] = true;
                anyTrack = true;
            }
        }

        /// <summary>The velocity for the note on the same row (setter).</summary>
        public void SetVelocity(int track, int value)
        {
            if ((uint)track >= (uint)Tracks) return;
            lock (trackLock) pendingVelocity[track] = Math.Clamp(value, 1, 127);
        }

        /// <summary>A value a track parameter besides Note and Velocity gave this row (a sample number, an offset, a tune).</summary>
        public void SetExtra(int track, int kind, int value)
        {
            if ((uint)track >= (uint)Tracks || (uint)kind >= ExtraCount) return;
            lock (trackLock) pendingExtra[track * ExtraCount + kind] = value;
        }

        /// <summary>Starts (or ends) a sample at its own speed, for the picker's hover (any thread; applied at the next block).</summary>
        public void PreviewSample(int sample, bool on) => Push(KindSample, sample, on ? 1 : 0, 0);

        /// <summary>MIDI note on/off from ReBuzz (MIDI thread). Velocity 0 is note off.</summary>
        public void MidiNote(int channel, int note, int velocity)
        {
            if (note < 0 || note > 127) return;
            Push(velocity > 0 ? KindNoteOn : KindNoteOff, note, velocity, channel);
        }

        /// <summary>The next MIDI note-on slides (a clip note's Slide flag, FU2b): queued before it, applied just before it by a sink that takes the flag.</summary>
        public void SlideNext() => Push(KindSlide, 0, 0, 0);

        /// <summary>
        /// MIDI controllers from ReBuzz (MIDI thread): CC numbers, plus pitch bend (0xE0 or 0xFF,
        /// 14-bit value) and channel pressure (0xD0 or 0xFC).
        /// </summary>
        public void MidiControl(int ctrl, int channel, int value)
        {
            Push(KindControl, ctrl, value, channel);
        }

        void Push(int kind, int a, int b, int channel)
        {
            lock (midiLock)
            {
                int next = (ringWrite + 1) & (RingSize - 1);
                int used = (ringWrite - Volatile.Read(ref ringRead)) & (RingSize - 1);
                bool off = kind == KindNoteOff;
                if (next == Volatile.Read(ref ringRead) || (!off && used >= RingSize - 1 - Reserve)) { dropped++; return; }   // full (or full but for the note-offs' room): drop
                ringKind[ringWrite] = kind;
                ringA[ringWrite] = a;
                ringB[ringWrite] = b;
                ringC[ringWrite] = channel;
                Volatile.Write(ref ringWrite, next);
            }
        }

        /// <summary>Events a note wire carried this block (audio thread, just before Work): queued with their sample offsets, applied there by <see cref="DrainWire"/>
        /// (or all at the block's start by <see cref="Drain"/>, for a machine that does not split its block).</summary>
        public void Receive(ReadOnlySpan<NoteMessage> events)
        {
            for (int i = 0; i < events.Length; i++)
            {
                ref readonly var e = ref events[i];
                switch (e.Kind)
                {
                    case NoteMessageKind.NoteOn:
                        if (e.Data1 <= 127) PushWire(KindNoteOn, e.Data1, Math.Max(1, e.Data2), e.Channel, e.Offset);
                        break;
                    case NoteMessageKind.NoteOff:
                        if (e.Data1 <= 127) PushWire(KindNoteOff, e.Data1, 0, e.Channel, e.Offset);
                        break;
                    case NoteMessageKind.Controller: PushWire(KindControl, e.Data1, e.Data2, e.Channel, e.Offset); break;
                    case NoteMessageKind.PitchBend: PushWire(KindControl, 0xE0, e.Data2, e.Channel, e.Offset); break;
                    case NoteMessageKind.Pressure: PushWire(KindControl, 0xD0, e.Data2, e.Channel, e.Offset); break;
                }
            }
        }

        void PushWire(int kind, int a, int b, int channel, int offset)
        {
            int next = (wireWrite + 1) & (WireSize - 1);
            int used = (wireWrite - wireRead) & (WireSize - 1);
            if (next == wireRead || (kind != KindNoteOff && used >= WireSize - 1 - WireReserve)) { Interlocked.Increment(ref dropped); return; }   // note-offs keep the last slots, as the MIDI ring's do
            wireKind[wireWrite] = kind;
            wireA[wireWrite] = a;
            wireB[wireWrite] = b;
            wireC[wireWrite] = channel;
            wireAt[wireWrite] = Math.Max(0, offset);
            wireWrite = next;
        }

        /// <summary>Audio thread: the sample offset of the oldest note-wire event not applied yet, or −1 when there is none.</summary>
        public int NextWireOffset => wireRead == wireWrite ? -1 : wireAt[wireRead];

        // The pieces of a split block, rendered here and copied back (blocks are at most 256 samples; it grows if one is longer).
        float[] pieceLeft = new float[256], pieceRight = new float[256];

        /// <summary>
        /// Audio thread, after <c>Drain(sink, true)</c>: renders the block in pieces cut where note-wire events fall, applying each event at its offset
        /// (the sample it was sent at), so a wire note is as exact as a note in a song. A block with no later wire event is one render call, as before.
        /// Returns whether anything sounds.
        /// </summary>
        public bool ProcessBlock(INoteSink sink, IBlockRender engine, float[] left, float[] right, int n)
        {
            if (NextWireOffset < 0) return engine.Render(left, right, n);
            if (pieceLeft.Length < n) { pieceLeft = new float[n]; pieceRight = new float[n]; }
            bool sounding = false;
            int pos = 0;
            while (pos < n)
            {
                int due = NextWireOffset;
                if (due >= 0 && due <= pos) { DrainWire(sink, pos); continue; }
                int end = due < 0 || due > n ? n : due;
                int len = end - pos;
                Array.Copy(left, pos, pieceLeft, 0, len);
                Array.Copy(right, pos, pieceRight, 0, len);
                sounding |= engine.Render(pieceLeft, pieceRight, len);
                Array.Copy(pieceLeft, 0, left, pos, len);
                Array.Copy(pieceRight, 0, right, pos, len);
                pos = end;
            }
            DrainWire(sink, int.MaxValue);   // an event at or after the block's end goes in with the next block's
            return sounding;
        }

        /// <summary>Audio thread: applies the note-wire events due at sample <paramref name="upTo"/> of the block or earlier (in order).</summary>
        public void DrainWire(INoteSink sink, int upTo)
        {
            var ch = sink as IChannelNoteSink;
            while (wireRead != wireWrite && wireAt[wireRead] <= upTo)
            {
                int r = wireRead;
                wireRead = (r + 1) & (WireSize - 1);
                Apply(sink, ch, wireKind[r], wireA[r], wireB[r], wireC[r]);
            }
        }

        /// <summary>Converts a Buzz note byte to a MIDI note (A-5 = 69), or −1.</summary>
        public static int BuzzToMidi(byte value)
        {
            int semi = (value & 15) - 1;
            if (semi < 0 || semi > 11) return -1;
            int midi = (value >> 4) * 12 + semi;
            return midi >= 0 && midi <= 127 ? midi : -1;
        }

        /// <summary>Forgets everything queued (a render starts from nothing).</summary>
        public void Clear()
        {
            lock (trackLock)
            {
                anyTrack = false;
                for (int t = 0; t < Tracks; t++) { hasNote[t] = false; pendingVelocity[t] = -1; }
                Array.Fill(pendingExtra, -1);
            }
            lock (midiLock) Volatile.Write(ref ringRead, Volatile.Read(ref ringWrite));
            wireRead = wireWrite;
        }

        /// <summary>Audio thread, at the start of a block: applies everything queued, the note-wire events too (at the block's start, whatever their offsets).</summary>
        public void Drain(INoteSink sink) => Drain(sink, false);

        /// <summary>Audio thread, at the start of a block: applies everything queued. With <paramref name="keepWireOffsets"/> only the note-wire events at offset 0
        /// go in now; the later ones wait for <see cref="DrainWire"/> at their offsets.</summary>
        public void Drain(INoteSink sink, bool keepWireOffsets)
        {
            if (anyTrack)
            {
                lock (trackLock)
                {
                    anyTrack = false;
                    for (int t = 0; t < Tracks; t++)
                    {
                        int x = t * ExtraCount;
                        if (!hasNote[t])
                        {
                            pendingVelocity[t] = -1;
                            for (int k = 0; k < ExtraCount; k++) pendingExtra[x + k] = -1;
                            continue;
                        }
                        hasNote[t] = false;
                        byte b = pendingNote[t];
                        int vel = pendingVelocity[t] > 0 ? pendingVelocity[t] : DefaultVelocity;
                        pendingVelocity[t] = -1;
                        if (b == 255)
                        {
                            for (int k = 0; k < ExtraCount; k++) pendingExtra[x + k] = -1;
                            sink.NoteOff(t);
                            continue;
                        }
                        int sample = pendingExtra[x + ExtraSample];
                        int offset = Math.Max(0, pendingExtra[x + ExtraOffset]) + OffsetStep * Math.Max(0, pendingExtra[x + ExtraOffsetHi]);
                        int tune = pendingExtra[x + ExtraTune] < 0 ? 0 : pendingExtra[x + ExtraTune] - TuneCentre;
                        for (int k = 0; k < ExtraCount; k++) pendingExtra[x + k] = -1;
                        int midi = BuzzToMidi(b);
                        if (midi < 0) continue;
                        if (sample > 0 && sink is ITrackNoteSink withSample) withSample.NoteOnSample(t, midi, vel / 127f, sample, offset, tune);
                        else sink.NoteOn(t, midi, vel / 127f);
                    }
                }
            }
            int read = ringRead;
            int write = Volatile.Read(ref ringWrite);
            var ch = sink as IChannelNoteSink;
            while (read != write)
            {
                int kind = ringKind[read], a = ringA[read], b = ringB[read], c = ringC[read];
                read = (read + 1) & (RingSize - 1);
                Apply(sink, ch, kind, a, b, c);
            }
            Volatile.Write(ref ringRead, read);
            DrainWire(sink, keepWireOffsets ? 0 : int.MaxValue);
        }

        void Apply(INoteSink sink, IChannelNoteSink ch, int kind, int a, int b, int c)
        {
            switch (kind)
            {
                case KindSlide:
                    slideNext = true;
                    break;
                case KindNoteOn:
                    if (slideNext && sink is ISlideNoteSink slider) slider.SlideNextNote();
                    slideNext = false;
                    if (ch != null) ch.NoteOn(MidiKeyBase + a, a, Math.Clamp(b, 1, 127) / 127f, Math.Clamp(c, 0, 15));
                    else sink.NoteOn(MidiKeyBase + a, a, Math.Clamp(b, 1, 127) / 127f);
                    break;
                case KindNoteOff:
                    if (ch != null) ch.NoteOff(MidiKeyBase + a, a, Math.Clamp(c, 0, 15));
                    else sink.NoteOff(MidiKeyBase + a);
                    break;
                case KindSample:
                    if (b > 0 && sink is ITrackNoteSink previewing) previewing.NoteOnSample(PreviewKey, PreviewNote, 1f, a, 0, 0);
                    else sink.NoteOff(PreviewKey);
                    break;
                case KindControl:
                    if (ch == null || !ch.Control(Math.Clamp(c, 0, 15), a, b)) Control(sink, a, b);
                    break;
            }
        }

        bool slideNext;

        static void Control(INoteSink sink, int ctrl, int value)
        {
            switch (ctrl)
            {
                case 1: sink.ModWheel(Math.Clamp(value, 0, 127) / 127f); break;
                case 64: sink.Sustain(value >= 64); break;
                case 120:   // all sound off
                    sink.AllNotesOff(true); break;
                case 123:   // all notes off
                    sink.AllNotesOff(false); break;
                case 0xE0:
                case 0xFF:
                    sink.PitchBend(Math.Clamp((value - 8192) / 8192f, -1f, 1f)); break;
                case 0xD0:
                case 0xFC:
                    sink.Aftertouch(Math.Clamp(value, 0, 127) / 127f); break;
            }
        }
    }
}
