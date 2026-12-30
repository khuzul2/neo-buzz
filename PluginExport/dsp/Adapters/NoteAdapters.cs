// The machines that send notes, as plug-ins (docs/specs/plugin-export.md §4 "Notes out"): they sit on a MIDI track and their notes go to another track.
// Each adapter does what the machine's Work does: gives the engine the clock and what arrived, and hands on what it sent. No sound.
using System;
using NeoBuzz.Dsp;

namespace NeoExport
{
    /// <summary>What the note machines share: the clock, the edge where the song stops, whole MIDI messages in, silence out.</summary>
    internal abstract class NoteExport : ExportEngine
    {
        protected SongClock Clock = new SongClock { Tempo = 120, SamplesPerBeat = 24000, BeatsPerBar = 4 };
        protected bool Stopped;          // the song stopped at the start of this block
        bool wasPlaying;

        protected NoteExport() { Sent = new ExportNote[8192]; }
        public override int MaxBlock => 256;
        public override int Latency => 0;
        public override bool TakesMidi => true;

        public override void SetClock(in SongClock clock)
        {
            Stopped = wasPlaying && !clock.Playing;
            wasPlaying = clock.Playing;
            Clock = clock;
        }

        protected void Send(int offset, int kind, byte channel, byte d1, int d2)
        {
            if (SentCount < Sent.Length) Sent[SentCount++] = new ExportNote { Offset = offset, Kind = (NoteKind)kind, Channel = channel, Data1 = d1, Data2 = d2 };
        }

        protected abstract void Run(int n);

        public override bool Process(float[] l, float[] r, float[] kl, float[] kr, int n)
        {
            SentCount = 0;
            Run(n);
            Stopped = false;
            return false;
        }

        /// <summary>A MIDI pitch bend, 0..16383, is what the note wires carry too.</summary>
        protected static int Clamp7(int v) => Math.Clamp(v, 0, 127);
    }

    internal sealed class ArpAdapter : NoteExport
    {
        NeoBuzz.Arp.ArpEngine e;
        readonly NeoBuzz.Arp.ArpEvent[] input = new NeoBuzz.Arp.ArpEvent[4096];
        int count;
        public override ParamDef[] Table => NeoBuzz.Arp.Params.Table;
        public override void Create(ParamValues values) => e = new NeoBuzz.Arp.ArpEngine(values);
        public override void SetSampleRate(float sr) => e.SetSampleRate((int)sr);
        public override void Reset() { e.RequestPanic(); count = 0; }
        public override void Midi(NoteKind kind, int channel, int d1, int d2)
        {
            if (count < input.Length) input[count++] = new NeoBuzz.Arp.ArpEvent { Kind = (NeoBuzz.Arp.ArpKind)(byte)kind, Channel = (byte)(channel & 15), Data1 = (byte)d1, Data2 = d2 };
        }

        protected override void Run(int n)
        {
            var b = new NeoBuzz.Arp.ArpBlock { Samples = n, Playing = Clock.Playing, Beat = Clock.Beat, SamplesPerBeat = Clock.SamplesPerBeat, BeatsPerBar = Clock.BeatsPerBar };
            e.Process(in b, new ReadOnlySpan<NeoBuzz.Arp.ArpEvent>(input, 0, count));
            count = 0;
            for (int i = 0; i < e.OutCount; i++) { ref var o = ref e.Out[i]; if (o.Offset < n) Send(o.Offset, (int)o.Kind, o.Channel, o.Data1, o.Data2); }
        }
    }

    internal sealed class PulseAdapter : NoteExport
    {
        NeoBuzz.Pulse.PulseEngine e;
        public override ParamDef[] Table => NeoBuzz.Pulse.Params.Table;
        public override void Create(ParamValues values) => e = new NeoBuzz.Pulse.PulseEngine(values);
        public override void SetSampleRate(float sr) => e.SetSampleRate((int)sr);
        public override void Reset() => e.RequestPanic();

        protected override void Run(int n)
        {
            var b = new NeoBuzz.Pulse.PulseBlock { Samples = n, Playing = Clock.Playing, Beat = Clock.Beat, SamplesPerBeat = Clock.SamplesPerBeat, BeatsPerBar = Clock.BeatsPerBar };
            e.Process(in b);
            for (int i = 0; i < e.OutCount; i++) { ref var o = ref e.Out[i]; if (o.Offset < n) Send(o.Offset, (int)o.Kind, o.Channel, o.Data1, o.Data2); }
        }
    }

