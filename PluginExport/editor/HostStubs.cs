// The host a machine's own class sees in a plug-in's editor (EditorHost.cs), as far as interfaces go: every member of the song interfaces answers
// with nothing. Only what the machines read is overridden there. Written once from BuzzGUI.Interfaces; a new member of an interface goes here too.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Xml.Linq;
using Buzz.MachineInterface;
using BuzzGUI.Interfaces;

namespace NeoExport
{
    internal abstract class BuzzStub : IBuzz
    {
        public event PropertyChangedEventHandler PropertyChanged { add { } remove { } }
        public virtual ISong Song { get => default; }
        public virtual BuzzView ActiveView { get => default; set { } }
        public virtual double MasterVolume { get => default; set { } }
        public virtual Tuple<double, double> VUMeterLevel { get => default; }
        public virtual int BPM { get => default; set { } }
        public virtual int TPB { get => default; set { } }
        public virtual bool Playing { get => default; set { } }
        public virtual bool Recording { get => default; set { } }
        public virtual bool Looping { get => default; set { } }
        public virtual bool AudioDeviceDisabled { get => default; set { } }
        public virtual ReadOnlyCollection<string> MIDIControllers { get => default; }
        public virtual IMenuItem MachineIndex { get => default; }
        public virtual IMachine MIDIFocusMachine { get => default; set { } }
        public virtual bool MIDIFocusLocked { get => default; set { } }
        public virtual bool MIDIActivity { get => default; }
        public virtual bool IsPianoKeyboardVisible { get => default; set { } }
        public virtual bool IsSettingsWindowVisible { get => default; set { } }
        public virtual bool IsCPUMonitorWindowVisible { get => default; set { } }
        public virtual bool IsHardDiskRecorderWindowVisible { get => default; set { } }
        public virtual bool IsFullScreen { get => default; set { } }
        public virtual int BuildNumber { get => default; }
        public virtual BuzzGUI.Interfaces.ReadOnlyDictionary<string, IMachineDLL> MachineDLLs { get => default; }
        public virtual ReadOnlyCollection<IInstrument> Instruments { get => default; }
        public virtual ReadOnlyCollection<string> AudioDrivers { get => default; }
        public virtual string SelectedAudioDriver { get => default; set { } }
        public virtual int SelectedAudioDriverSampleRate { get => default; }
        public virtual bool OverrideAudioDriver { get => default; set { } }
        public virtual IEditContext EditContext { get => default; set { } }
        public virtual BuzzPerformanceData PerformanceData { get => default; }
        public virtual IntPtr MachineViewHWND { get => default; }
        public virtual int HostVersion { get => default; }
        public virtual ReadOnlyCollection<string> Themes { get => default; }
        public virtual string SelectedTheme { get => default; set { } }
        public virtual void ExecuteCommand(BuzzCommand cmd) { }
        public virtual bool CanExecuteCommand(BuzzCommand cmd) => default;
        public virtual void DCWriteLine(string s) { }
        public virtual void DCWriteLine(string s, DCLogLevel level) { }
        public virtual void ActivateClipEditor() { }
        public virtual void ActivateSequenceEditor() { }
        public virtual void SetClipEditorMachine(IMachine m) { }
        public virtual void SetClipEditorClip(IClip p) { }
        public virtual void NewSequenceEditorActivated() { }
        public virtual void SendMIDIInput(int data) { }
        public virtual void ConfigureAudioDriver() { }
        public virtual int RenderAudio(float[] buffer, int nsamples, int samplerate) => default;
        public virtual int RenderAudioMultiChannel(float[] buffer, int nsamples, int samplerate) => default;
        public virtual IMachine GetIMachineFromCMachinePtr(IntPtr pmac) => default;
        public virtual void TakePerformanceDataSnapshot() { }
        public virtual void OpenSongFile(string filename) { }
        public virtual void AddMachineDLL(string path, MachineType type) { }
        public event Action<IOpenSong> OpenSong { add { } remove { } }
        public event Action<ISaveSong> SaveSong { add { } remove { } }
        public event Action<int> MIDIInput { add { } remove { } }
        public event Action ClipEditorActivated { add { } remove { } }
        public event Action<float[], bool, SongTime> MasterTap { add { } remove { } }
        public event Action<float[], int, SongTime> MasterTapMultiChannel { add { } remove { } }
        public virtual int MasterTapChannelCount { get => default; set { } }
        public virtual int OutputChannels { get => default; }
        public virtual int InputChannels { get => default; }
        public virtual void SetModifiedFlag() { }
        public event Action<float[], int, int> AudioReceived { add { } remove { } }
        public virtual void AudioOut(int channel, Sample[] samples, int n) { }
        public virtual IEnumerable<Tuple<int, string>> GetMidiOuts() => default;
        public virtual void SendMIDIOutput(int device, int data) { }
        public virtual System.Drawing.Color GetThemeColour(string name) => default;
        public virtual XElement GetModuleProfile(string modname) => default;
        public virtual XElement GetModuleProfileInts(string modname) => default;
        public virtual XElement GetModuleProfileBinary(string modname) => default;
        public virtual XElement GetModuleProfileStrings(string modname) => default;
        public virtual string GetInfoText() => default;
        public virtual void SetInfoText(string text) { }
        public virtual void SetGroovePattern(float[] grooveData) { }
    }

