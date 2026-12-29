// ReBuzzCore.cs
// Core host implementation for ReBuzz.
//
// This file contains the main application core `ReBuzzCore` which implements
// the `IBuzz` host interface. It coordinates the song, machines, audio engine,
// MIDI engine and communication with UI and file formats. The comments added
// here are informational only and do not change any runtime behavior.

using Buzz.MachineInterface;
using BuzzGUI.Common;
using BuzzGUI.Common.Settings;
using BuzzGUI.Interfaces;
using Microsoft.Win32;
using ReBuzz.Audio;
using ReBuzz.Audio.Engine;
using ReBuzz.Common;
using ReBuzz.Core.Actions.GraphActions;
using ReBuzz.Core.Session;
using ReBuzz.FileOps;
using ReBuzz.MachineManagement;
using ReBuzz.Midi;
using Serilog;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Xml.Linq;
using Timer = System.Timers.Timer;

namespace ReBuzz.Core
{
    [StructLayout(LayoutKind.Sequential)]
    public struct BuzzGlobalState
    {
        // Holds global playback-related values that are also shared with native
        // code. The struct layout is sequential because it is used for
        // interop with the native engine.
        public int AudioFrame;
        public int ADWritePos;
        public int ADPlayPos;
        public int SongPosition;
        public int LoopStart;
        public int LoopEnd;
        public int SongEnd;
        public int StateFlags;
        public byte MIDIFiltering;
        public byte SongClosing;
    }

    /// <summary>
    /// Main application core that implements the IBuzz host interface.
    ///
    /// Responsibilities:
    /// - Maintain song and machine lists
    /// - Coordinate audio and MIDI engines
    /// - Handle file load/save and import/export operations
    /// - Provide services to machines (create, remove, connect, edit)
    /// - Expose UI and state events to the WPF front-end
    ///
    /// The class is large because it brings together many subsystems; comments
    /// are added to explain high-level responsibilities and key public methods.
    /// </summary>
    public class ReBuzzCore : IBuzz, IMachineMidiBus, INoteWireHost, IBeatAnalysisHost, INotifyPropertyChanged, ISessionHost, UiEventQueue.ITarget
    {
        // Build and runtime info
        public static int buildNumber = int.Parse(BuildInfo.Number);
        public static MasterInfoExtended masterInfo;
        public static SubTickInfoExtended subTickInfo;
        internal static volatile bool masterInfoStructDirty = true;
        public static readonly int SubTicsPerTick = 8;
        internal static BuzzGlobalState GlobalState;
        public static string AppDataPath = "ReBuzz";

        // Groove data
        float[] grooveData = new float[256];
        GCHandle grooveHandle;

        // Feature flags
        public readonly bool AUTO_CONVERT_WAVES = false;

        // Host/MI version
        public int HostVersion { get => 66; } // MI_VERSION

        // State flags used in GlobalState.StateFlags
        public static readonly int SF_PLAYING = 1;
        public static readonly int SF_RECORDING = 2;

        // Safe mode uses defaults when initializing
        public static bool SafeMode { get; set; }

        // Song core and interface
        SongCore songCore;
        public ISong Song { get => songCore; }

        public SongCore SongCore
        {
            get => songCore;
            set
            {
                songCore = value;
                MidiControllerAssignments.Song = songCore;
            }
        }

        // Session View engine (fork addition, docs/specs/session-view.md)
        internal SessionCore SessionCore { get; }
        public ISession Session => SessionCore;

        // Session View layout of the song; created with the SongCore (ReBuzzCoreInitialization).
        internal SessionLayout SessionLayout { get; set; }

        // MIDI control of the Session View (0.2); created with the layout.
        internal SessionMidi SessionMidi { get; set; }
        internal MidiMapping MidiMapping { get; set; }          // fork (docs/specs/midi-mapping.md, MM1): MIDI mapping for any controller

        // Fork (0.8): Link, MIDI clock in and out; created with the layout.
        internal SessionSync SessionSync { get; set; }

        // Fork (0.8): control surfaces (Launchpad, APC, Push 2 and scripts); created with the layout.
        internal SessionControllers SessionControllers { get; set; }

        // Fork (0.5.1): arrangement events' start, end and volume in song files.
        internal ArrangementEventStore ArrangementEvents { get; set; }

        // Fork (mcp-server.md A3): named sections of the song, saved in song files.
        internal SongMarkerStore MarkerStore { get; set; }
        internal MachinePinStore PinStore { get; set; }         // fork (ux-overhaul.md, the parameter panel): the Inspector's pinned parameters
        internal TrackColourStore TrackColours { get; set; }    // fork (ux-overhaul.md, MX1): a colour per track
        internal EnvelopeLaneStore EnvelopeLanes { get; set; }    // fork (clips.md, FU2b): the envelope lanes each clip shows, saved with the song
        internal MixerFoldStore MixerFolds { get; set; }          // fork (ux-overhaul.md, MX1): the groups the mixer shows folded, saved with the song
        internal ReBuzz.Core.NoteWires.NoteWireStore NoteWires { get; set; }    // fork (note-wires.md): the note wires and insert chains

        bool IBeatAnalysisHost.TrackBeats(float[] mono, int count, int sampleRate, out double[] beats, out double[] down)    // fork (neo-groove.md section 5): the one copy of the beat model
        {
            beats = Array.Empty<double>(); down = null;
            if (mono == null || count <= 0) return false;
            if (count < mono.Length) mono = mono.AsSpan(0, count).ToArray();
            var track = ReBuzz.Core.Clips.BeatTracker.Of(new ReBuzz.Core.Clips.AudioSource(mono, null, sampleRate));
            if (track == null || !track.Found) return false;
            beats = track.Beats;
            down = track.Down != null && track.Down.Length == track.Beats.Length ? track.Down : null;
            return true;
        }

        IReadOnlyList<string> INoteWireHost.NoteTargetsOf(IMachine source) => NoteWires?.NoteTargetsOf(source) ?? Array.Empty<string>();
        IReadOnlyList<string> INoteWireHost.NoteTargetCandidates(IMachine source) => NoteWires?.NoteTargetCandidates(source) ?? Array.Empty<string>();
        string INoteWireHost.ConnectNotes(IMachine source, string target) => NoteWires?.ConnectNotes(source, target) ?? "This song has no note wires.";
        string INoteWireHost.SetNoteTarget(IMachine source, string target) => NoteWires?.SetNoteTarget(source, target) ?? "This song has no note wires.";
        bool INoteWireHost.DisconnectNotes(IMachine source, string target) => NoteWires?.DisconnectNotes(source, target) ?? false;

        // Fork (daw-modes.md S5): the arrangement's lane roles and folds, saved in song files.
        internal ArrangementStore Arrangement { get; set; }

        // Fork (daw-modes.md S2): the arrangement's clip ids and loops (saved by ArrangementEvents).
        internal ArrangementClips Clips { get; } = new ArrangementClips();

        // Fork (daw-modes.md S1): the song's bar list, which every view and the agent read, and
        // what reads and writes it in song files (created with the SongCore).
        internal SongMeter SongMeter { get; } = new SongMeter();
        internal SongMeterStore SongMeterStore { get; set; }

        // Fork (machine-safety.md §3.5): the song's notes (Song Notes), saved in song files.
        internal Notes.SongNotesStore SongNotes { get; set; }

        /// <summary>
        /// Fork (0.6): tempo nudge, a tempo factor while a nudge button is held (1: none). The
        /// engine divides each tick's length by it; the song's BPM doesn't change.
        /// </summary>
        internal volatile float TempoNudge = 1f;

        /// <summary>Fork (0.8): the audio thread's side of following Link or MIDI clock (docs/specs/session-view.md 0.8).</summary>
        internal readonly Sync.SyncClock SyncClock = new Sync.SyncClock();

        // UI related state
        BuzzView activeView = BuzzView.MachineView;
        public ReBuzzTheme Theme { get; set; }

        // Save profiles callback registration helper
        private void RegisterProfileSaveCallback(XElement element)
        {
            element.Changed += (sender, evtargs) =>
            {
                Utils.SaveProfile(buzzPath, element);
            };
        }

        // Module profile helpers: these return XElement nodes used to store
        // per-machine persistent settings (ints, binary blobs, strings).
        public XElement GetModuleProfile(string modname)
        {
            if (!profiles.ContainsKey(modname))
            {
                XElement modElement = new XElement(modname);
                modElement.Add(new XElement("Int"));
                modElement.Add(new XElement("Binary"));
                modElement.Add(new XElement("String"));
                
                profiles.Add(modname, modElement);
                RegisterProfileSaveCallback(modElement);
                return modElement;
            }

            return profiles[modname];
        }

        public XElement GetModuleProfileInts(string modname)
        {
            XElement modElement = GetModuleProfile(modname);
            return modElement.Element("Int");
        }

        public XElement GetModuleProfileBinary(string modname)
        {
            XElement modElement = GetModuleProfile(modname);
            return modElement.Element("Binary");
        }

        public XElement GetModuleProfileStrings(string modname)
        {
            XElement modElement = GetModuleProfile(modname);
            return modElement.Element("String");
        }

        public System.Drawing.Color GetThemeColour(string name)
        {
            // Fork (engine-split.md S4): from the ARGB table; black for a name it lacks, as before.
            return System.Drawing.Color.FromArgb(unchecked((int)GetThemeColourArgb(name)));
        }

        internal uint GetThemeColourArgb(string name) =>
            ThemeColourTable.TryGetValue(name, out uint argb) ? argb : ThemeColours.Missing;

        /// <summary>
        /// Fork (engine-split.md S4): the theme's colours, ARGB. The WPF app builds IBuzz.ThemeColors
        /// from this table; a new table (another instance) means the theme changed.
        /// </summary>
        internal IReadOnlyDictionary<string, uint> ThemeColourTable { get; private set; } = new Dictionary<string, uint>();

        /// <summary>
        /// Fork (engine-split.md S4): the UI's view of the theme colours, the same object as
        /// IBuzz.ThemeColors in the WPF app. It stays by name for theme XAML that binds
        /// Buzz.ThemeColors[...]; null when no UI set <see cref="ThemeColorsView"/>.
        /// </summary>
        public object ThemeColors => ThemeColorsView?.Invoke(this);

        /// <summary>Fork (S4): makes <see cref="ThemeColors"/>; set by the WPF app.</summary>
        public static Func<ReBuzzCore, object> ThemeColorsView { get; set; }

        /// <summary>Fork: (re)loads the selected theme's colours (start-up and theme change).</summary>
        internal void LoadThemeColours()
        {
            ThemeColourTable = ThemeColours.Load(buzzPath, SelectedTheme);
        }

        public BuzzView ActiveView { get { return activeView; } set { activeView = value; PropertyChanged.Raise(this, "ActiveView"); } }

        // VU meter level tuple (left,right)
        public Tuple<double, double> VUMeterLevel { get; set; }

        VUMeter meterData = new();

        // MIDI and controller assignment management
        internal MidiControllerAssignments MidiControllerAssignments { get; set; }

        internal IUiTimer dtEngineThread;

        // Fork (docs/specs/ui-gallery.md): none without an audio device (it threw, and the Hard Disk Recorder with it).
        public int OutputChannels { get => AudioEngine.GetAudioProvider()?.AudioSampleProvider.OutputChannels ?? 0; }
        public int InputChannels { get => AudioEngine.SelectedInDevice != null ? AudioEngine.SelectedInDevice.WaveFormat.Channels : 0; }

        bool playing;
        bool recording;
        bool looping;
        bool audioDeviceDisabled;

        double masterVolume = 1;
        bool settingMasterVolume;
        internal void SetMasterVolumeFromMidi(double gain, ParameterCore volumeParam, int trackFlags, int paramMax)
        {
            if (!(gain >= 0 && gain <= global::ReBuzz.Core.Session.SessionMixer.MaxMasterGain)) return;
            masterVolume = gain;
            if (volumeParam != null && paramMax > 0)
            {
                int volumeVal = gain >= 1.0 ? 0 : (int)Math.Round((1 - gain) * paramMax);
                settingMasterVolume = true;
                try { volumeParam.SetValue(trackFlags, volumeVal); }
                finally { settingMasterVolume = false; }
            }
        }

        public double MasterVolume
        {
            get => masterVolume;
            set
            {
                if (value >= 0 && value <= global::ReBuzz.Core.Session.SessionMixer.MaxMasterGain && masterVolume != value)
                {
                    masterVolume = value;
                    if (songCore != null)
                    {
                        var master = songCore.MachinesList.FirstOrDefault(m => m.DLL.Info.Type == MachineType.Master);
                        if (master != null)
                        {
                            int volumeVal = masterVolume >= 1.0 ? 0 : (int)Math.Round((1 - masterVolume) * 0x4000);
                            settingMasterVolume = true;
                            try { master.ParameterGroups[1].Parameters[0].SetValue(0, volumeVal); }
                            finally { settingMasterVolume = false; }
                        }
                    }

                    dispatcher.BeginInvoke(() =>
                    {
                        try
                        {
                            if (PropertyChanged != null)
                                PropertyChanged?.Raise(this, "MasterVolume");
                            SetModifiedFlag();
                        }
                        catch (Exception ex)
                        {
                            DCWriteLine(ex.Message);
                        }
                    });
                }
            }
        }

        int bpm = 126;
        public int BPM
        {
            get => bpm; set => SetBPM(value, record: true);
        }

        /// <summary>
        /// Fork (session-view.md 0.5): a scene's tempo, set from the audio thread on its launch
        /// tick. Not recorded into the master's clip, which would talk to the clip editor
        /// from the audio thread.
        /// </summary>
        internal void SetBPMFromEngine(int value) => SetBPM(value, record: false);

        void SetBPM(int value, bool record)
        {
            if (value >= 16 && value <= 500 && bpm != value)
            {
                bpm = value;
                if (songCore != null)
                {
                    var master = songCore.MachinesList.FirstOrDefault(m => m.DLL.Info.Type == MachineType.Master);
                    master.ParameterGroups[1].Parameters[1].SetValue(record ? 0 : 1 << 16, value);
                }
                // The engine's own tempo changes at the next block (WorkManager). Fork (AUD2 CR2, ENG-10): from any other thread it
                // changes now, under AudioLock (the audio thread, holding it, has UpdateMasterParams do it): with no audio running
                // (a headless host, a test, the gap before a render), a machine made meanwhile no longer reads the last song's tempo.
                SyncMasterInfo();
                // Fork (AUD2 CR2, ENG-5): from the audio thread (a scene's tempo, tempo automation) the notice goes through the UI event queue.
                if (bpmNotice != null && AudioLock.IsHeldByCurrentThread)
                    bpmNotice.Post();
                else
                    dispatcher.BeginInvoke(RaiseBpmChanged);
            }
        }

        UiEventQueue.Notice bpmNotice, tpbNotice, stoppedNotice;

        /// <summary>Fork (AUD2 CR2, ENG-10): the engine's tempo and tick length now, from a thread that isn't the audio thread (which holds AudioLock and sets them at its next block).</summary>
        void SyncMasterInfo()
        {
            if (!AudioLock.IsHeldByCurrentThread)
                lock (AudioLock) UpdateMasterInfo();
        }

        void RaiseBpmChanged()
        {
            try
            {
                if (PropertyChanged != null)
                    PropertyChanged?.Raise(this, "BPM");
                SetModifiedFlag();
            }
            catch (Exception ex)
            {
                DCWriteLine(ex.Message);
            }
        }

        void RaiseTpbChanged()
        {
            try
            {
                if (PropertyChanged != null)
                    PropertyChanged?.Raise(this, "TPB");
                SetModifiedFlag();
            }
            catch (Exception ex)
            {
                DCWriteLine(ex.Message);
            }
        }

