using BuzzGUI.Common;
using BuzzGUI.Common.InterfaceExtensions;
using BuzzGUI.Interfaces;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using WDE.ModernPatternEditor.Actions;
using WDE.ModernPatternEditor.MPEStructures;
using static WDE.ModernPatternEditor.ClipEditorUtils;

namespace WDE.ModernPatternEditor
{
    internal class PlayRecordManager
    {
        public ClipEditor Editor { get; }

        const int MaxAudioPlayingSlots = 1024;
        const int ActiveNoteFlag = 0x01000000;

        Dictionary<ISequence, PlayInfo> playInfoDictionary = new Dictionary<ISequence, PlayInfo>();
        List<CollectedEventState> midiEventsToTriggerLater = new List<CollectedEventState>();

        // LIFE-01: Audio-thread playback notes (UpdatePlayingNoteClip) are partitioned into a preallocated,
        // lock-free slot table (0 heap allocations, 0 locks shared with MIDI/UI threads), while live MIDI
        // recording / thru notes use their own synchronized pool (midiNotesLock).
        readonly AudioNoteSlot[] audioSlots = new AudioNoteSlot[MaxAudioPlayingSlots];
        int audioSlotReserved;
        int audioSlotCount;

        readonly object midiNotesLock = new object();
        readonly List<PlayingTrackInfo> midiPlayingNotes = new List<PlayingTrackInfo>();
        readonly Stack<PlayingTrackInfo> freeMidiTrackInfos = new Stack<PlayingTrackInfo>();
        readonly List<PlayingTrackInfo> midiStopScratch = new List<PlayingTrackInfo>();

        // Fork (neo-buzz audio hygiene, docs/specs/daw-modes.md §8.1): what Play needs, made once and
        // reused (it runs on the audio thread, under the editor's syncLock, on every tick and subtick).
        // It made a list, a sequence collection, a dictionary and a closure per column per call.
        readonly List<CollectedEventState> collectEvents = new List<CollectedEventState>();
        readonly List<IMachine> controlChangeMachines = new List<IMachine>();
        readonly List<ClipEvent> midiColumnEvents = new List<ClipEvent>();

        struct AudioNoteSlot
        {
            public int State;        // 0 = free, 2 = ready (Parameter and Track immutable)
            public IParameter Parameter;
            public int Track;
            public int ActiveNote;   // 0 = none, else ActiveNoteFlag | ((channel & 0xFF) << 16) | (buzzNote & 0xFFFF)
        }

        struct PlayInfo
        {
            public int PreviousPosition;
            public IClip PreviousClip { get; internal set; }
        }

        internal struct MidiColumnData
        {
            internal MPEClipColumn column;
            internal int value;
        }

        internal struct MidiEventData
        {
            internal MidiColumnData midiNote;
            internal MidiColumnData midiVelocity;
            internal MidiColumnData midiDelay;
            internal MidiColumnData midiCut;
            internal MidiColumnData midiPitchWheel;
            internal MidiColumnData midiCC;
            internal MidiColumnData midiChannel;
            internal bool noteOff;
            internal int midiNoteTimeQ;
        }

        PlayingTrackInfo RentMidiTrackInfo() => freeMidiTrackInfos.Count > 0 ? freeMidiTrackInfos.Pop() : new PlayingTrackInfo();

        void ReturnMidiTrackInfo(PlayingTrackInfo info)
        {
            info.clip = null;
            info.parameter = null;
            freeMidiTrackInfos.Push(info);
        }

        void StopAudioNotes(bool sendOff)
        {
            int count = Volatile.Read(ref audioSlotCount);
            for (int i = 0; i < count; i++)
            {
                if (Volatile.Read(ref audioSlots[i].State) != 2) continue;
                int prev = Interlocked.Exchange(ref audioSlots[i].ActiveNote, 0);
                if (prev != 0 && sendOff)
                    SendPackedMidiNoteOff(audioSlots[i].Parameter, prev);
            }
        }

        static void SendPackedMidiNoteOff(IParameter parameter, int packed)
        {
            int channel = (packed >> 16) & 0xFF;
            int note = packed & 0xFFFF;
            int midi = TryToMidiNote(note);
            if (midi != -1)
                parameter?.Group?.Machine?.SendMIDINote(channel, midi, 0);
        }

