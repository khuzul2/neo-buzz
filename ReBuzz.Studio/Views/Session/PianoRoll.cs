// Fork (docs/specs/studio-mvp.md S5): the Session View's piano roll, ported from the WPF view's
// PianoRoll.cs (session-view.md 0.7.1): a clip's notes, the note-ons of its engine MIDI column,
// drawn and edited Live's way. Until the clip editor comes (S6), this is where the studio
// writes notes. Double-click adds or deletes a note; drag moves, drag a note's end resizes it,
// Alt+drag changes velocity, drag on empty space selects. Arrows move the selection (Shift: an
// octave), Q quantizes, Del deletes, Ctrl+A selects all (Command on macOS). Every edit is one undo
// step of the session (SessionLayout.EditNotes). The notes come through a note source
// (daw-modes.md S4, ReBuzz/Core/Notes): the session's here; other hosts pass theirs.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Core.Notes;
using ReBuzz.Core.Session;

namespace ReBuzz.Studio.Views.Session
{
    using Control = Avalonia.Controls.Control;

    internal sealed class PianoRoll : Control
    {
        /// <summary>The key column's width: a machine with named keys widens it (<see cref="KeyColumn"/>).</summary>
        public const double KeysWidth = 46;
        const double EdgeGrab = 6;
        const double DragDistance = 4;

        enum Drag { None, Move, Resize, Velocity, Box, Key }

        readonly ISession session;
        readonly ReBuzzCore buzz;
        List<ClipNote> notes = new List<ClipNote>();
        readonly HashSet<int> selected = new HashSet<int>();

        Drag drag;
        Point down;
        int downTime, downNote, keyNote = -1;
        List<ClipNote> dragFrom;
        List<ClipNote> dragTo;
        bool dragging;
        Rect? box;
        int lastVelocity = 100;
        int lastDuration;
        int lastSample;
        bool chipDown;

        static readonly Cursor SizeWE = new Cursor(StandardCursorType.SizeWestEast);
        static readonly Cursor SizeAll = new Cursor(StandardCursorType.SizeAll);

        /// <summary>A session clip's piano roll: its notes on the session's undo history.</summary>
        public PianoRoll(ReBuzzCore buzz, SessionLayout layout, ISequence track, IClip clip)
            : this(buzz, new SessionClipNotes(layout, clip), track)
        {
        }

        /// <summary>A piano roll on any note source; the play position shows while <paramref name="track"/> plays the clip in the session.</summary>
        public PianoRoll(ReBuzzCore buzz, INoteSource source, ISequence track)
        {
            this.buzz = buzz;
            Source = source;
            session = buzz.Session;
            Track = track;
            Focusable = true;
            FocusAdorner = null;
            ClipToBounds = true;
            map = NoteMaps.For(Machine);
            UpdateKeyColumn();
            Reload();
        }

        public ISequence Track { get; }

        // ---- TM1: a machine that plays a sample per note (Neo Sampler's Tracker mode): a chip on each note, a picker, the Sample lane, colour by sample

        NoteSampleContext samples;

        /// <summary>The samples the notes can name, when the machine plays a sample per note (the host sets it); null: notes are as they always were.</summary>
        internal NoteSampleContext Samples
        {
            get => samples;
            set
            {
                samples = value;
                InvalidateVisual();
            }
        }

        /// <summary>Whether the notes carry a sample (chips, the picker and the Sample lane are on).</summary>
        internal bool PerNoteSamples => samples != null;

        /// <summary>Raised when a chip is clicked or S is pressed: the picker should open for the selection, near this rectangle (in the control's coordinates).</summary>
        internal event Action<Control, Rect> PickerRequested;

        /// <summary>Opens the picker for the selected notes (S).</summary>
        internal bool RequestPicker()
        {
            if (samples == null || selected.Count == 0) return false;
            int first = selected.Min();
            var anchor = ChipRect(notes[first]) ?? RectOf(notes[first]);
            PickerRequested?.Invoke(this, anchor);
            return true;
        }

        /// <summary>Opens the picker for one note (a click on its chip in the Sample lane): the note is selected.</summary>
        internal void RequestPickerFor(int index, Control from, Rect anchor)
        {
            if (samples == null || index < 0 || index >= notes.Count) return;
            if (!selected.Contains(index)) SelectOnly(new[] { index });
            PickerRequested?.Invoke(from, anchor);
        }

        /// <summary>Gives the selected notes a sample (0: none, the machine's own zones play them): one undo step.</summary>
        internal void SetSample(int number)
        {
            var from = SelectedNotes();
            if (samples == null || from.Count == 0) return;
            if (number > 0) lastSample = number;
            var to = from.Select(n => n.Sample == number ? n : n with { Sample = number, Offset = number == 0 ? 0 : n.Offset, Tune = number == 0 ? 0 : n.Tune }).ToList();
            if (!from.SequenceEqual(to)) Commit(from, to);
        }

        /// <summary>Steps each selected note's own sample by <paramref name="delta"/> in the machine's list (one undo step).</summary>
        internal void StepSelected(int delta) => StepNotes(SelectedNotes(), delta);

        /// <summary>Steps one note's sample (Alt+wheel), or the selection's when the note is in it.</summary>
        internal void StepSample(int index, int delta)
        {
            if (index < 0 || index >= notes.Count) return;
            StepNotes(selected.Contains(index) ? SelectedNotes() : new List<ClipNote> { notes[index] }, delta);
        }

        void StepNotes(List<ClipNote> from, int delta)
        {
            if (samples == null || from.Count == 0) return;
            var to = from.Select(n => { int next = samples.Step(n.Sample, delta); return next == n.Sample ? n : n with { Sample = next }; }).ToList();
            if (to.Count > 0) lastSample = to[0].Sample > 0 ? to[0].Sample : lastSample;
            if (!from.SequenceEqual(to)) Commit(from, to);
        }

        /// <summary>The note's chip, or null when the note is too small for one (it keeps its colour).</summary>
        internal Rect? ChipRect(ClipNote n)
        {
            if (samples == null) return null;
            var r = RectOf(n);
            double h = Math.Min(20, r.Height - 6);
            if (h < 10) return null;
            double w = Math.Max(22, SampleColours.Label(n.Sample).Length * (h * 0.6) + 8);
            if (r.Width < w + 6) return null;
            return new Rect(r.X + 4, r.Y + (r.Height - h) / 2, w, h);
        }

        /// <summary>What the tooltip over a note says: its sample's number and name, and how to change it.</summary>
        internal string NoteTip(ClipNote n) =>
            samples == null ? null
            : n.Sample > 0 ? $"{SampleColours.Label(n.Sample)}  {samples.NameOf(n.Sample)}\nAlt+wheel: next sample · S: menu"
            : "Key map: the sampler's zones play this note by its pitch\nAlt+wheel: first sample · S: menu";

        /// <summary>Where the notes come from and go to (daw-modes.md S4).</summary>
        internal INoteSource Source { get; }

        /// <summary>The clip, as it stands now: the session's undo may have made it again (0.7.1 hardening).</summary>
        public IClip Clip => Source.Clip;

        /// <summary>Whether the clip is in the song (not deleted, or brought back by an undo).</summary>
        public bool IsLive => Source.IsLive;

        /// <summary>Whether the clip can't be edited now though it is in the song: it records (edits wait until it stops).</summary>
        public bool IsRecording => Source.IsLive && Source.WhyNotEditable != null;

        /// <summary>Snap grid in clip time (1/240 tick); 1 for none.</summary>
        public int Grid { get; set; } = ClipNotes.TimeBase;

        /// <summary>Horizontal zoom: pixels per tick.</summary>
        public double TickWidth { get; set; } = 24;