        int tpb = 4;
        public int TPB
        {
            get => tpb; set
            {
                if (value >= 1 && value <= 32 && tpb != value)
                {
                    tpb = value;
                    if (songCore != null)
                    {
                        var master = songCore.MachinesList.FirstOrDefault(m => m.DLL.Info.Type == MachineType.Master);
                        master.ParameterGroups[1].Parameters[2].SetValue(0, value);
                    }
                    // Fork (AUD2 CR2, ENG-10, ENG-5): as SetBPM.
                    SyncMasterInfo();
                    if (tpbNotice != null && AudioLock.IsHeldByCurrentThread)
                        tpbNotice.Post();
                    else
                        dispatcher.BeginInvoke(RaiseTpbChanged);
                }
            }
        }

        /// <summary>
        /// Fork: raises PropertyChanged on the UI thread, never under AudioLock. On the UI thread
        /// outside the lock it raises at once; anywhere else (the audio thread at the song end, a
        /// MIDI or IPC thread, or code holding AudioLock) it posts to the UI thread.
        /// </summary>
        internal void RaiseOutsideAudioLock(string propertyName)
        {
            if (!AudioLock.IsHeldByCurrentThread && dispatcher.CheckAccess())
                PropertyChanged.Raise(this, propertyName);
            else
                dispatcher.BeginInvoke(() => PropertyChanged.Raise(this, propertyName));
        }

        internal bool StartPlaying()
        {
            if (preparePlaying)
            {
                preparePlaying = false;
                playing = true;
                GlobalState.StateFlags |= SF_PLAYING;
                // Fork: posted, not Invoke. This runs on the audio thread under AudioLock: waiting
                // for the UI here made the first buffer late whenever the UI was busy, and could
                // deadlock with a UI request waiting for AudioLock. Fork (audio hygiene): through the
                // UI event queue, as the play position is: a posted closure and the dispatcher's
                // operation were 216 bytes on the audio thread at every start.
                if (Interlocked.Exchange(ref playingEventPending, 1) == 0)
                    UiEvents.Enqueue(this, 0, 0);
                return true;
            }
            return false;
        }

        bool preparePlaying;
        int playingEventPending;

        void UiEventQueue.ITarget.Deliver(int arg, int kind)
        {
            Volatile.Write(ref playingEventPending, 0);
            PropertyChanged.Raise(this, "Playing");
        }

        /// <summary>
        /// Fork: playing, or set to play and waiting for the next tick. Start/stop toggles
        /// (Session View) go by this, since Playing only turns true on that tick.
        /// </summary>
        internal bool PlayRequested => playing || preparePlaying;

        /// <summary>
        /// Fork (0.4.1): estimated frames between rendering a sample and hearing it (driver buffer
        /// plus ReBuzz's own buffering), set when the audio driver is created; 0 when unknown.
        /// The Session View quantizes launches from what is heard (SessionCore.HeardClock).
        /// </summary>
        internal int OutputLatencySamples { get; set; }

        /// <summary>
        /// Fork (docs/specs/neo-audio.md "Inputs and arm"): the audio device's input, owned by the engine: the drivers push what the device
        /// captured, the engine takes each block's frames out of it, audio machines read them.
        /// </summary>
        internal EngineInput EngineInput { get; } = new EngineInput();

        /// <summary>
        /// Gets or sets whether the host is currently playing.
        /// Setting to true prepares playback synchronized on the next tick.
        /// Setting to false stops playback, stops all machines and clears solo state.
        /// </summary>
        public bool Playing
        {
            get => playing;
            set
            {
                if (!value)
                {
                    // Fork (0.6.1): from another thread (a native machine's host message), the
                    // stop goes through the UI thread, so that thread never waits for AudioLock
                    // here (a machine call holding AudioLock may be waiting for it).
                    if (!AudioLock.IsHeldByCurrentThread && !dispatcher.CheckAccess())
                    {
                        dispatcher.BeginInvoke(() => Playing = false);
                        return;
                    }
                    // Fork (0.6.1): under AudioLock, so the stop can't land between the audio
                    // thread's Playing check and the session's tick (a recording pass left open,
                    // the session clock left running).
                    lock (AudioLock)
                    {
                        preparePlaying = false;
                        playing = false;
                        GlobalState.StateFlags &= ~SF_PLAYING;
                        SessionCore.OnTransportStopped();
                    }
                    FinishStop();
                }

                if (value)
                {
                    // Sync with tick == 0
                    preparePlaying = true;
                }
            }
        }

        /// <summary>The rest of a stop: the machines stop, the recording ends, the editors hear of it (UI thread, no AudioLock held).</summary>
        void FinishStop()
        {
            songCore.WavetableCore.StopPlayingWave();

            foreach (var machine in songCore.MachinesList)
            {
                MachineManager.Stop(machine);
            }

            if (Recording)
            {
                Recording = false;
            }

            SoloClip = null;
            RaiseOutsideAudioLock("Playing");
        }

        /// <summary>
        /// Fork (AUD2 CR2, ENG-16): the song ends while it plays (audio thread, AudioLock held). Only the flags are cleared and the
        /// session told here; the rest of the stop (every machine's Stop, the recording, the events) was run inline on the audio
        /// thread, and is posted once through the UI event queue now.
        /// </summary>
        internal void StopAtSongEnd()
        {
            preparePlaying = false;
            playing = false;
            GlobalState.StateFlags &= ~SF_PLAYING;
            SessionCore.OnTransportStopped();
            if (stoppedNotice != null)
                stoppedNotice.Post();
            else
                dispatcher.BeginInvoke(FinishStop);
        }

        public bool Recording
        {
            get => recording;
            set
            {
                if (Global.GeneralSettings.WorkingMode == WorkingModeType.Play)
                {
                    recording = false;
                }
                else
                {
                    recording = value;
                }

                if (recording)
                    GlobalState.StateFlags |= SF_RECORDING;
                else
                    GlobalState.StateFlags &= ~SF_RECORDING;

                if (recording && !playing)
                {
                    Playing = true;
                }
                RaiseOutsideAudioLock("Recording");
            }
        }
        public bool Looping { get => looping; set { looping = value; PropertyChanged.Raise(this, "Looping"); } }
        public bool AudioDeviceDisabled
        {
            get => audioDeviceDisabled;
            set
            {
                audioDeviceDisabled = value;
                PropertyChanged.Raise(this, "AudioDeviceDisabled");
            }
        }

        private IList<string> midiControllers = new string[] { };

        public ReadOnlyCollection<string> MIDIControllers
        {
            get => new ReadOnlyCollection<string>(midiControllers);
            set
            {
                midiControllers = value;
                PropertyChanged.Raise(this, "MIDIControllers");
            }
        }


        public IMenuItem MachineIndex { get; set; }



        // MIDI
        IMachine midiFocusMachine;
        public IMachine MIDIFocusMachine
        {
            get => midiFocusMachine;
            set
            {
                //lock (AudioLock)
                {
                    if (midiFocusMachine != value && !MIDIFocusLocked)
                    {
                        if (midiFocusMachine != null)
                        {
                            MachineManager.LostMidiFocus(midiFocusMachine as MachineCore);
                        }

                        midiFocusMachine = value;

                        if (midiFocusMachine != null)
                        {
                            MachineManager.GotMidiFocus(midiFocusMachine as MachineCore);
                        }

                        // Fork: posted (native machines set this from the IPC thread, which the audio
                        // thread may be waiting on).
                        dispatcher.BeginInvoke(() => PropertyChanged.Raise(this, "MIDIFocusMachine"));
                    }
                }
            }
        }

        private bool midiFocusLocked;
        public bool MIDIFocusLocked { get => midiFocusLocked; set { midiFocusLocked = value; PropertyChanged.Raise(this, "MIDIFocusLocked"); } }

        private bool midiActivity;

        // Timer to set MIDIActivity to false afeter 0.5 seconds
        IUiTimer midiActivityTimer;
        
        public bool MIDIActivity
        {
            get => midiActivity;
            set
            {
                midiActivity = value;

                if (midiActivity)
                {
                    midiActivityTimer.Start();
                }
                PropertyChanged.Raise(this, "MIDIActivity");
            }
        }

        // Misc
        //KeyboardWindow keyboardWindow = null;
        bool isPianoKeyboardVisible;
        public bool IsPianoKeyboardVisible
        {
            get => isPianoKeyboardVisible;
            set
            {
                isPianoKeyboardVisible = value;
                PropertyChanged.Raise(this, "IsPianoKeyboardVisible");
            }
        }

        bool isSettingsWindowVisible;
        public bool IsSettingsWindowVisible
        {
            get => isSettingsWindowVisible;
            set
            {
                isSettingsWindowVisible = value;
                if (isSettingsWindowVisible)
                {
                    ShowSettings.Invoke("");
                }
            }
        }

        bool isCPUMonitorWindowVisible;
        public bool IsCPUMonitorWindowVisible { get => isCPUMonitorWindowVisible; set { isCPUMonitorWindowVisible = value; PropertyChanged.Raise(this, "IsCPUMonitorWindowVisible"); } }


        bool isHardDiskRecorderWindowVisible;

        public bool IsHardDiskRecorderWindowVisible
        {
            get => isHardDiskRecorderWindowVisible;
            set
            {
                isHardDiskRecorderWindowVisible = value;
                PropertyChanged.Raise(this, "IsHardDiskRecorderWindowVisible");
            }
        }

        public event Action<bool> FullScreenChanged;
        bool fullScreen;
        public bool IsFullScreen
        {
            get => fullScreen;
            set
            {
                fullScreen = value;
                if (FullScreenChanged != null)
                {
                    FullScreenChanged.Invoke(fullScreen);
                }
            }
        }

        public int BuildNumber { get => int.Parse(BuildInfo.Number); }
        public string BuildString { get => Product.Name + " Build " + BuildNumber + " " + BuildInfo.Date; }

        Dictionary<string, MachineDLL> machineDLLsList = new Dictionary<string, MachineDLL>();
        internal Dictionary<string, MachineDLL> MachineDLLsList { get => machineDLLsList; set => machineDLLsList = value; }
        public BuzzGUI.Interfaces.ReadOnlyDictionary<string, IMachineDLL> MachineDLLs
        {
            get => new BuzzGUI.Interfaces.ReadOnlyDictionary<string, IMachineDLL>(MachineDLLsList
                .ToDictionary(p => p.Key, p => (IMachineDLL)p.Value));
        }

        List<Instrument> InstrumentList { get; set; }
        public ReadOnlyCollection<IInstrument> Instruments { get => InstrumentList.Cast<IInstrument>().ToReadOnlyCollection(); }

        private List<string> audioDrivers;

        public ReadOnlyCollection<string> AudioDrivers { get => audioDrivers.ToReadOnlyCollection(); }
        public List<string> AudioDriversList { get => audioDrivers; set => audioDrivers = value; }

        private string selectedAudioDriver;
        public string SelectedAudioDriver
        {
            get => selectedAudioDriver;
            set
            {
                if (SelectedAudioDriver != value)
                {
                    try
                    {
                        AudioEngine.CreateAudioOut(value);
                        if (AudioEngine.SelectedOutDevice != null)
                        {
                            selectedAudioDriver = AudioEngine.SelectedOutDevice.Name;
                            registryEx.Write("AudioDriver", selectedAudioDriver, "Settings");
                            AudioEngine.Play();
                            PropertyChanged.Raise(this, "SelectedAudioDriver");
                        }
                    }
                    catch (Exception e)
                    {
                        userMessages.Error("Selected Audio Driver Error: " + e.Message, "Selected Audio Driver Error", e);
                    }
                }
            }
        }

        public int SelectedAudioDriverSampleRate
        {
            get => masterInfo.SamplesPerSec;
            set
            {
                lock (AudioLock)
                {
                    masterInfo.SamplesPerSec = value;
                    UpdateMasterInfo();
                }
                PropertyChanged.Raise(this, "SelectedAudioDriverSampleRate");
            }
        }

        readonly int SubTickSize = 260;
        internal void UpdateMasterInfo()
        {
            // Fork (AUD2 CR2, AGT-18): the tempo is set whatever the sample rate. masterInfo is static, and with no rate (a headless
            // host before its first render) it kept the last song's or test's tempo, which tempo-synced machines read.
            int safeBpm = Math.Max(1, bpm);
            int safeTpb = Math.Max(1, tpb);
            masterInfo.BeatsPerMin = safeBpm;
            masterInfo.TicksPerBeat = safeTpb;
            if (masterInfo.SamplesPerSec > 0)
            {
                double currentASPT = masterInfo.AverageSamplesPerTick;

                masterInfo.AverageSamplesPerTick = 60.0 * masterInfo.SamplesPerSec / (safeBpm * (double)safeTpb);
                masterInfo.SamplesPerTick = Math.Max(1, (int)masterInfo.AverageSamplesPerTick);
                masterInfo.TicksPerSec = safeBpm * safeTpb / 60.0f;
                masterInfo.PosInTick = currentASPT > 0 && double.IsFinite(currentASPT)
                    ? (int)(masterInfo.PosInTick * masterInfo.AverageSamplesPerTick / currentASPT)
                    : 0;
                if (masterInfo.PosInTick < 0)
                    masterInfo.PosInTick = 0;
                // Fork (AUD2 CR2, ENG-3): never past the tick. The running tick may be longer than the new
                // tempo's own (a nudge, a groove, a followed clock), and the position is left past its end.
                if (masterInfo.PosInTick > masterInfo.SamplesPerTick)
                    masterInfo.PosInTick = masterInfo.SamplesPerTick;

                // Fork (0.6.3): at least one. Short ticks (high tempo and TPB) gave 0, and the audio
                // thread divided by it (UpdateSubTickLength).
                int subTickCount = Math.Max(1, masterInfo.SamplesPerTick / SubTickSize / Math.Max(1, (int)engineSettings.SubTickResolution));
                subTickInfo.AverageSamplesPerSubTick = masterInfo.SamplesPerTick / (double)subTickCount;
                subTickInfo.SamplesPerSubTick = Math.Max(1, (int)(subTickInfo.AverageSamplesPerSubTick));
                subTickInfo.SubTicksPerTick = subTickCount;
                subTickInfo.CurrentSubTick = 0;
                subTickInfo.PosInSubTick = 0;

                subTickInfo.SubTickReminderCounter = 0;// masterInfo.SamplesPerTick % subTickInfo.SubTicksPerTick;
                masterInfoStructDirty = true;
            }
        }

        bool overrideAudioDriver;

        public bool OverrideAudioDriver
        {
            get => overrideAudioDriver;
            set
            {
                overrideAudioDriver = value;
            }
        }

        public void SetGroovePattern(float[] grooveData)
        {
            int grooveSize = grooveData == null ? 0 : grooveData.Length;
            masterInfo.GrooveSize = grooveSize;

            if (grooveSize == 0)
                return;

            // 1. Compute average
            float sum = 0f;
            for (int i = 0; i < grooveSize; i++)
            {
                // Groove tick length can't be zero, so replace any zero values with 1.0
                if (grooveData[i] <= 0)
                    grooveData[i] = 1;

                sum += grooveData[i];
            }

            unsafe
            {
                float* gptr = (float*)masterInfo.GrooveData.ToPointer();

                for (int i = 0; i < grooveSize; i++)
                {
                    gptr[i] = (grooveData[i] / sum) * grooveSize;
                }
            }
        }

        public IEditContext EditContext { get; set; }

        long performanceCountTime;
        internal BuzzPerformanceData PerformanceCurrent { get; set; }
        public BuzzPerformanceData PerformanceData { get; set; }