        static int TryToMidiNote(int buzzNote)
        {
            try { return BuzzNote.ToMIDINote(buzzNote); }
            catch { return -1; }
        }

        public void Release()
        {
            StopAudioNotes(sendOff: false);
            lock (midiNotesLock)
            {
                for (int i = 0; i < midiPlayingNotes.Count; i++)
                    ReturnMidiTrackInfo(midiPlayingNotes[i]);
                midiPlayingNotes.Clear();
            }
            midiEventsToTriggerLater.Clear();
            playInfoDictionary.Clear();
        }

        class PlayingTrackInfo
        {
            internal int track;
            internal int note;
            internal IClip clip;
            internal IParameter parameter;
            internal int channel;
        }
        public PlayRecordManager(ClipEditor editor)
        {
            Editor = editor;
        }

        internal enum CollectedEventType
        {
            Buzz,
            MidiNote,
            MidiCC
        }

        // Fork (audio hygiene): a struct, so collecting events allocates nothing (it was a class).
        internal struct CollectedEventState
        {
            internal IParameter parameter;
            internal int time;
            internal int ParamTrack;
            internal int value;
            internal int midiNote;
            internal int midiVolume;
            internal IMachine machine;
            internal CollectedEventType eventType;
            internal int midiChannel;
        }

        // Fork (docs/specs/clips.md §5.6, CU3): one store, one engine. In the Studio build the engine plays every lane of a clip (parameter lanes before
        // the tick, the Notes lane through SendMidiInput) and the editor plays nothing: Play and what it fires are Classic's (WPF) build only.
        internal void RefreshPlayPosData()
        {
            lock (Editor.syncLock)
            {
                if (Editor.Song != null)
                {
                    foreach (var seq in Editor.Song.Sequences)
                    {
                        playInfoDictionary[seq] = new PlayInfo();
                    }
                }
            }
        }


        internal void Stop()
        {
            lock (Editor.syncLock)
            {
                foreach (var e in midiEventsToTriggerLater)
                {
                    var machine = e.machine;
                    machine.SendMIDINote(machine.MIDIInputChannel, e.midiNote, 0);
                }
                midiEventsToTriggerLater.Clear();

                StopAudioNotes(sendOff: true);

                midiStopScratch.Clear();
                lock (midiNotesLock)
                {
                    for (int i = 0; i < midiPlayingNotes.Count; i++)
                        midiStopScratch.Add(midiPlayingNotes[i]);
                    midiPlayingNotes.Clear();
                }
                for (int i = 0; i < midiStopScratch.Count; i++)
                {
                    var note = midiStopScratch[i];
                    int midi = TryToMidiNote(note.note);
                    if (midi != -1)
                        note.parameter?.Group?.Machine?.SendMIDINote(note.channel, midi, 0);
                }
                lock (midiNotesLock)
                {
                    for (int i = 0; i < midiStopScratch.Count; i++)
                        ReturnMidiTrackInfo(midiStopScratch[i]);
                }
                midiStopScratch.Clear();
            }
        }

        internal void StopNonEditorMidiNotes()
        {
            lock (Editor.syncLock)
            {
                midiStopScratch.Clear();
                lock (midiNotesLock)
                {
                    for (int i = 0; i < midiPlayingNotes.Count; i++)
                    {
                        var note = midiPlayingNotes[i];
                        if (note.track == -1)
                            midiStopScratch.Add(note);
                        else
                            ReturnMidiTrackInfo(note);
                    }
                    midiPlayingNotes.Clear();
                }
                for (int i = 0; i < midiStopScratch.Count; i++)
                {
                    var note = midiStopScratch[i];
                    int midi = TryToMidiNote(note.note);
                    if (midi != -1)
                        note.parameter?.Group?.Machine?.SendMIDINote(note.channel, midi, 0);
                }
                lock (midiNotesLock)
                {
                    for (int i = 0; i < midiStopScratch.Count; i++)
                        ReturnMidiTrackInfo(midiStopScratch[i]);
                }
                midiStopScratch.Clear();
            }
        }


