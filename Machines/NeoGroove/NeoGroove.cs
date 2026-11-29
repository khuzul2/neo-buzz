#nullable disable
// Neo Groove (docs/specs/neo-groove.md): notes in, the same notes out, moved in time and velocity to match a groove. A note insert before an instrument
// or a stage on a free note wire (docs/specs/note-wires.md). It has no audio. The engine is Engine/GrooveEngine.cs; the groove template comes from a
// built-in groove or from a wave of the song (analysed on a worker thread, saved in the song); parameters are generated from Params.def; the editor is
// NeoGrooveEditor.cs.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Buzz.MachineInterface;
using BuzzGUI.Common;
using BuzzGUI.Interfaces;
using NeoBuzz.Dsp;
using NeoBuzz.Machine;

namespace NeoBuzz.Groove
{
    /// <summary>What the analysis is doing, for the editor.</summary>
    internal enum GrooveStatus { Idle, Reading, Analysing, Done, Failed }

    [MachineDecl(Name = "Neo Groove", ShortName = "Groove", Author = "neo-buzz", MaxTracks = 0, InputCount = 0, OutputCount = 1)]
    public partial class NeoGrooveMachine : NeoMachineBase, IBuzzMachine, INoteCapable, INoteReceiver
    {
        readonly GrooveEngine engine;
        INoteEmitter emitter;
        int rate;
        volatile bool stopRequested;
        int barCheck;

        readonly object gate = new object();
        readonly GrooveEvent[] legacy = new GrooveEvent[256];
        int legacyCount;

        // The analysis (worker thread) and what the song saves.
        GrooveState state = new GrooveState();
        GrooveTemplate fresh;                       // a template just made: the audio thread takes it at the start of a block
        volatile int status;                        // GrooveStatus
        volatile string reason;
        int lastSlot = -1, lastSource = -1;
        long analysisThreadId;                      // for the tests: the thread the last analysis ran on

        public NeoGrooveMachine(IBuzzMachineHost host) : base(host, Params.Table)
        {
            engine = new GrooveEngine(Values);
            Waves = new GrooveWaves(() => Wavetable, OnClip);
        }

        internal GrooveEngine Engine => engine;
        internal GrooveWaves Waves { get; }
        internal GrooveStatus Status => (GrooveStatus)status;
        internal string Reason => reason;
        internal long AnalysisThreadId => Interlocked.Read(ref analysisThreadId);

        /// <summary>The song's wavetable (null before the machine is in a song).</summary>
        internal IWavetable Wavetable
        {
            get
            {
                try { return host?.Machine?.Graph?.Buzz?.Song?.Wavetable; }
                catch (Exception) { return null; }
            }
        }

        bool INoteCapable.AcceptsNotes => true;
        bool INoteCapable.SendsNotes => true;

        /// <summary>Samples of delay ReBuzz compensates: the lookahead (docs/specs/neo-groove.md §6).</summary>
        public int GetLatency()
        {
            double ms = Values.Value(P.Lookahead);
            return (int)Math.Floor(ms * SampleRate / 1000.0 + 0.5);
        }

        /// <summary>The template the groove is taken from now (saved in the song), or null.</summary>
        internal GrooveTemplate Stored => engine.Stored;

        /// <summary>The song's saved state: the template taken from a wave.</summary>
        public GrooveState MachineState
        {
            get
            {
                lock (gate)
                {
                    var t = engine.Stored;
                    var s = state.Copy();
                    s.Template = t == null ? "" : Convert.ToBase64String(t.ToBytes());
                    return s;
                }
            }
            set
            {
                lock (gate)
                {
                    state = value?.Copy() ?? new GrooveState();
                    var t = string.IsNullOrEmpty(state.Template) ? null : GrooveTemplate.FromBytes(SafeBase64(state.Template));
                    engine.Stored = t;
                    // A song's own template and slot: nothing is analysed because the song opened.
                    lastSlot = Math.Max(0, state.Slot) - 1;
                    lastSource = 1;
                }
            }
        }

        static byte[] SafeBase64(string s)
        {
            try { return Convert.FromBase64String(s); } catch (FormatException) { return null; }
        }