        public IntPtr MachineViewHWND { get; set; }

        public event Action<string> ThemeChanged;
        readonly List<string> themes;
        readonly Dictionary<string, XElement> profiles;

        public ReadOnlyCollection<string> Themes { get => themes.ToReadOnlyCollection(); }

        public System.Collections.ObjectModel.ReadOnlyDictionary<string, XElement> ModuleProfiles { get => CollectionExtensions.AsReadOnly<string, XElement>(profiles); }

        public string SelectedTheme
        {
            get
            {
                if (SafeMode)
                {
                    return "<default>";
                }
                else
                {
                    return registryEx.Read("Theme", "<default>", "Settings");
                }
            }
            set
            {
                registryEx.Write("Theme", value, "Settings");
                ThemeChanged?.Invoke(value);
            }
        }
        public IntPtr MainWindowHandle { get; internal set; }
        public MachineManager MachineManager { get; internal set; }

        IMachineDatabase machineDB;
        internal IMachineDatabase MachineDB
        {
            get => machineDB;
            set
            {
                machineDB = value;
                MachineIndex = machineDB.IndexMenu;
                UpdateInstrumentList(MachineDB);
            }
        }

        bool modified;
        public bool Modified
        {
            get => modified;
            internal set
            {
                if (masterLoading)
                    return;

                modified = value;
                if (value) Snapshots?.NoteChanged();
                dispatcher.BeginInvoke(() =>
                  PropertyChanged.Raise(this, "Modified"));
            }
        }
        public IClip ClipEditorClip { get; private set; }
        internal ClipCore SoloClip { get; set; }

        public event Action<IOpenSong> OpenSong;
        public event Action<ISaveSong> SaveSong;
        public event Action<int> MIDIInput;
        public event Action ClipEditorActivated;
        public event Action SequenceEditorActivated;
        public event Action<float[], bool, SongTime> MasterTap;
        public event Action<float[], int, SongTime> MasterTapMultiChannel;

        // ─── MasterTap double-buffer (avoid a per-sub-chunk alloc) ───────────
        // The tap copy escapes to the GUI thread via BeginInvoke and is read
        // there asynchronously, so a reused buffer must NOT be overwritten by
        // the audio thread while the GUI is still reading it. Two buffers, each
        // with an in-flight flag (0 = free, 1 = handed to GUI). The audio thread
        // claims a free buffer via Interlocked.CompareExchange; the GUI callback
        // clears the flag AFTER MasterTap.Invoke returns. If neither buffer is
        // free (GUI fell behind) it allocates a fresh one for that sub-chunk —
        // correctness is unconditional; the alloc-elision is best-effort.
        // Buffers are audio-thread-owned for sizing; the flags are the only
        // cross-thread state (Interlocked, so free/claim is atomic + ordered).
        private float[] masterTapBufferA;
        private float[] masterTapBufferB;
        private int masterTapInFlightA;   // 0 free, 1 in flight
        private int masterTapInFlightB;
        public event PropertyChangedEventHandler PropertyChanged;

        public event Action<string> ShowSettings;

        public event Action<BuzzCommand> BuzzCommandRaised;

        internal MidiEngine MidiInOutEngine { get; }

        IUiTimer dtVUMeter;

        readonly IUiTimer timerAutomaticBackups;

        internal static string BackupPathFor(string songName) =>
            string.IsNullOrEmpty(songName) ? null : Path.ChangeExtension(songName, ".backup");

        /// <summary>
        /// Constructor - initializes the ReBuzz engine core and subsystems.
        /// This wiring includes engine settings, MIDI devices, themes, profiles,
        /// and registering the assembly resolve handler used to load
        /// unmanaged/managed machine DLLs at runtime.
        /// </summary>
        internal ReBuzzCore(
            GeneralSettings generalSettings,
            EngineSettings engineSettings,
            string buzzPath,
            string registryRoot,
            IMachineDLLScanner machineDllScanner,
            IUiDispatcher dispatcher,
            IRegistryEx registryEx,
            IFileNameChoice fileNameToLoadChoice,
            IFileNameChoice fileNameToSaveChoice,
            IUserMessages userMessages, 
            IKeyboard keyboard)
        {
            this.fileNameToLoadChoice = fileNameToLoadChoice;
            this.fileNameToSaveChoice = fileNameToSaveChoice;
            this.registryEx = registryEx;
            this.generalSettings = generalSettings;
            this.engineSettings = engineSettings;
            this.buzzPath = buzzPath;
            this.registryRoot = registryRoot;
            this.machineDllScanner = machineDllScanner;
            this.dispatcher = dispatcher;
            this.userMessages = userMessages;
            global::ReBuzz.Core.Notes.NoteMapSources.Install(dispatcher);      // fork (daw-modes.md §8.9, NM1): the note maps' manifest reader and UI thread
            SafeMaster.Load(registryEx);                // fork (machine-safety.md §3.3)
            ReBuzz.Agent.ModulationHost.Install();      // fork (neo-patch.md §3): the modulators' safe ranges
            ClearMasterOverCommand = new SimpleCommand { CanExecuteDelegate = _ => true, ExecuteDelegate = _ => ClearMasterOver() };

            // Init process and thread priorities
            ProcessAndThreadProfile.SetProfile(engineSettings.PriorityProfile);

            DefaultClipEditor = null;

            SessionCore = new SessionCore(this);
            global::ReBuzz.Core.Session.SessionClipEngine.Install();      // fork (1.0): audio tracks
            global::ReBuzz.Core.Clips.NeoStretch.Log = line => DCWriteLine(line, DCLogLevel.Warning);   // fork (NA5): the Pro warp mode's missing library says so once
            UiEvents = UiEventQueue.For(dispatcher);    // fork (audio hygiene): with its signal, made here on the UI thread
            UiEvents.Reserve(1);                        // the transport's Playing event (StartPlaying)
            bpmNotice = new UiEventQueue.Notice(UiEvents, RaiseBpmChanged);        // fork (AUD2 CR2, ENG-5): tempo changes on the audio thread
            tpbNotice = new UiEventQueue.Notice(UiEvents, RaiseTpbChanged);
            stoppedNotice = new UiEventQueue.Notice(UiEvents, FinishStop);         // ENG-16: the stop at the song end
            SessionCore.PrepareNotices(UiEvents);
            midiInputTarget = new MidiInputEvents(this);    // fork (MM1): the UI half of a MIDI message

            midiActivityTimer = dispatcher.CreateTimer(TimeSpan.FromSeconds(0.5), () =>
            {
                MIDIActivity = false;
                PropertyChanged.Raise(this, "MIDIActivity");
                midiActivityTimer.Stop();
            });

            generalSettings.PropertyChanged += GeneralSettings_PropertyChanged;
            engineSettings.PropertyChanged += EngineSettings_PropertyChanged;

            masterInfo = new MasterInfoExtended
            {
                SamplesPerSec = 44100,
                SamplesPerTick = (int)((60 * 44100) / (126 * 4.0)),
                TicksPerSec = (float)(126 * 4 / 60.0)
            };

            subTickInfo = new SubTickInfoExtended
            {
                CurrentSubTick = 0,
                PosInSubTick = 0
            };

            grooveHandle = GCHandle.Alloc(grooveData, GCHandleType.Pinned);

            // Get pointer to first element
            masterInfo.GrooveData = grooveHandle.AddrOfPinnedObject();

            UpdateMasterInfo();

            GlobalState.LoopStart = 0;
            GlobalState.LoopEnd = 16;
            GlobalState.SongEnd = 16;

            PerformanceData = new BuzzPerformanceData();
            PerformanceCurrent = new BuzzPerformanceData();

            VUMeterLevel = new Tuple<double, double>(0, 0);

            Gear = Gear.LoadGearFile(Path.Combine(buzzPath, "Gear", "gear_defaults.xml"));
            var moreGear = Gear.LoadGearFile(Path.Combine(buzzPath, "Gear", "gear.xml"));
            Gear.Merge(moreGear);

            try
            {
                Theme = ReBuzzTheme.LoadCurrentTheme(this, buzzPath);
            }
            catch (Exception e)
            {
                DCWriteLine(e.Message + "\n\nInner Exception: " + e.InnerException, DCLogLevel.Error);
                string skinPath = buzzPath + "\\Themes\\Default\\theme.xml";
                Theme = ReBuzzTheme.LoadCurrentTheme(this, buzzPath);
            }

            DCWriteLine(BuildString);

            MidiInOutEngine = new MidiEngine(this, registryEx);
            MidiInOutEngine.CreateMidi2Endpoint();
            MidiInOutEngine.OpenMidiInDevices();
            MidiInOutEngine.OpenMidiOutDevices();

            MidiControllerAssignments = new MidiControllerAssignments(this, registryEx, registryRoot);
            MIDIControllers = MidiControllerAssignments.GetMidiControllerNames().ToReadOnlyCollection();

            themes = Utils.GetThemes(buzzPath);
            profiles = Utils.GetProfiles(buzzPath);

            // Register change callback on all profiles so edits get persisted
            foreach(var p in profiles)
            {
                RegisterProfileSaveCallback(p.Value);
            }

            AppDomain currentDomain = AppDomain.CurrentDomain;
            currentDomain.AssemblyResolve += MyResolveEventHandler;

            Autosave = new SongAutosave(this);   // fork (0.4.1)
            Snapshots = new SongHistory.SongSnapshots(this);   // fork (history-snapshots.md HS2)

            timerAutomaticBackups = dispatcher.CreateTimer(TimeSpan.FromSeconds(10), () =>
            {
                string songName = SongCore?.SongName;
                if (!string.IsNullOrEmpty(songName) && Modified && !SongLoading)
                {
                    try
                    {
                        string backupName = BackupPathFor(songName);
                        if (backupName != null && File.Exists(songName) && new FileInfo(songName).Length > 0)
                        {
                            DCWriteLine($"Backup Created: {backupName}", DCLogLevel.Information);
                            File.Copy(songName, backupName, true);
                        }
                    }
                    catch (Exception)
                    {
                        DCWriteLine($"Backup error for song: {songName}", DCLogLevel.Error);
                    }
                }
            });

            if (generalSettings.WPFSoftwareRendering)
            {
                SoftwareRendering?.Invoke(true);   // fork (engine-split.md S6): the UI sets WPF's render mode
            }

            // These are not good for real time audio. Just use defaults.
            /*
            if (engineSettings.LowLatencyGC)
            {
                // GCLatencyMode.LowLatency is bad for performance
                // Seems that this has little positive effects on real time audio
                // SustainedLowLatency might be the way to go...
                GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency;
            }
            */

            Process.GetCurrentProcess().PriorityClass = ProcessAndThreadProfile.ProcessPriorityClassMainProcess;
            Utils.SetProcessorAffinityMask(registryEx, userMessages, true);

            dtEngineThread = dispatcher.CreateTimer(TimeSpan.FromSeconds(1 / 30.0), () =>
            {
                foreach (var m in Song.Machines)
                {
                    var machine = m as MachineCore;
                    machine.UpdateLastEngineThread();
                }
            });
            this.keyboard = keyboard;
        }

        /// <summary>
        /// Start periodic events managed by the core (automatic backups etc.).
        /// Called after initialization once UI and main window are ready.
        /// </summary>
        public void StartEvents()
        {
            if (generalSettings.AutomaticBackups)
            {
                timerAutomaticBackups.Start();
            }
        }

        private void EngineSettings_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            // These are not good for real time audio. Just use defaults.
            /*
            if (e.PropertyName == "LowLatencyGC")
            {
                if (engineSettings.LowLatencyGC)
                {
                    GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency;
                }
                else
                {
                    GCSettings.LatencyMode = GCLatencyMode.Interactive;
                }
            }
            */

            if (e.PropertyName == "MachineDelayCompensation")
            {
                UpdateMachineDelayCompensation();
            }
            else if (e.PropertyName == "SubTickResolution")
            {
                lock (AudioLock)
                {
                    UpdateMasterInfo();
                }
            }
        }

        internal void DeleteBackup()
        {
            Autosave?.Discard();   // fork (0.4.1): saved or closed on purpose
            string songName = SongCore?.SongName;
            if (!string.IsNullOrEmpty(songName) && !generalSettings.KeepBackups)
            {
                timerAutomaticBackups.Stop();
                string backupName = BackupPathFor(songName);
                if (backupName != null && File.Exists(backupName))
                {
                    File.Delete(backupName);
                }
                if (generalSettings.AutomaticBackups)
                {
                    timerAutomaticBackups.Start();
                }
            }
        }