        internal int GetPositionInClip(out IClip? pat, ISequence seq, IMachine target)
        {
            pat = null;

            if (seq.Machine == target && seq.PlayingClip != null && !seq.IsDisabled)
            {
                pat = seq.PlayingClip;
                if (pat != null && pat.PlayPosition >= 0)
                {
                    return pat.PlayPosition;
                }
                else return -1;
            }
            return -1;
        }

        internal ReadOnlyCollection<ISequence> GetPlayingSequences(IMachine target)
        {
            List<ISequence> sequences = new List<ISequence>();
            foreach (ISequence seq in Global.Buzz.Song.Sequences)
            {
                if (seq.Machine == target)
                {
                    IClip pat = seq.PlayingClip;
                    if (pat != null)
                    {
                        sequences.Add(seq);
                    }
                }
            }
            return sequences.AsReadOnly();
        }

        internal IClip? GetPlayingClip(IMachine target)
        {
            IClip? clip = null;
            foreach (ISequence seq in Global.Buzz.Song.Sequences)
            {
                if (seq.Machine == target)
                {
                    clip = seq.PlayingClip;
                    if (clip != null)
                    {
                        break;
                    }
                }
            }
            return clip;
        }

        internal void Init()
        {
            if (Editor.TargetMachine == null)
                return;

            lock (Editor.syncLock)
            {
                StopAudioNotes(sendOff: false);
                lock (midiNotesLock)
                {
                    for (int i = 0; i < midiPlayingNotes.Count; i++)
                        ReturnMidiTrackInfo(midiPlayingNotes[i]);
                    midiPlayingNotes.Clear();
                }
                if (Editor.Song != null)
                {
                    for (int i = 0; i < playInfoDictionary.Keys.Count; i++)
                    {
                        var info = playInfoDictionary.ElementAt(i).Value;
                        info.PreviousPosition = Editor.Song.PlayPosition;
                    }
                }
            }
        }

        internal void RecordControlChange(IParameter param, int track, int value)
        {
            IMachine mac = param.Group.Machine;
            IClip pat = mac.Clips.FirstOrDefault(x => x.PlayPosition >= 0);
            if (pat != null)
            {
                int playPostion = pat.PlayPosition;
                if (playPostion >= 0)
                {
                    RecordControlChangeToClip(pat, playPostion, param, track, value);
                }
            }
        }

        private void RecordControlChangeToClip(IClip pat, int playPosition, IParameter parameter, int track, int value)
        {
            var selected = Editor.SelectedMachine;
            var vmClip = selected?.Clips.FirstOrDefault(x => x.Clip == pat);
            if (vmClip == null) return;

            foreach (var columnSet in vmClip.ColumnSets)
            {
                foreach (var column in columnSet.Columns)
                {
                    var parameterColumn = (ParameterColumn)column;
                    if (parameterColumn.ClipColumn.Parameter == parameter && parameterColumn.ClipColumn.Track == track)
                    {
                        var targetCol = parameterColumn;
                        int pos = playPosition;
                        int val = value;
                        Editor.Dispatcher.BeginInvoke(() =>
                        {
                            if (Editor.EditContext == null) return;
                            var digit = targetCol.GetDigitAtTime(pos);
                            foreach (var a in targetCol.EditValue(digit, val))
                                Editor.EditContext.ActionStack.Do(a);
                        });
                    }
                }
            }
        }

        internal void RecordPlayingMidiNote(int channel, int value, int velocity)
        {
            var selected = Editor.SelectedMachine?.Machine;
            if (selected == null) return;
            foreach (var clip in selected.Clips)
            {
                int playPosition = clip.PlayPosition;
                if (playPosition >= 0)
                {
                    RecordPlayingMidiNoteClip(clip, playPosition, value, velocity, channel);
                }
            }
        }

