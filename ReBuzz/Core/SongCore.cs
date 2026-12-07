using BuzzGUI.Common;
using BuzzGUI.Common.Settings;
using BuzzGUI.Interfaces;
using ReBuzz.Common;
using ReBuzz.Core.Actions.GraphActions;
using ReBuzz.MachineManagement;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;

namespace ReBuzz.Core
{
    public class SongCore : ISong, INotifyPropertyChanged, UiEventQueue.ITarget
    {
        #region ISong_Interface

        int playPosition = 0;
        internal int PlayPositionSetNextTick = -1; // Update this in the next tick
        internal bool AdjustPositionOnTick = false;
        /// <summary>Fork (clips.md §7.1, CU3): what opening the song did to its clips (the loss report), and whether any clip was moved into the store (in memory only).</summary>
        internal ClipOpenReport ClipOpen { get; set; }
        internal bool ClipsMigrated { get; set; }

        public int PlayPosition
        {
            get { return playPosition; }
            set
            {
                if (value < LoopStart)
                    value = LoopStart;

                AdjustPositionOnTick = true;

                if (BuzzCore.Playing && BuzzCore.SoloClip == null)
                {
                    PlayPositionSetNextTick = value;
                }
                else
                {
                    playPosition = value;
                    ReBuzzCore.GlobalState.SongPosition = playPosition;

                    dispatcher.BeginInvoke(() =>
                    {
                        PropertyChanged.Raise(this, "PlayPosition");
                    });
                }
            }
        }

        // Move play position 
        internal void UpdatePlayPosition(int ticks)
        {
            if (ReBuzzCore.masterInfo.PosInTick == 0 && PlayPositionSetNextTick != -1)
            {
                playPosition = PlayPositionSetNextTick;
                PlayPositionSetNextTick = -1;
            }
            else
            {
                playPosition += ticks;
            }

            if (playPosition >= LoopEnd && !Buzz.Looping && Buzz.Recording && BuzzCore.SessionCore.HasActivity)
            {
                // Fork: recording the session into the arrangement (docs/specs/session-view.md 0.3)
                // runs on past the end like Live's arrangement: the song grows a bar at a time.
                ExtendEnd(playPosition, Math.Max(1, BuzzCore.TPB * BuzzCore.SessionCore.BeatsPerBar));
            }
            else if (playPosition >= LoopEnd)
            {
                playPosition = LoopStart;
                // Fork: the song end stops only the arrangement; keep running while session clips play or wait.
                if (!Buzz.Looping && !BuzzCore.SessionCore.HasActivity)
                {
                    BuzzCore.StopAtSongEnd();       // fork (AUD2 CR2, ENG-16): the flags here, the rest through the UI event queue
                }
            }

            UpdateSpecialSequeceEvents();

            ReBuzzCore.GlobalState.SongPosition = playPosition;

            // Fork: the injected dispatcher (as in the PlayPosition setter above) instead of
            // Application.Current, which is null when the engine runs headless (tests).
            // 0.4.1: one cached delegate instead of a new closure every tick (audio thread).
            // Audio hygiene: through the engine's UI event queue, once until delivered (a post
            // made the dispatcher's operation on every tick).
            if (uiEvents != null)
            {
                if (System.Threading.Interlocked.Exchange(ref playPositionEventPending, 1) == 0)
                    uiEvents.Enqueue(this, 0, 0);
            }
            else
            {
                raisePlayPosition ??= () => PropertyChanged.Raise(this, "PlayPosition");
                dispatcher.BeginInvoke(raisePlayPosition);
            }
        }

        Action raisePlayPosition;
        readonly UiEventQueue uiEvents;
        int playPositionEventPending;

        void UiEventQueue.ITarget.Deliver(int arg, int kind)
        {
            System.Threading.Volatile.Write(ref playPositionEventPending, 0);
            PropertyChanged.Raise(this, "PlayPosition");
        }