        private void GeneralSettings_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "AutomaticBackups")
            {
                if (generalSettings.AutomaticBackups)
                {
                    timerAutomaticBackups.Start();
                }
                else
                {
                    timerAutomaticBackups.Stop();
                }
            }
            else if (e.PropertyName == "WPFSoftwareRendering")
            {
                SoftwareRendering?.Invoke(generalSettings.WPFSoftwareRendering);
            }
        }

        /// <summary>
        /// Assembly resolve handler used to locate and load assemblies (e.g.
        /// machine DLLs) from the buzzPath. This allows managed plugin DLLs
        /// shipped with the application to be found at runtime.
        /// </summary>
        private Assembly MyResolveEventHandler(object sender, ResolveEventArgs args)
        {
            var loadedAssemblies = AppDomain.CurrentDomain.GetAssemblies();
            var loadedAssembly = AppDomain.CurrentDomain.GetAssemblies().Where(a => a.FullName == args.Name).FirstOrDefault();
            if (loadedAssembly != null)
            {
                return loadedAssembly;
            }

            string strTempAssmbPath = "";

            strTempAssmbPath = args.Name.Substring(0, args.Name.IndexOf(","));

            string folderPath = buzzPath;
            string rawAssemblyFile = new AssemblyName(args.Name).Name;
            string rawAssemblyPath = Path.Combine(folderPath, rawAssemblyFile);

            string assemblyPath = rawAssemblyPath + ".dll";
            Assembly assembly = null;

            if (File.Exists(assemblyPath))
            {
                assembly = Assembly.LoadFile(assemblyPath);
            }

            return assembly;
        }

        public void ScanDlls()
        {
            // Use the configured scanner to populate available machine DLLs.
            MachineDLLsList = machineDllScanner.GetMachineDLLs(this, buzzPath);
        }

        internal void UpdateInstrumentList(IMachineDatabase mdb)
        {
            InstrumentManager instrumentManager = new InstrumentManager();
            InstrumentList = instrumentManager.CreateInstrumentsList(this, mdb);
            PropertyChanged.Raise(this, "Instruments");
        }

        internal void AddInstrument(MachineDLL mDll)
        {
            Instrument inst = InstrumentManager.CreateFromMoreMachines(mDll);
            InstrumentList.Add(inst);
            PropertyChanged.Raise(this, "Instruments");
        }

        public void StartTimer()
        {
            dtVUMeter = dispatcher.CreateTimer(TimeSpan.FromMilliseconds(1000 / 30), () =>
            {
                var lr = meterData.GetLevels();
                double left = lr.Item1;
                double right = lr.Item2;

                if ((left >= 0) && (right >= 0) && (left != VUMeterLevel.Item1 || right != VUMeterLevel.Item2))
                {
                    VUMeterLevel = new Tuple<double, double>(left, right);
                    PropertyChanged.Raise(this, "VUMeterLevel");
                }
                RefreshMasterLamps();
            });
            dtVUMeter.Start();
        }

        // Fork (docs/specs/machine-safety.md §3.2–3.3): the guard's notices and the safe master.

        /// <summary>The device output's safety limiter and clip indicator.</summary>
        internal SafeMaster SafeMaster { get; } = new SafeMaster();

        /// <summary>A machine's guard tripped (on the UI thread, after it was stopped).</summary>
        internal event Action<MachineCore> MachineDiverged;

        internal void RaiseMachineDiverged(MachineCore machine) => MachineDiverged?.Invoke(machine);

        /// <summary>
        /// Fork: a machine stopped working (its work stopped answering or failed): the apps tell the user (on the UI thread, once a machine), not only the debug
        /// console, which named no machine (gallery win-704).
        /// </summary>
        internal event Action<MachineCore, string> MachineCrashed;

        readonly HashSet<MachineCore> reportedCrashes = new HashSet<MachineCore>();

        /// <summary>Any thread: logs that a machine stopped working, named, and tells the apps once.</summary>
        internal void ReportMachineCrashed(MachineCore machine, string reason)
        {
            if (machine == null) return;
            lock (reportedCrashes)
            {
                if (!reportedCrashes.Add(machine)) return;
            }
            DCWriteLine($"{machine.Name} ({machine.DLL?.Name}) stopped working: {reason}. It is left out of the sound.", DCLogLevel.Fatal);
            dispatcher?.BeginInvoke(() => MachineCrashed?.Invoke(machine, reason));
        }

        /// <summary>The machine was reported as stopped working (<see cref="ReportMachineCrashed"/>).</summary>
        internal bool IsReportedCrashed(MachineCore machine)
        {
            lock (reportedCrashes) return reportedCrashes.Contains(machine);
        }

        /// <summary>WPF's toolbar lamp: the latched over ("+3.2 dB"), empty when there is none.</summary>
        public string MasterOverText { get; private set; } = "";

        /// <summary>WPF's toolbar lamp: the master went over the clip threshold since the lamp was cleared.</summary>
        public bool MasterOver { get; private set; }

        /// <summary>WPF's toolbar lamp: the safety limiter turned the output down in the last moment.</summary>
        public bool MasterLimiting { get; private set; }

        /// <summary>A click on the clip lamp clears it.</summary>
        public System.Windows.Input.ICommand ClearMasterOverCommand { get; }

        public void ClearMasterOver()
        {
            SafeMaster.ClearOver();
            RefreshMasterLamps();
        }

        /// <summary>UI thread: the lamps from the safe master's latch and gain (WPF's VU timer).</summary>
        internal void RefreshMasterLamps()
        {
            var over = SafeMaster.LatchedOverDb;
            string text = over is double db ? $"{db:+0.0;-0.0} dB" : "";
            bool limiting = SafeMaster.TakeGain() < 1f;
            if (text != MasterOverText)
            {
                MasterOverText = text;
                MasterOver = text.Length > 0;
                PropertyChanged.Raise(this, "MasterOverText");
                PropertyChanged.Raise(this, "MasterOver");
            }
            if (limiting != MasterLimiting)
            {
                MasterLimiting = limiting;
                PropertyChanged.Raise(this, "MasterLimiting");
            }
        }

        public void ActivateClipEditor()
        {
            NewSequenceEditorActivate = false;
            if (ActiveView != BuzzView.ClipView)
            {
                ActiveView = BuzzView.ClipView;
            }
            ClipEditorActivated?.Invoke();

            if (ClipEditorClip != null)
            {
                var mc = ClipEditorClip.Machine as MachineCore;
                var em = mc.EditorMachine;
                MachineManager.ActivateEditor(em);
            }
        }

        public void ActivateSequenceEditor()
        {
            NewSequenceEditorActivate = true;
            if (ActiveView != BuzzView.ClipView)
            {
                ActiveView = BuzzView.ClipView;
            }
            SequenceEditorActivated?.Invoke();
        }

        public void AddMachineDLL(string path, MachineType type)
        {
            // AddMachineDLL is called by MDBTab to add "More Machines" during start
            try
            {
                string libName = Path.GetFileNameWithoutExtension(path);
                string libPath = path;

                if (!machineDLLsList.ContainsKey(libName))
                {
                    XMLMachineDLL mDll = new XMLMachineDLL();
                    mDll.Name = libName;
                    mDll.Path = libPath;
                    mDll.MachineInfo = new XMLMachineInfo
                    {
                        Name = libName,
                        ShortName = libName,
                        Type = type
                    };

                    XMLMachineDLL[] mdxmlArray = [mDll];
                    machineDllScanner.AddMachineDllsToDictionary(this, mdxmlArray, machineDLLsList);

                    if (machineDLLsList.ContainsKey(libName))
                    {
                        var dll = machineDLLsList[libName];
                        dll.Buzz = this;
                        AddInstrument(machineDLLsList[libName]);
                        //PropertyChanged.Raise(this, "MachineDLLs");
                    }
                }
            }
            catch { }
        }

        public bool CanExecuteCommand(BuzzCommand cmd)
        {
            if (cmd == BuzzCommand.Stop)
            {
                return true;
            }
            return true;
        }

        public void ConfigureAudioDriver()
        {
            AudioEngine.ShowControlPanel();
        }

        public void DCWriteLine(string s)
        {
            DCWriteLine(s, DCLogLevel.Information);
        }

        public void DCWriteLine(string s, DCLogLevel level)
        {
            if (s != null)
            {
                s = Utils.RemoveInvalidXmlChars(s);

                switch (level)
                {
                    case DCLogLevel.Verbose:
                        Log.Verbose(s);
                        break;
                    case DCLogLevel.Debug:
                        Log.Debug(s);
                        break;
                    case DCLogLevel.Information:
                    default:
                        Log.Information(s);
                        break;
                    case DCLogLevel.Warning:
                        Log.Warning(s);
                        break;
                    case DCLogLevel.Error:
                        Log.Error(s);
                        break;
                    case DCLogLevel.Fatal:
                        Log.Fatal(s);
                        break;
                }
            }
        }

        public void ExecuteCommand(BuzzCommand cmd)
        {
            // Fork: null-safe like the other commands below. In tests a failing Driver.Start()
            // left no handler, and the resulting exception in Dispose hid the real error.
            if (cmd == BuzzCommand.DebugConsole)
            {
                BuzzCommandRaised?.Invoke(cmd);
            }
            else if (cmd == BuzzCommand.About)
            {
                BuzzCommandRaised?.Invoke(cmd);
            }
            else if (cmd == BuzzCommand.Exit)
            {
                BuzzCommandRaised?.Invoke(cmd);
            }
            else if (cmd == BuzzCommand.Stop)
            {
                //lock (AudioLock)
                {
                    Playing = Recording = false;
                    if (SoloClip != null)
                    {
                        SoloClip.IsPlayingSolo = false;
                    }
                }
            }
            else if (cmd == BuzzCommand.OpenFile)
            {
                ChosenValue<string> fileName = fileNameToLoadChoice.SelectFileName();

                if (fileName.HasValue)
                {
                    OpenSongFile(fileName.Value());
                    BuzzCommandRaised?.Invoke(cmd);
                }
            }
            else if (cmd == BuzzCommand.SaveFile)
            {
                SaveSongFile(SongCore.SongName);
            }
            else if (cmd == BuzzCommand.SaveFileAs)
            {
                SaveSongFile(null);
            }
            else if (cmd == BuzzCommand.NewFile)
            {
                if (CheckSaveSong())
                {
                    NewSong(resetTransport: true);      // fork (AUD2 CR10): File > New only; File > Open keeps the transport as it is
                    BuzzCommandRaised?.Invoke(cmd);
                }
            }
            else if (cmd == BuzzCommand.Undo || cmd == BuzzCommand.Redo || cmd == BuzzCommand.Copy || cmd == BuzzCommand.Cut || cmd == BuzzCommand.Paste)
            {
                BuzzCommandRaised?.Invoke(cmd);
            }
            /*
            else if (cmd == BuzzCommand.Redo)
            {

            }
            else if (cmd == BuzzCommand.Copy)
            {

            }
            else if (cmd == BuzzCommand.Cut)
            {

            }
            else if (cmd == BuzzCommand.Paste)
            {
            }
            */
            else if (cmd == BuzzCommand.Preferences)
            {
                BuzzCommandRaised?.Invoke(cmd);
            }
            else if (cmd == BuzzCommand.SessionView || cmd == BuzzCommand.SessionWindow)
            {
                BuzzCommandRaised?.Invoke(cmd);
            }
        }

        internal void Release()
        {
            engineSettings.PropertyChanged -= EngineSettings_PropertyChanged;
            generalSettings.PropertyChanged -= GeneralSettings_PropertyChanged;

            MidiControllerAssignments.Song = null;
            Arrangement?.Detach();         // fork (AR6): the same bus
            SessionLayout?.Detach();       // fork (0.6.3): off the static restoration bus
            SessionSync?.Dispose();        // fork (0.8): the Link helper and the clock thread end
            SessionSync = null;
            SessionControllers?.Dispose(); // fork (0.8): controllers' lights off, their own modes back
            MidiMapping?.ReleaseControllers(); // fork (midi-mapping.md, MM2): so do the controllers a profile runs
            SessionControllers = null;

            timerAutomaticBackups.Stop();
            MidiInOutEngine.ReleaseAll();
            MidiInOutEngine.DisposeWatcher();
            AudioEngine.FinalStop();
            DeleteBackup();
            Snapshots?.Dispose();

            if (grooveHandle.IsAllocated)
                grooveHandle.Free();
        }

        private bool CheckSaveSong()
        {
            if (Modified)
            {
                var result = userMessages.Ask("Save changes to " + (SongCore.SongName == null ? "Untitled" : SongCore.SongName), Product.Name, UserButtons.YesNoCancel);
                if (result == UserAnswer.Yes)
                {
                    // Fork (AUD2 CR13, CR1 carry): a save that fails keeps the song, its flag and the autosave, so New and Open don't go on.
                    return SaveSongFile(SongCore.SongName);
                }

                if (result == UserAnswer.Cancel)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>Fork (agent-knowledge.md K3): the preferences store the audio and safety settings are in; the agent's settings tools read it.</summary>
        internal IRegistryEx SettingsRegistry => registryEx;

        /// <summary>Fork (agent-knowledge.md K3): the recently opened songs, newest first (song_recent).</summary>
        internal List<string> RecentFilesList() => registryEx.ReadNumberedList<string>("File", "Recent File List").ToList();

        private void UpdateRecentFilesList(string fileName)
        {
            var files = registryEx.ReadNumberedList<string>("File", "Recent File List").ToList();
            foreach (var file in files.ToArray())
            {
                if (file == fileName)
                {
                    files.Remove(file);
                }
            }

            // Move to top
            files.Insert(0, fileName);

            try
            {
                registryEx.DeleteCurrentUserSubKey(registryRoot + "\\" + "Recent File List");
            }
            catch { }

            var regKey = registryEx.CreateCurrentUserSubKey(registryRoot + "\\" + "Recent File List");
            int maxFiles = Math.Min(files.Count, 10);
            for (int i = 0; i < maxFiles; i++)
            {
                regKey.SetValue("File" + (i + 1), files[i]);
            }
        }

        public IMachine GetIMachineFromCMachinePtr(IntPtr pmac)
        {
            return Song.Machines.FirstOrDefault(m => m.CMachinePtr == pmac);
        }

        internal bool NewSequenceEditorActivate { get; set; }
        public void NewSequenceEditorActivated()
        {
            NewSequenceEditorActivate = true;
        }

        internal event Action<FileEventType, string, object> FileEvent;
        internal event Action<string> OpenFile;

        /// <summary>
        /// Fork (agent server): opens a song by path as the Open command would, without a file
        /// dialog. False when it couldn't be loaded (the reason went to the user messages).
        /// </summary>
        internal bool OpenSongForAgent(string filename)
        {
            if (!TryOpenSongFile(filename)) return false;
            BuzzCommandRaised?.Invoke(BuzzCommand.OpenFile);
            return true;
        }

        /// <summary>
        /// Open and load a song file into the current session. Handles backup,
        /// audio stop/play, song creation and sends events for UI and machines.
        /// </summary>
        public void OpenSongFile(string filename) => TryOpenSongFile(filename);

        /// <summary>
        /// Fork (0.6.1): true when the song was loaded (crash recovery keeps the autosave
        /// otherwise). While it loads, <see cref="SongLoading"/> is set.
        /// </summary>
        internal bool TryOpenSongFile(string filename) => TryOpenSongFile(filename, null, false);

        /// <summary>Fork (history-snapshots.md HS2): the song file's bytes (a snapshot's) replace the song, which keeps its name and its history folder, and is marked modified. UI thread, transport stopped.</summary>
        internal bool RestoreSongBytes(byte[] bmx, string songName, bool utf8 = true)
        {
            string temp = Path.Combine(Path.GetTempPath(), "NeoBuzz-restore-" + Guid.NewGuid().ToString("N") + NblCoreSections.SnapshotExtension);
            File.WriteAllBytes(temp, bmx);
            var carry = NativeCarry;
            // Fork (CR1, ENG-9): a snapshot has no way to be checked before it replaces the song, so the song as it is now is kept in memory: a restore
            // that fails puts it back (its flag as it was) instead of leaving an empty song.
            bool wasModified = Modified;
            byte[] before = null;
            try { before = NblCoreSections.Assemble(CaptureSongSections(utf8: true)); }
            catch (Exception e) { DCWriteLine("Restore: the song as it is couldn't be kept to fall back on: " + e.Message, DCLogLevel.Warning); }
            try
            {
                restoringSnapshot = true;
                bool ok;
                using (NblCoreSections.StringEncoding(utf8))
                    ok = TryOpenSongFile(temp, songName ?? "", true);
                if (!ok && before != null)
                {
                    File.WriteAllBytes(temp, before);
                    bool restoredFallback;
                    using (NblCoreSections.Utf8Strings())
                        restoredFallback = TryOpenSongFile(temp, songName ?? "", true);
                    if (restoredFallback)
                    {
                        DCWriteLine("The restore failed; the song is back as it was.", DCLogLevel.Warning);
                        dispatcher.BeginInvoke(() => Modified = wasModified);       // after the open's own flag, which is set later still
                    }
                }
                NativeCarry = carry;        // a snapshot is core sections; what the file carries stays
                return ok;
            }
            finally
            {
                restoringSnapshot = false;
                try { File.Delete(temp); } catch (IOException) { }
            }
        }

        volatile bool restoringSnapshot;

        /// <summary>Fork (clips.md §7.4, CU3): the format version of the .nbl being opened (0 for another kind of file); 3 and above hold their lanes in the store.</summary>
        internal int OpenedNativeVersion { get; set; }

        /// <summary>Fork (history-snapshots.md HS3): the live restore waiting for its boundary or gliding; the audio thread reads it each tick and block.</summary>
        internal volatile SongHistory.LiveRestorePlan ActiveRestore;
        /// <summary>Added to by each WorkManager: rebuilds its cached work order now, on the calling (UI) thread, so the audio thread meets it already built.</summary>
        internal System.Action PrebuildWorkOrder;

        /// <summary>Fork (history-snapshots.md HS2): the song as its file sections are, for a snapshot. UI thread; touches no file.</summary>
        internal List<(uint Magic, byte[] Data)> CaptureSongSections(bool utf8 = true)
        {
            var file = new NblCoreSections(this, buzzPath, dispatcher, keyboard, engineSettings);
            SaveSongCore ss = new SaveSongCore();
            ss.Song = songCore;
            SaveSong?.Invoke(ss);
            file.SetSubSections(ss);
            using (NblCoreSections.StringEncoding(utf8))
                return file.BuildSections(false);
        }

        /// <summary>Fork (history-snapshots.md HS2): the song's snapshots (a history folder beside the song).</summary>
        internal SongHistory.SongSnapshots Snapshots { get; private set; }

        /// <summary>Fork (clean-break.md CB1): what the UI and the agent say when a file that is not a .nbl song is opened.</summary>
        public const string OpenNblOnlyMessage = "NeoBuzz Live opens .nbl songs only.";
        public const string SaveNblOnlyMessage = "NeoBuzz Live saves .nbl songs only.";

        internal bool TryOpenSongFile(string filename, string restoreAs, bool restore)
        {
            if (!File.Exists(filename))
                return false;
            if (!restore && !NblFile.IsNative(filename))
            {
                // Fork (clean-break.md CB1): NeoBuzz Live opens its own songs only.
                userMessages.Error(OpenNblOnlyMessage, Product.Name, null);
                DCWriteLine($"Not opened: {filename}: {OpenNblOnlyMessage}", DCLogLevel.Warning);
                return false;
            }
            bool outer = SongLoading;
            SongLoading = true;
            try
            {
                return OpenSongFileCore(filename, restoreAs, restore);
            }
            finally
            {
                SongLoading = outer;
            }
        }

        /// <summary>
        /// Fork (0.6.1): a song is being closed or loaded. MIDI pads and the session don't start
        /// the transport or launch clips meanwhile (they'd play a half-loaded song).
        /// </summary>
        internal volatile bool SongLoading;

        bool OpenSongFileCore(string filename, string restoreAs = null, bool restore = false)
        {
            if (!restore && !CheckSaveSong())
                return false;

            // Fork (CR1, ENG-9): the file is read and checked first (container, checksum, migrations, core, audio). A file that can't be opened
            // leaves the song in memory, its flag and its autosave as they were; only a file that reads is let replace the song.
            IReBuzzFile bmxFile = null;
            try
            {
                bmxFile = GetReBuzzFile(filename);
                (bmxFile as NblFile)?.Prepare(filename);
            }
            catch (Exception e)
            {
                userMessages.Error(OpenFailedMessage(filename, e), Product.Name, e);
                DCWriteLine($"Opening {filename}: {e}", DCLogLevel.Error);
                return false;
            }

            bool loaded = false;
            masterLoading = true;
            try
            {
                DeleteBackup();
                NewSong();

                bool playing = Playing;
                Playing = false;

                try
                {
                    bmxFile.FileEvent += (type, eventText, o) =>
                    {
                        FileEvent?.Invoke(type, eventText, o);
                    };

                    OpenFile.Invoke(filename);
                    OpenedNativeVersion = 0;
                    bmxFile.Load(filename);
                }
                catch (Exception e)
                {
                    // Fork: what happened in words, the exception under Details (the apps' Error dialogs);
                    // it said only "Unable to read beyond the end of the stream." (gallery mac-338).
                    userMessages.Error(OpenFailedMessage(filename, e), Product.Name, e);
                    DCWriteLine($"Opening {filename}: {e}", DCLogLevel.Error);
                    bmxFile.EndFileOperation(false);
                    NewSong();
                    return false;
                }

                // Fork (docs/specs/clips.md §7.1, CU3): after the machines and the engine columns, the clips of every machine move into the
                // store, in memory (the file is never written), and each clip editor is told to view it. Where the engine plays every lane.
                if (ClipColumnCore.PlaysEveryLane)
                    ClipOpen.Run(this, OpenedNativeVersion >= 3 || NblCoreSections.IsSnapshot(filename));       // a snapshot is cut from the live song: its lanes are in the store's columns

                SongCore.SongName = restore ? (restoreAs.Length == 0 ? null : restoreAs) : filename;
                if (!restore)
                {
                    UpdateRecentFilesList(filename);
                    Snapshots?.Bind(filename);          // fork (history-snapshots.md HS2)
                }
                if (OpenSong != null)
                {
                    OpenSongCore os = new OpenSongCore();
                    os.Song = songCore;
                    var subSelections = bmxFile.GetSubSections();
                    foreach (var sub in subSelections)
                    {
                        os.AddStream(sub.Key, sub.Value);
                    }

                    OpenSong.Invoke(os);
                }
                SongCore.PlayPosition = 0;

                loaded = true;
                dispatcher.BeginInvoke(() =>
                {
                    masterLoading = false;
                    Modified = restore;     // a restored song differs from its file
                });

                // Fork (CR1, ENG-20): what the open skipped or couldn't honour (damaged settings, a song saved by a newer build) is told, not only logged.
                if (bmxFile is NblFile native && native.Warnings.Count > 0)
                    userMessages.Info(string.Join("\n", native.Warnings.Take(5)) + (native.Warnings.Count > 5 ? $"\n(and {native.Warnings.Count - 5} more, in the log)" : ""),
                        $"\u201C{Path.GetFileName(filename)}\u201D opened with warnings");
                return true;
            }
            finally
            {
                // Fork (CR1, ENG-1): a failed open must not leave the flag set for good: the Modified setter ignores every write while it is, so the title
                // shows no dot, quit asks nothing and the autosave never runs.
                if (!loaded) masterLoading = false;
            }
        }

        /// <summary>
        /// Fork: the message when a song can't be opened (the exception goes under the dialog's Details):
        /// a machine it needs that isn't installed, by name (the loader's own reason), else damaged or not a song.
        /// </summary>
        internal static string OpenFailedMessage(string filename, Exception exception = null)
        {
            string name = $"\u201C{Path.GetFileName(filename)}\u201D";
            const string Needs = "To load this song, you need to have following machine in your Gear forlder: ";     // NblCoreSections'
            string message = exception?.InnerException?.Message ?? exception?.Message;
            if (message != null && message.StartsWith(Needs))
                return $"{name} couldn't be opened: it uses {message.Substring(Needs.Length).Trim()}, a machine that isn't installed.";
            return $"{name} couldn't be opened. The file is damaged or isn't a song this app can read.";
        }

        internal void ImportSong(float x, float y)
        {
            // The same dialog as File > Open (engine-split.md S9).
            ChosenValue<string> chosen = fileNameToLoadChoice.SelectFileName();
            if (chosen.HasValue)
            {
                var filename = chosen.Value();
                if (!NblFile.IsNative(filename)) { userMessages.Error(OpenNblOnlyMessage, Product.Name, null); return; }
                Snapshots?.Auto("before importing " + Path.GetFileName(filename));     // fork (history-snapshots.md HS2)
                IReBuzzFile rebuzzFile = GetReBuzzFile(filename);

                var impotAction = new ImportSongAction(this, rebuzzFile, filename, x, y, this.dispatcher, engineSettings);
                songCore.ActionStack.Do(impotAction);
            }
        }

        IReBuzzFile GetReBuzzFile(string path)
        {
            IReBuzzFile file;
            if (NblFile.IsNative(path))
            {
                file = new NblFile(this, buzzPath, dispatcher, keyboard, engineSettings);       // fork (native-format.md)
            }
            else if (NblCoreSections.IsSnapshot(path))
            {
                file = new NblCoreSections(this, buzzPath, dispatcher, keyboard, engineSettings);       // a snapshot: the core sections alone
            }
            else
            {
                throw new InvalidDataException(OpenNblOnlyMessage);
            }
            return file;
        }

        /// <summary>
        /// Save the current song to disk. If filename is null prompts the user
        /// for a file path via the configured save handler.
        /// </summary>
        public bool SaveSongFile(string filename)
        {
            // Fork (CR1, ENG-2 and UI-1): true when the file was written. A save that fails keeps the autosave, the unsaved flag and the old name,
            // so nothing downstream (quit, new, open) takes the song for saved. The autosave is discarded and the flag cleared only after the write.
            string previousName = songCore.SongName;
            bool picked = false;

            // Check filename
            if (filename == null)
            {
                ChosenValue<string> saveFileName = fileNameToSaveChoice.SelectFileName();

                if (saveFileName.HasValue)
                {
                    filename = saveFileName.Value();
                    picked = true;
                }
                else
                {
                    return false;
                }
            }

            // Fork (clean-break.md CB1): .nbl is the only song format.
            if (Path.GetExtension(filename).Length == 0) filename += NblFile.Extension;
            if (!NblFile.IsNative(filename))
            {
                userMessages.Error(SaveNblOnlyMessage, Product.Name, null);
                return false;
            }

            if (picked) songCore.SongName = filename;
            bool relocated = false;
            try
            {
                // Fork (history-snapshots.md HS2): the snapshot of a save, kept beside the song (and in it when "embed history" is on).
                if (Snapshots != null)
                {
                    Snapshots.Relocate(filename);
                    relocated = true;
                    Snapshots.Capture("Saved " + DateTime.Now.ToString("HH:mm:ss"), "auto", "save");
                    if (Snapshots.Embed) Snapshots.Flush();
                }

                // Do save
                IReBuzzFile file = GetReBuzzFile(filename);

                SaveSongCore ss = new SaveSongCore();
                ss.Song = songCore;
                SaveSong.Invoke(ss);

                file.SetSubSections(ss);
                file.Save(filename);
            }
            catch (Exception ex)
            {
                if (picked) songCore.SongName = previousName;
                if (relocated && picked && previousName != null) Snapshots?.Bind(previousName);
                userMessages.Error("Error saving file " + filename + "\n\n" + ex, "Error saving file.", ex);
                return false;
            }

            // Rebind any streamed AudioAsset recipes still pointing at a temporary recovered autosave backing file before DeleteBackup removes it.
            string recoveredBacking = Autosave?.RecoveredBackingPath;
            if (!string.IsNullOrEmpty(recoveredBacking))
            {
                var referenced = SessionLayout?.ReferencedAssets();
                var rebindSet = referenced != null ? referenced.ToHashSet() : new HashSet<AudioLibrary.AudioAsset>(AudioAssets.All);
                foreach (var a in rebindSet)
                {
                    if (a.Recipe is FileOps.Nbl.NblRecipe nr && string.Equals(nr.Path, recoveredBacking, StringComparison.OrdinalIgnoreCase))
                        a.Recipe = new FileOps.Nbl.NblRecipe(filename, a.Id);
                }
            }

            DeleteBackup();         // saved on purpose: the autosave (and the backup of the file) are no longer needed
            if (picked) UpdateRecentFilesList(filename);
            Modified = false;
            return true;
        }

        /// <summary>Fork (0.4.1): autosave of unsaved changes (the main window drives it).</summary>
        internal SongAutosave Autosave { get; private set; }

        /// <summary>
        /// Fork (0.4.1): writes the song to a file without making it the song's file (no name,
        /// recent files, backup or modified-flag changes). Used by autosave.
        /// </summary>
        internal void SaveSongCopy(string filename)
        {
            IReBuzzFile file = GetReBuzzFile(filename);
            SaveSongCore ss = new SaveSongCore();
            ss.Song = songCore;
            SaveSong?.Invoke(ss);
            file.SetSubSections(ss);
            file.Save(filename);
        }

        public int RenderAudio(float[] buffer, int nsamples, int samplerate)
        {
            var ap = AudioEngine.GetAudioProvider();
            if (ap != null)
            {
                ap.ReadOverride(buffer, 0, nsamples, false);
                return nsamples;
            }
            return 0;
        }

        public int RenderAudioMultiChannel(float[] buffer, int nsamples, int samplerate)
        {
            var ap = AudioEngine.GetAudioProvider();
            if (ap != null)
            {
                ap.ReadOverride(buffer, 0, nsamples, true);
                return nsamples;
            }
            return 0;
        }

        /// <summary>
        /// Entry point for MIDI input from devices. Routes incoming MIDI messages
        /// to the focused machine/editor and other machines depending on settings.
        /// </summary>
        public void SendMIDIInput(int data) => SendMIDIInput(MidiDevice.Unknown, data);

        /// <summary>
        /// Fork (docs/specs/neo-audio.md "Inputs and arm"): MIDI input from a known device. A track armed for one device hears only
        /// that device; a message with no device (<see cref="MidiDevice.Unknown"/>) is heard by tracks listening to all inputs.
        /// </summary>
        public void SendMIDIInput(MidiDevice device, int data)
        {
            // Fork (0.8 groundwork): active sensing (0xFE, every 300 ms from many keyboards) means
            // nothing here; clock and other real-time bytes go to the machines but not to the UI
            // (48 a second of posted work for nothing).
            int status = data & 0xFF;
            if (status == 0xFE) return;
            bool realTime = status >= 0xF8;
            // Fork (0.8): MIDI clock in, when the session follows it, takes clock, Start,
            // Continue, Stop and the song position.
            if ((realTime || status == 0xF2) && SessionSync?.OnClockInput(data) == true) return;
            try
            {
                RouteMidiInput(device, data);
            }
            catch (Exception e)
            {
                // Fork: this runs on the MIDI driver's thread, where an exception (e.g. the machine
                // list changing under the loop) would take the process down.
                DCWriteLine("MIDI input: " + e.Message, DCLogLevel.Warning);
            }

            if (realTime) return;

            // Some UI components require MIDIInput.Invoke to be called from UI thread (Midi Keyboard)
            // Fork: posted rather than Invoke, so the MIDI thread never waits for the UI.
            // Fork (MM1): the engine's queue of UI events, not a closure per message: nothing is allocated here for a message.
            UiEvents.Enqueue(midiInputTarget, data, 0);
        }

        MidiInputEvents midiInputTarget;

        /// <summary>The UI-thread half of a MIDI message: the activity light and the MIDIInput event.</summary>
        sealed class MidiInputEvents : UiEventQueue.ITarget
        {
            readonly ReBuzzCore core;

            public MidiInputEvents(ReBuzzCore core)
            {
                this.core = core;
                core.UiEvents.Reserve(512);              // messages waiting for the UI thread (a burst of CCs); more only grows the queue
            }

            public void Deliver(int data, int kind)
            {
                core.MIDIActivity = true;
                core.MIDIInput?.Invoke(data);
            }
        }

        /// <summary>
        /// Fork (docs/specs/voice-to-midi.md §7): a machine's own MIDI (Neo Voice to MIDI) for the armed tracks whose MIDI From names that machine. It goes
        /// to those tracks and nowhere else: not to All inputs, the MIDI focus, the selected machine, the session's mapped controls or the MIDI activity light.
        /// </summary>
        public void SendMachineMIDI(IMachine source, int data) => SendMachineMIDI(source, data, 0);

        /// <summary>Fork (AT1): as above for a message whose cause lies <paramref name="earlierSamples"/> samples back; a recording track stamps it that much earlier.</summary>
        public void SendMachineMIDI(IMachine source, int data, int earlierSamples)
        {
            if (source == null || SessionCore == null) return;
            try
            {
                SessionCore.OnMidiInput(MidiDevice.Machine(source.Name), data, earlierSamples);
            }
            catch (Exception e)
            {
                DCWriteLine("Machine MIDI: " + e.Message, DCLogLevel.Warning);
            }
        }

        void RouteMidiInput(MidiDevice device, int data)
        {
            // Fork: notes and CCs mapped to the Session View control the session only
            // (docs/specs/session-view.md 0.2). The session handles them here, on the MIDI thread
            // (0.4.1), so launches don't wait for the UI.
            // Fork (midi-mapping.md, MM1): a control being mapped or taught takes the message first; then the session's map; then the mapping's own
            // (the selected track's page, the global maps, a pinned device's keys). Each runs on this thread and allocates nothing.
            var mapping = MidiMapping;
            bool mapped = mapping != null && mapping.IsListening && mapping.OnMidiThread(device, data);
            bool sessionOnly = !mapped && SessionMidi?.OnMidiThread(data) == true;
            if (!mapped && !sessionOnly && mapping != null) mapped = mapping.OnMidiThread(device, data);
            sessionOnly |= mapped;

            // Fork (0.7): armed tracks take the keyboard: their machines play it and it is recorded.
            if (!sessionOnly && SessionCore.OnMidiInput(device, data))
                return;

            if (!sessionOnly && midiFocusMachine != null && !midiFocusMachine.DLL.IsMissing)
            {
                var focusMachine = midiFocusMachine as MachineCore;
                var editor = (midiFocusMachine as MachineCore).EditorMachine;

                int b = MIDI.DecodeStatus(data);
                int channel = 0;

                if ((b & 0xF0) == 0xF0)
                {
                    // both bytes are used for command code in this case
                }
                else
                {
                    channel = (b & 0x0F);
                }

                // Don't double send MIDI to machine
                MachineCore machineHandled = null;

                // Route channel 1 MIDI input to the active machine.
                if (Global.MIDISettings.MasterKeyboardMode)
                {
                    if (channel == 0)
                    {
                        SendMidiInput(focusMachine, editor, data);
                        machineHandled = focusMachine;
                    }

                    foreach (var m in Song.Machines)
                    {
                        var mc = m as MachineCore;
                        if (mc.DLL.Info.Type != MachineType.Master && (mc.MIDIInputChannel == 0 || mc.MIDIInputChannel == channel + 1) && mc != machineHandled)
                        {
                            SendMidiInput(mc, mc.EditorMachine, data);
                        }
                    }
                }
                else
                {
                    // Don't send all MIDI to all machines like old Buzz used to do.
                    if (Global.MIDISettings.MIDIFiltering)
                    {
                        foreach (var m in Song.Machines)
                        {
                            var mc = m as MachineCore;
                            if (mc.DLL.Info.Type != MachineType.Master && (mc.MIDIInputChannel == 0 || mc.MIDIInputChannel == channel + 1) && mc != machineHandled)
                            {
                                SendMidiInput(mc, mc.EditorMachine, data);
                            }
                        }
                    }
                    else if (!Global.MIDISettings.MIDIFiltering)
                    {
                        foreach (var m in Song.Machines)
                        {
                            var mc = m as MachineCore;
                            if (mc.DLL.Info.Type != MachineType.Master && mc != machineHandled)
                                SendMidiInput(mc, mc.EditorMachine, data);
                        }
                    }
                }
            }
        }

        void SendMidiInput(MachineCore machine, MachineCore editor, int data)
        {
            if (editor == null)
            {
                // Send to machine
                MachineManager.SendMidiInput(machine, data);
            }
            else
            {
                // Send to editor. Editor will send midi message to machine.
                MachineManager.SendMidiInput(editor, data);
            }
        }

        public IEnumerable<Tuple<int, string>> GetMidiOuts()
        {
            return MidiInOutEngine.GetMidiOuts();
        }

        public void SendMIDIOutput(int device, int data)
        {
            MidiInOutEngine.SendMidiOut(device, data);
        }

        /// <summary>The clip editor's control (a WPF UserControl in the app), or null.</summary>
        public event Action<object> SetClipEditorControl;
        public event Action<IClip> SetClipEditorClipChanged;
        public event Action<IMachine> SelectedMachineChanged;


        public void SetClipEditorMachine(IMachine m)
        {
            ClipEditorMachine = m;
            object clipEditorControl;
            MachineCore mc;
            if (m != null)
            {
                mc = m as MachineCore;
            }
            else
            {
                mc = Song.Machines.Last() as MachineCore;
            }


            var em = mc.EditorMachine;
            clipEditorControl = MachineManager.GetClipEditorControl(em);

            if (SetClipEditorControl != null)
            {
                SetClipEditorControl.Invoke(clipEditorControl);
            }

            if (SelectedMachineChanged != null)
            {
                SelectedMachineChanged.Invoke(mc);
            }
        }

        /// <summary>
        /// Fork (docs/specs/studio-mvp.md S6): a machine whose clips a song loader is making, and
        /// whose built-in contents go to an editor it makes next (BuiltInClip.ToPXP). Making a
        /// clip doesn't give it an editor of its own meanwhile, which would stay in the song unused
        /// (a machine that is ready while it loads got one: a managed machine, or a placeholder).
        /// </summary>
        internal MachineCore ClipsAwaitingEditor;

        public void SetClipEditorClip(IClip p)
        {
            ClipEditorClip = p;
            if (p != null)
            {
                var mc = p.Machine as MachineCore;

                if (!mc.Ready)
                    return;

                var em = mc.EditorMachine;
                if (em == null && mc != ClipsAwaitingEditor)
                {
                    // Create editor
                    CreateEditor(mc, null, null);
                    em = mc.EditorMachine;
                }
                // Fork (mac-engine.md M2): no clip editor machine in this host: nothing to link.
                if (em == null)
                {
                    SetClipEditorClipChanged?.Invoke(p);
                    return;
                }

                object clipEditorControl = MachineManager.GetClipEditorControl(em);

                // Calling this first time will link editor machine to machine owning clip p.
                // Make "AssingEditorToMachineMethod"?
                MachineManager.SetClipEditorClip(em, p);
                if (SetClipEditorControl != null && clipEditorControl != null)
                {
                    SetClipEditorControl.Invoke(clipEditorControl);
                }
            }
            else
            {
                SetClipEditorControl?.Invoke(null);
            }
            SetClipEditorClipChanged?.Invoke(p);
        }


        public void TakePerformanceDataSnapshot()
        {
            lock (AudioLock)
            {
                PerformanceData = new BuzzPerformanceData();
                foreach (var m in Song.Machines)
                {
                    var machine = m as MachineCore;
                    var pd = new MachinePerformanceData();
                    var pdc = machine.PerformanceDataCurrent;
                    pd.MaxEngineLockTime = pdc.MaxEngineLockTime;
                    pd.PerformanceCount = pdc.PerformanceCount;
                    pd.CycleCount = pdc.CycleCount * 1000;
                    pd.SampleCount = pdc.SampleCount;

                    machine.PerformanceData = pd;
                    pdc.MaxEngineLockTime = 0;
                }

                long now = Stopwatch.GetTimestamp();
                PerformanceCurrent.PerformanceCount += now - performanceCountTime;
                performanceCountTime = now;

                PerformanceData.EnginePerformanceCount = PerformanceCurrent.EnginePerformanceCount;
                PerformanceData.PerformanceCount = PerformanceCurrent.PerformanceCount;
            }
        }


        internal Gear Gear { get; }
        internal void MasterTapSamples(float[] resSamples, int offset, int count)
        {
            // Fork (0.4.1): the meter doesn't use the song time; build it (a class) only for a
            // tap, so a block with nobody tapping allocates nothing.
            meterData.UpdateMax(resSamples, true, null, offset, count);

            if (MasterTap == null) return;
            TapMaster(resSamples, offset, count);
        }

        /// <summary>
        /// Fork (0.4.1): the tap itself, in its own method. Its lambda captures locals, and C#
        /// allocates the closure on entry to the method that declares them, so this used to
        /// allocate on every block even with nobody tapping.
        /// </summary>
        void TapMaster(float[] resSamples, int offset, int count)
        {
            var s = GetSongTime();

            // Claim a free reuse buffer (correct size), else allocate. A buffer
            // is claimable only if its in-flight flag flips 0 -> 1 atomically AND
            // it is already the right length (count can change if the driver
            // buffer size changes; a stale-size buffer is replaced).
            float[] samples = null;
            int claimed = 0;   // 0 = none (allocated), 1 = A, 2 = B
            if (System.Threading.Interlocked.CompareExchange(ref masterTapInFlightA, 1, 0) == 0)
            {
                if (masterTapBufferA == null || masterTapBufferA.Length != count)
                    masterTapBufferA = new float[count];
                samples = masterTapBufferA;
                claimed = 1;
            }
            else if (System.Threading.Interlocked.CompareExchange(ref masterTapInFlightB, 1, 0) == 0)
            {
                if (masterTapBufferB == null || masterTapBufferB.Length != count)
                    masterTapBufferB = new float[count];
                samples = masterTapBufferB;
                claimed = 2;
            }
            else
            {
                // Both buffers still in flight (GUI behind) — fall back to a
                // fresh allocation for this sub-chunk. Never overwrite a buffer
                // the GUI may still be reading.
                samples = new float[count];
            }

            for (int i = 0; i < count; i++)
            {
                samples[i] = resSamples[offset + i];
            }

            dispatcher.BeginInvoke(() =>
            {
                try
                {
                    if (MasterTap != null)
                    {
                        MasterTap.Invoke(samples, true, s);
                    }
                }
                finally
                {
                    // Release the reuse buffer only after the GUI has finished
                    // reading it. Allocated buffers (claimed == 0) just drop.
                    if (claimed == 1)
                        System.Threading.Interlocked.Exchange(ref masterTapInFlightA, 0);
                    else if (claimed == 2)
                        System.Threading.Interlocked.Exchange(ref masterTapInFlightB, 0);
                }
            });
        }

        internal void MasterTapSamplesMultiChannel(float[] samples, int offset, int count)
        {
            if (MasterTapMultiChannel != null)
                TapMasterMultiChannel(samples, offset, count);   // fork (0.4.1): see TapMaster
        }

        void TapMasterMultiChannel(float[] samples, int offset, int count)
        {
            {
                var s = GetSongTime();
                float[] resSamples = new float[count * MasterTapChannelCount / 2];
                AudioEngine.GetAudioProvider()?.AudioSampleProvider?.FillBufferForMultiChannelMasterTap(resSamples, samples, offset, count);
                dispatcher.BeginInvoke(() =>
                {
                    try
                    {
                        MasterTapMultiChannel?.Invoke(resSamples, MasterTapChannelCount, s);
                    }
                    finally
                    {
                    }
                });
            }
        }

        int masterTapChannelCount = 2;
        public int MasterTapChannelCount { get => masterTapChannelCount; set { masterTapChannelCount = Math.Max(2, Math.Min((AudioEngine.GetAudioProvider()?.AudioSampleProvider.MaxStereoChannelCount ?? 1) * 2, value)); PropertyChanged.Raise(this, "MasterTapChannelCount"); } }

        internal MachineCore CloneMachine(MachineCore machineToClone, float x, float y)
        {
            MachineCore machine = null;
            var instInfo = MachineDB.DictLibRef.Values.FirstOrDefault(i => i.InstrumentFullName == machineToClone.InstrumentName);

            var MachineDll = MachineDLLs[instInfo.libName];

            Modified = true;
            return machine;
        }

        /// <summary>Fork: a machine whose tracks are optional (an effect that can have none: Neo Delay's taps) is created with no track.</summary>
        internal static bool OptionalTracks(IMachineInfo info) => info.Type == MachineType.Effect && info.MinTracks == 0 && info.MaxTracks > 0;

        internal MachineCore CreateMachine(int id, float x, float y)
        {
            MachineCore machine = null;
            if (MachineDB.DictLibRef.ContainsKey(id))
            {
                var instInfo = MachineDB.DictLibRef[id];
                var MachineDll = MachineDLLs[instInfo.libName];
                machine = MachineManager.CreateMachine(MachineDll.Name, MachineDll.Path, instInfo.InstrumentFullName,
                    null, MachineDll.Info.MinTracks, x, y, false);

                // CreateEditor(machine, null, null);

                MIDIFocusMachine = machine;
                Modified = true;
            }

            return machine;
        }

        internal MachineCore CreateMachine(string machine, string instrument, string name, byte[] data,
            string clipEditor, byte[] clipeditordata, int trackcount, float x, float y, string editorName = null)
        {
            if (machine == "Master")
                return null;

            string path = null;
            if (MachineDLLs.ContainsKey(machine))
            {
                var MachineDll = MachineDLLs[machine];
                path = MachineDll.Path;

                if (trackcount < 0)
                    trackcount = MachineDll.Info.MinTracks;
            }

            // Fork (Neo Delay's taps): an effect whose tracks are optional extras (managed, MinTracks 0, MaxTracks above 0) starts with none.
            if (trackcount <= 0 && !(MachineDLLs.ContainsKey(machine) && OptionalTracks(MachineDLLs[machine].Info)))
                trackcount = 1;

            MachineCore machineCore = MachineManager.CreateMachine(machine, path, instrument, data, trackcount, x, y, false, name);

            //if (songCore.Importing)
            //{
            //}

            if (machineCore != null && clipEditor != null)
            {
                CreateEditor(machineCore, clipEditor, clipeditordata, editorName);
            }

            MIDIFocusMachine = machineCore;

            Modified = true;
            return machineCore;
        }

        internal void CreateEditor(MachineCore machineToUseEditor, string clipEditor, byte[] clipeditordata, string editorName = null)
        {
            // The Tracker (Modern Pattern Editor) is retired: clips keep all note and automation
            // lanes natively in ClipStore and are edited in the Piano Roll. During song load,
            // keep any legacy editor blob on LoadedEditorData so ClipOpen can migrate it into ClipStore.
            if (string.IsNullOrEmpty(DefaultClipEditor))
            {
                if (SongLoading && clipeditordata != null && clipeditordata.Length > 0)
                    machineToUseEditor.LoadedEditorData = clipeditordata;
                return;
            }

            // Create clip editor but keep it hidden
            MachineCore peMachine = null;
            IMachineDLL editorMachineDll = null;

            if (!(clipEditor != null && MachineDLLs.ContainsKey(clipEditor)) && !MachineDLLs.ContainsKey(DefaultClipEditor))
                return;

            if (clipEditor != null)
            {
                if (MachineDLLs.ContainsKey(clipEditor))
                {
                    editorMachineDll = MachineDLLs[clipEditor];
                }
                else
                {
                    if (!Gear.HasSameDataFormat(clipEditor, DefaultClipEditor))
                    {
                        // Clear clip editor data if not compatible with MPE
                        clipeditordata = null;
                    }
                    editorMachineDll = MachineDLLs[DefaultClipEditor];
                }
            }
            else
            {
                editorMachineDll = MachineDLLs[DefaultClipEditor];
            }
            string name = editorName == null ? GetNewEditorName() : editorName;
            peMachine = MachineManager.CreateMachine(editorMachineDll.Name, editorMachineDll.Path, null, clipeditordata, editorMachineDll.Info.MinTracks, 0, 0, true, name);

            // Connect editor to master
            var master = SongCore.Machines.FirstOrDefault(m => m.DLL.Info.Type == MachineType.Master);
            new ConnectMachinesAction(this, peMachine, master, [0], [0], 0x4000, 0x4000, dispatcher, engineSettings).Do();

            // Link machine to editor. Maybe specific call?
            MachineManager.SetClipEditorClip(peMachine, machineToUseEditor.Clips.FirstOrDefault());
            machineToUseEditor.EditorMachine = peMachine;

            // Fork (clips.md §6, CU3): a machine made while no song is loading has no clips to move: its editor views the store from the start.
            // (A song's machines are attached by ClipOpen after the load.)
            if (ClipColumnCore.PlaysEveryLane && !SongLoading && (clipeditordata == null || clipeditordata.Length == 0) && machineToUseEditor.ClipsList.Count <= 1 && machineToUseEditor.ClipsList.All(p => p.BuiltInData == null))
            {
                peMachine.LoadedEditorData = null;
                if (MachineManager.AttachClipStore(machineToUseEditor))
                    machineToUseEditor.ClipsAttached = true;
            }
        }

        public string GetNewEditorName()
        {
            string name = ((char)1) + "pe";
            int num = 1;
            while (songCore.MachinesList.FirstOrDefault(m => m.Name == (name + num)) != null)
            {
                num++;
            }

            return name + num;
        }

        /// <summary>
        /// The engine's lock: the audio thread holds it for the whole buffer. Fork (AUD2 CR2, ENG-4): a plain monitor
        /// (<c>lock (AudioLock)</c>), not a System.Threading.Lock: the first time a thread waits for a given Lock, .NET makes
        /// that lock's wait event on the waiting thread (56 bytes), and the audio thread must not allocate.
        /// </summary>
        public static AudioMonitor AudioLock = new();

        /// <summary>The type of <see cref="AudioLock"/>: a monitor that can tell whether the calling thread holds it.</summary>
        public sealed class AudioMonitor
        {
            public bool IsHeldByCurrentThread => Monitor.IsEntered(this);
        }

        // #107 prototype: bumped on every connection add/remove (see
        // MachineCore.AddInput/RemoveInput). The cached work order rebuilds when
        // this (or the machine count) changes. Mutated under AudioLock.
        internal long TopologyGeneration;

        // ─── Deadline-referenced audio dropout counter (PP2 Option 2, v3) ────
        // The ONLY true, device-reported dropout signal observable in-process:
        // the audio driver's own reset/xrun notification. ASIO raises
        // AsioOut.DriverResetRequest; WASAPI raises PlaybackStopped with an
        // exception. Both mean the device could not be served in time and forced
        // a reset — an actual dropout. Coarse (one event can bundle several lost
        // buffers, and it triggers a device rebuild) but REAL, unlike the
        // budget-relative metrics or any wall-clock/ring inference from the
        // managed side (which don't sit at the hardware deadline). Incremented
        // by AudioEngine's driver-event handlers. Monotonic since process start;
        // PP2 delta-samples. v1 (ring-empty) and v2 (Read wall-time) were both
        // invalid — they instrumented CommonAudioProvider, which is not even the
        // live path under ASIO (that's AudioWaveProvider).
        internal static long DriverResets;
        internal static void RecordDriverReset() =>
            System.Threading.Interlocked.Increment(ref DriverResets);
        public long DriverResetCount => DriverResets;

        // Deadline-referenced dropout counter. Unlike DriverResets (the device's own
        // catastrophic-reset notification, which is blind to ordinary underruns), this
        // counts audio callbacks whose wall-time exceeded their OWN block period
        // (frames/sampleRate) — the real, per-callback playback deadline. Read by Pedal
        // Profiler2 via reflection as DeadlineMissCount / DeadlineWorstOverrunMicros.
        // Read is single-threaded (one driver-callback thread), so the worst-overrun
        // max needs no CAS loop.
        internal static long DeadlineMisses;
        internal static long DeadlineWorstOverrunUs;
        internal static void RecordDeadlineMiss(long overrunUs)
        {
            System.Threading.Interlocked.Increment(ref DeadlineMisses);
            if (overrunUs > DeadlineWorstOverrunUs)
                System.Threading.Interlocked.Exchange(ref DeadlineWorstOverrunUs, overrunUs);
        }
        public long DeadlineMissCount => DeadlineMisses;
        public long DeadlineWorstOverrunMicros => DeadlineWorstOverrunUs;

        // Fork: frames the audio device has taken since it opened (every callback, silent ones
        // too): the device's own clock. studio_status reports it, so a client can tell a device
        // that stopped asking for audio from an engine that stopped answering (worst overrun).
        internal static long PlayedFrames;

        public void ResetAudioDropoutCounters()
        {
            System.Threading.Interlocked.Exchange(ref DriverResets, 0);
            System.Threading.Interlocked.Exchange(ref DeadlineMisses, 0);
            System.Threading.Interlocked.Exchange(ref DeadlineWorstOverrunUs, 0);
            AudioLibrary.StreamStats.Reset();           // NA1b: blocks a streamed clip played silence
        }

        public MachineCore CreateMaster()
        {
            var machine = MachineManager.GetMaster(this);
            MIDIFocusMachine = machine;
            AddMachine(machine);

            // Create editor for Master
            CreateEditor(machine, DefaultClipEditor, null);

            var masterGlobalParameters = machine.ParameterGroups[1].Parameters;
            masterGlobalParameters[0].SubscribeEvents(0, MasterVolumeChanged, null);
            //masterGlobalParameters[1].SubscribeEvents(0, BPMChanged, null);
            //masterGlobalParameters[2].SubscribeEvents(0, TPBChanged, null);

            Modified = false;
            return machine;
        }

        private void TPBChanged(IParameter parameter, int track)
        {
            TPB = parameter.GetValue(track);
        }

        private void BPMChanged(IParameter parameter, int track)
        {
            BPM = parameter.GetValue(track);
        }

        private void MasterVolumeChanged(IParameter parameter, int track)
        {
            if (settingMasterVolume) return;
            MasterVolume = (parameter.MaxValue - parameter.GetValue(track)) / (double)parameter.MaxValue;
        }

        public MachineCore GetMachineFromHostID(long id)
        {
            return SongCore.MachinesList.FirstOrDefault(m => m.CMachineHost == id);
        }

        internal bool RenameMachine(MachineCore machine, string name)
        {
            lock (AudioLock)
            {
                if (machine.Name != name)
                {
                    string oldName = machine.Name;
                    machine.Name = MachineManager.GetNewMachineName(name);
                    if (!string.IsNullOrEmpty(oldName) && SongCore.MachinesList.Contains(machine))
                    {
                        PinStore?.Rename(oldName, machine.Name);     // fork (ux-overhaul.md): pins and locks follow a renamed machine
                        MidiMapping?.RenameMachine(oldName, machine.Name);     // fork (midi-mapping.md): so do its mappings and its track's pages
                        TrackColours?.Rename(oldName, machine.Name);   // fork (ux-overhaul.md, MX1): and so does its track colour
                        EnvelopeLanes?.Rename(oldName, machine.Name);   // fork (clips.md, FU2b): and its clips their envelope lanes
                        MixerFolds?.Rename(oldName, machine.Name);   // fork (ux-overhaul.md, MX1): and a group its fold
                        NoteWires?.Rename(oldName, machine.Name);      // fork (note-wires.md): and its note wires and inserts
                    }
                    Modified = true;

                    return true;
                }
                return false;
            }
        }

        internal void SetModifyFlag(MachineCore machine)
        {
            Modified = true;
        }

        internal void AddMachine(MachineCore machine)
        {
            lock (AudioLock)
            {
                if (!SongCore.MachinesList.Contains(machine))
                {
                    SongCore.MachinesList.Add(machine);
                }

                if (!machine.Hidden)
                {
                    // Make visible in UI
                    SongCore.InvokeMachineAdded(machine);
                }

                if (machine.Ready)
                    machine.Latency = MachineManager.GetMachineLatency(machine);
            }
        }

        internal void InvokeMachineAdded(MachineCore machine)
        {
            if (!machine.Hidden)
            {
                // Make visible in UI
                SongCore.InvokeMachineAdded(machine);
            }
        }

        internal void RemoveAndDeleteMachine(MachineCore machine)
        {
            if (machine.DLL.Info.Type == MachineType.Master)
                return;

            MidiControllerAssignments.UnbindAllMIDIControllers(machine);

            lock (AudioLock)
            {
                foreach (var seq in SongCore.Sequences.Where(s => s.Machine == machine).ToArray())
                {
                    SongCore.RemoveSequence(seq);
                }
                machine.CloseWindows();

                // Disconnect editor machine
                if (machine.EditorMachine != null)
                {
                    foreach (var mc in machine.EditorMachine.AllOutputs.ToArray())
                    {
                        (mc.Destination as MachineCore).AllInputs.Remove(mc);
                        (mc as MachineConnectionCore).ClearEvents();
                    }
                    machine.EditorMachine.AllOutputs.Clear();
                }

                foreach (var clip in machine.ClipsList.ToArray())
                {
                    machine.DeleteClip(clip);
                    clip.ClearEvents();
                }
            }

            SongCore.RemoveMachine(machine.EditorMachine);
            SongCore.RemoveMachine(machine);

            MachineManager.DeleteMachine(machine.EditorMachine);
            MachineManager.DeleteMachine(machine);
            machine.EditorMachine = null;
        }

        internal void RemoveMachine(MachineCore machine)
        {
            if (machine.DLL.Info.Type == MachineType.Master)
                return;

            RemoveAndDeleteMachine(machine);

            // If this is a clip editor machine, then make sure the current clip editor
            // isn't the machine being removed.
            if (machine.DLL.Info.Flags.HasFlag(MachineInfoFlags.PATTERN_EDITOR))
            {
                SetClipEditorMachine(SongCore.Machines.Last());
            }
        }

        internal void RemoveClipEditorMachine(MachineCore patEdMach, MachineCore newEditorMachine)
        {
            if (patEdMach.DLL.Info.Type == MachineType.Master)
                return;

            RemoveAndDeleteMachine(patEdMach);

            // If this is a clip editor machine, then make sure the current clip editor
            // isn't the machine being removed.
            if (patEdMach.DLL.Info.Flags.HasFlag(MachineInfoFlags.PATTERN_EDITOR))
            {
                if (newEditorMachine == null)
                    SetClipEditorMachine(SongCore.Machines.Last());
                else
                    SetClipEditorMachine(newEditorMachine);
            }
        }

        public void SetModifiedFlag()
        {
            Modified = true;
        }

        internal void RecordControlChange(ParameterCore parameter, int track, int value)
        {
            SessionCore.OnParameterChange(parameter, track, value);      // fork (0.7): session automation
            Arrangement?.Recorder.OnParameterChange(parameter, track, value);      // fork (daw-modes.md AR4): knob moves into armed automation lanes
            var machine = parameter.Group.Machine as MachineCore;
            var peMachine = machine.EditorMachine;
            if (Recording && peMachine != null)
            {
                // No need to do this?
                //parameter.SetValue(track | 1 << 16, value);
                MachineManager.RecordContolChange(peMachine, parameter, track, value);
            }
        }

        internal void PlayCurrentEditorClip()
        {
            ClipEditorClip.IsPlayingSolo = true;
            Playing = true;
        }

        // Clean up song 
        /// <summary>Fork (native-format.md §6): what the .nbl this song came from holds that this build doesn't know, written back on save. Null for a new song or one opened from another format.</summary>
        internal NblCarry NativeCarry { get; set; }

        /// <summary>Fork (docs/specs/neo-audio.md): the song's audio assets (what audio clips play). Cleared with the song; a .nbl's are read into it on load.</summary>
        internal AudioLibrary.AudioAssetStore AudioAssets { get; } = new AudioLibrary.AudioAssetStore();

        /// <summary>Fork: a snapshot is being restored (the song's audio assets stay: a snapshot holds the core sections, which name them).</summary>
        internal bool IsRestoringSnapshot => restoringSnapshot;

        /// <param name="resetTransport">File > New (not Open, not a snapshot restore): master volume, tempo nudge and Loop go back to a new song's.</param>
        internal void NewSong(bool resetTransport = false)
        {
            NativeCarry = null;
            if (!restoringSnapshot) AudioAssets.Clear();       // fork (neo-audio.md)
            bool outer = SongLoading;
            SongLoading = true;                 // fork (0.6.1)
            try
            {
                NewSongCore(resetTransport);
            }
            finally
            {
                SongLoading = outer;
            }
        }

        void NewSongCore(bool resetTransport)
        {
            lock (reportedCrashes) reportedCrashes.Clear();     // fork: a new song's machines are new
            Autosave?.Discard();   // fork (0.4.1)
            if (!restoringSnapshot)
            {
                Snapshots?.DiscardUntitled();
                Snapshots?.Bind(null);      // fork (history-snapshots.md HS2): an untitled song has its own history
            }
            MachineGuard.Enabled = true;        // fork (machine-safety.md §3.2): off only for a song's session
            Playing = false;
            SessionLayout?.Reset();             // fork (0.6.1): no launches from the old song's map while it closes
            MarkerStore?.Clear();               // fork (mcp-server.md A3)
            PinStore?.Clear();                  // fork (ux-overhaul.md, the parameter panel)
            TrackColours?.Clear();              // fork (ux-overhaul.md, MX1)
            EnvelopeLanes?.Clear();             // fork (clips.md, FU2b): envelope lanes of the clips
            MixerFolds?.Clear();               // fork (ux-overhaul.md, MX1): groups folded in the mixer
            NoteWires?.Clear();                 // fork (note-wires.md)
            MidiMapping?.Clear();               // fork (midi-mapping.md, MM1)
            Arrangement?.Clear();               // fork (daw-modes.md S5)
            Clips.Reset();                      // fork (daw-modes.md S2)
            SongMeter.Reset();                  // fork (daw-modes.md S1)
            SongNotes?.Clear();                 // fork (machine-safety.md §3.5)
            InfoText = "";

            // Create status window
            OpenFile.Invoke("Closing song...");

            MidiControllerAssignments.ClearControllerBindings();

            DeleteBackup();
            AudioEngine.ClearAudioBuffer();

            // Remove groups
            SongCore.RemoveAllGroups();

            var master = SongCore.MachinesList.First();

            FileEvent?.Invoke(FileEventType.StatusUpdate, "Remove Connections...", null);
            // Remove connections
            foreach (var machine in SongCore.MachinesList)
            {
                // Remove connections
                foreach (var input in machine.AllInputs.ToArray())
                {
                    new DisconnectMachinesAction(this, input, dispatcher, engineSettings).Do();
                }
            }

            // Remove machines
            foreach (var machine in SongCore.MachinesList.ToArray())
            {
                machine.CloseWindows();
                if (machine != master)
                {
                    if (!machine.Hidden)
                        FileEvent?.Invoke(FileEventType.StatusUpdate, "Remove Machine " + machine.Name, null);

                    // Remove machine
                    RemoveMachine(machine);

                    if (machine == master.EditorMachine)
                    {
                        master.EditorMachine = null;
                    }
                }
                else
                {
                    // Master
                    foreach (var clip in machine.Clips.ToArray())
                        machine.DeleteClip(clip);

                    foreach (var seq in SongCore.Sequences.Where(s => s.Machine == machine).ToArray())
                    {
                        SongCore.RemoveSequence(seq);
                    }
                }
            }


            FileEvent?.Invoke(FileEventType.StatusUpdate, "Clear Wavetable...", null);
            // Clear Wavetable
            for (int i = 0; i < songCore.WavetableCore.WavesList.Count; i++)
            {
                var wave = songCore.WavetableCore.WavesList[i];
                if (wave != null)
                {
                    songCore.WavetableCore.LoadWave(i, null, null, false);
                }
            }

            // Clear clip and sequece
            master.ClipsList.Clear();
            SetClipEditorClip(null);

            FileEvent?.Invoke(FileEventType.Close, "Done.", null);

            // Center Master position
            List<Tuple<IMachine, Tuple<float, float>>> moveList = new List<Tuple<IMachine, Tuple<float, float>>>
            {
                new Tuple<IMachine, Tuple<float, float>>(Song.Machines.First(), new Tuple<float, float>(0, 0))
            };
            SongCore.MoveMachines(moveList);
            songCore.SongName = null;

            SongCore.ActionStack = HistorySettings.NewStack();
            SongCore.PlayPosition = 0;
            SongCore.LoopStart = 0;
            SongCore.LoopEnd = 16;
            SongCore.SongEnd = 16;
            TPB = 4;
            BPM = 126;
            SyncMasterInfo();                   // fork (AUD2 CR2, AGT-18): the static tempo is this song's, whatever the last one or a test left
            // Fork (AUD2 CR2, ENG-11): a new song starts at the master level and the tempo nudge it was made with (the master machine
            // stays, with its volume parameter, so File > New kept the last song's level). A snapshot restore keeps the nudge: it is not
            // in a song's data. These are the transport's, not a song's, so only File > New resets them (AUD2 CR10, option c): File > Open
            // keeps them as they were, and Looping, which is not in a song file, stays too (the agent evaluation saves, opens and reads it).
            if (resetTransport)
            {
                MasterVolume = 1;
                if (!restoringSnapshot)
                    TempoNudge = 1f;
                if (looping) Looping = false;
            }
            SessionCore.Reset();
            SessionLayout?.Reset();
            Modified = false;

            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect();
            GC.WaitForFullGCComplete();
        }


        string infoText;
        private bool masterLoading;
        internal readonly string registryRoot;
        private readonly GeneralSettings generalSettings;
        private readonly EngineSettings engineSettings;
        /// <summary>Fork (docs/specs/mcp-server.md): the engine settings, for the agent server's offline renders.</summary>
        internal EngineSettings EngineSettings => engineSettings;
        private readonly string buzzPath;
        private readonly IMachineDLLScanner machineDllScanner;
        internal readonly IUiDispatcher dispatcher;
        private readonly IRegistryEx registryEx;
        private readonly IFileNameChoice fileNameToLoadChoice;
        private readonly IFileNameChoice fileNameToSaveChoice;
        private readonly IUserMessages userMessages;
        /// <summary>Fork (engine-split.md S1): messages for the engine classes this core owns.</summary>
        internal IUserMessages UserMessages => userMessages;
        private readonly IKeyboard keyboard;
        /// <summary>
        /// Fork (engine-split.md S3): shows machine windows; <see cref="DefaultUiHost"/> unless set.
        /// Null: no windows (the machines remember which ones a song wants open).
        /// </summary>
        internal IMachineUiHost UiHost { get; set; } = DefaultUiHost;

        /// <summary>
        /// Fork (engine-split.md S6): the WPFSoftwareRendering setting, applied by the UI (WPF's
        /// RenderOptions.ProcessRenderMode). Called at start-up when on, and when it changes.
        /// </summary>
        internal static Action<bool> SoftwareRendering { get; set; }

        /// <summary>Fork (S3): the host new cores get; the WPF app sets it before the first core.</summary>
        internal static IMachineUiHost DefaultUiHost { get; set; }

        /// <summary>
        /// Fork (engine-split.md S8): the platform's audio drivers (ASIO and WASAPI on Windows) and
        /// MIDI devices. New cores take the defaults, which the app sets before the first core; with
        /// none there are no ASIO drivers and no MIDI devices.
        /// </summary>
        internal IAudioDriverFactory AudioDriverFactory { get; } = DefaultAudioDriverFactory;
        internal static IAudioDriverFactory DefaultAudioDriverFactory { get; set; }
        internal static Func<ReBuzzCore, IMidiBackend> DefaultMidiBackend { get; set; }

        /// <summary>Fork (engine-split.md S5): the keyboard for the engine classes this core owns.</summary>
        internal IKeyboard Keyboard => keyboard;

        public string InfoText { get => infoText; set
            {
                if (infoText != value)
                {
                    infoText = value; PropertyChanged.Raise(this, "InfoText");
                }
            }
        }

        public AudioEngine AudioEngine { get; internal set; }
        public string DefaultClipEditor { get; internal set; }
        internal IMachine ClipEditorMachine { get; set; }

        /// <summary>Fork (audio hygiene): the audio thread's events on their way to the UI thread (UiEventQueue).</summary>
        internal UiEventQueue UiEvents { get; }

        internal SongTime GetSongTime()
        {
            SongTime songTime = new SongTime();
            songTime.CurrentTick = Song.PlayPosition;
            songTime.CurrentSubTick = subTickInfo.CurrentSubTick;
            songTime.PosInSubTick = subTickInfo.PosInSubTick;
            songTime.SamplesPerSec = SelectedAudioDriverSampleRate;
            songTime.BeatsPerMin = BPM;
            songTime.PosInTick = masterInfo.PosInTick;
            songTime.SamplesPerSubTick = subTickInfo.SamplesPerSubTick;
            songTime.TicksPerBeat = TPB;
            songTime.SubTicksPerTick = subTickInfo.SubTicksPerTick;
            return songTime;
        }

        internal void ClipEditorCommand(BuzzCommand cmd)
        {
            if (ClipEditorClip != null)
            {
                var machine = ClipEditorClip.Machine as MachineCore;

                MachineManager.Command(machine.EditorMachine, (int)cmd);
            }
        }

        public event Action<float[], int, int> AudioReceived;
        internal void AudioInputAvalable(float[] samples, int frames, int channels)
        {
            // Fork (docs/specs/neo-audio.md "Inputs and arm"): the engine's own input, then the event.
            EngineInput.Push(samples, frames, channels);
            AudioReceived?.Invoke(samples, frames, channels);
        }

        // Fork (AUD2 CR2, ENG-4): a plain monitor, as AudioLock is (a machine's AudioOut runs on the audio thread).
        readonly object audioOutLock = new object();
        public void AudioOut(int channel, Sample[] samples, int n)
        {
            lock (audioOutLock)
            {
                var AudioProvider = AudioEngine.GetAudioProvider();
                AudioProvider?.AudioSampleProvider.FillChannel(channel, samples, n);
            }
        }

        internal bool SetEditorMachineForCurrent(IMachineDLL editorMachine)
        {
            bool ret = false;
            if (ClipEditorClip != null && ClipEditorClip.Machine.ClipEditorDLL != editorMachine)
            {
                ret = false;
                var machine = ClipEditorClip.Machine as MachineCore;
                byte[] data = null;
                var currentEditorMachine = machine.EditorMachine;
                // Change it
                if (Gear.HasSameDataFormat(machine.EditorMachine.DLL.Info.Name, editorMachine.Info.Name))
                    data = machine.EditorMachine.Data;

                lock (AudioLock)
                {
                    try
                    {
                        CreateEditor(machine, editorMachine.Name, data);
                        // Do we need to do this?
                        foreach (var p in machine.Clips)
                        {
                            MachineManager.SetClipEditorClip(machine.EditorMachine, p);
                        }

                        // Remove connections
                        foreach (var output in currentEditorMachine.AllOutputs.ToArray())
                        {
                            new DisconnectMachinesAction(this, output, dispatcher, engineSettings).Do();
                        }

                        //Remove and delete old clip editor, and replace it with the new one
                        RemoveClipEditorMachine(currentEditorMachine, machine);
                    }
                    catch (Exception)
                    {
                        machine.EditorMachine = currentEditorMachine;
                        ret = true;
                    }
                }

                if (ClipEditorClip != null)
                    SetClipEditorClip(ClipEditorClip);
            }
            return ret;
        }

        internal void NotifyOpenFile(string filename)
        {
            OpenFile.Invoke(filename);
        }

        internal void NotifyFileEvent(FileEventType type, string eventText, object o)
        {
            FileEvent?.Invoke(type, eventText, o);
        }

        internal MachineGroupCore CreateMachineGroup(string name, float x, float y)
        {
            var group = new MachineGroupCore(songCore);
            group.Position = new Tuple<float, float>(x, y);
            group.Name = name;
            songCore.MachineGroupsList.Add(group);
            songCore.InvokeMachineGroupAdded(group);
            return group;
        }

        internal void RemoveMachineGroup(MachineGroupCore group)
        {
            group.machines.Clear();

            songCore.MachineGroupsList.Remove(group);
            songCore.InvokeMachineGroupRemoved(group);

            songCore.RemoveGroupFromDictionary(group);
        }

        internal int totalLatency = 0;

        // Fork (docs/specs/mastering-tools.md §4.1): machine delay compensation as a plan (LatencyPlan): the
        // machines reaching Master in topological order with their inputs, built here on the UI thread when the
        // graph changes and applied again, allocating nothing, on the audio thread when a machine's latency
        // changes (ApplyLatencyIfDirty, before the block's work): the same samples every run. Each input's
        // delay goes to its connection's LatencyRing, which crossfades to a new delay instead of dropping what
        // is in flight. A bypassed effect keeps its latency (its dry input is delayed by it, MachineCore).
        LatencyPlan latencyPlan;
        MachineCore[] latencyMachines = Array.Empty<MachineCore>();
        MachineConnectionCore[] latencyConnections = Array.Empty<MachineConnectionCore>();
        int[] latencyOwn = Array.Empty<int>(), latencyDelays = Array.Empty<int>();
        // Note machines that hold notes back (GRV1, note-wires.md section 12): their latency counts for the machines the notes feed.
        ReBuzz.Core.NoteWires.NoteLatencyPlan noteLatencyPlan = ReBuzz.Core.NoteWires.NoteLatencyPlan.Empty;
        MachineCore[] noteLatencyMachines = Array.Empty<MachineCore>();
        int[] noteLatencyOwn = Array.Empty<int>(), noteLatencyArrival = Array.Empty<int>(), latencyNoteIndex = Array.Empty<int>();

        /// <summary>A machine's latency changed on the audio thread: the plan is applied before the next block's work.</summary>
        internal volatile bool LatencyDirty;

        /// <summary>The graph changed since the plan was built (MachineCore.AddInput, RemoveInput): a rebuild is queued.</summary>
        internal bool LatencyPlanStale { get; private set; }
        int latencyRebuildQueued;

        /// <summary>The compensation's crossfade when a delay changes: 10 ms.</summary>
        static int LatencyFade => Math.Max(64, (masterInfo?.SamplesPerSec ?? 44100) / 100);

        /// <summary>UI thread: builds the plan from the graph as it is and applies it (growing the rings it needs).</summary>
        internal void UpdateMachineDelayCompensation()
        {
            lock (AudioLock)
            {
                LatencyPlanStale = false;
                if (songCore == null || songCore.MachinesList.Count == 0) return;
                BuildLatencyPlan();
                ApplyLatencyPlan(onUiThread: true);
            }
        }

        /// <summary>
        /// A connection came or went (UI thread, MachineCore.AddInput and RemoveInput): the plan is rebuilt once the change is
        /// done, so paths that change the graph without asking for compensation (inserting a machine into a connection,
        /// opening a song) are compensated too. Renders rebuild it first when it is stale (RenderTools).
        /// </summary>
        internal void LatencyGraphChanged()
        {
            LatencyPlanStale = true;
            if (dispatcher == null || Interlocked.Exchange(ref latencyRebuildQueued, 1) == 1) return;
            dispatcher.BeginInvoke(() =>
            {
                Volatile.Write(ref latencyRebuildQueued, 0);
                if (LatencyPlanStale) UpdateMachineDelayCompensation();
            });
        }

        /// <summary>Audio thread, before the block's work (AudioLock held): a machine's new latency reaches the delays at once.</summary>
        internal void ApplyLatencyIfDirty()
        {
            if (!LatencyDirty) return;
            LatencyDirty = false;
            ApplyLatencyPlan(onUiThread: false);
        }

        void BuildLatencyPlan()
        {
            var ids = new Dictionary<MachineCore, int>();
            var machines = new List<MachineCore>();
            var connections = new List<MachineConnectionCore>();
            int Id(MachineCore m)
            {
                if (!ids.TryGetValue(m, out int id))
                {
                    id = machines.Count;
                    ids[m] = id;
                    machines.Add(m);
                }
                return id;
            }
            Id(songCore.MachinesList[0]);
            var plan = LatencyPlan.Build(0, id =>
            {
                var edges = new List<(int, int)>();
                foreach (var input in machines[id].Inputs)
                {
                    edges.Add((connections.Count, Id(input.Source as MachineCore)));
                    connections.Add(input as MachineConnectionCore);
                }
                return edges;
            });
            latencyPlan = plan;
            latencyMachines = plan.Nodes.Select(n => machines[n]).ToArray();
            latencyConnections = plan.Connections.Select(c => connections[c]).ToArray();
            latencyOwn = new int[plan.Count];
            latencyDelays = new int[latencyConnections.Length];
            BuildNoteLatencyPlan();
        }

        /// <summary>The note wires' latency (a song with none has the plan it always had): each machine on a note wire, and for each machine of the plan its place in it.</summary>
        void BuildNoteLatencyPlan()
        {
            noteLatencyPlan = ReBuzz.Core.NoteWires.NoteLatencyPlan.Empty;
            noteLatencyMachines = Array.Empty<MachineCore>();
            latencyNoteIndex = new int[latencyMachines.Length];
            Array.Fill(latencyNoteIndex, -1);
            var noteState = NoteWires?.State;
            if (noteState == null || noteState.IsEmpty || songCore == null) return;
            var index = new Dictionary<MachineCore, int>();
            var list = new List<MachineCore>();
            var edges = new List<(int, int)>();
            int Of(string name)
            {
                MachineCore m = null;
                foreach (var c in songCore.MachinesList) if (c.Name == name) { m = c; break; }
                if (m == null) return -1;
                if (!index.TryGetValue(m, out int i)) { i = list.Count; index[m] = i; list.Add(m); }
                return i;
            }
            foreach (var e in noteState.AllEdges())
            {
                int f = Of(e.From), t = Of(e.To);
                if (f >= 0 && t >= 0) edges.Add((f, t));
            }
            if (edges.Count == 0) return;
            noteLatencyMachines = list.ToArray();
            noteLatencyPlan = ReBuzz.Core.NoteWires.NoteLatencyPlan.Build(list.Count, edges);
            noteLatencyOwn = new int[list.Count];
            noteLatencyArrival = new int[list.Count];
            for (int i = 0; i < latencyMachines.Length; i++)
                if (index.TryGetValue(latencyMachines[i], out int k)) latencyNoteIndex[i] = k;
        }

        void ApplyLatencyPlan(bool onUiThread)
        {
            var plan = latencyPlan;
            if (plan == null) return;
            bool on = engineSettings.MachineDelayCompensation;
            for (int i = 0; i < latencyMachines.Length; i++)
                latencyOwn[i] = on ? latencyMachines[i].LatencyCompensated : 0;
            if (on && !noteLatencyPlan.IsEmpty)
            {
                // The notes a machine gets arrive that late (a note insert's lookahead): its sound is that late too, so the other paths wait for it.
                for (int k = 0; k < noteLatencyMachines.Length; k++) noteLatencyOwn[k] = noteLatencyMachines[k].LatencyCompensated;
                noteLatencyPlan.Apply(noteLatencyOwn, noteLatencyArrival);
                for (int i = 0; i < latencyMachines.Length; i++)
                    if (latencyNoteIndex[i] >= 0) latencyOwn[i] += noteLatencyArrival[latencyNoteIndex[i]];
            }
            plan.Apply(latencyOwn, latencyDelays);
            int fade = LatencyFade;
            for (int j = 0; j < latencyConnections.Length; j++)
            {
                var ring = latencyConnections[j].Ring;
                if (onUiThread) ring.EnsureCapacity(latencyDelays[j]);
                ring.Request(latencyDelays[j], fade);
            }
            if (onUiThread)
                for (int i = 0; i < latencyMachines.Length; i++)
                    if (on && latencyOwn[i] > 0) latencyMachines[i].EnsureBypassRing(latencyOwn[i]);
            totalLatency = on ? plan.Total : 0;
        }

        /// <summary>The delays the plan gives (tests): each compensated input with its delay now.</summary>
        internal IEnumerable<(MachineConnectionCore Connection, int Delay)> CompensationDelays()
        {
            for (int j = 0; j < latencyConnections.Length; j++)
                yield return (latencyConnections[j], latencyDelays[j]);
        }

        public string GetInfoText()
        {
            return InfoText;
        }

        public void SetInfoText(string text)
        {
            InfoText = text;
        }
    }

    public class MasterInfoExtended : MasterInfo
    {
        public double AverageSamplesPerTick { get; internal set; }
        public int SamplesPerTickReminderCounter { get; internal set; }
    }

    public class SubTickInfoExtended : SubTickInfo
    {
        public double AverageSamplesPerSubTick { get; internal set; }
        public int SubTickReminderCounter { get; internal set; }
    }
}
