// The only thing the DSP library and the editor library share: one blittable struct in native memory (allocated by the DSP
// library, passed to the editor library as a pointer). No managed object crosses the boundary, so neither runtime's GC
// ever sees the other's data. Single writer per field; the edit ring is single producer (editor), single consumer (the audio
// thread in process, or the main thread in params.flush while the host is not processing).
using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace NeoExport
{
    /// <summary>One thing the tap reports: a block (Kind 0: Frames from Frame on, with the song's clock) or a note message (Kind 1: A status, B and C data).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct TapEvent
    {
        public long Frame;
        public int Kind, Frames, Playing, A, B, C;
        public double Beat, Tempo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct Shared
    {
        public const int MaxParams = 512, RingSize = 256;
        public const int Magic = 0x4E454F59;
        public const int TapFrames = 16384, TapEventCount = 1024;
        public const int EditValue = 0, EditBegin = 1, EditEnd = 2, NoteOn = 3, NoteOff = 4;   // (a note: index = key, raw = velocity)

        public int Magic_, Size, ParamCount;
        // DSP -> editor
        public fixed int Param[MaxParams];       // current raw values
        public int ParamSeq;                     // bumped when one changes
        public float InPeak, OutPeak;            // meters: peak of the last block (max over both channels)
        public int MeterSeq;
        public int Closing;                      // the DSP library asks the editor to stop
        public long EditsApplied;                // edits the DSP side has taken from the ring
        public double Rate, Tempo;               // sample rate, host tempo (0: unknown)
        // editor -> DSP: edits (kind, index, raw) and a way to make the host call params.flush
        public int RingHead, RingTail;
        public fixed int Ring[RingSize * 3];
        public void* FlushFn, FlushCtx;          // [UnmanagedCallersOnly] void (void* ctx), set by the DSP library
        // editor runtime's own figures (written by the editor library; the tests read them)
        public int EdGc0, EdGc1, EdGc2, EdReady, EdAlive;
        // what the machine keeps besides its parameters (PluginData bytes), main thread both ways: the editor hands over what the user made; it asks for
        // what the engine has when DataSeq moves (a state was loaded). GetData returns the size, and copies when it fits.
        public void* SetDataFn, GetDataFn;       // void (void* ctx, byte* data, int size); int (void* ctx, byte* buffer, int capacity). ctx = FlushCtx
        public int DataSeq;
        // the tap: what the plug-in hears, for an editor that runs its own copy of the machine (meters, scopes). Written by the audio thread only while
        // TapOn is set; TapFrames interleaved frames of main L, R and sidechain L, R, and a ring of what happened at which frame.
        public int TapOn;                        // set by the editor
        public long TapHead;                     // frames written, ever
        public long TapEventHead;                // events written, ever
        public float* TapAudio;                  // TapFrames * 4 floats
        public TapEvent* TapEvents;              // TapEventCount events
        // a preset picked in the editor: every parameter at once, and the machine's data when the preset has some (size 0: the data stays). Main thread.
        public void* PresetFn;                   // void (void* ctx, int* raw, int count, byte* data, int size)
        public int PresetIndex;                  // the preset last picked, from 1 (0: none), for an editor that is opened again
        public void* ResizeFn;                   // int (void* ctx, int width, int height): asks the host for another editor size; 0 when it refuses
        // the notes that sound, for the editor's keyboard: a velocity per key, written by the audio thread
        public fixed byte Notes[128];
        public int NoteSeq;
        public long EdPauseNs, EdMaxPauseNs, EdAllocBytes, EdEditsPosted, EdFrames, EdPixels;

        /// <summary>Editor side: post an edit. False when the ring is full (the edit is dropped).</summary>
        public static bool Post(Shared* s, int kind, int index, int raw)
        {
            int head = Volatile.Read(ref s->RingHead), tail = Volatile.Read(ref s->RingTail);
            if (head - tail >= RingSize) return false;
            int slot = (head & (RingSize - 1)) * 3;
            s->Ring[slot] = kind; s->Ring[slot + 1] = index; s->Ring[slot + 2] = raw;
            Volatile.Write(ref s->RingHead, head + 1);
            return true;
        }

        /// <summary>Take the next edit, if any. No allocation, no lock.</summary>
        public static bool Take(Shared* s, out int kind, out int index, out int raw)
        {
            int tail = Volatile.Read(ref s->RingTail);
            if (tail == Volatile.Read(ref s->RingHead)) { kind = index = raw = 0; return false; }
            int slot = (tail & (RingSize - 1)) * 3;
            kind = s->Ring[slot]; index = s->Ring[slot + 1]; raw = s->Ring[slot + 2];
            Volatile.Write(ref s->RingTail, tail + 1);
            return true;
        }
    }
}