        /// <summary>Audio thread: moves the loop and song end past the play position.</summary>
        void ExtendEnd(int position, int bar)
        {
            int newEnd = position + bar;
            loopEnd = newEnd;
            ReBuzzCore.GlobalState.LoopEnd = newEnd;
            if (songEnd < newEnd)
            {
                songEnd = newEnd;
                ReBuzzCore.GlobalState.SongEnd = newEnd;
            }
            // Fork (AUD2 CR2, ENG-5): through the UI event queue (a posted closure was 216 bytes on the audio thread).
            if (endNotice != null)
                endNotice.Post();
            else
                dispatcher.BeginInvoke(RaiseEndChanged);
        }

        UiEventQueue.Notice endNotice;

        void RaiseEndChanged()
        {
            PropertyChanged.Raise(this, "LoopEnd");
            PropertyChanged.Raise(this, "SongEnd");
        }

        void UpdateSpecialSequeceEvents()
        {
            foreach (var seq in sequences)
            {
                // Fork: a track the session has taken over ignores its arrangement, Off/Mute/Thru included.
                if (BuzzCore?.SessionCore.IsArrangementOverridden(seq) == true)
                    continue;
                // Fork (0.4.1): look up the sorted snapshot; seq.Events built a new dictionary
                // wrapper per sequence per tick on the audio thread.
                var arranged = seq.Arranged;
                int index = arranged.IndexAtOrBefore(playPosition);
                if (index >= 0 && arranged.Times[index] == playPosition)
                {
                    var se = arranged.Events[index];
                    if (se.Type == SequenceEventType.Mute)
                    {
                        seq.MachineCore.IsSeqMute = true;
                    }
                    else if (se.Type == SequenceEventType.Thru && seq.Machine.DLL.Info.Type == MachineType.Effect)
                    {
                        seq.MachineCore.IsSeqThru = true;
                    }
                    else if (se.Type == SequenceEventType.Off)
                    {
                        BuzzCore.MachineManager.Stop(seq.MachineCore);
                    }
                    else
                    {
                        seq.MachineCore.IsSeqMute = seq.MachineCore.IsSeqThru = false;
                    }
                }
            }
        }

        int loopStart = 0;
        public int LoopStart
        {
            get { return loopStart; }
            set
            {
                lock (ReBuzzCore.AudioLock)
                {
                    loopStart = value;
                    ReBuzzCore.GlobalState.LoopStart = value;
                    if (PlayPosition < loopStart)
                    {
                        PlayPosition = loopStart;
                    }
                }
                PropertyChanged.Raise(this, "LoopStart");   // fork (0.4.1): after releasing AudioLock
            }
        }

        int loopEnd = 16;
        public int LoopEnd
        {
            get { return loopEnd; }
            set
            {
                lock (ReBuzzCore.AudioLock)
                {
                    loopEnd = value;
                    ReBuzzCore.GlobalState.LoopEnd = value;
                    if (PlayPosition >= loopEnd)
                    {
                        PlayPosition = LoopStart;
                    }
                }
                if (SongEnd < loopEnd)
                {
                    SongEnd = loopEnd;
                }
                PropertyChanged.Raise(this, "LoopEnd");   // fork (0.4.1): after releasing AudioLock
            }
        }

        int songEnd = 16;
        public int SongEnd
        {
            get { return songEnd; }
            set
            {
                lock (ReBuzzCore.AudioLock)
                {
                    songEnd = value;
                    ReBuzzCore.GlobalState.SongEnd = value;
                    if (PlayPosition >= songEnd)
                    {
                        PlayPosition = LoopStart;
                    }
                }
                PropertyChanged.Raise(this, "SongEnd");   // fork (0.4.1): after releasing AudioLock
            }
        }

        List<SequenceCore> sequences = new List<SequenceCore>();

        // Fork (audio hygiene): the copy is kept while the list holds the same sequences (it was made
        // on every call; the Modern Pattern Editor reads it on the audio thread on every tick).
        ReadOnlyCollection<ISequence> sequencesView;
        public ReadOnlyCollection<ISequence> Sequences { get => ParameterGroup.ViewOf(ref sequencesView, sequences); }

