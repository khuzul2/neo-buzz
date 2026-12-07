// Fork (docs/specs/daw-modes.md S4): where a piano roll's notes come from. The Session View's
// rolls (WPF and the studio) had SessionLayout's calls built in; the arrangement and the Clip
// tab will show the same control on other stores. A source is one clip's notes in one store:
//  - SessionClipNotes: a session clip's MIDI column, on the Session View's own undo history;
//  - MidiColumnNotes: a clip's engine MIDI column, on the song's undo history;
//  - TrackerColumnNotes: the Note and velocity lanes of a machine that takes notes in its tracks, edited with tracker rules (D3 A:
//    a note per track, so no more notes at once than the machine has tracks).
// SongNotes.For chooses; every reader and writer of notes (the rolls, the Session, the Arrangement, the agent, drops) goes through it (CU4).

using System;
using System.Collections.Generic;
using BuzzGUI.Interfaces;
using ReBuzz.Core.Session;

namespace ReBuzz.Core.Notes
{
    internal interface INoteSource
    {
        /// <summary>The clip, as it stands now (an undo may have made it again); null if there is none.</summary>
        IClip Clip { get; }

        /// <summary>Whether the clip is in the song (not deleted). Without it there are no notes.</summary>
        bool IsLive { get; }

        /// <summary>The notes, in time order (empty when the clip isn't live).</summary>
        List<ClipNote> Notes();

        /// <summary>
        /// A number that is the same while <see cref="Notes"/> would give the same notes and changes when a lane they come from is written
        /// (an edit, an undo, a take, a restore, the agent): a host that polls compares it instead of reading every note. Negative when
        /// the source cannot tell: read the notes then.
        /// </summary>
        long Version { get; }

        /// <summary>The clip's length in clip time (1/240 tick).</summary>
        int Length { get; }

        /// <summary>The length of a row of the tracker's grid in clip time, for the roll's grid (a tick when the store has no rows).</summary>
        int RowTime { get; }

        /// <summary>Null when the notes can be edited now, else why not, in words for the user.</summary>
        string WhyNotEditable { get; }

        /// <summary>
        /// One edit, one undo step: <paramref name="removed"/> (notes as <see cref="Notes"/> gave
        /// them) go, <paramref name="added"/> come. Null when done (or nothing to do), else why not;
        /// nothing changes then.
        /// </summary>
        string Edit(IReadOnlyList<ClipNote> removed, IReadOnlyList<ClipNote> added);

        /// <summary>Plays (or ends) a note on the clip's machine, as the keys or a note are clicked.</summary>
        void Preview(int note, int velocity, bool on);

        /// <summary>Undo and redo in the history the edits go to.</summary>
        void Undo();

        void Redo();

        /// <summary>Raised after this source's own edits, undos and redos (hosts poll for changes made elsewhere).</summary>
        event Action Changed;
    }

    /// <summary>What every source does the same way.</summary>
    internal abstract class NoteSourceBase : INoteSource
    {
        public abstract IClip Clip { get; }

        public virtual bool IsLive => Clip is ClipCore p && !p.IsDeleted && p.Machine?.Graph?.Buzz?.Song?.Machines.Contains(p.Machine) == true;

        public abstract List<ClipNote> Notes();

        public virtual long Version => -1;

        /// <summary>Folds one more value into a version (not commutative: the lanes' order counts).</summary>
        protected static long Fold(long version, long value) => unchecked(version * 1000003 + value) & long.MaxValue;

        /// <summary>The lane as a part of a version: which lane it is and how often it was written; null when it is not an engine lane.</summary>
        protected static long? LaneVersion(IClipColumn lane) =>
            lane is ClipColumnCore core ? Fold(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(core), core.Version) : null;

        public virtual int RowTime => ClipNotes.TimeBase;

        public virtual int Length => SessionLayout.ClipLengthOf(Clip);

        public abstract string WhyNotEditable { get; }

        public string Edit(IReadOnlyList<ClipNote> removed, IReadOnlyList<ClipNote> added)
        {
            if (WhyNotEditable is string why) return why;
            removed ??= Array.Empty<ClipNote>();
            added ??= Array.Empty<ClipNote>();
            if (removed.Count == 0 && added.Count == 0) return null;
            if (removed.Count == added.Count && System.Linq.Enumerable.SequenceEqual(removed, added)) return null;
            string refused = Apply(removed, added);
            if (refused == null) Changed?.Invoke();
            return refused;
        }

        /// <summary>The edit, checked as editable and not empty: null when made, else why not.</summary>
        protected abstract string Apply(IReadOnlyList<ClipNote> removed, IReadOnlyList<ClipNote> added);

        public abstract void Preview(int note, int velocity, bool on);

        public void Undo()
        {
            DoUndo();
            Changed?.Invoke();
        }

        public void Redo()
        {
            DoRedo();
            Changed?.Invoke();
        }

        protected abstract void DoUndo();

        protected abstract void DoRedo();

        public event Action Changed;

        /// <summary>A MIDI note-on (or note-off) sent to the machine, as SessionLayout.PreviewNote sends it.</summary>
        protected static void SendMidiNote(ReBuzzCore buzz, IClip clip, int note, int velocity, bool on)
        {
            if (clip?.Machine is not MachineCore machine || machine.DLL == null || machine.DLL.IsMissing || machine.DLL.IsCrashed || !machine.Ready) return;
            int data = on
                ? 0x90 | ((note & 0x7F) << 8) | ((Math.Clamp(velocity, 1, 127) & 0x7F) << 16)
                : 0x80 | ((note & 0x7F) << 8);
            buzz.MachineManager.SendMidiInput(machine, data, false);
        }
    }
}