        internal void RecordPlayingMidiNoteClip(IClip clip, int playPosition, int value, int velocity, int channel)
        {
            if (clip?.Machine == null) return;
            int availableTrack = -1;
            int buzzNote = -1;
            try
            {
                buzzNote = BuzzNote.FromMIDINote(value);
            }
            catch (Exception)
            {
            }

            if (buzzNote == -1)
                return;

            IMachine selectedColumnMachine = clip.Machine;
            MidiEventData machineClipColumnData;

            // 1. Note off event. Is there a note already playing?
            if (velocity == 0)
            {
                int offTrack = -1;
                lock (midiNotesLock)
                {
                    for (int i = 0; i < midiPlayingNotes.Count; i++)
                    {
                        var x = midiPlayingNotes[i];
                        if (x.note == buzzNote)
                        {
                            offTrack = x.track;
                            midiPlayingNotes.RemoveAt(i);
                            ReturnMidiTrackInfo(x);
                            break;
                        }
                    }
                }

                if (offTrack >= 0)
                {
                    machineClipColumnData = GetMidiDataParameterIndexes(clip, selectedColumnMachine, offTrack);
                    RecordMidiNoteOff(clip, playPosition, machineClipColumnData, channel);
                }
                return;
            }

            // 2. Find available track and register the playing MIDI note atomically under midiNotesLock
            int trackCount = Math.Max(1, selectedColumnMachine.TrackCount);
            lock (midiNotesLock)
            {
                for (int i = 0; i < trackCount; i++)
                {
                    bool trackAvailable = true;
                    for (int j = 0; j < midiPlayingNotes.Count; j++)
                    {
                        var playingNote = midiPlayingNotes[j];
                        if (playingNote.track == i)
                        {
                            if (playingNote.note != buzzNote)
                                trackAvailable = false;
                            break;
                        }
                    }

                    if (trackAvailable)
                    {
                        availableTrack = i;
                        break;
                    }
                }

                // Not found, steal the oldest track
                if (availableTrack == -1)
                {
                    if (midiPlayingNotes.Count == 0)
                    {
                        availableTrack = 0;
                    }
                    else
                    {
                        var oldest = midiPlayingNotes[0];
                        availableTrack = oldest.track;
                        midiPlayingNotes.RemoveAt(0);
                        ReturnMidiTrackInfo(oldest);
                    }
                }
            }

            machineClipColumnData = GetMidiDataParameterIndexes(clip, selectedColumnMachine, availableTrack);

            if (machineClipColumnData.midiNote.column != null)
            {
                IParameter noteParameter = machineClipColumnData.midiNote.column.Parameter;
                lock (midiNotesLock)
                {
                    PlayingTrackInfo ptinew = RentMidiTrackInfo();
                    ptinew.clip = clip;
                    ptinew.note = buzzNote;
                    ptinew.track = availableTrack;
                    ptinew.channel = channel;
                    ptinew.parameter = noteParameter;
                    midiPlayingNotes.Add(ptinew);
                }

                IClip targetClip = clip;
                int pos = playPosition;
                int noteVal = buzzNote;
                int velVal = velocity;
                int chanVal = channel;
                var noteCol = machineClipColumnData.midiNote.column;
                var velCol = machineClipColumnData.midiVelocity.column;
                var delayCol = machineClipColumnData.midiDelay.column;
                var chanCol = machineClipColumnData.midiChannel.column;

                Editor.Dispatcher.BeginInvoke(() =>
                {
                    if (Editor.EditContext == null) return;
                    using (new ActionGroup(Editor.EditContext.ActionStack))
                    {
                        if (noteCol != null)
                        {
                            int timeq = noteCol.GetTimeQuantized(pos);
                            Editor.DoAction(new MPESetOrClearEventsAction(targetClip, noteCol, new ClipEvent[] { new ClipEvent() { Time = timeq, Value = noteVal } }, true));
                        }
                        if (velCol != null)
                        {
                            int timeq = velCol.GetTimeQuantized(pos);
                            int vol = (int)(velVal * ((velCol.Parameter.MaxValue - velCol.Parameter.MinValue) / 127.0));
                            Editor.DoAction(new MPESetOrClearEventsAction(targetClip, velCol, new ClipEvent[] { new ClipEvent() { Time = timeq, Value = vol } }, true));
                        }
                        if (delayCol != null)
                        {
                            int timeq = delayCol.GetTimeQuantized(pos);
                            int delay = (int)((delayCol.Parameter.MaxValue - delayCol.Parameter.MinValue) * delayCol.GetRelativeTimeInRow(pos));
                            Editor.DoAction(new MPESetOrClearEventsAction(targetClip, delayCol, new ClipEvent[] { new ClipEvent() { Time = timeq, Value = delay } }, true));
                        }
                        if (chanCol != null)
                        {
                            int timeq = chanCol.GetTimeQuantized(pos);
                            Editor.DoAction(new MPESetOrClearEventsAction(targetClip, chanCol, new ClipEvent[] { new ClipEvent() { Time = timeq, Value = chanVal + 1 } }, true));
                        }
                    }
                });
            }
        }