    internal sealed class MutateAdapter : NoteExport
    {
        NeoBuzz.Mutate.MutateEngine e;
        public override ParamDef[] Table => NeoBuzz.Mutate.Params.Table;
        public override void Create(ParamValues values) => e = new NeoBuzz.Mutate.MutateEngine(values);
        public override void SetSampleRate(float sr) => e.SetSampleRate((int)sr);
        public override void Reset() => e.RequestPanic();

        /// <summary>The stored loop ("Keep"): "seed register rng", the numbers of the song's NeoMutateState.</summary>
        public override void SetData(PluginData data)
        {
            var p = (data?.Text("mutate") ?? "").Split(' ');
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            if (p.Length == 3 && int.TryParse(p[0], System.Globalization.NumberStyles.Integer, inv, out int seed) && int.TryParse(p[1], System.Globalization.NumberStyles.Integer, inv, out int reg)
                && ulong.TryParse(p[2], System.Globalization.NumberStyles.AllowHexSpecifier, inv, out ulong rng))
                e.LoadStored(new NeoBuzz.Mutate.MutateStored { Seed = seed, Register = reg, Rng = rng });
        }

        protected override void Run(int n)
        {
            var b = new NeoBuzz.Mutate.MutateBlock { Samples = n, Playing = Clock.Playing, Beat = Clock.Beat, SamplesPerBeat = Clock.SamplesPerBeat };
            e.Process(in b);
            for (int i = 0; i < e.OutCount; i++) { ref var o = ref e.Out[i]; if (o.Offset < n) Send(o.Offset, o.Kind, o.Channel, o.Data1, o.Data2); }
        }
    }

    internal sealed class ChordAdapter : NoteExport
    {
        NeoBuzz.Chord.ChordEngine e;
        public override ParamDef[] Table => NeoBuzz.Chord.Params.Table;
        public override void Create(ParamValues values) => e = new NeoBuzz.Chord.ChordEngine(values);
        public override void SetSampleRate(float sr) => e.SetSampleRate((int)sr);
        public override void Reset() => e.Panic();
        public override void Midi(NoteKind kind, int channel, int d1, int d2) =>
            e.Input(new NeoBuzz.Chord.ChordEvent { Kind = (byte)kind, Channel = (byte)(channel & 15), Data1 = (byte)d1, Data2 = d2 });

        protected override void Run(int n)
        {
            if (Stopped) e.Panic();
            foreach (ref readonly var o in e.Process(n)) Send(o.Offset, o.Kind, o.Channel, o.Data1, o.Data2);
        }
    }

    internal sealed class NotesAdapter : NoteExport
    {
        NeoBuzz.Notes.NotesEngine e;
        public override ParamDef[] Table => NeoBuzz.Notes.Params.Table;
        public override void Create(ParamValues values) => e = new NeoBuzz.Notes.NotesEngine(values);
        public override void SetSampleRate(float sr) => e.SetSampleRate((int)sr);
        public override void Reset() => e.Panic();
        public override void Midi(NoteKind kind, int channel, int d1, int d2) =>
            e.Input(new NeoBuzz.Notes.NotesEvent { Kind = (byte)kind, Channel = (byte)(channel & 15), Data1 = (byte)d1, Data2 = d2 });

        protected override void Run(int n)
        {
            e.SamplesPerBeat = Clock.SamplesPerBeat;
            if (Stopped) e.Panic();
            foreach (ref readonly var o in e.Process(n)) Send(o.Offset, o.Kind, o.Channel, o.Data1, o.Data2);
        }
    }

    internal sealed class GrooveAdapter : NoteExport
    {
        NeoBuzz.Groove.GrooveEngine e;
        public override ParamDef[] Table => NeoBuzz.Groove.Params.Table;
        public override void Create(ParamValues values) => e = new NeoBuzz.Groove.GrooveEngine(values);
        public override void SetSampleRate(float sr) => e.SetSampleRate((int)sr);
        public override void Reset() => e.Panic();
        /// <summary>Every note leaves Lookahead after it arrives, so that notes can be pushed early.</summary>
        public override int Latency => e.LookaheadSamples;
        public override void Midi(NoteKind kind, int channel, int d1, int d2) =>
            e.Input(new NeoBuzz.Groove.GrooveEvent { Kind = (byte)kind, Channel = (byte)(channel & 15), Data1 = (byte)d1, Data2 = d2 });

        /// <summary>The groove taken from a sample: the editor analyses it, this side plays its template.</summary>
        public override void SetData(PluginData data)
        {
            NeoBuzz.Dsp.GrooveTemplate t = null;
            var b = data?["groove.template"];
            if (b != null) try { t = NeoBuzz.Dsp.GrooveTemplate.FromBytes(b); } catch (Exception) { }
            e.Stored = t;
        }