    internal abstract class SongStub : ISong
    {
        public virtual void Do(IAction a) { }
        public virtual bool CanUndo { get => default; }
        public virtual bool CanRedo { get => default; }
        public virtual void Undo() { }
        public virtual void Redo() { }
        public virtual void BeginActionGroup() { }
        public virtual void EndActionGroup() { }
        public event PropertyChangedEventHandler PropertyChanged { add { } remove { } }
        public virtual IBuzz Buzz { get => default; }
        public virtual ReadOnlyCollection<IMachine> Machines { get => default; }
        public virtual void CreateMachine(int id, float x, float y) { }
        public virtual void CreateMachine(string machine, string instrument, string name, byte[] data, string clipeditor, byte[] clipeditordata, int trackcount, float x, float y) { }
        public virtual void ReplaceMachine(IMachine m, int id, float x, float y) { }
        public virtual void ReplaceMachine(IMachine m, string machine, string instrument, float x, float y) { }
        public virtual void InsertMachine(IMachineConnection m, int id, float x, float y) { }
        public virtual void InsertMachine(IMachineConnection m, string machine, string instrument, float x, float y) { }
        public virtual void CloneMachine(IMachine m, float x, float y) { }
        public virtual void MoveMachines(IEnumerable<Tuple<IMachine, Tuple<float, float>>> mm) { }
        public virtual void ConnectMachines(IMachine src, IMachine dst, IEnumerable<int> srcchn, IEnumerable<int> dstchn, int amp, int pan) { }
        public virtual void DisconnectMachines(IMachineConnection mc) { }
        public virtual void DeleteMachines(IEnumerable<IMachine> m) { }
        public virtual void SetConnectionParameter(IMachineConnection mc, int index, int oldvalue, int newvalue) { }
        public virtual void SetConnectionChannel(IMachineConnection mc, bool destination, int channel) { }
        public virtual void SetConnectionChannelMultiSelect(IMachineConnection mc, bool destination, int channel, bool isChecked) { }
        public virtual bool CanConnectMachines(IMachine src, IMachine dst) => default;
        public virtual void ShowContextMenu(int x, int y) { }
        public virtual void DoubleClick(int x, int y) { }
        public virtual void QuickNewMachine(char firstch) { }
        public virtual void ImportSong(float x, float y) { }
        public virtual void BeginImport(IDictionary<string, string> machinerename) { }
        public virtual void EndImport() { }
        public event Action<IMachine> MachineAdded { add { } remove { } }
        public event Action<IMachine> MachineRemoved { add { } remove { } }
        public event Action<IMachineConnection> ConnectionAdded { add { } remove { } }
        public event Action<IMachineConnection> ConnectionRemoved { add { } remove { } }
        public virtual ReadOnlyCollection<IMachineGroup> MachineGroups { get => default; }
        public virtual IDictionary<IMachine, IMachineGroup> MachineToGroupDict { get => default; }
        public virtual void CreateMachineGroup(string name, float x, float y) { }
        public virtual void DeleteMachineGroups(IEnumerable<IMachineGroup> mg) { }
        public virtual void AddMachineToGroup(IMachine machine, IMachineGroup machineGroup) { }
        public virtual void GroupMachines(IMachineGroup machineGroup, bool group) { }
        public virtual void RemoveMachineFromGroup(IMachine machine) { }
        public virtual void MoveMachineGroups(IEnumerable<Tuple<IMachineGroup, Tuple<float, float>>> mmg) { }
        public virtual void UpdateGroupedMachinesPositions(IEnumerable<Tuple<IMachine, Tuple<float, float>>> mm) { }
        public virtual void InvokeImportGroupedMachinePositions(IMachine machine, float x, float y) { }
        public event Action<IMachineGroup> MachineGroupAdded { add { } remove { } }
        public event Action<IMachineGroup> MachineGroupRemoved { add { } remove { } }
        public event Action<IMachine, float, float> ImportGroupedMachinePosition { add { } remove { } }
        public virtual string SongName { get => default; }
        public virtual int PlayPosition { get => default; set { } }
        public virtual int LoopStart { get => default; set { } }
        public virtual int LoopEnd { get => default; set { } }
        public virtual int SongEnd { get => default; set { } }
        public virtual ReadOnlyCollection<ISequence> Sequences { get => default; }
        public virtual IWavetable Wavetable { get => default; }
        public virtual IDictionary<string, object> Associations { get => default; }
        public event Action<int, ISequence> SequenceAdded { add { } remove { } }
        public event Action<int, ISequence> SequenceRemoved { add { } remove { } }
        public event Action<int, ISequence> SequenceChanged { add { } remove { } }
        public virtual void AddSequence(IMachine m, int index) { }
        public virtual void RemoveSequence(ISequence s) { }
        public virtual void SwapSequences(ISequence s, ISequence t) { }
    }