        internal List<SequenceCore> SequencesList { get => sequences; set => sequences = value; }
        internal WavetableCore WavetableCore { get; set; }
        public IWavetable Wavetable { get => WavetableCore; }

        readonly IDictionary<string, object> associations = new Dictionary<string, object>();
        public IDictionary<string, object> Associations { get => associations; }

        string name;
        public string SongName { get => name; internal set { name = value; PropertyChanged.Raise(this, "Name"); } }

        public event Action<int, ISequence> SequenceAdded;
        public event Action<int, ISequence> SequenceRemoved;
        public event Action<int, ISequence> SequenceChanged;

        public SongCore(IUiDispatcher dispatcher, EngineSettings engineSettings)
        {
            this.dispatcher = dispatcher;
            this.engineSettings = engineSettings;
            HookHistory(actionStack, true);
            if (dispatcher != null)
            {
                uiEvents = UiEventQueue.For(dispatcher);
                uiEvents.Reserve(1);                    // its PlayPosition event
                endNotice = new UiEventQueue.Notice(uiEvents, RaiseEndChanged);     // fork (AUD2 CR2, ENG-5): the end moved on the audio thread
            }
        }

        // Fork (0.4.1): sequence list changes happen under AudioLock, their events after it.

        public void AddSequence(IMachine m, int index)
        {
            SequenceCore sequenceCore = new SequenceCore(m as MachineCore);
            lock (ReBuzzCore.AudioLock)
            {
                sequences.Insert(index, sequenceCore);
            }
            PropertyChanged.Raise(this, "Sequences");
            SequenceAdded?.Invoke(index, sequenceCore);

            Buzz.SetModifiedFlag();
        }

        public void RemoveSequence(ISequence s)
        {
            var sc = s as SequenceCore;
            int index;
            lock (ReBuzzCore.AudioLock)
            {
                index = sequences.IndexOf(sc);
                sequences.Remove(sc);
                sc.IsRemoved = true;                                    // fork (0.6.1): before the session forgets it
                BuzzCore.SessionCore.OnSequenceRemoved(sc);
            }
            PropertyChanged.Raise(this, "Sequences");
            SequenceRemoved?.Invoke(index, sc);
            sc.Release();       // no longer in the list the audio thread reads
            Buzz.SetModifiedFlag();
        }

        public void SwapSequences(ISequence s, ISequence t)
        {
            int indexs, indext;
            lock (ReBuzzCore.AudioLock)
            {
                indexs = sequences.IndexOf((SequenceCore)s);
                indext = sequences.IndexOf((SequenceCore)t);
                sequences.RemoveAt(indexs);
                sequences.Insert(indexs, (SequenceCore)t);
                sequences.RemoveAt(indext);
                sequences.Insert(indext, (SequenceCore)s);
            }
            SequenceChanged?.Invoke(indexs, t);
            SequenceChanged?.Invoke(indext, s);

            Buzz.SetModifiedFlag();
        }

        #endregion

        #region MachineGraph

        ReBuzzCore reBuzzCore;
        public ReBuzzCore BuzzCore
        {
            get => reBuzzCore; set
            {
                reBuzzCore = value;
                WavetableCore = new WavetableCore(BuzzCore);
            }
        }

        public IBuzz Buzz { get => reBuzzCore; }

        List<MachineCore> machinesList = new List<MachineCore>();
        public List<MachineCore> MachinesList { get => machinesList; set => machinesList = value; }
        public ReadOnlyCollection<IMachine> Machines { get => machinesList.Where(m => !m.Hidden && m.Ready).Cast<IMachine>().ToReadOnlyCollection(); }

        public bool CanUndo { get => ActionStack.CanUndo; }

        public bool CanRedo { get => ActionStack.CanRedo; }
        ManagedActionStack actionStack = HistorySettings.NewStack();
        private IDictionary<string, string> importDictionary;

