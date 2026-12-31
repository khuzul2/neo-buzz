// What the plug-in runtime needs of a Neo engine, in one shape. The adapter for each machine is generated from its descriptor
// (tools/gen-plugin-export.py): it only forwards to the engine's own members, the parameter table is the machine's own.
using System;
using NeoBuzz.Dsp;

namespace NeoExport
{
    internal abstract class ExportEngine
    {
        public abstract ParamDef[] Table { get; }
        public abstract int MaxBlock { get; }
        public abstract void Create(ParamValues values);
        public abstract void SetSampleRate(float sr);
        public abstract int Latency { get; }
        public virtual bool Idle => false;
        public abstract void Reset();
        /// <summary>Starts the work the engine needs before it can sound (Dye Essence and the Neo Learn synths build their wavetables and samples on background threads); never blocks. Main thread: at creation and at activation.</summary>
        public virtual void Prepare() { }
        /// <summary>True while that work is not done: the engine is silent until it is.</summary>
        public virtual bool Preparing => false;
        /// <summary>Tempo (beats per minute), whether the song plays, and its position in beats (quarter notes), before each block.</summary>
        public virtual void SetTransport(double tempo, bool playing, double beats, double rate) { }
        /// <summary>One block in place (<paramref name="kl"/>, <paramref name="kr"/>: the sidechain, or null). Instruments: false when silent.</summary>
        public abstract bool Process(float[] l, float[] r, float[] kl, float[] kr, int n);

        /// <summary>The version of the machine's saved state (its parameters: append-only, so older states load, newer ones load what is known).</summary>
        public virtual int StateVersion => 1;
        /// <summary>A state saved by an older version, before it is applied (values in table order).</summary>
        public virtual void MigrateState(int fromVersion, int[] values) { }

        public virtual void NoteOn(int key, int note, float velocity) { }
        public virtual void NoteOff(int key) { }
        public virtual void ModWheel(float v) { }
        public virtual void PitchBend(float v) { }
        public virtual void Sustain(bool down) { }
        public virtual void Aftertouch(float v) { }
        public virtual void AllNotesOff(bool hard) { }

        /// <summary>The song at the first sample of the next <see cref="Process"/> (engines that follow the position inside a host block): beats in quarter notes.</summary>
        public virtual void SetClock(in SongClock clock) { }

        /// <summary>True for a machine that takes whole MIDI messages (channel, controllers): <see cref="Midi"/> gets them instead of the note calls above.</summary>
        public virtual bool TakesMidi => false;
        public virtual void Midi(NoteKind kind, int channel, int data1, int data2) { }

        /// <summary>The notes the last <see cref="Process"/> sent, in time order (machines that send notes).</summary>
        public ExportNote[] Sent = Array.Empty<ExportNote>();
        public int SentCount;

        /// <summary>The outputs after the first (Neo Split), as the last <see cref="Process"/> left them.</summary>
        public virtual void ExtraOutput(int output, out float[] l, out float[] r) { l = r = null; }

        /// <summary>What the machine keeps besides its parameters. Main thread; the engine swaps it in at a block. Null: back to nothing.</summary>
        public virtual void SetData(PluginData data) { }
        /// <summary>An engine that makes its own data (Neo Looper's loop) writes it here when the state is saved; false: what <see cref="SetData"/> last gave stands.</summary>
        public virtual bool GetData(PluginData data) => false;
        /// <summary>A parameter the engine moved by itself (Neo Tune's Natural sets six others), after a block: the plug-in and the host show it.</summary>
        public virtual bool TakeParam(out int index, out int raw) { index = raw = 0; return false; }
        /// <summary>A saved state's parameters are in (audio thread, or the main thread while no block runs).</summary>
        public virtual void StateApplied() { }
        /// <summary>True: the engine keeps running over a new activation (it holds something the user recorded) instead of being made again.</summary>
        public virtual bool Outlives => false;
        /// <summary>The instance is gone: end the engine's threads.</summary>
        public virtual void Close() { }
    }

    internal enum NoteKind : byte { On, Off, Controller, PitchBend, Pressure }

    /// <summary>A note or controller a machine sends: PitchBend's Data2 is 0..16383, Pressure's 0..127.</summary>
    internal struct ExportNote { public int Offset; public NoteKind Kind; public byte Channel, Data1; public int Data2; }

    internal struct SongClock
    {
        public bool Playing;
        public double Tempo, Beat, SamplesPerBeat;
        public int BeatsPerBar;
    }

    internal sealed class PluginInfo
    {
        public readonly string Id, Name, Description;
        public readonly string[] Features;
        public readonly bool Instrument, Sidechain, GateIdle, GateQuiet;
        public readonly int TailSeconds;
        public readonly Func<ExportEngine> Make;
        /// <summary>More than the plain effect or instrument: names of the outputs after the first; notes into an effect; notes out; audio into an instrument; data besides the parameters.</summary>
        public string[] ExtraOutputs = Array.Empty<string>();
        public bool NotesIn, NotesOut, AudioIn, HasData;
        /// <summary>Hosts group plug-ins by it (Live's browser): one per kind.</summary>
        public string Vendor = "NeoBuzz Live";
        /// <summary>The machine's name, without what it is (Name: "Neo Poly Synth", Machine: "Neo Poly").</summary>
        public string Machine = "";
        /// <summary>The number of audio inputs: main, sidechain.</summary>
        public int Inputs => Instrument ? (AudioIn ? 1 : 0) : Sidechain ? 2 : 1;
        public bool TakesNotes => Instrument || NotesIn;

        public PluginInfo(string id, string name, string description, string[] features, bool instrument, bool sidechain, bool gateIdle, int tailSeconds, Func<ExportEngine> make, bool gateQuiet = false)
        {
            Id = id; Name = name; Description = description; Features = features; Instrument = instrument; Sidechain = sidechain; GateIdle = gateIdle; GateQuiet = gateQuiet; TailSeconds = tailSeconds; Make = make;
        }
    }
}