        internal void RecordMidiNoteOff(IClip clip, int playPosition, MidiEventData machineClipColumnData, int channel)
        {
            var columnNote = machineClipColumnData.midiNote.column;
            if (columnNote == null) return;

            int noteTrack = columnNote.ParamTrack;
            IParameter noteParam = columnNote.Parameter;
            lock (midiNotesLock)
            {
                for (int i = midiPlayingNotes.Count - 1; i >= 0; i--)
                {
                    var x = midiPlayingNotes[i];
                    if (x.track == noteTrack && x.parameter == noteParam)
                    {
                        midiPlayingNotes.RemoveAt(i);
                        ReturnMidiTrackInfo(x);
                    }
                }
            }

            IClip targetClip = clip;
            int pos = playPosition;
            int chanVal = channel;
            var columnDelay = machineClipColumnData.midiDelay.column;
            var columnCut = machineClipColumnData.midiCut.column;
            var columnChannel = machineClipColumnData.midiChannel.column;

            Editor.Dispatcher.BeginInvoke(() =>
            {
                if (Editor.EditContext == null) return;

                int noteTimeQ = columnNote.GetTimeQuantized(pos);
                var noteEvents = columnNote.GetEvents(noteTimeQ, noteTimeQ + 1);

                // If there is a note and playPosition > timeq + delay, then edit cut
                int delay = 0;
                int delayTimeQ = 0;
                if (columnDelay != null)
                {
                    delayTimeQ = columnDelay.GetTimeQuantized(pos);
                    var delayEvents = columnDelay.GetEvents(delayTimeQ, delayTimeQ + 1);
                    int rowLenght = columnDelay.RowLenghtAt(delayTimeQ);
                    if (delayEvents.Any())
                    {
                        var delayEvent = delayEvents.First();
                        delay = (int)((delayEvent.Value - columnDelay.Parameter.MinValue) /
                            (columnDelay.Parameter.MaxValue - (double)columnDelay.Parameter.MinValue)) * rowLenght;
                    }
                }

                if (noteEvents.Any())
                {
                    if (columnCut != null && pos > noteTimeQ + delay)
                    {
                        int cutTimeQ = columnCut.GetTimeQuantized(pos);
                        var cutEvents = columnCut.GetEvents(cutTimeQ, cutTimeQ + 1);
                        if (!cutEvents.Any())
                        {
                            int cutTime = columnCut.GetRelativeTimeInRowToParamValue(pos);
                            Editor.DoAction(new MPESetOrClearEventsAction(targetClip, columnCut, new ClipEvent[] { new ClipEvent() { Time = cutTimeQ, Value = cutTime } }, true));
                        }
                    }
                }
                else
                {
                    using (new ActionGroup(Editor.EditContext.ActionStack))
                    {
                        Editor.DoAction(new MPESetOrClearEventsAction(targetClip, columnNote, new ClipEvent[] { new ClipEvent() { Time = noteTimeQ, Value = BuzzNote.Off } }, true));

                        if (columnDelay != null)
                        {
                            int delayTime = columnDelay.GetRelativeTimeInRowToParamValue(pos);
                            Editor.DoAction(new MPESetOrClearEventsAction(targetClip, columnDelay, new ClipEvent[] { new ClipEvent() { Time = delayTimeQ, Value = delayTime } }, true));
                        }

                        if (columnChannel != null)
                        {
                            int channelTimeQ = columnChannel.GetTimeQuantized(pos);
                            Editor.DoAction(new MPESetOrClearEventsAction(targetClip, columnChannel, new ClipEvent[] { new ClipEvent() { Time = channelTimeQ, Value = chanVal + 1 } }, true));
                        }
                    }
                }
            });
        }