        private readonly IUiDispatcher dispatcher;
        private readonly EngineSettings engineSettings;
        //private bool initImportDone;

        //internal bool Importing { get; set; }

        public ManagedActionStack ActionStack
        {
            get => actionStack;
            set
            {
                HookHistory(actionStack, false);
                actionStack = value;
                HookHistory(actionStack, true);
                HistoryChanged?.Invoke();
            }
        }

        /// <summary>Fork (history-snapshots.md HS1): the song's history changed (a step, undo, redo, a new song's stack).</summary>
        public event Action HistoryChanged;

        /// <summary>Fork (history-snapshots.md HS1): a group was done, undone or redone, whichever view asked.</summary>
        public event Action<HistoryChange> HistoryApplied;

        void HookHistory(ManagedActionStack stack, bool on)
        {
            if (stack == null) return;
            if (on)
            {
                stack.Changed += RaiseHistoryChanged;
                stack.Applied += RaiseHistoryApplied;
            }
            else
            {
                stack.Changed -= RaiseHistoryChanged;
                stack.Applied -= RaiseHistoryApplied;
            }
        }

        void RaiseHistoryChanged() => HistoryChanged?.Invoke();
        void RaiseHistoryApplied(HistoryChange change) => HistoryApplied?.Invoke(change);

        /// <summary>
        /// Fork (0.4.1): clips given a play position in the last block, so the next block
        /// clears just those. Audio thread (WorkManager, under AudioLock).
        /// </summary>
        internal readonly List<ClipCore> PositionedClips = new List<ClipCore>(256);   // fork (audio hygiene): room made here, not by the first play
        public bool SoloMode { get; private set; }

        public event Action<IMachine> MachineAdded;
        public event Action<IMachine> MachineRemoved;
        public event Action<IMachineConnection> ConnectionAdded;
        public event Action<IMachineConnection> ConnectionRemoved;
        public event PropertyChangedEventHandler PropertyChanged;

        public void BeginActionGroup()
        {
            ActionStack.BeginActionGroup();
        }

        /// <summary>
        /// Fork (docs/specs/instrument-input.md): whether audio can be wired into the machine. Effects and Master take it; a generator takes it
        /// only if it declares an input (MachineDecl.Generator with InputCount above 0), so every other generator is as it was.
        /// </summary>
        public static bool TakesAudio(IMachine dst) =>
            dst.DLL.Info.Type != MachineType.Generator || (dst.InputChannelCount > 0 && dst.DLL.Info.Flags.HasFlag(MachineInfoFlags.MULTI_IO));

        public bool CanConnectMachines(IMachine src, IMachine dst)
        {
            if (src.DLL.Info.Type != MachineType.Master &&
                !src.DLL.Info.Flags.HasFlag(MachineInfoFlags.CONTROL_MACHINE) &&
                !dst.DLL.Info.Flags.HasFlag(MachineInfoFlags.CONTROL_MACHINE) &&
                TakesAudio(dst) &&
                dst.Outputs.FirstOrDefault(o => o.Destination == src) == null &&
                src.Outputs.FirstOrDefault(o => o.Destination == dst) == null &&
                !FindDestinationFromSourceConnetions(src, dst) &&
                reBuzzCore?.NoteWires?.CheckAudio(src.Name, dst.Name) == null)      // fork (note-wires.md §4): nor a loop through the note wires
                return true;
            else
                return false;
        }

        private bool FindDestinationFromSourceConnetions(IMachine src, IMachine dst)
        {
            foreach (var mc in src.Inputs)
            {
                if (FindDestinationFromSourceConnetions(mc.Source, dst))
                    return true;
            }

            if (src == dst)
                return true;
            else
                return false;
        }

        public void CloneMachine(IMachine m, float x, float y)
        {
            Do(new CloneMachineAction(reBuzzCore, m, x, y));
        }