        public double RowHeight { get; set; } = 11;

        /// <summary>
        /// Fork (ux-overhaul.md P3b): the part of the roll the viewer shows, in this control's coordinates (the host sets it as
        /// the scroll viewer scrolls). Only that part is drawn, and the keys stay at its left edge; empty: all of it.
        /// </summary>
        public Rect Viewport { get; set; }

        /// <summary>
        /// Fork (P3b): Alt held bypasses the grid (the docked roll; Shift does too). Off in the Session View's roll, where Alt+drag
        /// changes a note's velocity.
        /// </summary>
        public bool AltBypassesGrid { get; set; }

        Rect Visible => Viewport.Width > 0 && Viewport.Height > 0 ? Viewport : new Rect(0, 0, Math.Max(Bounds.Width, X(Length) + 40), RowCount * RowHeight);

        double KeysLeft => Viewport.Width > 0 ? Viewport.X : 0;

        int GridFor(KeyModifiers mods) => mods.HasFlag(KeyModifiers.Shift) || (AltBypassesGrid && mods.HasFlag(KeyModifiers.Alt)) ? 1 : Grid;

        internal IReadOnlyList<ClipNote> Notes => notes;
        internal IReadOnlyCollection<int> Selection => selected;

        /// <summary>Raised after the notes or the selection changed (the window shows a summary).</summary>
        public event Action Changed;

        int Length => Source.Length;

        int BeatTime => Math.Max(1, buzz.TPB) * ClipNotes.TimeBase;

        /// <summary>
        /// Fork (ux-overhaul.md P3b2): the bar's length in ticks when the host knows the song's (the docked roll takes the
        /// bar of the song's list where its clip lies); 0: the Session View's beats a bar.
        /// </summary>
        public int BarTicks { get; set; }

        internal int BarTime => BarTicks > 0 ? BarTicks * ClipNotes.TimeBase : BeatTime * Math.Max(1, session.BeatsPerBar);

        internal int BeatLength => BeatTime;

        // ------------------------------------------------------------------ geometry

        internal double X(int time) => KeyColumn + time / (double)ClipNotes.TimeBase * TickWidth;

        // Fork (daw-modes.md AR2): a fold keeps some pitches only (rows, highest first); without one every pitch has a row.
        int[] rows;

        /// <summary>The pitches the rows show, highest first, or null for all 128 (folded: <see cref="Fold"/>).</summary>
        internal IReadOnlyList<int> Rows => rows;

        int RowCount => rows?.Length ?? 128;

        int RowOf(int note)
        {
            if (rows == null) return 127 - Math.Clamp(note, 0, 127);
            int best = 0, bestDistance = int.MaxValue;
            for (int i = 0; i < rows.Length; i++)       // rows are descending: the nearest pitch (the higher of two)
            {
                int d = Math.Abs(rows[i] - note);
                if (d < bestDistance) { best = i; bestDistance = d; }
                if (rows[i] < note) break;
            }
            return best;
        }

        int NoteOfRow(int row) => rows == null ? 127 - Math.Clamp(row, 0, 127) : rows[Math.Clamp(row, 0, rows.Length - 1)];

        internal double Y(int note) => RowOf(note) * RowHeight;

        internal int TimeAt(double x) => (int)Math.Round(Math.Max(0, x - KeyColumn) / TickWidth * ClipNotes.TimeBase);

        int NoteAt(double y) => NoteOfRow(Math.Max(0, (int)Math.Floor(y / RowHeight)));

        /// <summary>Whether a pitch has a row of its own (always, unless folded).</summary>
        bool HasRow(int note) => rows == null || Array.IndexOf(rows, note) >= 0;

        Rect RectOf(ClipNote n) =>
            new Rect(X(n.Time), Y(n.Note) + 1, Math.Max(3, n.Duration / (double)ClipNotes.TimeBase * TickWidth), RowHeight - 2);

        protected override Size MeasureOverride(Size availableSize) =>
            new Size(X(Length) + 40, RowCount * RowHeight);

        /// <summary>Scrolls a viewer to the notes (or middle C).</summary>
        public double FocusOffset() => FocusOffset(320);

        /// <summary>The scroll offset that puts the notes' mean pitch in the middle of a viewport of this height (UX19: a short panel still shows its notes).</summary>
        public double FocusOffset(double viewportHeight)
        {
            int note = notes.Count > 0 ? (int)notes.Average(n => n.Note) : 60;
            return Math.Max(0, Y(note) - viewportHeight / 2);
        }

        // ------------------------------------------------------------------ Fork (daw-modes.md AR2): scale, fold, ghosts, step input

        NoteScale scale;
        FoldMode fold;

        /// <summary>The key and scale whose rows are tinted (null: none).</summary>
        public NoteScale Scale
        {
            get => scale;
            set
            {
                scale = value;
                RefreshRows();
                InvalidateVisual();
            }
        }

        /// <summary>Which rows show: all, the pitches used, or the scale's (and those used).</summary>
        public FoldMode Fold
        {
            get => fold;
            set
            {
                fold = value;
                RefreshRows();
                InvalidateMeasure();
                InvalidateVisual();
            }
        }

        /// <summary>New notes and moved ones land on the scale's pitches.</summary>
        public bool SnapToScale { get; set; }

        // ------------------------------------------------------------------ Fork (daw-modes.md §8.9, NM1): the machine's note map

        NoteMap map = NoteMap.None;
        double keyColumn = KeysWidth;
        readonly DispatcherTimer mapTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };

        /// <summary>The machine the roll plays: the track's, else its clip's.</summary>
        internal IMachine Machine => Track?.Machine ?? Source.Clip?.Machine;

        /// <summary>The machine's keys: which make a sound and their names (<see cref="NoteMap.None"/> when it reports none).</summary>
        internal NoteMap Map => map;

        /// <summary>The key column's width: <see cref="KeysWidth"/>, or wider when the machine names its keys (the ruler and the lanes under the roll follow it).</summary>
        public double KeyColumn => keyColumn;

        /// <summary>Raised after the machine's note map changed and the rows were made again (the host updates its Fold choice).</summary>
        internal event Action MapChanged;

        /// <summary>
        /// Takes the machine's note map as it is now (it checks the provider's version first): when it changed the key column and the rows
        /// follow, with no reopening. The roll does this itself a few times a second while it is on screen; tests call it.
        /// </summary>
        internal bool SyncMap()
        {
            var fresh = NoteMaps.For(Machine);
            if (ReferenceEquals(fresh, map)) return false;
            map = fresh;
            UpdateKeyColumn();
            RefreshRows();
            InvalidateMeasure();
            InvalidateVisual();
            MapChanged?.Invoke();
            return true;
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            NoteMaps.Changed += OnNoteMapsChanged;
            mapTimer.Tick += OnMapTick;
            mapTimer.Start();
            SyncMap();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            NoteMaps.Changed -= OnNoteMapsChanged;
            mapTimer.Stop();
            mapTimer.Tick -= OnMapTick;
            base.OnDetachedFromVisualTree(e);
        }

        void OnNoteMapsChanged(IMachine machine)
        {
            if (ReferenceEquals(machine, Machine)) SyncMap();
        }

        void OnMapTick(object sender, EventArgs e)
        {
            // Neo machines' maps follow their parameters and the song's waves, which raise no event: ask a few times a second.
            NoteMaps.Poll(Machine);
            SyncMap();
        }

        // The widest a name column grows, and what a note name next to a name takes.
        const double MaxKeyColumn = 132, NoteNameWidth = 26;