        public void UpdatePlayingNoteClip(IParameter parameter, int track, int buzzNote, int volume)
        {
            if (parameter == null) return;
            bool isMidiNote = parameter is MPEInternalParameter mpeParam && mpeParam.InternalType == InternalParameter.MidiNote;

            int count = Volatile.Read(ref audioSlotCount);
            int primarySlot = -1;
            for (int i = 0; i < count; i++)
            {
                if (Volatile.Read(ref audioSlots[i].State) == 2 &&
                    ReferenceEquals(audioSlots[i].Parameter, parameter) &&
                    audioSlots[i].Track == track)
                {
                    if (primarySlot < 0 && buzzNote != BuzzNote.Off)
                    {
                        primarySlot = i;
                    }
                    else
                    {
                        int prev = Interlocked.Exchange(ref audioSlots[i].ActiveNote, 0);
                        if (prev != 0 && isMidiNote)
                            SendPackedMidiNoteOff(parameter, prev);
                    }
                }
            }

            if (buzzNote == BuzzNote.Off)
                return;

            int packed = ActiveNoteFlag | (buzzNote & 0xFFFF);
            if (primarySlot >= 0)
            {
                int prev = Interlocked.Exchange(ref audioSlots[primarySlot].ActiveNote, packed);
                if (prev != 0 && isMidiNote)
                    SendPackedMidiNoteOff(parameter, prev);
            }
            else
            {
                int idx = Interlocked.Increment(ref audioSlotReserved) - 1;
                if ((uint)idx < MaxAudioPlayingSlots)
                {
                    audioSlots[idx].Parameter = parameter;
                    audioSlots[idx].Track = track;
                    Volatile.Write(ref audioSlots[idx].ActiveNote, packed);
                    Volatile.Write(ref audioSlots[idx].State, 2);
                    int cur = Volatile.Read(ref audioSlotCount);
                    while (idx + 1 > cur)
                    {
                        int prevCount = Interlocked.CompareExchange(ref audioSlotCount, idx + 1, cur);
                        if (prevCount == cur) break;
                        cur = prevCount;
                    }
                }
            }

            if (isMidiNote)
            {
                int midiNote = TryToMidiNote(buzzNote);
                if (midiNote != -1)
                    parameter.Group?.Machine?.SendMIDINote(0, midiNote, volume);
            }
        }

        private MidiEventData GetMidiDataParameterIndexes(IClip clip, IMachine machine, int track)
        {
            MidiEventData midiData = new MidiEventData();

            // If there is a midi note, then try to find rest of the midi columns.
            var mpeClip = Editor.MPEClipsDB.GetMPEClip(clip);
            var midiNote = mpeClip.GetColumn(machine, (int)InternalParameter.MidiNote, track);
            if (midiNote != null)
            {
                midiData.midiNote.column = midiNote;
                midiData.midiVelocity.column = mpeClip.GetColumn(machine, (int)InternalParameter.MidiVelocity, track);
                midiData.midiCut.column = mpeClip.GetColumn(machine, (int)InternalParameter.MidiNoteCut, track);
                midiData.midiDelay.column = mpeClip.GetColumn(machine, (int)InternalParameter.MidiNoteDelay, track);
                midiData.midiPitchWheel.column = mpeClip.GetColumn(machine, (int)InternalParameter.MidiPitchWheel, track);
                midiData.midiCC.column = mpeClip.GetColumn(machine, (int)InternalParameter.MidiCC, track);
            }

            return midiData;
        }