        public void ConnectMachines(IMachine src, IMachine dst, IEnumerable<int> srcchn, IEnumerable<int> dstchn, int amp, int pan)
        {
            //if (Importing)
            {
                // Call native machine init before connecting
                //InitImport();
            }
            Do(new ConnectMachinesAction(reBuzzCore, src, dst, srcchn, dstchn, amp, pan, dispatcher, engineSettings));
        }

        internal void ConnectMachines(MachineConnectionCore mcc)
        {
            Do(
                new ConnectMachinesAction(
                    reBuzzCore,
                    mcc.Source,
                    mcc.Destination,
                    mcc.SourceChannels,
                    mcc.DestinationChannels,
                    mcc.Amp,
                    mcc.Pan,
                    dispatcher,
                    engineSettings));
        }

        public void CreateMachine(int id, float x, float y)
        {
            if (id >= 0)
            {
                Do(new CreateMachineAction(reBuzzCore, id, x, y));
            }
        }

        public void CreateMachine(string machine, string instrument, string name, byte[] data, string clipeditor, byte[] clipeditordata, int trackcount, float x, float y)
        {
            Do(new CreateMachineAction(reBuzzCore, machine, instrument, name, data, clipeditor, clipeditordata, trackcount, x, y));
        }

        public void DeleteMachines(IEnumerable<IMachine> m)
        {
            var dm = m.Where(machine => machine.DLL.Info.Type != MachineType.Master);
            if (dm.Count() > 0)
            {
                Do(new DeleteMachinesAction(reBuzzCore, dm, dispatcher, engineSettings));
            }
        }

        public void DisconnectMachines(IMachineConnection mc)
        {
            Do(new DisconnectMachinesAction(reBuzzCore, mc, dispatcher, engineSettings));
        }

        public void Do(IAction a)
        {
            ActionStack.Do(a);
        }

        public void DoubleClick(int x, int y)
        {

        }

        public void EndActionGroup()
        {
            ActionStack.EndActionGroup();
        }

        public void BeginImport(IDictionary<string, string> machinerename)
        {
            //initImportDone = false;
            //Importing = true;
            this.importDictionary = machinerename;
        }

        public void EndImport()
        {
            lock (ReBuzzCore.AudioLock)
            {
                foreach (var remap in importDictionary)
                {
                    var machine = MachinesList.FirstOrDefault(m => m.Name == remap.Value);
                    if (machine != null)
                    {
                        reBuzzCore.MachineManager.ImportFinished(machine, importDictionary);
                        var editor = machine.EditorMachine;
                        if (editor != null)
                        {
                            reBuzzCore.MachineManager.ImportFinished(editor, importDictionary);
                        }
                    }
                }
            }
            //Importing = false;
        }

        public void ImportSong(float x, float y)
        {
            BuzzCore.ImportSong(x, y);
        }

        public void InsertMachine(IMachineConnection m, int id, float x, float y)
        {
            Do(new InsertMachineAction(BuzzCore, m, id, x, y, dispatcher, engineSettings));
        }

        public void InsertMachine(IMachineConnection m, string machineName, string instrument, float x, float y)
        {
            Do(new InsertMachineAction(BuzzCore, m, machineName, instrument, x, y, dispatcher, engineSettings));
        }

        public void MoveMachines(IEnumerable<Tuple<IMachine, Tuple<float, float>>> mm)
        {
            Do(new MoveMachinesAction(reBuzzCore, mm));
        }

        public void QuickNewMachine(char firstch)
        {

        }

        public void Redo()
        {
            if (CanRedo)
                ActionStack.Redo();
        }

        public void ReplaceMachine(IMachine m, int id, float x, float y)
        {
            Do(new ReplaceMachineAction(reBuzzCore, m, id, x, y, dispatcher, engineSettings));
        }

        public void ReplaceMachine(IMachine m, string machine, string instrument, float x, float y)
        {
            Do(new ReplaceMachineAction(reBuzzCore, m, machine, instrument, x, y, dispatcher, engineSettings));
        }