    internal abstract class WavetableStub : IWavetable
    {
        public event PropertyChangedEventHandler PropertyChanged { add { } remove { } }
        public virtual ISong Song { get => default; }
        public virtual ReadOnlyCollection<IWave> Waves { get => default; }
        public virtual float Volume { get => default; set { } }
        public virtual void AllocateWave(int index, string path, string name, int size, WaveFormat format, bool stereo, int root, bool add, bool wavechangedevent) { }
        public virtual void LoadWave(int index, string path, string name, bool add) { }
        public virtual void PlayWave(string path) { }
        public event Action<int> WaveChanged { add { } remove { } }
    }

    internal abstract class WaveStub : IWave
    {
        public event PropertyChangedEventHandler PropertyChanged { add { } remove { } }
        public virtual int Index { get => default; }
        public virtual string Name { get => default; }
        public virtual WaveFlags Flags { get => default; set { } }
        public virtual float Volume { get => default; set { } }
        public virtual ReadOnlyCollection<IWaveLayer> Layers { get => default; }
        public virtual IEnvelope GetEnvelope(int index, IMachine m) => default;
        public virtual void Play(IMachine m, int start = 0, int end = -1, LoopType looptype = LoopType.None, int layer = -1) { }
        public virtual void Stop(IMachine m) { }
    }

    internal abstract class WaveLayerStub : IWaveLayer
    {
        public event PropertyChangedEventHandler PropertyChanged { add { } remove { } }
        public virtual WaveFormat Format { get => default; }
        public virtual int SampleCount { get => default; }
        public virtual int RootNote { get => default; set { } }
        public virtual int SampleRate { get => default; set { } }
        public virtual int LoopStart { get => default; set { } }
        public virtual int LoopEnd { get => default; set { } }
        public virtual int ChannelCount { get => default; }
        public virtual void GetDataAsFloat(float[] output, int outoffset, int outstride, int channel, int offset, int count) { }
        public virtual void SetDataAsFloat(float[] input, int inoffset, int instride, int channel, int offset, int count) { }
        public virtual void InvalidateData() { }
        public virtual string Path { get => default; }
        public virtual IntPtr RawSamples { get => default; }
    }
}