        internal MidiEventData GetMidiDataForNote(IClip clip, MPEClipColumn mpeColumn, IMachine machine, int start, int end, int track)
        {
            var machineClipColumnData = GetMidiDataParameterIndexes(clip, machine, track);
            machineClipColumnData.midiNote.value = -1;
            machineClipColumnData.midiVelocity.value = MPEInternalParameter.DefaultMidiVolume;

            // Fork (audio hygiene): each column's events into a list made once (GetEvents made an array).
            var events = midiColumnEvents;
            if (machineClipColumnData.midiNote.column != null)
            {
                var columnNote = machineClipColumnData.midiNote.column;
                var noteEvents = columnNote.GetEventsInto(start, end, events);
                machineClipColumnData.midiNoteTimeQ = columnNote.GetTimeQuantized(end);
                if (noteEvents.Count > 0)
                {
                    int val = noteEvents[0].Value;
                    if (val == BuzzNote.Off)
                        machineClipColumnData.noteOff = true;
                    else
                        machineClipColumnData.midiNote.value = BuzzNote.ToMIDINote(noteEvents[0].Value);
                }
            }
            if (machineClipColumnData.midiVelocity.column != null)
            {
                var columnVol = machineClipColumnData.midiVelocity.column;
                var volEvents = columnVol.GetEventsInto(start, end, events);
                if (volEvents.Count > 0)
                {
                    int vol = volEvents[0].Value;
                    machineClipColumnData.midiVelocity.value = vol;
                    machineClipColumnData.midiVelocity.column.Parameter.SetValue(track, vol);
                }
                else
                {
                    machineClipColumnData.midiVelocity.value = machineClipColumnData.midiVelocity.column.Parameter.GetValue(track);
                }
            }
            if (machineClipColumnData.midiDelay.column != null)
            {
                var columnDelay = machineClipColumnData.midiDelay.column;
                var delayEvents = columnDelay.GetEventsInto(start, end, events);

                if (delayEvents.Count > 0)
                {
                    int delayTimeQ = columnDelay.GetTimeQuantized(end);
                    int rowLenght = columnDelay.RowLenghtAt(delayTimeQ);
                    machineClipColumnData.midiDelay.value = (int)(rowLenght * (delayEvents[0].Value - columnDelay.Parameter.MinValue) / ((double)columnDelay.Parameter.MaxValue - columnDelay.Parameter.MinValue));
                }
            }
            if (machineClipColumnData.midiCut.column != null)
            {
                var columnCut = machineClipColumnData.midiCut.column;
                var cutEvents = columnCut.GetEventsInto(start, end, events);

                if (cutEvents.Count > 0)
                {
                    int cutTimeQ = columnCut.GetTimeQuantized(end);
                    int rowLenght = columnCut.RowLenghtAt(cutTimeQ);
                    machineClipColumnData.midiCut.value = (int)(rowLenght * (cutEvents[0].Value - columnCut.Parameter.MinValue) / ((double)columnCut.Parameter.MaxValue - columnCut.Parameter.MinValue));
                }
            }
            if (machineClipColumnData.midiChannel.column != null)
            {
                var columnChannel = machineClipColumnData.midiChannel.column;
                var chanEvents = columnChannel.GetEventsInto(start, end, events);
                if (chanEvents.Count > 0)
                {
                    machineClipColumnData.midiChannel.value = chanEvents[0].Value;
                }
            }
            else
            {
                machineClipColumnData.midiChannel.value = mpeColumn.Machine.MIDIInputChannel + 1;
            }


            return machineClipColumnData;
        }

        internal void UpdatePlayingMidiNote(int channel, int value, int velocity)
        {
            int buzzNote = -1;
            try
            {
                buzzNote = BuzzNote.FromMIDINote(value);
            }
            catch
            {
                return;
            }

            if (velocity == 0)
            {
                lock (midiNotesLock)
                {
                    for (int i = midiPlayingNotes.Count - 1; i >= 0; i--)
                    {
                        var x = midiPlayingNotes[i];
                        if (x != null && x.note == buzzNote)
                        {
                            midiPlayingNotes.RemoveAt(i);
                            ReturnMidiTrackInfo(x);
                        }
                    }
                }
            }
            else if (Editor.SelectedMachine != null)
            {
                var param = Editor.SelectedMachine.Machine?.ParameterGroups[0].Parameters[0];
                if (param == null) return;
                lock (midiNotesLock)
                {
                    PlayingTrackInfo pti = RentMidiTrackInfo();
                    pti.note = buzzNote;
                    pti.track = -1;
                    pti.channel = channel;
                    pti.parameter = param; // Just get a parameter
                    midiPlayingNotes.Add(pti);
                }
            }
        }
    }
}