        public void SetConnectionChannel(IMachineConnection mc, bool destination, int channel)
        {
            lock (ReBuzzCore.AudioLock)
            {
                var conn = (mc as MachineConnectionCore);
                if (destination)
                {
                    conn.DestinationChannel = channel;
                }
                else
                {
                    conn.SourceChannel = channel;
                }
            }
        }

        public void SetConnectionChannelMultiSelect(IMachineConnection mc, bool destination, int channel, bool isChecked)
        {
            lock (ReBuzzCore.AudioLock)
            {
                var conn = (mc as MachineConnectionCore);
                if (destination)
                {
                    if (isChecked)
                    {
                        conn.SetDestinationChannel(channel, true);
                    }
                    else
                    {
                        conn.SetDestinationChannel(channel, false);
                    }
                }
                else
                {
                    if (isChecked)
                    {
                        conn.SetSourceChannel(channel, true);
                    }
                    else
                    {
                        conn.SetSourceChannel(channel, false);
                    }
                }
            }
        }

        public void SetConnectionParameter(IMachineConnection mc, int index, int oldvalue, int newvalue)
        {
            lock (ReBuzzCore.AudioLock)
            {
                var conn = (mc as MachineConnectionCore);
                if (index == 0) // amp
                {
                    conn.Amp = newvalue;
                }
                else if (index == 1 && conn.HasPan)
                {
                    conn.Pan = newvalue;
                }
            }
        }

        public event Action<int, int> ShowMachineViewContextMenu;

        public void ShowContextMenu(int x, int y)
        {
            // ToDo: pos
            if (ShowMachineViewContextMenu != null)
            {
                ShowMachineViewContextMenu.Invoke(x, y);
            }
            //reBuzzCore.MachineView.ContextMenu.IsOpen = true;
        }

        public void Undo()
        {
            if (ActionStack.CanUndo)
            {
                ActionStack.Undo();
            }
        }

        internal void InvokeMachineAdded(MachineCore machine)
        {
            MachineAdded?.Invoke(machine);
            Buzz.SetModifiedFlag();
        }

        internal void InvokeConnectionAdded(MachineConnectionCore mc)
        {
            ConnectionAdded?.Invoke(mc);
            (mc.Destination as MachineCore).RaiseTrackCount();

            Buzz.SetModifiedFlag();
        }

        internal void InvokeConnectionRemoved(MachineConnectionCore mc)
        {
            ConnectionRemoved?.Invoke(mc);
            (mc.Destination as MachineCore).RaiseTrackCount();
            Buzz.SetModifiedFlag();
        }

        internal void RemoveMachine(MachineCore machine)
        {
            if (machine == null)
                return;
            lock (ReBuzzCore.AudioLock)
            {
                MachinesList.Remove(machine);

                if (!machine.Hidden)
                {
                    try
                    {
                        MachineRemoved?.Invoke(machine);
                        RemoveMachineFromGroup(machine);
                    }
                    catch (Exception e)
                    {
                        Buzz.DCWriteLine(e.Message);
                    }
                }
            }
        }

        internal void UpdateSoloMode()
        {
            bool solo = false;
            foreach (MachineCore machine in MachinesList)
            {
                if (machine.IsSoloed)
                {
                    solo = true;
                    break;
                }
            }

            this.SoloMode = solo;
        }
        #endregion

        #region MachineGraphGroup

        List<MachineGroupCore> machineGroups = new List<MachineGroupCore>();
        internal List<MachineGroupCore> MachineGroupsList { get => machineGroups; set => machineGroups = value; }
        public ReadOnlyCollection<IMachineGroup> MachineGroups => machineGroups.Cast<IMachineGroup>().ToReadOnlyCollection();

        Dictionary<IMachine, IMachineGroup> machineToGroupList = new Dictionary<IMachine, IMachineGroup>();
        public IDictionary<IMachine, IMachineGroup> MachineToGroupDict => machineToGroupList;