        /// <summary>The wave the template was taken from, for the editor: its name, and whether the slot still holds a wave that looks like it.</summary>
        internal void TemplateOrigin(out int slot, out string name, out bool missing, out bool differs)
        {
            GrooveState s;
            lock (gate) s = state;
            slot = s.Slot; name = s.WaveName ?? ""; missing = false; differs = false;
            if (slot < 1) return;
            try
            {
                var waves = Wavetable?.Waves;
                var w = waves != null && slot <= waves.Count ? waves[slot - 1] : null;
                var layer = w?.Layers?.FirstOrDefault(l => l != null && l.SampleCount > 0);
                if (layer == null) { missing = true; return; }
                string[] f = (s.Fingerprint ?? "").Split(':');
                if (f.Length >= 2 && (f[0] != layer.SampleCount.ToString() || f[1] != (layer.SampleRate > 0 ? layer.SampleRate : 44100).ToString())) differs = true;
            }
            catch (Exception) { }
        }

        // ---------------------------------------------------------------------------------------------------- notes in

        void INoteReceiver.ReceiveNotes(ReadOnlySpan<NoteMessage> events)
        {
            for (int i = 0; i < events.Length; i++)
            {
                ref readonly var e = ref events[i];
                engine.Input(new GrooveEvent { Offset = e.Offset, Kind = (byte)e.Kind, Channel = e.Channel, Data1 = e.Data1, Data2 = e.Data2 });
            }
        }

        public void MidiNote(int channel, int value, int velocity)
        {
            if (value < 0 || value > 127) return;
            Push(new GrooveEvent { Offset = 0, Kind = velocity > 0 ? GrooveEvent.On : GrooveEvent.Off, Channel = (byte)(channel & 15), Data1 = (byte)value, Data2 = velocity });
        }

        public void MidiControlChange(int ctrl, int channel, int value)
        {
            byte kind = ctrl == 0xE0 || ctrl == 0xFF ? (byte)3 : ctrl == 0xD0 || ctrl == 0xFC ? (byte)4 : (byte)2;
            Push(new GrooveEvent { Offset = 0, Kind = kind, Channel = (byte)(channel & 15), Data1 = (byte)(kind == 2 ? ctrl & 127 : 0), Data2 = value });
        }

        void Push(in GrooveEvent e)
        {
            lock (gate)
            {
                if (legacyCount < legacy.Length - (e.Kind == GrooveEvent.Off ? 0 : 32)) legacy[legacyCount++] = e;
            }
        }

        public void Stop() => stopRequested = true;

        public void ResetForRender()
        {
            stopRequested = false;
            lock (gate) legacyCount = 0;
            engine.Reset();
            ResetTransport();
        }

        // ---------------------------------------------------------------------------------------------------- the analysis (worker thread)

        /// <summary>Reads the wave of the Wave slot and makes its template (the Analyse command and button, and picking a slot).</summary>
        public void Analyse()
        {
            status = (int)GrooveStatus.Reading;
            reason = null;
            Waves.Want(Values[P.Wave] + 1);
        }

