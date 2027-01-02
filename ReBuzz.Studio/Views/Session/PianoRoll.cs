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

        enum Drag { None, Move, Resize, Velocity, Box, Key, DrawSingle, DrawRow, Erase, Audition }

        readonly ISession session;
        readonly ReBuzzCore buzz;
        List<ClipNote> notes = new List<ClipNote>();
        readonly HashSet<int> selected = new HashSet<int>();

        Drag drag;
        Point down, lastDragPoint;
        int downTime, downNote, keyNote = -1;
        int drawStartTime, drawPitch;
        List<ClipNote> dragFrom;
        List<ClipNote> dragTo;
        readonly HashSet<int> erasedIndices = new HashSet<int>();
        readonly Dictionary<(int Time, int Note), ClipNote> paintedNotes = new Dictionary<(int, int), ClipNote>();
        bool dragging;
        Rect? box;
        int lastVelocity = 100;
        int lastDuration;
        int lastSample;
        bool chipDown;

        // #371: Active editing tool and momentary-hold state for keys 1–5.
        Detail.RollTool tool = Detail.RollTool.Select;
        Key heldToolKey = Key.None;
        Detail.RollTool toolBeforeHold = Detail.RollTool.Select;
        long toolHoldStart;

        static readonly Cursor SizeWE = new Cursor(StandardCursorType.SizeWestEast);
        static readonly Cursor SizeAll = new Cursor(StandardCursorType.SizeAll);
        static readonly Cursor CrossCursor = new Cursor(StandardCursorType.Cross);
        static readonly Cursor IbeamCursor = new Cursor(StandardCursorType.Ibeam);
        static readonly Cursor HandCursor = new Cursor(StandardCursorType.Hand);
        static readonly Cursor NoCursor = new Cursor(StandardCursorType.No);

        /// <summary>The active editing tool (#371).</summary>
        internal Detail.RollTool Tool
        {
            get => tool;
            set
            {
                if (tool == value) return;
                tool = value;
                Cursor = ToolDefaultCursor(tool);
                ToolChanged?.Invoke(tool);
            }
        }

        /// <summary>Raised when the active tool changes via keys 1–5, Escape, or code (#371).</summary>
        internal event Action<Detail.RollTool> ToolChanged;

        /// <summary>Monotonic millisecond clock for momentary tool hold (> 250 ms); overridable in tests.</summary>
        internal Func<long> ClockMs { get; set; } = () => Environment.TickCount64;

        static Cursor ToolDefaultCursor(Detail.RollTool t) => t switch
        {
            Detail.RollTool.Draw => CrossCursor,
            Detail.RollTool.Erase => NoCursor,
            Detail.RollTool.Split => IbeamCursor,
            Detail.RollTool.Audition => HandCursor,
            _ => null,
        };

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

        /// <summary>Clip Start marker in ticks (regions before it render dimmed).</summary>
        public int ActiveStartTick { get; set; }

        /// <summary>Clip End / Loop End marker in ticks (regions after it up to clip end render dimmed; &lt;= 0 means full length).</summary>
        public int ActiveEndTick { get; set; }

        /// <summary>Raised on right-click (or Ctrl+click on macOS) over the roll grid.</summary>
        internal event Action<Point> ContextMenuRequested;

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
            new Size(X(Length) + 120, RowCount * RowHeight);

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

            // Inactive regions inside the clip (before Start or after End) and past the clip's end.
            int lengthTicks = Length / ClipNotes.TimeBase;
            int activeStart = Math.Clamp(ActiveStartTick, 0, Math.Max(0, lengthTicks));
            int activeEnd = ActiveEndTick > 0 ? Math.Clamp(ActiveEndTick, activeStart, lengthTicks) : lengthTicks;
            double activeStartX = X(activeStart * ClipNotes.TimeBase);
            double activeEndX = X(activeEnd * ClipNotes.TimeBase);
            if (activeStart > 0 && activeStartX > gridLeft)
            {
                double x0 = Math.Max(gridLeft, left);
                double x1 = Math.Min(activeStartX, right);
                if (x1 > x0)
                {
                    using (dc.PushOpacity(0.55))
                        dc.FillRectangle(OutOfClip, new Rect(x0, top, x1 - x0, bottom - top));
                }
            }
            double end = X(Length);
            if (activeEnd < lengthTicks && activeEndX < Math.Min(end, right))
            {
                double x0 = Math.Max(activeEndX, gridLeft);
                double x1 = Math.Min(end, right);
                if (x1 > x0)
                {
                    using (dc.PushOpacity(0.55))
                        dc.FillRectangle(OutOfClip, new Rect(x0, top, x1 - x0, bottom - top));
                }
            }
            if (end < right)
                dc.FillRectangle(OutOfClip, new Rect(Math.Max(end, left), top, right - Math.Max(end, left), bottom - top));

            // Time lines: active musical Grid subdivisions (when wide enough), then beats and bars on top.
            double pxPerUnit = TickWidth / ClipNotes.TimeBase;
            int startUnits = Math.Max(0, (int)Math.Floor((gridLeft - KeyColumn) / pxPerUnit));
            int endUnits = Math.Min(Length, (int)Math.Ceiling((right - KeyColumn) / pxPerUnit));
            int gridStep = Grid > 1 ? Grid : 0;
            if (gridStep > 0 && gridStep * pxPerUnit >= 6)
            {
                int firstStep = (startUnits / gridStep) * gridStep;
                for (int t = firstStep; t <= endUnits; t += gridStep)
                {
                    if (t % BarTime == 0 || t % BeatTime == 0) continue;
                    double x = Math.Round(X(t)) + 0.5;
                    if (x >= gridLeft && x <= right)
                        dc.DrawLine(TickLine, new Point(x, top), new Point(x, bottom));
                }
            }
            int firstBeat = (startUnits / BeatTime) * BeatTime;
            for (int t = firstBeat; t <= endUnits; t += BeatTime)
            {
                IPen pen = t % BarTime == 0 ? BarLine : BeatLine;
                double x = Math.Round(X(t)) + 0.5;
                if (x >= gridLeft && x <= right)
                    dc.DrawLine(pen, new Point(x, top), new Point(x, bottom));
            }
            if (BarTime > 0 && BarTime % BeatTime != 0)
            {
                int firstBar = (startUnits / BarTime) * BarTime;
                for (int t = firstBar; t <= endUnits; t += BarTime)
                {
                    double x = Math.Round(X(t)) + 0.5;
                    if (x >= gridLeft && x <= right)
                        dc.DrawLine(BarLine, new Point(x, top), new Point(x, bottom));
                }
            }
            // Crisp clip boundary line at clip end and active region markers.
            if (end >= gridLeft && end <= right)
                dc.DrawLine(BarLine, new Point(Math.Round(end) + 0.5, top), new Point(Math.Round(end) + 0.5, bottom));
            if (activeStart > 0 && activeStartX >= gridLeft && activeStartX <= right)
                dc.DrawLine(BarLine, new Point(Math.Round(activeStartX) + 0.5, top), new Point(Math.Round(activeStartX) + 0.5, bottom));
            if (activeEnd < lengthTicks && activeEndX >= gridLeft && activeEndX <= right)
                dc.DrawLine(BarLine, new Point(Math.Round(activeEndX) + 0.5, top), new Point(Math.Round(activeEndX) + 0.5, bottom));

            // The other clips' notes, faintly behind this one's.
            foreach (var g in ghosts)
            {
                if (!HasRow(g.Note) || !InView(g, vis)) continue;
                dc.DrawRectangle(GhostFill, GhostEdge, RectOf(g));
            }

            // Notes: the drag's preview instead of what it moves, or hide erased notes during an Erase drag.
            HashSet<int> hidden = drag == Drag.Erase && erasedIndices.Count > 0
                ? erasedIndices
                : dragTo != null && dragFrom != null && dragFrom.Count > 0 ? new HashSet<int>(selected) : null;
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
            var props = e.GetCurrentPoint(this).Properties;
            if (props.IsRightButtonPressed || (OperatingSystem.IsMacOS() && props.IsLeftButtonPressed && e.KeyModifiers.HasFlag(KeyModifiers.Control)))
            {
                Focus();
                e.Handled = true;
                return;
            }
            if (!props.IsLeftButtonPressed) return;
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

            // #371: Audition tool plays the note under the pointer (or row pitch) and changes nothing.
            if (tool == Detail.RollTool.Audition)
            {
                keyNote = hit >= 0 ? notes[hit].Note : downNote;
                int vel = hit >= 0 ? notes[hit].Velocity : lastVelocity;
                Source.Preview(keyNote, vel, true);
                drag = Drag.Audition;
                e.Pointer.Capture(this);
                InvalidateVisual();
                e.Handled = true;
                return;
            }

            // #371: Split tool cuts the note under the pointer at the nearest grid line (Shift: exact place).
            if (tool == Detail.RollTool.Split)
            {
                if (hit >= 0)
                {
                    var n = notes[hit];
                    int step = Grid > 1 ? Grid : ClipNotes.TimeBase;
                    int cut = mods.HasFlag(KeyModifiers.Shift) ? downTime : ClipNotes.Snap(downTime, step);
                    if (cut > n.Time && cut < n.End)
                    {
                        var left = n with { Duration = cut - n.Time };
                        var right = n with { Time = cut, Duration = n.End - cut, Fine = 0 };
                        Commit(new[] { n }, new[] { left, right });
                    }
                }
                e.Handled = true;
                return;
            }

            // #371: Erase tool deletes notes pressed or dragged over in one undo step.
            if (tool == Detail.RollTool.Erase)
            {
                erasedIndices.Clear();
                if (hit >= 0) erasedIndices.Add(hit);
                lastDragPoint = p;
                drag = Drag.Erase;
                e.Pointer.Capture(this);
                InvalidateVisual();
                e.Handled = true;
                return;
            }

            // #371: Draw tool on empty grid makes a note (drag sets length; Shift+drag writes a row of grid-length notes).
            // Press on an existing note falls through to Select behavior.
            if (tool == Detail.RollTool.Draw && hit < 0)
            {
                if (downTime < Length)
                {
                    int step = Grid > 1 ? Grid : ClipNotes.TimeBase;
                    int pitch = SnapToScale && scale != null ? scale.Snap(downNote) : downNote;
                    if (mods.HasFlag(KeyModifiers.Shift))
                    {
                        paintedNotes.Clear();
                        PaintRowCell(downTime, pitch, step);
                        dragFrom = new List<ClipNote>();
                        dragTo = paintedNotes.Values.ToList();
                        lastDragPoint = p;
                        drag = Drag.DrawRow;
                    }
                    else
                    {
                        drawStartTime = Math.Clamp(ClipNotes.SnapDown(downTime, GridFor(mods)), 0, Math.Max(0, Length - 1));
                        drawPitch = pitch;
                        int dur = Math.Clamp(step, ClipNotes.MinDuration, Math.Max(ClipNotes.MinDuration, Length - drawStartTime));
                        dragFrom = new List<ClipNote>();
                        dragTo = new List<ClipNote> { MakeDrawnNote(drawStartTime, dur, drawPitch) };
                        drag = Drag.DrawSingle;
                    }
                    keyNote = pitch;
                    Source.Preview(keyNote, lastVelocity, true);
                    e.Pointer.Capture(this);
                    InvalidateVisual();
                }
                e.Handled = true;
                return;
            }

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
                Cursor = tool switch
                {
                    Detail.RollTool.Erase => NoCursor,
                    Detail.RollTool.Split => IbeamCursor,
                    Detail.RollTool.Audition => HandCursor,
                    Detail.RollTool.Draw => hit >= 0
                        ? (p.X >= RectOf(notes[hit]).Right - EdgeGrab ? SizeWE : SizeAll)
                        : CrossCursor,
                    _ => hit >= 0 && p.X >= RectOf(notes[hit]).Right - EdgeGrab ? SizeWE : hit >= 0 ? SizeAll : null,
                };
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
                case Drag.DrawSingle:
                    {
                        int g = GridFor(mods);
                        int endT = g > 1 ? ClipNotes.Snap(TimeAt(p.X), g) : TimeAt(p.X);
                        int minDur = Math.Min(Grid > 1 ? Grid : ClipNotes.TimeBase, Math.Max(ClipNotes.MinDuration, Length - drawStartTime));
                        int dur = Math.Clamp(Math.Max(minDur, endT - drawStartTime), ClipNotes.MinDuration, Math.Max(ClipNotes.MinDuration, Length - drawStartTime));
                        dragTo = new List<ClipNote> { MakeDrawnNote(drawStartTime, dur, drawPitch) };
                        break;
                    }
                case Drag.DrawRow:
                    {
                        int step = Grid > 1 ? Grid : ClipNotes.TimeBase;
                        double dx = p.X - lastDragPoint.X, dy = p.Y - lastDragPoint.Y;
                        int samplesCount = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(dx * dx + dy * dy) / 6.0));
                        for (int s = 1; s <= samplesCount; s++)
                        {
                            double t = s / (double)samplesCount;
                            var q = new Point(lastDragPoint.X + (p.X - lastDragPoint.X) * t, lastDragPoint.Y + (p.Y - lastDragPoint.Y) * t);
                            if (q.X < KeysLeft + KeyColumn) continue;
                            int rowPitch = SnapToScale && scale != null ? scale.Snap(NoteAt(q.Y)) : NoteAt(q.Y);
                            PaintRowCell(TimeAt(q.X), rowPitch, step);
                        }
                        lastDragPoint = p;
                        dragTo = paintedNotes.Values.ToList();
                        break;
                    }
                case Drag.Erase:
                    {
                        double dx = p.X - lastDragPoint.X, dy = p.Y - lastDragPoint.Y;
                        int samplesCount = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(dx * dx + dy * dy) / 4.0));
                        for (int s = 1; s <= samplesCount; s++)
                        {
                            double t = s / (double)samplesCount;
                            var q = new Point(lastDragPoint.X + (p.X - lastDragPoint.X) * t, lastDragPoint.Y + (p.Y - lastDragPoint.Y) * t);
                            if (q.X < KeysLeft + KeyColumn) continue;
                            int h = ClipNotes.HitTest(notes, TimeAt(q.X), NoteAt(q.Y));
                            if (h >= 0) erasedIndices.Add(h);
                        }
                        lastDragPoint = p;
                        break;
                    }
            }
            InvalidateVisual();
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            bool macRight = OperatingSystem.IsMacOS() && e.InitialPressMouseButton == MouseButton.Left && e.KeyModifiers.HasFlag(KeyModifiers.Control) && drag == Drag.None;
            if (e.InitialPressMouseButton == MouseButton.Right || macRight)
            {
                ContextMenuRequested?.Invoke(e.GetPosition(this));
                e.Handled = true;
                return;
            }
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

        ClipNote MakeDrawnNote(int start, int dur, int pitch)
        {
            var n = new ClipNote(start, Math.Clamp(dur, ClipNotes.MinDuration, Math.Max(ClipNotes.MinDuration, Length - start)), Math.Clamp(pitch, 0, 127), Math.Clamp(lastVelocity, 1, 127));
            if (samples != null) n = n with { Sample = lastSample > 0 ? lastSample : samples.Default };
            return n;
        }

        void PaintRowCell(int time, int pitch, int step)
        {
            if (time < 0 || time >= Length) return;
            int cellStart = Math.Clamp(ClipNotes.SnapDown(time, step), 0, Math.Max(0, Length - 1));
            var key = (cellStart, pitch);
            if (paintedNotes.ContainsKey(key)) return;
            if (notes.Any(existing => existing.Note == pitch && existing.Time == cellStart)) return;
            int dur = Math.Clamp(step, ClipNotes.MinDuration, Math.Max(ClipNotes.MinDuration, Length - cellStart));
            paintedNotes[key] = MakeDrawnNote(cellStart, dur, pitch);
        }

        void EndDrag(bool commit)
        {
            if (drag == Drag.None) return;
            var mode = drag;
            bool clicked = !dragging && chipDown && commit && mode == Drag.Move;
            chipDown = false;
            drag = Drag.None;
            dragging = false;
            if (keyNote >= 0 && mode is Drag.Key or Drag.Move or Drag.DrawSingle or Drag.DrawRow or Drag.Audition)
                Source.Preview(keyNote, 0, false);
            keyNote = -1;
            var from = dragFrom;
            var to = dragTo;
            dragFrom = null;
            dragTo = null;
            box = null;
            if (mode == Drag.Audition)
            {
                InvalidateVisual();
                return;
            }
            if (mode == Drag.Erase)
            {
                var gone = erasedIndices.OrderBy(i => i).Where(i => i < notes.Count).Select(i => notes[i]).ToList();
                erasedIndices.Clear();
                if (commit && gone.Count > 0) Commit(gone, Array.Empty<ClipNote>());
                else InvalidateVisual();
                return;
            }
            if (mode is Drag.DrawSingle or Drag.DrawRow)
            {
                paintedNotes.Clear();
                if (commit && to != null && to.Count > 0)
                {
                    if (mode == Drag.DrawSingle) lastDuration = to[0].Duration;
                    Commit(Array.Empty<ClipNote>(), to);
                }
                else InvalidateVisual();
                return;
            }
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
            else if (!stepInput && e.KeyModifiers == KeyModifiers.None && TryToolKey(e.Key, out var chosenTool))
            {
                // #371: Keys 1–5 choose a tool; releasing after > 250 ms returns to the previous tool.
                if (heldToolKey != e.Key)
                {
                    heldToolKey = e.Key;
                    toolBeforeHold = tool;
                    toolHoldStart = ClockMs();
                    Tool = chosenTool;
                }
                e.Handled = true;
                return;
            }
            if (HandleKey(e.Key, SessionView.Normalize(e.KeyModifiers)))
                e.Handled = true;
        }

        static bool TryToolKey(Key key, out Detail.RollTool chosen)
        {
            switch (key)
            {
                case Key.D1: chosen = Detail.RollTool.Select; return true;
                case Key.D2: chosen = Detail.RollTool.Draw; return true;
                case Key.D3: chosen = Detail.RollTool.Erase; return true;
                case Key.D4: chosen = Detail.RollTool.Split; return true;
                case Key.D5: chosen = Detail.RollTool.Audition; return true;
                default: chosen = default; return false;
            }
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
                return;
            }
            if (heldToolKey != Key.None && e.Key == heldToolKey)
            {
                long elapsed = ClockMs() - toolHoldStart;
                var prev = toolBeforeHold;
                heldToolKey = Key.None;
                if (elapsed > 250) Tool = prev;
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
            heldToolKey = Key.None;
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
                    if (selected.Count > 0)
                    {
                        selected.Clear();
                        InvalidateVisual();
                        Changed?.Invoke();
                    }
                    else if (tool != Detail.RollTool.Select)
                    {
                        Tool = Detail.RollTool.Select;
                    }
                    break;
                default:
                    return false;
            }
            return true;
        }
    }
}