        private Dictionary<IMachine, Tuple<float, float>> groupedMachinePositions = new Dictionary<IMachine, Tuple<float, float>>();
        internal Dictionary<IMachine, Tuple<float, float>> GroupedMachinePositions { get => groupedMachinePositions; set => groupedMachinePositions = value; }

        public void CreateMachineGroup(string name, float x, float y)
        {
            Do(new CreateMachineGroupAction(reBuzzCore, name, x, y));
        }

        public void DeleteMachineGroups(IEnumerable<IMachineGroup> mgl)
        {
            Do(new DeleteMachineGroupsAction(reBuzzCore, mgl)); 
        }

        public void RenameMachineUndoable(MachineCore machine, string name)
        {
            Do(new RenameMachineAction(reBuzzCore, machine, name));
        }

        public void RenameMachineGroupUndoable(MachineGroupCore machine, string name)
        {
            Do(new RenameMachineGroupAction(reBuzzCore, machine, name));
        }

        internal void RemoveGroupFromDictionary(IMachineGroup g)
        {
            foreach (var mg in machineToGroupList.ToArray())
            {
                if (mg.Value == g)
                    machineToGroupList.Remove(mg.Key);

                GroupedMachinePositions.Remove(mg.Key);
            }
        }

        internal string GetNewGroupName(string name)
        {
            while (machineGroups.FirstOrDefault(g => g.Name == name) != null)
            {
                var result = string.Concat(name.ToArray().Reverse().TakeWhile(char.IsNumber).Reverse());
                if (result.Length > 0 &&
                    name.Length > result.Length &&
                    name.Substring(name.Length - result.Length - 3).StartsWith(" | "))
                {
                    int number = int.Parse(result);
                    number++;
                    name = name.Substring(0, name.Length - result.Length) + number;
                }
                else
                {
                    name += " | 2";
                }
            }

            return name;
        }

        public void AddMachineToGroup(IMachine machine, IMachineGroup machineGroup)
        {
            RemoveMachineFromGroup(machine);

            if (machine != null && machineGroup != null)
            {
                var mc = machineGroup as MachineGroupCore;
                mc.machines.Add(machine as MachineCore);
                machineToGroupList[machine] = machineGroup;
            }
        }

        public void RemoveMachineFromGroup(IMachine machine)
        {
            if (machine != null)
            {
                if (machineToGroupList.ContainsKey(machine))
                {
                    var g = machineToGroupList[machine] as MachineGroupCore;
                    machineToGroupList.Remove(machine);
                    g.machines.Remove(machine as MachineCore);
                    GroupedMachinePositions.Remove(machine);
                }
            }
        }

        public void MoveMachineGroups(IEnumerable<Tuple<IMachineGroup, Tuple<float, float>>> mmg)
        {
            Do(new MoveGroupMachinesAction(reBuzzCore, mmg));
        }

        internal void RemoveAllGroups()
        {
            DeleteMachineGroups(MachineGroups);

        }


        // Needed to save group positions
        public void UpdateGroupedMachinesPositions(IEnumerable<Tuple<IMachine, Tuple<float, float>>> mm)
        {
            foreach (var mp in mm)
            {
                var pos = mp.Item2;
                GroupedMachinePositions[mp.Item1] = pos;
            }
        }

        public void InvokeImportGroupedMachinePositions(IMachine machine, float x, float y)
        {
            ImportGroupedMachinePosition?.Invoke(machine, x, y);
        }

        internal void InvokeMachineGroupAdded(IMachineGroup group)
        {
            MachineGroupAdded?.Invoke(group);
        }

        internal void InvokeMachineGroupRemoved(IMachineGroup group)
        {
            MachineGroupRemoved?.Invoke(group);
        }

        public void GroupMachines(IMachineGroup machineGroup, bool group)
        {
            Do(new GroupMachinesAction(BuzzCore, machineGroup, group));
        }

        public event Action<IMachineGroup> MachineGroupAdded;
        public event Action<IMachineGroup> MachineGroupRemoved;
        public event Action<IMachine, float, float> ImportGroupedMachinePosition;
        #endregion
    }
}