        void UpdateKeyColumn()
        {
            double want = KeysWidth;
            if (map.HasNames)
            {
                double widest = 0;
                foreach (int k in map.PlayableKeys)
                    if (map.NameOf(k) is string name) widest = Math.Max(widest, KeyText(name, Brushes.Black).Width);
                want = Math.Min(MaxKeyColumn, Math.Max(KeysWidth, widest + 10 + NoteNameWidth));
            }
            keyColumn = Math.Ceiling(want);
        }

        FormattedText KeyText(string text, IBrush brush) =>
            new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, Math.Min(10, RowHeight - 1), brush);

        // A key's tooltip: its name, its note and its group ("Kick · C2 · Drums"), while the pointer is over the key column.
        string keyTip;

        void UpdateKeyTip(Point p)
        {
            string tip = p.X >= KeysLeft && p.X < KeysLeft + KeyColumn && !map.IsEmpty ? KeyTip(NoteAt(p.Y)) : null;
            if (tip == null && samples != null && p.X >= KeysLeft + KeyColumn && ClipNotes.HitTest(notes, TimeAt(p.X), NoteAt(p.Y)) is int under and >= 0)
                tip = NoteTip(notes[under]);
            if (tip == keyTip) return;
            keyTip = tip;
            ToolTip.SetTip(this, tip);
        }

        /// <summary>What the tooltip over a key says (tests).</summary>
        internal string KeyTip(int note)
        {
            var parts = new List<string>();
            if (map.NameOf(note) is string name) parts.Add(name);
            parts.Add(ClipNotes.Name(note));
            if (map.GroupOf(note) is string group && group != map.NameOf(note)) parts.Add(group);
            if (!map.IsEmpty && !map.IsPlayable(note)) parts.Add("no sound");
            return string.Join(" · ", parts);
        }

        void RefreshRows()
        {
            rows = NoteScale.Rows(fold, notes.Select(n => n.Note), scale, map);
            InvalidateMeasure();
        }

        List<ClipNote> ghosts = new List<ClipNote>();

        /// <summary>Other clips' notes in this clip's time, drawn faintly behind the notes (the host sets them).</summary>
        internal IReadOnlyList<ClipNote> Ghosts
        {
            get => ghosts;
            set
            {
                ghosts = value?.ToList() ?? new List<ClipNote>();
                InvalidateVisual();
            }
        }

        /// <summary>Step input: the keyboard's piano keys write notes at the step cursor and step on by the grid; held keys make a chord.</summary>
        public bool StepInput
        {
            get => stepInput;
            set
            {
                if (stepInput == value) return;
                stepInput = value;
                EndStepChord();
                InvalidateVisual();
            }
        }

        bool stepInput;
        int stepTime;
        int stepChordTime = -1;
        readonly Dictionary<PhysicalKey, int> stepKeys = new Dictionary<PhysicalKey, int>();

        /// <summary>Where the next step-input note goes (clip time).</summary>
        public int StepTime
        {
            get => stepTime;
            set
            {
                stepTime = Math.Clamp(value, 0, Math.Max(0, Length - 1));
                InvalidateVisual();
            }
        }

        /// <summary>The octave of the keyboard's lowest piano key (Z): a pitch is 12 × octave + the key's place.</summary>
        public int StepOctave { get; set; } = 4;

        /// <summary>One step of the cursor: the grid, else a tick.</summary>
        internal int StepSize => Grid > 1 ? Grid : ClipNotes.TimeBase;

        /// <summary>The piano key at <paramref name="index"/> (0 = Z) goes down: a note at the cursor, the cursor staying while any key is held.</summary>
        internal void StepNoteOn(PhysicalKey key, int index)
        {
            if (stepKeys.ContainsKey(key)) return;
            int note = Math.Clamp(12 * StepOctave + index, 0, 127);
            if (SnapToScale && scale != null) note = scale.Snap(note);
            if (stepKeys.Count == 0) stepChordTime = stepTime;
            stepKeys[key] = note;
            var n = ClipNotes.Draw(stepChordTime, note, lastVelocity, 1, Length, StepSize);
            Commit(Array.Empty<ClipNote>(), new[] { n });
            Source.Preview(note, lastVelocity, true);
        }

        internal void StepNoteOff(PhysicalKey key)
        {
            if (!stepKeys.Remove(key, out int note)) return;
            Source.Preview(note, 0, false);
            if (stepKeys.Count == 0 && stepChordTime >= 0)
            {
                StepTime = Math.Min(stepChordTime + StepSize, Math.Max(0, Length - 1));
                stepChordTime = -1;
            }
        }

        void EndStepChord()
        {
            foreach (int note in stepKeys.Values) Source.Preview(note, 0, false);
            stepKeys.Clear();
            stepChordTime = -1;
        }

        /// <summary>Space or Right in step input: a rest, the cursor steps on.</summary>
        internal void StepRest() => StepTime = stepTime + StepSize;

        /// <summary>Backspace or Left in step input: the cursor steps back.</summary>
        internal void StepBack() => StepTime = stepTime - StepSize;

        // ------------------------------------------------------------------ state

        /// <summary>Reads the clip's notes again (after an edit, an undo, a recording); keeps what is selected where it can.</summary>
        public void Reload()
        {
            var keep = selected.Where(i => i < notes.Count).Select(i => notes[i]).ToList();
            notes = Source.Notes();
            selected.Clear();
            foreach (var n in keep)
            {
                int i = notes.IndexOf(n);
                if (i >= 0) selected.Add(i);
            }
            RefreshRows();
            InvalidateVisual();
            Changed?.Invoke();
        }

        /// <summary>Why the last edit was refused (the tracker has no track left for a chord…), or null.</summary>
        public string Refusal { get; private set; }

        void Commit(IReadOnlyList<ClipNote> removed, IReadOnlyList<ClipNote> added)
        {
            Refusal = Source.Edit(removed, added);
            if (Refusal != null)
            {
                Reload();                                    // nothing changes: show the notes as they are
                return;
            }
            notes = Source.Notes();
            selected.Clear();
            foreach (var n in added)
            {
                int i = notes.IndexOf(n);
                if (i >= 0) selected.Add(i);
            }
            RefreshRows();
            InvalidateVisual();
            Changed?.Invoke();
        }

        List<ClipNote> SelectedNotes() => selected.OrderBy(i => i).Where(i => i < notes.Count).Select(i => notes[i]).ToList();

        // ------------------------------------------------------------------ commands (keys, buttons, tests)

        internal void AddNote(int time, int note, int? grid = null)
        {
            if (SnapToScale && scale != null) note = scale.Snap(note);
            var n = ClipNotes.Draw(time, note, lastVelocity, grid ?? Grid, Length, lastDuration);
            if (samples != null) n = n with { Sample = lastSample > 0 ? lastSample : samples.Default };     // a new note plays the sample used last
            Commit(Array.Empty<ClipNote>(), new[] { n });
        }

        /// <summary>Copies the selected notes right after themselves (the selection's span later); the copies are selected.</summary>
        internal void DuplicateSelected()
        {
            var from = SelectedNotes();
            if (from.Count == 0) return;
            int start = from.Min(n => n.Time), end = from.Max(n => n.End);
            int step = Grid > 1 ? (int)Math.Ceiling((end - start) / (double)Grid) * Grid : end - start;
            var copies = from.Select(n => n with { Time = n.Time + step }).Where(n => n.Time < Length).ToList();
            if (copies.Count > 0) Commit(Array.Empty<ClipNote>(), copies);
        }

        // ---- Fork (P3b2): the clipboard of notes. One per app, so a copy can be pasted in another clip; the notes keep their pitch
        // and their distances in time (the first one at the paste time).

        static List<ClipNote> clipboard = new List<ClipNote>();

        /// <summary>The notes the last Copy or Cut took, the first at time 0 (tests).</summary>
        internal static IReadOnlyList<ClipNote> Clipboard => clipboard;

        internal static void ClearClipboard() => clipboard = new List<ClipNote>();

        /// <summary>Where the keyboard's paste goes when the pointer is elsewhere: the last click on the roll or its ruler.</summary>
        public int InsertTime { get; set; }

        /// <summary>Where the pointer is over the grid (clip time), or -1.</summary>
        int hoverTime = -1;

        /// <summary>The clip time the roll plays now (the host sets it), or -1: pasting goes there while it plays.</summary>
        public int PlayheadTime { get; set; } = -1;

        /// <summary>Copies the selected notes to the clipboard; false when none is selected.</summary>
        internal bool CopySelected()
        {
            var from = SelectedNotes();
            if (from.Count == 0) return false;
            int start = from.Min(n => n.Time);
            clipboard = from.Select(n => n with { Time = n.Time - start }).ToList();
            return true;
        }

        /// <summary>Copies the selected notes and deletes them (one undo step).</summary>
        internal bool CutSelected()
        {
            if (!CopySelected()) return false;
            DeleteSelected();
            return true;
        }

        /// <summary>
        /// Where a paste lands: under the pointer when it is over the grid, else at the playhead while the clip plays, else at the
        /// last click; on the grid.
        /// </summary>
        internal int PasteTime()
        {
            int t = hoverTime >= 0 ? hoverTime : PlayheadTime >= 0 ? PlayheadTime : InsertTime;
            int grid = Math.Max(1, Grid);
            return Math.Max(0, (int)Math.Round(t / (double)grid) * grid);
        }

        /// <summary>Pastes the clipboard at <paramref name="at"/> (else <see cref="PasteTime"/>); the new notes are selected. One undo step.</summary>
        internal bool Paste(int? at = null)
        {
            if (clipboard.Count == 0) return false;
            int time = at ?? PasteTime();
            var added = clipboard.Select(n => n with { Time = n.Time + time }).Where(n => n.Time < Length).ToList();
            if (added.Count == 0) return false;
            added = added.Select(n => n.End > Length ? n with { Duration = Math.Max(1, Length - n.Time) } : n).ToList();
            Commit(Array.Empty<ClipNote>(), added);
            return Refusal == null;
        }

        /// <summary>Writes notes for others (the velocity lane): the one edit of a gesture, on the source's undo history.</summary>
        internal void ApplyEdit(IReadOnlyList<ClipNote> removed, IReadOnlyList<ClipNote> added) => Commit(removed, added);

        /// <summary>Selects exactly these notes by index (the velocity lane's click).</summary>
        internal void SelectOnly(IEnumerable<int> indexes)
        {
            selected.Clear();
            foreach (int i in indexes) if (i >= 0 && i < notes.Count) selected.Add(i);
            InvalidateVisual();
            Changed?.Invoke();
        }

        internal void ToggleSelect(int index)
        {
            if (index < 0 || index >= notes.Count) return;
            if (!selected.Remove(index)) selected.Add(index);
            InvalidateVisual();
            Changed?.Invoke();
        }

        /// <summary>Selects nothing.</summary>
        internal void DeselectAll()
        {
            selected.Clear();
            InvalidateVisual();
            Changed?.Invoke();
        }

        internal void SelectAll()
        {
            selected.Clear();
            for (int i = 0; i < notes.Count; i++) selected.Add(i);
            InvalidateVisual();
            Changed?.Invoke();
        }

        internal void DeleteSelected()
        {
            var gone = SelectedNotes();
            if (gone.Count > 0) Commit(gone, Array.Empty<ClipNote>());
        }

        /// <summary>Lengthens (or shortens) the selected notes by <paramref name="deltaTime"/>.</summary>
        internal void ResizeSelected(int deltaTime)
        {
            var from = SelectedNotes();
            if (from.Count > 0) Commit(from, ClipNotes.Resize(from, deltaTime, 1, Length));
        }

        internal void MoveSelected(int deltaTime, int deltaNote)
        {
            var from = SelectedNotes();
            if (from.Count > 0) Commit(from, ClipNotes.Move(from, deltaTime, deltaNote, 1, Length));
        }

        /// <summary>Whether this roll's notes can carry the Slide flag (the MIDI column's can; a sample-note column has no such flag).</summary>
        internal bool CanSlide => ReBuzz.Core.Notes.SongNotes.IsMidi(Source);

        /// <summary>
        /// FU2b: sets the Slide flag on the selected notes, or clears it when all of them have it. A slide note glides into its pitch from the
        /// note before it (Neo Poly, at its Slide time; other machines play it as a plain note). One undo step; false when nothing was selected.
        /// </summary>
        internal bool ToggleSlide()
        {
            var from = SelectedNotes();
            if (!CanSlide || from.Count == 0) return false;
            bool on = from.Any(n => !n.Slide);
            var to = from.Select(n => n with { Slide = on }).ToList();
            Commit(from, to);
            return true;
        }

        internal void ChangeVelocity(int delta)
        {
            var from = SelectedNotes();
            if (from.Count > 0) Commit(from, ClipNotes.Velocity(from, delta));
        }

        /// <summary>Quantizes the selection, or every note if none is selected.</summary>
        internal void Quantize(double strength = 1.0, bool ends = false)
        {
            var from = selected.Count > 0 ? SelectedNotes() : notes.ToList();
            if (from.Count == 0) return;
            int grid = Grid > 1 ? Grid : BeatTime / 4;
            Commit(from, ClipNotes.Quantize(from, grid, strength, ends, Length));
        }

        /// <summary>Where a note's cell is, for tests that click it: (time, note) to a point in this control.</summary>
        internal Point PointOf(int time, int note) => new Point(X(time) + 2, Y(note) + RowHeight / 2);

        // ------------------------------------------------------------------ drawing

        // Fork (ux-overhaul.md P4b): the roll's own table, a dark and a light colour each; the brushes and pens follow the theme.
        static readonly IBrush Back = SessionPalette.Pair("#1E1E22", "#F8F8FB");
        static readonly IBrush BlackKeyRow = SessionPalette.Pair("#19191C", "#EDEDF2");
        static readonly IBrush WhiteKey = SessionPalette.Pair("#D9D9DE", "#FAFAFC");
        static readonly IBrush BlackKey = SessionPalette.Pair("#2A2A30", "#2A2A30");
        internal static readonly IBrush NoteFill = SessionPalette.Pair("#E0457B", "#C2185B");
        internal static readonly IBrush NoteSelected = SessionPalette.Pair("#F0C24B", "#8F6200");
        static readonly IBrush OutOfClip = SessionPalette.Pair("#141417", "#D8D8E0");
        static readonly IPen RowLine = SessionPalette.PairPen("#26262B", "#E8E8EE", 1);
        internal static readonly IPen TickLine = SessionPalette.PairPen("#24242A", "#ECECF1", 1);      // (EV1: the envelope lanes draw the same grid)
        internal static readonly IPen BeatLine = SessionPalette.PairPen("#34343C", "#DCDCE3", 1);
        internal static readonly IPen BarLine = SessionPalette.PairPen("#55555F", "#B4B4BF", 1);
        static readonly IPen NoteEdge = SessionPalette.PairPen("#101012", "#101012", 1);
        static readonly IPen BoxPen = SessionPalette.PairPen("#F0C24B", "#8F6200", 1, DashStyle.Dash);
        static readonly IPen PlayheadPen = SessionPalette.PairPen("#6FD98A", "#008A20", 1.5);
        static readonly IBrush ScaleRow = SessionPalette.Pair("#2A2A3A", "#E4E6F6");
        // NM1: keys the machine's note map says make no sound are dimmed (their rows too); a key's colour hint is a stripe at its edge.
        static readonly IBrush UnplayableRow = SessionPalette.Pair("#40000000", "#14000000");
        static readonly IBrush UnplayableKey = SessionPalette.Pair("#99141417", "#99E8E8EE");
        static readonly IBrush ScaleRoot = SessionPalette.Pair("#35355A", "#D2D6F2");
        static readonly IBrush GhostFill = SessionPalette.Pair("#55E0457B", "#55C2185B");
        static readonly IPen GhostEdge = SessionPalette.PairPen("#80E0457B", "#80C2185B", 1);
        static readonly IPen StepPen = SessionPalette.PairPen("#6FD98A", "#008A20", 1.5);
        static readonly IBrush StepFill = SessionPalette.Pair("#226FD98A", "#22008A20");

        static bool IsBlack(int note) => (note % 12) is 1 or 3 or 6 or 8 or 10;

        public override void Render(DrawingContext dc)
        {
            // Only what the viewer shows (P3b): rows, time lines and notes outside it cost nothing.
            var vis = Visible;
            double width = Math.Max(Bounds.Width, X(Length) + 40);
            double height = RowCount * RowHeight;
            double left = Math.Max(0, vis.X), right = Math.Min(width, vis.Right), top = Math.Max(0, vis.Y), bottom = Math.Min(height, vis.Bottom);
            dc.FillRectangle(Back, new Rect(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top)));
            int rowFirst = Math.Clamp((int)Math.Floor(top / RowHeight), 0, RowCount - 1);
            int rowLast = Math.Clamp((int)Math.Floor((bottom - 0.01) / RowHeight), 0, RowCount - 1);
            double gridLeft = Math.Max(left, KeyColumn);

            // Rows: black-key rows darker, a line under each C; the scale's pitches lighter, its root marked.
            for (int row = rowFirst; row <= rowLast; row++)
            {
                int note = NoteOfRow(row);
                double y = row * RowHeight;
                if (IsBlack(note))
                    dc.FillRectangle(BlackKeyRow, new Rect(gridLeft, y, Math.Max(0, right - gridLeft), RowHeight));
                if (scale != null && scale.Contains(note))
                    dc.FillRectangle(scale.IsRoot(note) ? ScaleRoot : ScaleRow, new Rect(gridLeft, y, Math.Max(0, right - gridLeft), RowHeight));
                if (!map.IsEmpty && !map.IsPlayable(note))
                    dc.FillRectangle(UnplayableRow, new Rect(gridLeft, y, Math.Max(0, right - gridLeft), RowHeight));
                if (note % 12 == 0 || rows != null)
                    dc.DrawLine(RowLine, new Point(gridLeft, y + RowHeight), new Point(right, y + RowHeight));
            }

            // Past the clip's end.
            double end = X(Length);
            if (end < right)
                dc.FillRectangle(OutOfClip, new Rect(Math.Max(end, left), top, right - Math.Max(end, left), bottom - top));

            // Time lines: ticks when they are wide enough, beats, bars; those in view.
            int tickTime = ClipNotes.TimeBase;
            int firstTick = Math.Max(0, (int)Math.Floor((gridLeft - KeyColumn) / TickWidth));
            int lastTick = Math.Min(Length / tickTime, (int)Math.Ceiling((right - KeyColumn) / TickWidth));
            for (int k = firstTick; k <= lastTick; k++)
            {
                int t = k * tickTime;
                IPen pen = t % BarTime == 0 ? BarLine : t % BeatTime == 0 ? BeatLine : TickWidth >= 10 ? TickLine : null;
                if (pen == null) continue;
                double x = Math.Round(X(t)) + 0.5;
                dc.DrawLine(pen, new Point(x, top), new Point(x, bottom));
            }

            // The other clips' notes, faintly behind this one's.
            foreach (var g in ghosts)
            {
                if (!HasRow(g.Note) || !InView(g, vis)) continue;
                dc.DrawRectangle(GhostFill, GhostEdge, RectOf(g));
            }

            // Notes: the drag's preview instead of what it moves.
            HashSet<int> hidden = dragTo != null && dragFrom != null ? new HashSet<int>(selected) : null;
            for (int i = 0; i < notes.Count; i++)
            {
                if (hidden != null && hidden.Contains(i)) continue;
                if (!InView(notes[i], vis)) continue;
                DrawNote(dc, notes[i], selected.Contains(i));
            }
            if (dragTo != null)
                foreach (var n in dragTo)
                    DrawNote(dc, n, true);

            if (box is Rect b)
                dc.DrawRectangle(null, BoxPen, b.Normalize());

            // The step input's cursor.
            if (stepInput)
            {
                double sx = Math.Round(X(stepTime)) + 0.5;
                dc.DrawLine(StepPen, new Point(sx, top), new Point(sx, bottom));
                dc.DrawRectangle(StepFill, null, new Rect(sx, top, Math.Max(2, StepSize / (double)ClipNotes.TimeBase * TickWidth), bottom - top));
            }

            // The play position, while the clip plays on its track.
            if (Track != null && Clip != null && session.GetState(Track, Clip) is ClipState.Playing or ClipState.Stopping)
            {
                int position = session.GetClipPosition(Track);
                if (position >= 0)
                {
                    double x = X(position * ClipNotes.TimeBase);
                    dc.DrawLine(PlayheadPen, new Point(x, top), new Point(x, bottom));
                }
            }

            // Keys, at the viewer's left edge. A machine that names its keys: the name (and the note beside it when there is room); keys
            // that make no sound are dimmed, and a colour hint is a stripe at the key's left edge.
            double keysX = KeysLeft;
            bool mapped = !map.IsEmpty;
            for (int row = rowFirst; row <= rowLast; row++)
            {
                int note = NoteOfRow(row);
                double y = row * RowHeight;
                bool black = IsBlack(note);
                var keyRect = new Rect(keysX, y, KeyColumn, RowHeight);
                dc.DrawRectangle(black ? BlackKey : WhiteKey, NoteEdge, keyRect);
                var brush = black ? WhiteKey : BlackKey;
                string name = mapped ? map.NameOf(note) : null;
                if (mapped && map.ColorOf(note) is uint argb and not 0)
                    dc.FillRectangle(StripeBrush(argb), new Rect(keysX + 1, y + 1, 3, Math.Max(0, RowHeight - 2)));
                if (name != null)
                {
                    double textLeft = keysX + (map.ColorOf(note) != 0 ? 7 : 3);
                    var label = KeyText(name, brush);
                    var pitch = KeyText(ClipNotes.Name(note), brush);
                    bool both = label.Width + NoteNameWidth + 6 <= KeyColumn - (textLeft - keysX);
                    if (!both && label.Width > KeyColumn - (textLeft - keysX) - 2)
                    {
                        label.MaxTextWidth = Math.Max(10, KeyColumn - (textLeft - keysX) - 2);
                        label.MaxLineCount = 1;
                        label.Trimming = TextTrimming.CharacterEllipsis;
                    }
                    dc.DrawText(label, new Point(textLeft, y + (RowHeight - label.Height) / 2));
                    if (both)
                    {
                        dc.DrawText(pitch, new Point(keysX + KeyColumn - pitch.Width - 3, y + (RowHeight - pitch.Height) / 2));
                    }
                }
                else if (note % 12 == 0 || note == keyNote || rows != null)
                {
                    var text = KeyText(ClipNotes.Name(note), brush);
                    dc.DrawText(text, new Point(keysX + 3, y + (RowHeight - text.Height) / 2));
                }
                if (mapped && !map.IsPlayable(note)) dc.FillRectangle(UnplayableKey, keyRect);
            }
        }

        static readonly Dictionary<uint, IBrush> stripes = new Dictionary<uint, IBrush>();

        static IBrush StripeBrush(uint argb)
        {
            lock (stripes)
            {
                if (!stripes.TryGetValue(argb, out var b))
                    stripes[argb] = b = new ImmutableSolidColorBrush(Color.FromUInt32(argb));
                return b;
            }
        }

        bool InView(ClipNote n, Rect vis)
        {
            var r = RectOf(n);
            return r.Right >= vis.X && r.X <= vis.Right && r.Bottom >= vis.Y && r.Y <= vis.Bottom;
        }

        /// <summary>How many notes the last redraw would draw in the current view (tests: only the visible region is drawn).</summary>
        internal int NotesInView() => notes.Count(n => InView(n, Visible));

        static readonly IPen SelectedRing = new Pen(Brushes.White, 2);
        static readonly IBrush SelectedGlow = new ImmutableSolidColorBrush(Color.FromArgb(0x8C, 0x5B, 0x8D, 0xEF));
        static readonly IBrush KeyMapInk = new ImmutableSolidColorBrush(Color.Parse("#8B929C"));

        void DrawNote(DrawingContext dc, ClipNote n, bool isSelected)
        {
            var r = RectOf(n);
            // TM1: a note that names a sample takes its colour when the toolbar says so; a selected one keeps it, ringed.
            bool coloured = samples != null && samples.ColourBySample && n.Sample > 0;
            var fill = coloured ? SampleColours.BrushOf(n.Sample) : isSelected ? NoteSelected : NoteFill;
            if (coloured && isSelected)
            {
                dc.DrawRectangle(SelectedGlow, null, r.Inflate(3), 6, 6);
            }
            using (dc.PushOpacity(coloured ? 0.55 + 0.45 * n.Velocity / 127.0 : 0.45 + 0.55 * n.Velocity / 127.0))
                dc.DrawRectangle(fill, coloured ? null : NoteEdge, r, coloured ? 5 : 0, coloured ? 5 : 0);
            if (coloured && isSelected) dc.DrawRectangle(null, SelectedRing, r.Inflate(1), 5, 5);
            if (n.Slide)
            {
                // FU2b: the Slide flag: a rising wedge at the note's start (a glide into it), dark under light so it reads on any note colour.
                double w = Math.Min(10, Math.Max(4, r.Width * 0.5));
                var a = new Point(r.X + 1, r.Bottom - 1.5);
                var b = new Point(r.X + w, r.Y + 1.5);
                dc.DrawLine(new Pen(SlideHalo, 4, lineCap: PenLineCap.Round), a, b);
                dc.DrawLine(new Pen(NoteTextInk, 2, lineCap: PenLineCap.Round), a, b);
            }
            if (samples == null || ChipRect(n) is not Rect chip) return;
            dc.DrawRectangle(SampleColours.ChipBack, null, chip, 4, 4);
            var label = SampleColours.Text(SampleColours.Label(n.Sample), Math.Min(11, chip.Height - 5), n.Sample > 0 ? SampleColours.BrushOf(n.Sample) : KeyMapInk);
            dc.DrawText(label, new Point(chip.X + (chip.Width - label.Width) / 2, chip.Y + (chip.Height - label.Height) / 2));
            if (n.Sample > 0 && r.Width - (chip.Right - r.X) > 60)
            {
                var name = SampleColours.Text(samples.ShortName(n.Sample), Math.Min(11, chip.Height - 5), coloured ? SampleColours.Ink : NoteTextInk);
                name.MaxTextWidth = Math.Max(10, r.Right - chip.Right - 10);
                name.MaxLineCount = 1;
                name.Trimming = TextTrimming.CharacterEllipsis;
                dc.DrawText(name, new Point(chip.Right + 6, chip.Y + (chip.Height - name.Height) / 2));
            }
        }

        static readonly IBrush NoteTextInk = Brushes.White;
        static readonly IBrush SlideHalo = new SolidColorBrush(Color.FromArgb(190, 0, 0, 0));

        // ------------------------------------------------------------------ pointer

        static bool Additive(KeyModifiers mods) => mods.HasFlag(KeyModifiers.Shift) || SessionView.Normalize(mods).HasFlag(KeyModifiers.Control);

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            Focus();
            var p = e.GetPosition(this);
            down = p;
            downTime = TimeAt(p.X);
            if (p.X >= KeysLeft + KeyColumn) InsertTime = Math.Min(downTime, Math.Max(0, Length - 1));
            downNote = NoteAt(p.Y);
            var mods = e.KeyModifiers;
            bool additive = Additive(mods);

            if (p.X < KeysLeft + KeyColumn && p.X >= KeysLeft)
            {
                keyNote = downNote;
                Source.Preview(keyNote, lastVelocity, true);
                drag = Drag.Key;
                e.Pointer.Capture(this);
                InvalidateVisual();
                e.Handled = true;
                return;
            }

            int hit = ClipNotes.HitTest(notes, downTime, downNote);
            if (e.ClickCount == 2)
            {
                if (hit >= 0)
                {
                    selected.Clear();
                    Commit(new[] { notes[hit] }, Array.Empty<ClipNote>());
                }
                else if (downTime < Length)
                {
                    AddNote(downTime, downNote, GridFor(mods));
                    Source.Preview(downNote, lastVelocity, true);
                    Source.Preview(downNote, 0, false);
                }
                e.Handled = true;
                return;
            }

            if (hit >= 0)
            {
                if (additive)
                {
                    if (!selected.Remove(hit)) selected.Add(hit);
                }
                else if (!selected.Contains(hit))
                {
                    selected.Clear();
                    selected.Add(hit);
                }
                var r = RectOf(notes[hit]);
                chipDown = !additive && samples != null && ChipRect(notes[hit]) is Rect chip && chip.Contains(p);
                if (notes[hit].Sample > 0) lastSample = notes[hit].Sample;
                drag = mods.HasFlag(KeyModifiers.Alt) && !AltBypassesGrid ? Drag.Velocity
                     : p.X >= r.Right - EdgeGrab ? Drag.Resize
                     : Drag.Move;
                dragFrom = SelectedNotes();
                lastVelocity = notes[hit].Velocity;
                lastDuration = notes[hit].Duration;
                if (drag == Drag.Move)
                {
                    keyNote = notes[hit].Note;
                    Source.Preview(keyNote, lastVelocity, true);
                }
            }
            else
            {
                if (!additive) selected.Clear();
                drag = Drag.Box;
                box = new Rect(p, p);
            }
            e.Pointer.Capture(this);
            InvalidateVisual();
            Changed?.Invoke();
            e.Handled = true;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            var p = e.GetPosition(this);
            var mods = e.KeyModifiers;
            hoverTime = p.X >= KeysLeft + KeyColumn ? TimeAt(p.X) : -1;
            if (drag == Drag.None)
            {
                int hit = p.X >= KeysLeft + KeyColumn ? ClipNotes.HitTest(notes, TimeAt(p.X), NoteAt(p.Y)) : -1;
                UpdateKeyTip(p);
                Cursor = hit >= 0 && p.X >= RectOf(notes[hit]).Right - EdgeGrab ? SizeWE : hit >= 0 ? SizeAll : null;
                return;
            }
            // A click that wobbles a pixel is no drag (it would snap the note to the grid).
            if (!dragging && (drag == Drag.Move || drag == Drag.Resize || drag == Drag.Velocity))
            {
                if (Math.Abs(p.X - down.X) < DragDistance && Math.Abs(p.Y - down.Y) < DragDistance) return;
                dragging = true;
            }
            switch (drag)
            {
                case Drag.Move:
                    {
                        int dt = TimeAt(p.X) - downTime;
                        int dn = NoteAt(p.Y) - downNote;
                        if (SnapToScale && scale != null && dragFrom.Count > 0) dn = scale.Snap(dragFrom[0].Note + dn) - dragFrom[0].Note;
                        dragTo = ClipNotes.Move(dragFrom, dt, dn, GridFor(mods), Length);
                        int heard = dragTo.Count > 0 ? dragTo[0].Note : -1;
                        if (heard != keyNote && heard >= 0)
                        {
                            Source.Preview(keyNote, 0, false);
                            keyNote = heard;
                            Source.Preview(keyNote, lastVelocity, true);
                        }
                        break;
                    }
                case Drag.Resize:
                    {
                        int dd = (int)Math.Round((p.X - down.X) / TickWidth * ClipNotes.TimeBase);
                        dragTo = ClipNotes.Resize(dragFrom, dd, GridFor(mods), Length);
                        break;
                    }
                case Drag.Velocity:
                    dragTo = ClipNotes.Velocity(dragFrom, (int)Math.Round((down.Y - p.Y) / 2));
                    break;
                case Drag.Box:
                    {
                        box = new Rect(down, p);
                        var b = box.Value.Normalize();
                        if (!Additive(mods)) selected.Clear();
                        foreach (int i in ClipNotes.InBox(notes, TimeAt(b.Left), TimeAt(b.Right), NoteAt(b.Bottom), NoteAt(b.Top)))
                            selected.Add(i);
                        break;
                    }
            }
            InvalidateVisual();
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            EndDrag(commit: true);
            e.Handled = true;
        }

        protected override void OnPointerExited(PointerEventArgs e)
        {
            base.OnPointerExited(e);
            hoverTime = -1;
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            EndDrag(commit: false);
        }

        void EndDrag(bool commit)
        {
            if (drag == Drag.None) return;
            var mode = drag;
            bool clicked = !dragging && chipDown && commit && mode == Drag.Move;
            chipDown = false;
            drag = Drag.None;
            dragging = false;
            if (keyNote >= 0 && (mode == Drag.Key || mode == Drag.Move))
                Source.Preview(keyNote, 0, false);
            keyNote = -1;
            var from = dragFrom;
            var to = dragTo;
            dragFrom = null;
            dragTo = null;
            box = null;
            if (clicked)
            {
                // A click on a chip (no drag): the picker, for the selection.
                InvalidateVisual();
                Changed?.Invoke();
                RequestPicker();
                return;
            }
            if (commit && from != null && to != null && !from.SequenceEqual(to))
            {
                if (mode == Drag.Velocity && to.Count > 0) lastVelocity = to[0].Velocity;
                if (mode == Drag.Resize && to.Count > 0) lastDuration = to[0].Duration;
                Commit(from, to);
            }
            else
            {
                InvalidateVisual();
                Changed?.Invoke();
            }
        }

        // ------------------------------------------------------------------ keys

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (stepInput && e.KeyModifiers == KeyModifiers.None)
            {
                int index = ReBuzz.Studio.Parameters.PianoKeys.IndexOf(e.PhysicalKey);
                if (index >= 0)
                {
                    StepNoteOn(e.PhysicalKey, index);
                    e.Handled = true;
                    return;
                }
                // Space is the transport's in most windows, so the arrows rest and step back too.
                if (e.Key is Key.Space or Key.Right) { StepRest(); e.Handled = true; return; }
                if (e.Key is Key.Back or Key.Left) { StepBack(); e.Handled = true; return; }
            }
            if (HandleKey(e.Key, SessionView.Normalize(e.KeyModifiers)))
                e.Handled = true;
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            base.OnPointerWheelChanged(e);
            // TM1: Alt+wheel on a note steps its sample to the next (wheel up) or the previous.
            if (samples == null || !e.KeyModifiers.HasFlag(KeyModifiers.Alt)) return;
            var p = e.GetPosition(this);
            if (p.X < KeysLeft + KeyColumn) return;
            int hit = ClipNotes.HitTest(notes, TimeAt(p.X), NoteAt(p.Y));
            double d = e.Delta.Y != 0 ? e.Delta.Y : e.Delta.X;
            if (hit < 0 || d == 0) return;
            StepSample(hit, d > 0 ? 1 : -1);
            e.Handled = true;
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            base.OnKeyUp(e);
            if (stepInput && stepKeys.ContainsKey(e.PhysicalKey))
            {
                StepNoteOff(e.PhysicalKey);
                e.Handled = true;
            }
        }

        protected override void OnTextInput(TextInputEventArgs e)
        {
            base.OnTextInput(e);
            // As the machine's keyboard: * and / move the octave.
            if (!stepInput) return;
            if (e.Text == "*" && StepOctave < 9) { StepOctave++; e.Handled = true; }
            else if (e.Text == "/" && StepOctave > 0) { StepOctave--; e.Handled = true; }
        }

        protected override void OnLostFocus(Avalonia.Input.FocusChangedEventArgs e)
        {
            base.OnLostFocus(e);
            EndStepChord();
        }

        /// <summary>A key's command (Control is Command on macOS); returns whether it was used.</summary>
        internal bool HandleKey(Key key, KeyModifiers mods)
        {
            int step = Grid > 1 ? Grid : ClipNotes.TimeBase;
            switch (key)
            {
                case Key.Delete:
                case Key.Back:
                    DeleteSelected();
                    break;
                case Key.A when mods == KeyModifiers.Control:
                    SelectAll();
                    break;
                case Key.Left when mods.HasFlag(KeyModifiers.Shift):
                    ResizeSelected(-step);
                    break;
                case Key.Right when mods.HasFlag(KeyModifiers.Shift):
                    ResizeSelected(step);
                    break;
                case Key.Left:
                    MoveSelected(-step, 0);
                    break;
                case Key.Right:
                    MoveSelected(step, 0);
                    break;
                case Key.Up when mods.HasFlag(KeyModifiers.Control):
                    ChangeVelocity(8);
                    break;
                case Key.Down when mods.HasFlag(KeyModifiers.Control):
                    ChangeVelocity(-8);
                    break;
                case Key.Up:
                    MoveSelected(0, mods.HasFlag(KeyModifiers.Shift) ? 12 : 1);
                    break;
                case Key.Down:
                    MoveSelected(0, mods.HasFlag(KeyModifiers.Shift) ? -12 : -1);
                    break;
                case Key.Q:
                    Quantize();
                    break;
                case Key.L when mods == KeyModifiers.None && CanSlide:
                    // FU2b: the Slide flag of the selected notes.
                    ToggleSlide();
                    break;
                case Key.S when mods == KeyModifiers.None && samples != null:
                    // TM1: the sample picker for the selected notes.
                    return RequestPicker();
                case Key.X when mods == KeyModifiers.Control:
                    CutSelected();
                    break;
                case Key.C when mods == KeyModifiers.Control:
                    CopySelected();
                    break;
                case Key.V when mods == KeyModifiers.Control:
                    Paste();
                    break;
                case Key.Z when mods == KeyModifiers.Control:
                    Source.Undo();
                    Reload();
                    break;
                case Key.Y when mods == KeyModifiers.Control:
                case Key.Z when mods == (KeyModifiers.Control | KeyModifiers.Shift):
                    Source.Redo();
                    Reload();
                    break;
                case Key.Escape:
                    selected.Clear();
                    InvalidateVisual();
                    Changed?.Invoke();
                    break;
                default:
                    return false;
            }
            return true;
        }
    }

    /// <summary>A window with a clip's piano roll and its tools (0.7.1). One per clip.</summary>
    internal sealed class PianoRollWindow : Window
    {
        static readonly Dictionary<IClip, PianoRollWindow> open = new Dictionary<IClip, PianoRollWindow>();

        readonly PianoRoll roll;
        readonly TextBlock summary;
        readonly Detail.RollToolbar toolbar;
        readonly ScrollViewer scroll;
        readonly ComboBox gridBox;
        readonly DispatcherTimer timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(80) };
        readonly SessionLayout layout;
        (int Count, long Sum) seen;

        /// <summary>Shows the clip's piano roll (bringing an open one to the front).</summary>
        public static PianoRollWindow Show(Window owner, ReBuzzCore buzz, SessionLayout layout, ISequence track, IClip clip)
        {
            if (clip == null) return null;
            var existing = open.Values.FirstOrDefault(w => ReferenceEquals(w.roll.Clip, layout.Current(clip)));
            if (existing != null)
            {
                existing.Activate();
                return existing;
            }
            var window = new PianoRollWindow(buzz, layout, track, clip);
            open[clip] = window;
            window.Closed += (s, e) => open.Remove(clip);
            if (owner != null) window.Show(owner);
            else window.Show();
            return window;
        }

        /// <summary>Open piano roll windows (tests).</summary>
        internal static int OpenCount => open.Count;

        internal static IEnumerable<PianoRollWindow> OpenWindows => open.Values.ToList();

        internal PianoRollWindow(ReBuzzCore buzz, SessionLayout layout, ISequence track, IClip clip)
        {
            this.layout = layout;
            Title = $"Notes — {clip.Machine?.Name} · {clip.Name}";
            Width = 960;
            Height = 560;
            Background = SessionPalette.Window;
            Foreground = SessionPalette.Text;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            roll = new PianoRoll(buzz, layout, track, clip);
            scroll = new ScrollViewer
            {
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                Content = roll,
                Background = SessionPalette.Window
            };
            scroll.AddHandler(PointerWheelChangedEvent, (s, e) =>
            {
                if (!SessionView.Normalize(e.KeyModifiers).HasFlag(KeyModifiers.Control)) return;
                Zoom(e.Delta.Y > 0 ? 1.25 : 0.8);
                e.Handled = true;
            }, RoutingStrategies.Tunnel);
            Opened += (s, e) =>
            {
                scroll.Offset = new Vector(0, roll.FocusOffset());
                roll.Focus();
                timer.Start();
            };

            int beat = Math.Max(1, buzz.TPB) * ClipNotes.TimeBase;
            var grids = new (string Label, int Value)[]
            {
                ("Grid: beat", beat), ("Grid: 1/8", beat / 2), ("Grid: 1/16", beat / 4), ("Grid: 1/32", beat / 8), ("Grid: tick", ClipNotes.TimeBase), ("Grid: off", 1)
            };
            gridBox = new ComboBox { FontSize = 12 };
            foreach (var g in grids) gridBox.Items.Add(g.Label);
            Detail.RollToolbar.FitWidth(gridBox);
            gridBox.SelectedIndex = Math.Max(0, Array.FindIndex(grids, g => g.Value == ClipNotes.TimeBase));
            gridBox.SelectionChanged += (s, e) => { if (gridBox.SelectedIndex >= 0) roll.Grid = Math.Max(1, grids[gridBox.SelectedIndex].Value); roll.Focus(); };
            roll.Grid = Math.Max(1, grids[gridBox.SelectedIndex].Value);

            Button Tool(string label, string tip, Action action, bool closeAfter = false)
            {
                var b = new Button { Content = label };
                Avalonia.Automation.AutomationProperties.SetName(b, label == "−" ? "Zoom out" : label == "+" ? "Zoom in" : label);
                ToolTip.SetTip(b, tip);
                b.Click += (s, e) => { action(); if (closeAfter) toolbar.CloseOverflow(); roll.Focus(); };
                return b;
            }

            // UX19: the same toolbar class as the other piano rolls (one fixed row, the rest under the overflow); this window has no ruler, so the
            // status text takes the right end of the row.
            string mod = SessionView.ModName;
            toolbar = new Detail.RollToolbar(withStatus: true);
            summary = toolbar.Status;
            summary.Foreground = SessionPalette.DimText;
            toolbar.Add(gridBox);
            toolbar.Add(Tool("Quantize", "Quantize the selected notes (or all) to the grid (Q)", () => roll.Quantize()));
            toolbar.AddMore(Tool("Vel −", $"Softer ({mod}+Down)", () => roll.ChangeVelocity(-8)));
            toolbar.AddMore(Tool("Vel +", $"Louder ({mod}+Up)", () => roll.ChangeVelocity(8)));
            toolbar.AddMore(Tool("Select all", $"{mod}+A", roll.SelectAll));
            toolbar.AddMore(Tool("Delete", "Delete the selected notes (Del)", roll.DeleteSelected, closeAfter: true));
            toolbar.AddMore(Tool("−", $"Zoom out ({mod}+wheel)", () => Zoom(0.8)));
            toolbar.AddMore(Tool("+", $"Zoom in ({mod}+wheel)", () => Zoom(1.25)));
            var tools = toolbar;
            var help = new TextBlock
            {
                Margin = new Thickness(8, 0, 8, 6),
                Foreground = SessionPalette.DimText,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                Text = "Double-click adds or deletes a note · drag moves (Shift: off the grid) · drag a note's end resizes · Alt+drag: velocity · " +
                       $"drag on empty space selects · arrows move (Shift: octave) · click the keys to hear them · every edit is one undo step ({mod}+Z)"
            };

            var dock = new DockPanel();
            DockPanel.SetDock(tools, Dock.Top);
            DockPanel.SetDock(help, Dock.Bottom);
            dock.Children.Add(tools);
            dock.Children.Add(help);
            dock.Children.Add(scroll);
            Content = dock;

            roll.Changed += UpdateSummary;
            UpdateSummary();
            seen = Signature();

            // Recording, undo in the Session View and other edits change the notes: follow them; and the play position.
            timer.Tick += (s, e) => Poll();
            // A new or opened song ends the old one's clips, and its undo: close (0.7.1 hardening).
            Action reset = () => Dispatcher.UIThread.Post(Close);
            layout.Resetting += reset;
            Closed += (s, e) => { timer.Stop(); layout.Resetting -= reset; };
        }

        internal PianoRoll Roll => roll;
        internal ScrollViewer Scroll => scroll;
        internal ComboBox GridBox => gridBox;
        internal string SummaryText => summary.Text;

        /// <summary>Follows changes made elsewhere (the timer calls it; tests too).</summary>
        internal void Poll()
        {
            var now = Signature();
            if (now != seen)
            {
                seen = now;
                roll.Reload();
            }
            else
            {
                roll.InvalidateVisual();
            }
        }

        (int, long) Signature()
        {
            if (!roll.IsLive) return (-1, roll.IsRecording ? 1 : 0);
            var notes = roll.Source.Notes();
            long sum = roll.IsRecording ? 1 : 0;
            foreach (var n in notes) sum = sum * 31 + n.Time * 7 + n.Duration * 3 + n.Note * 131 + n.Velocity;
            return (notes.Count, sum);
        }

        void Zoom(double factor)
        {
            roll.TickWidth = Math.Clamp(roll.TickWidth * factor, 3, 160);
            roll.InvalidateMeasure();
            roll.InvalidateVisual();
        }

        void UpdateSummary()
        {
            int count = roll.Notes.Count;
            int sel = roll.Selection.Count;
            summary.Text = roll.Source.WhyNotEditable is string why ? why
                : count == 0 ? "No notes yet: double-click to draw one."
                : sel == 0 ? $"{count} note{(count == 1 ? "" : "s")}"
                : $"{sel} of {count} selected" + (sel == 1 ? $" · {ClipNotes.Name(roll.Notes[roll.Selection.First()].Note)}, velocity {roll.Notes[roll.Selection.First()].Velocity}" : "");
            seen = Signature();
        }
    }
}