        void OnClip(GrooveClip clip)
        {
            status = (int)GrooveStatus.Analysing;
            int grid = Values.Choice(P.Grid), feel = Values.Choice(P.Feel), bars = Values.Choice(P.Bars), from = Values.Choice(P.GridFrom);
            Task.Run(() =>
            {
                Interlocked.Exchange(ref analysisThreadId, Environment.CurrentManagedThreadId);
                try
                {
                    string why;
                    GrooveTemplate t = from == 1 ? GrooveBeats.Analyse(clip.Samples, clip.Samples.Length, clip.Rate, grid, feel, bars, out why)
                                                 : GrooveAnalysis.FromLoop(clip.Samples, clip.Samples.Length, clip.Rate, grid, feel, bars, out why);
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

        /// <summary>Agent server and renders ask first: true while a wave is being read or analysed.</summary>
        public bool Busy
        {
            get
            {
                try
                {
                    var s = Status;
                    if (s == GrooveStatus.Reading) Waves.Synchronise();
                    return Status == GrooveStatus.Reading || Status == GrooveStatus.Analysing || Volatile.Read(ref fresh) != null;
                }
                catch (Exception) { return false; }
            }
        }

        // ---------------------------------------------------------------------------------------------------- the block

        public bool Work(Sample[] output, int n, WorkModes mode)
        {
            emitter ??= host.Machine as INoteEmitter;
            if (SampleRate != rate) { rate = SampleRate; engine.SetSampleRate(rate); }
            // Under the audio lock: the song's waves can't change while the wave is copied in.
            Waves.Pump(GrooveWaves.FramesPerBlock);
            var made = Interlocked.Exchange(ref fresh, null);
            if (made != null) engine.Stored = made;
            WatchSlot();
            ReadClock();
            bool edge = TransportStopped();
            bool stop = stopRequested;
            stopRequested = false;
            if (edge || stop) engine.Panic();
            lock (gate)
            {
                for (int i = 0; i < legacyCount; i++) engine.Input(legacy[i]);
                legacyCount = 0;
            }
            var events = engine.Process(n);
            if (emitter != null)
                for (int i = 0; i < events.Length; i++)
                {
                    ref readonly var e = ref events[i];
                    emitter.EmitNote(new NoteMessage { Offset = e.Offset, Kind = (NoteMessageKind)e.Kind, Channel = e.Channel, Data1 = e.Data1, Data2 = e.Data2 });
                }
            Array.Clear(output, 0, n);
            return false;
        }

        /// <summary>A newly picked wave slot, or Source turned to Wave with no template yet, is analysed; nothing else (a song that opens, a wave that changes later) is.</summary>
        void WatchSlot()
        {
            int src = Values.Choice(P.Source), slot = Values[P.Wave];
            if (lastSource < 0) { lastSource = src; lastSlot = slot; return; }
            bool picked = src == 1 && (lastSource != 1 || slot != lastSlot) && (slot != lastSlot || engine.Stored == null);
            lastSource = src; lastSlot = slot;
            if (picked && Status != GrooveStatus.Reading && Status != GrooveStatus.Analysing) Analyse();
        }

        void ReadClock()
        {
            var mi = host?.MasterInfo;
            if (mi == null) return;
            int spt = Math.Max(1, mi.SamplesPerTick), tpb = Math.Max(1, mi.TicksPerBeat);
            engine.SamplesPerBeat = (double)spt * tpb;
            engine.Playing = false;
            try
            {
                var buzz = host.Machine?.Graph?.Buzz;
                if (buzz != null && buzz.Playing)
                {
                    engine.Playing = true;
                    engine.Beat = (buzz.Song.PlayPosition + mi.PosInTick / (double)spt) / tpb;
                }
            }
            catch (Exception) { }
        }

        public void Dispose() => Waves.Dispose();

        public IEnumerable<IMenuItem> Commands => new IMenuItem[]
        {
            new MenuItemVM
            {
                Text = "Analyse the wave",
                Command = new SimpleCommand { CanExecuteDelegate = _ => true, ExecuteDelegate = _ => Analyse() },
            },
            new MenuItemVM
            {
                Text = "Panic: release every note",
                Command = new SimpleCommand { CanExecuteDelegate = _ => true, ExecuteDelegate = _ => Stop() },
            },
            new MenuItemVM
            {
                Text = "About Neo Groove...",
                Command = new SimpleCommand
                {
                    CanExecuteDelegate = _ => true,
                    ExecuteDelegate = _ => NeoBuzz.Machine.NeoAbout.Show(
                        "Neo Groove — notes in, the same notes out, moved in time and velocity to a groove. Put it before an instrument (a note insert) or on a note wire. " +
                        "The groove is one of twelve built-in grooves or is taken from a wave of the song (a drum loop or a recording): its timing against the grid and its accents, step by step, " +
                        "over 1, 2 or 4 bars. Timing pulls each note toward its step's groove position, Velocity applies the accents, Length keeps notes' lengths or follows the groove. " +
                        "Every note leaves Lookahead milliseconds after it arrives so that notes can be pushed early; the track is compensated by that, and live MIDI through it is that late. " +
                        "Every note it sends ends. It makes no sound itself.\n\nPart of neo-buzz (docs/specs/neo-groove.md).", "Neo Groove"),
                },
            },
        };
    }

#if AVALONIA   // the editor: Avalonia in the studio (studio-mvp.md S1); none headless
    [MachineGUIFactoryDecl(PreferWindowedGUI = true, IsGUIResizable = false, UseThemeStyles = false)]
    public class MachineGUIFactory : IMachineGUIFactory
    {
        public IMachineGUI CreateGUI(IMachineGUIHost host) => new NeoGrooveEditor();
    }
#endif
}