        protected override void Run(int n)
        {
            e.SamplesPerBeat = Clock.SamplesPerBeat; e.Playing = Clock.Playing;
            if (Clock.Playing) e.Beat = Clock.Beat;
            if (Stopped) e.Panic();
            foreach (ref readonly var o in e.Process(n)) Send(o.Offset, o.Kind, o.Channel, o.Data1, o.Data2);
        }
    }

    /// <summary>Audio in, notes out, the audio passing through at the Monitor level (the two listening machines' Work).</summary>
    internal abstract class ListenExport : NoteExport
    {
        protected ParamValues Values;
        readonly float[] mono = new float[256];
        long quiet = long.MaxValue;
        float rate = 48000;

        public override bool TakesMidi => false;
        public override void SetSampleRate(float sr) { rate = sr; SetRate((int)sr); }
        protected abstract void SetRate(int sr);
        protected abstract float Monitor { get; }
        protected abstract bool Busy { get; }
        protected abstract int Listen(float[] mono, int n);
        protected abstract int Flush();
        protected abstract MidiEvent[] Events { get; }
        protected override void Run(int n) { }

        public override bool Process(float[] l, float[] r, float[] kl, float[] kr, int n)
        {
            SentCount = 0;
            bool input = false;
            for (int i = 0; i < n && !input; i++) input = Math.Abs(l[i]) > 9.2e-7f || Math.Abs(r[i]) > 9.2e-7f;
            int count;
            if (input) { quiet = 0; for (int i = 0; i < n; i++) mono[i] = (l[i] + r[i]) * 0.5f; count = Listen(mono, n); }
            else if (!Busy || quiet > 2 * rate)
            {
                // The input has stopped: run on with silence until every note has ended (at most two seconds), then rest.
                count = quiet == long.MaxValue ? 0 : Flush();
                quiet = long.MaxValue;
            }
            else { quiet += n; Array.Clear(mono, 0, n); count = Listen(mono, n); }
            var ev = Events;
            for (int i = 0; i < count; i++)
            {
                ref var e = ref ev[i];
                Send(Math.Min(e.Offset, n - 1), e.Kind == MidiKind.NoteOn ? 0 : e.Kind == MidiKind.NoteOff ? 1 : e.Kind == MidiKind.Controller ? 2 : 3, e.Channel, e.Data1,
                     e.Kind == MidiKind.NoteOn ? Math.Max(1, e.Data2) : e.Data2);
            }
            float g = Monitor;
            if (!input || g <= 0) return false;
            for (int i = 0; i < n; i++) { l[i] *= g; r[i] *= g; }
            return true;
        }
    }

    internal sealed class AudioToMidiAdapter : ListenExport
    {
        NeoBuzz.AudioToMidi.AudioMidiEngine e;
        public override ParamDef[] Table => NeoBuzz.AudioToMidi.Params.Table;
        public override void Create(ParamValues values) { Values = values; e = new NeoBuzz.AudioToMidi.AudioMidiEngine(values); }
        public override void Reset() => e.Reset();
        protected override void SetRate(int sr) => e.SetSampleRate(sr);
        protected override float Monitor => (float)Values.Value(NeoBuzz.AudioToMidi.P.Monitor);
        protected override bool Busy => e.Busy;
        protected override int Listen(float[] mono, int n) => e.Process(mono, n);
        protected override int Flush() => e.Flush();
        protected override MidiEvent[] Events => e.Events;
        public override void SetData(PluginData data) => Training.Load(e.Classifier, data);
    }

    internal sealed class VoiceToMidiAdapter : ListenExport
    {
        NeoBuzz.VoiceToMidi.VoiceEngine e;
        public override ParamDef[] Table => NeoBuzz.VoiceToMidi.Params.Table;
        public override void Create(ParamValues values) { Values = values; e = new NeoBuzz.VoiceToMidi.VoiceEngine(values); }
        public override void Reset() => e.Reset();
        protected override void SetRate(int sr) => e.SetSampleRate(sr);
        protected override float Monitor => (float)Values.Value(NeoBuzz.VoiceToMidi.P.Monitor);
        protected override bool Busy => e.Busy;
        protected override int Listen(float[] mono, int n) => e.Process(mono, n);
        protected override int Flush() => e.Flush();
        protected override MidiEvent[] Events => e.Events;
        public override void SetData(PluginData data) => Training.Load(e.Classifier, data);
    }

    static class Training
    {
        /// <summary>The examples the user recorded (drum hits, mouth sounds): VoiceClassifier's own text.</summary>
        public static void Load(VoiceClassifier c, PluginData data)
        {
            string t = data?.Text("training") ?? "";
            if (t.Length == 0 || !c.Deserialize(t)) c.Clear();
        }
    }
}
