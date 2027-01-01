// Fork (docs/specs/studio-mvp.md S5): the Session View's interaction, ported from the WPF view's
// SessionView.Actions.cs: selection, launching, recording, clip edits, drag, keys and menus.
// Engine calls and undo are the WPF view's (SessionLayout, ISession).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Core.Session;
using ReBuzz.Studio.Shell;

namespace ReBuzz.Studio.Views.Session
{
    using Control = Avalonia.Controls.Control;

    internal sealed partial class SessionView
    {
        /// <summary>
        /// The view's keys, as the shortcuts window lists them (ux-overhaul.md §4: one keymap, StudioKeymap), and how the mouse
        /// works here.
        /// </summary>
        internal static string KeyboardHelp =>
            string.Join("\n", Shell.Commands.StudioKeymap.ViewKeys().Where(k => k.Section == "Session").Select(k => k.Keys + "\t" + k.What)) + "\n\n" +
            "Mouse: ▶ launches (hold it for Gate and Repeat clips); click selects and shows the clip in the clip panel; " +
            $"double-click edits a clip or creates one in an empty slot ({ModName}+double-click: its notes in the piano roll); " +
            $"drag a clip to move it within its track (hold {ModName} to copy); right-click for menus and the MIDI Map.\n" +
            "Mixer: drag a fader, pan or send (Shift for fine), use the wheel, double-click to reset.";

        /// <summary>A key of the keymap as the menus show it ("⇧⌫", "Ctrl+D").</summary>
        static string KeyOf(string keys) => Shell.Commands.KeyText.Of(keys);

        static string DeleteKeys => OperatingSystem.IsMacOS() ? "Back" : "Delete";

        // ------------------------------------------------------------------ selection and playing

        internal void Select(int track, int scene)
        {
            selected = (track, scene);
            Focus();                              // commits a marker being typed for the clip shown so far
            FollowClip();
            PublishSelection();
        }

        /// <summary>Fork (ux-overhaul.md P2c): the selected slot's track (its machine), clip (its clip) and scene are the studio's selection.</summary>
        void PublishSelection()
        {
            if (followingSelection || selected is not { } sel) return;
            var machine = headers.FirstOrDefault(h => h.Track == sel.Track)?.Machine;
            if (machine == null) return;
            StudioSelection.For(buzz).Set(machine, CellAt(sel.Track, sel.Scene)?.Clip, this, sel.Scene);
        }

        bool followingSelection;

        /// <summary>
        /// Another view selected a machine: its track is selected here, in the scene already selected, else the scene of the
        /// selected clip's slot, else the first. Nothing moves when the track already is the selected one.
        /// </summary>
        void FollowSelection(object source)
        {
            if (source == this) return;
            var selection = StudioSelection.For(buzz);
            if (selection.Machine is not { } machine || headers.FirstOrDefault(h => h.Machine == machine) is not { } header) return;
            if (selected?.Track == header.Track) return;
            int scene = selected?.Scene ?? 0;
            if (selection.Clip is { } clip && slots.FirstOrDefault(c => c.Track == header.Track && c.Clip == clip) is { } cell) scene = cell.Scene;
            followingSelection = true;
            try
            {
                selected = (header.Track, Math.Clamp(scene, 0, Math.Max(0, sceneCount - 1)));
                FollowClip();
                RefreshState();
            }
            finally
            {
                followingSelection = false;
            }
        }

        SlotCell CellAt(int track, int scene) => slots.FirstOrDefault(c => c.Track == track && c.Scene == scene);

        bool SelectOnLaunch => session is not SessionCore core || core.SelectOnLaunch;

        /// <summary>A press of a slot's launch control (▶, Enter): launches its clip with its settings.</summary>
        internal void LaunchSlot(SlotCell cell)
        {
            if (SelectOnLaunch) Select(cell.Track, cell.Scene);
            if (cell.Sequence == null) return;
            if (cell.Clip != null)
                layout.LaunchClip(cell.Sequence, cell.Clip, 127, cell.Scene);
            else
                session.Stop(cell.Sequence);     // an empty slot works as the track's stop button, as in Live
            RefreshState();
        }

        /// <summary>The release of a slot's launch control (0.5): Gate clips stop, Repeat clips play on.</summary>
        void ReleaseSlot(SlotCell cell)
        {
            if (cell.Sequence != null && cell.Clip != null)
                layout.ReleaseClip(cell.Sequence, cell.Clip);
            RefreshState();
        }

        SlotCell enterHeld;                          // slot launched with Enter, released on key up
        readonly HashSet<Key> keysDown = new HashSet<Key>();     // held keys (Avalonia doesn't flag repeats)

        void OnKeyUp(object sender, KeyEventArgs e)
        {
            keysDown.Remove(e.Key);
            if (e.Source is Visual v && FindParent<TextBox>(v) != null) return;
            if (HandleKeyUp(e.Key))
                e.Handled = true;
        }

        /// <summary>A key released: Enter releases the slot it launched. Returns whether the key was used.</summary>
        internal bool HandleKeyUp(Key key)
        {
            if (key != Key.Enter || enterHeld == null) return false;
            ReleaseHeldKey();
            return true;
        }

        void ReleaseHeldKey()
        {
            var cell = enterHeld;
            enterHeld = null;
            if (cell != null)
                ReleaseSlot(cell);
        }

        internal void LaunchScene(int scene)
        {
            layout.LaunchScene(scene);
            if (SelectOnLaunch) SelectLaunched(-1, scene);
            RefreshState();
        }

        /// <summary>
        /// A slot (or, with track -1, a scene) was launched (0.6, Select on Launch): the
        /// selection follows, a scene keeping the selected track.
        /// </summary>
        internal void SelectLaunched(int track, int scene)
        {
            if (scene < 0 || scene >= sceneCount) return;
            if (track < 0) track = selected?.Track ?? 0;
            if (trackCount == 0)
            {
                selected = (-1, scene);
                FollowClip();
                return;
            }
            if (track < 0 || track >= trackCount) return;
            selected = (track, scene);
            FollowClip();
            PublishSelection();
        }

        void ShowClipPanel()
        {
            if (inspectorLink != null)
            {
                inspectorLink.Open();
                return;
            }
            if (!layout.Ensure().ShowClipPanel)
                layout.SetShowClipPanel(true);
        }

        internal void StopTrack(int track)
        {
            if (layout.SequenceOf(track) is ISequence s)
            {
                layout.StopRecording(s);                     // 0.7: a take recording until stopped gets its length
                session.Stop(s);
            }
            RefreshState();
        }

        /// <summary>
        /// The clip's notes in the piano roll (UX45: the one roll, the detail panel's, which floats from its bar). In a window without a detail panel
        /// the roll opens floated.
        /// </summary>
        internal void EditNotes(ISequence track, IClip clip)
        {
            if (clip == null) return;
            if (TopLevel.GetTopLevel(this) is Shell.MainWindow main && main.Detail != null)
            {
                main.Detail.SetSessionClipContext(true);
                main.ShowPianoRoll();
                Views.ClipView.Edit(clip);
                return;
            }
            Views.Detail.FloatingRoll.Show(TopLevel.GetTopLevel(this) as Window, buzz, clip);
        }

        // ------------------------------------------------------------------ recording (0.7)

        internal void ToggleArm(int track)
        {
            layout.SetArmed(track, !layout.IsArmed(track));
            RefreshState();
        }

        internal void RecordInto(SlotCell cell)
        {
            Select(cell.Track, cell.Scene);
            layout.RecordTake(cell.Track, cell.Scene);
            RefreshState();
        }

        void Capture()
        {
            layout.CaptureMidi(selected?.Scene ?? 0);
            RefreshState();
        }

        void ToggleSessionRecord()
        {
            layout.SetSessionRecord(!layout.IsSessionRecording, selected?.Scene ?? 0);
            RefreshState();
        }

        // The shell's Edit menu and shortcuts (IStudioEditTarget): Undo and Redo are the grid's own history, as on Windows.
        // Fork (ux-overhaul.md §4): Duplicate, Delete and Rename act on the selected slot, as the view's own keys do.

        public bool Duplicate()
        {
            if (selected is not { } at || layout.ClipAt(at.Track, at.Scene) == null) return false;
            DuplicateClip(at.Track, at.Scene);
            return true;
        }

        public bool Delete()
        {
            if (selected is not { } at || layout.ClipAt(at.Track, at.Scene) == null) return false;
            layout.ClearSlot(at.Track, at.Scene);
            return true;
        }

        public bool Rename()
        {
            if (selected is not { } at || layout.ClipAt(at.Track, at.Scene) is not { } clip) return false;
            _ = RenameClip(clip);
            return true;
        }

        public bool Undo()
        {
            if (!layout.UndoStack.CanUndo) return false;
            layout.Undo();
            return true;
        }

        public bool Redo()
        {
            if (!layout.UndoStack.CanRedo) return false;
            layout.Redo();
            return true;
        }

        internal void SlotDoubleClicked(SlotCell cell, KeyModifiers mods)
        {
            Select(cell.Track, cell.Scene);
            var clip = cell.Clip;
            var seq = cell.Sequence;
            if (clip == null)
            {
                clip = CreateClip(cell.Track, cell.Scene);
                if (clip == null) return;
                seq ??= layout.SequenceOf(cell.Track);
            }
            OpenClipEditor(seq, clip);
        }

        /// <summary>Opens any Session clip (audio or note) in the unified bottom Detail ▸ Clip panel.</summary>
        internal void OpenClipEditor(ISequence track, IClip clip)
        {
            if (clip == null) return;
            if (layout.IsAudioClip(clip))
            {
                if (TopLevel.GetTopLevel(this) is Shell.MainWindow main && main.Detail != null)
                    main.Detail.SetSessionClipContext(true);
                if (Audio.AudioClipPage.Opener?.Invoke(clip) == true) return;
            }
            EditNotes(track, clip);
        }

        // ------------------------------------------------------------------ clip edits

        IClip CreateClip(int track, int scene)
        {
            if (layout.ClipAt(track, scene) is { } existing) return existing;
            var made = layout.CreateClip(track, scene);
            if (made != null) Select(track, scene);
            return made;
        }

        /// <summary>Daw-modes.md AR5, §6: the slot's clip becomes a clip on its machine's main lane, after the lane's last clip (shared with the slot; its region from the clip settings).</summary>
        void SendToArrangement(SlotCell cell)
        {
            string why = buzz.Arrangement.Links.SlotToLane(cell.Track, cell.Scene);
            if (why != null) _ = Dialogs.Info(why, "Send to Arrangement");
        }

        void DuplicateClip(int track, int scene)
        {
            if (layout.DuplicateClip(track, scene, out int target) != null)
                Select(track, target);
        }

        async Task RenameClip(IClip clip)
        {
            if (clip == null) return;
            string name = await Prompt("Rename clip", $"New name for clip '{clip.Name}' of {clip.Machine?.Name}", clip.Name);
            if (name == null) return;
            if (!layout.RenameClip(clip, name) && name.Trim() != clip.Name)
                await Dialogs.Info($"'{name.Trim()}' is empty or already used by another clip of {clip.Machine?.Name}.", "Rename clip");
        }

        async Task DeleteClip(IClip clip)
        {
            if (clip == null) return;
            bool arranged = buzz.Song.Sequences.Any(s => s.Events.Values.Any(e => e.Clip == clip));
            if (arranged)
            {
                var answer = await Dialogs.Ask(
                    $"Clip '{clip.Name}' is also used in the arrangement. Deleting it removes it there too, and undo only brings the clip back.\n\nDelete it?",
                    "Delete clip", UserButtons.YesNo, DialogChoices.Delete);
                if (answer != UserAnswer.Yes) return;
            }
            layout.DeleteClip(clip);
        }

        async Task InsertSceneIntoArrangement(int scene)
        {
            int ticksPerBar = Math.Max(1, buzz.TPB * session.BeatsPerBar);
            int length = SceneToArrangement.SceneLength(layout, scene, ticksPerBar);
            int position = buzz.SongCore.PlayPosition / ticksPerBar * ticksPerBar;
            var doc = layout.Ensure();
            string name = scene < doc.Scenes.Count && !string.IsNullOrEmpty(doc.Scenes[scene].Name) ? doc.Scenes[scene].Name : $"scene {scene + 1}";
            var answer = await ArrangementInsertDialog.Ask(name, position / ticksPerBar + 1, length / ticksPerBar);
            if (answer is not { } a) return;
            SceneToArrangement.Insert(buzz, layout, scene, (a.Bar - 1) * ticksPerBar, a.Bars * ticksPerBar, a.Insert);
        }

        /// <summary>Scene tempo (0.5): set when the scene launches.</summary>
        async Task AskSceneTempo(int scene)
        {
            var doc = layout.Ensure();
            if (scene < 0 || scene >= doc.Scenes.Count) return;
            int current = doc.Scenes[scene].Tempo;
            string text = await Prompt("Scene tempo",
                $"Tempo (BPM, 16–500) set when the scene launches, on its launch beat.\nEmpty for none. Now: {buzz.BPM} BPM.",
                current > 0 ? current.ToString() : "");
            if (text == null) return;
            text = text.Trim();
            if (text.Length == 0) { layout.SetSceneTempo(scene, 0); return; }
            if (int.TryParse(text, out int bpm) && bpm >= 16 && bpm <= 500)
                layout.SetSceneTempo(scene, bpm);
            else
                await Dialogs.Info($"'{text}' is not a tempo between 16 and 500.", "Scene tempo");
        }

        /// <summary>Scene time signature (0.5): beats per bar set when the scene launches.</summary>
        async Task AskSceneBeats(int scene)
        {
            var doc = layout.Ensure();
            if (scene < 0 || scene >= doc.Scenes.Count) return;
            int current = doc.Scenes[scene].BeatsPerBar;
            string text = await Prompt("Scene beats per bar",
                "Beats per bar (1–64) set when the scene launches; bars count from there.\nEmpty for none.",
                current > 0 ? current.ToString() : "");
            if (text == null) return;
            text = text.Trim();
            if (text.Length == 0) { layout.SetSceneBeatsPerBar(scene, 0); return; }
            if (int.TryParse(text, out int beats) && beats >= 1 && beats <= 64)
                layout.SetSceneBeatsPerBar(scene, beats);
            else
                await Dialogs.Info($"'{text}' is not a number of beats between 1 and 64.", "Scene beats per bar");
        }

        async Task RenameScene(int scene)
        {
            var doc = layout.Ensure();
            if (scene < 0 || scene >= doc.Scenes.Count) return;
            string name = await Prompt("Rename scene", "Scene name", doc.Scenes[scene].Name);
            if (name != null)
                layout.RenameScene(scene, name);
        }

        /// <summary>A line of text, with a label saying what it is for; null when cancelled. Tests answer through Dialogs.TextResponder.</summary>
        static async Task<string> Prompt(string title, string label, string initial)
        {
            if (Dialogs.TextResponder != null) return Dialogs.TextResponder(title, initial);
            var box = new TextBox { Text = initial ?? "", MinWidth = 280 };
            string result = null;
            var window = ReBuzz.Studio.Shell.Design.StudioDialog.Create(title);
            var ok = ReBuzz.Studio.Shell.Design.StudioDialog.Primary();
            var cancel = ReBuzz.Studio.Shell.Design.StudioDialog.Secondary();
            ok.Click += (s, e) => { result = box.Text; window.Close(); };
            cancel.Click += (s, e) => window.Close();
            // UX16 (shot 335): the title is in the body, in the title font, as every dialog's (StudioDialog.Compose).
            window.Content = ReBuzz.Studio.Shell.Design.StudioDialog.Compose(
                title,
                new Avalonia.Controls.Control[] { new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 }, box },
                ok, cancel);
            window.Opened += (s, e) => { box.Focus(); box.SelectAll(); };
            await ReBuzz.Studio.Shell.Design.StudioDialog.Run(window);
            return result;
        }

        // ------------------------------------------------------------------ drag (move/copy within a track)

        internal void DragOver(SlotCell source, Point position)
        {
            var target = slots.FirstOrDefault(c => c.Track == source.Track && BoundsInView(c).Contains(position));
            dropTarget = target == null || target.Scene == source.Scene ? null : (target.Track, target.Scene);
        }

        internal void EndDrag(SlotCell source, Point? position, bool copy)
        {
            if (position is Point p)
                DragOver(source, p);
            var target = dropTarget;
            dropTarget = null;
            if (target is { } t && layout.MoveSlot(source.Track, source.Scene, t.Scene, copy))
            {
                selected = t;
                PublishSelection();
            }
            RefreshState();
        }

        Rect BoundsInView(Control element)
        {
            var origin = element.TranslatePoint(new Point(0, 0), this) ?? new Point(-1e6, -1e6);
            return new Rect(origin, element.Bounds.Size);
        }

        // ------------------------------------------------------------------ keyboard

        /// <summary>
        /// The view's shortcuts with Control (and Command on macOS) as key bindings of its own.
        /// Avalonia matches key bindings from the focused element up before it raises KeyDown,
        /// so the main window's (Ctrl+Z: the song's undo) would otherwise take them; this way
        /// the view gets its keys first, as the docked WPF view does. Not while typing in a box.
        /// </summary>
        void BindShortcuts()
        {
            var commands = new List<KeyModifiers> { KeyModifiers.Control };
            if (OperatingSystem.IsMacOS()) commands.Add(KeyModifiers.Meta);
            var shortcuts = new (Key Key, KeyModifiers With)[]
            {
                (Key.Z, KeyModifiers.None), (Key.Y, KeyModifiers.None), (Key.Z, KeyModifiers.Shift), (Key.I, KeyModifiers.None),
                (Key.D, KeyModifiers.None), (Key.R, KeyModifiers.None), (Key.M, KeyModifiers.Shift), (Key.M, KeyModifiers.Alt), (Key.Z, KeyModifiers.Alt),
            };
            foreach (var command in commands)
                foreach (var (key, with) in shortcuts)
                {
                    var mods = command | with;
                    KeyBindings.Add(new KeyBinding
                    {
                        Gesture = new KeyGesture(key, mods),
                        Command = new Command(() => HandleKey(key, Normalize(mods)), () => attached && !TypingInBox()),
                    });
                }
        }

        /// <summary>Whether the keys go to a text box (or an open drop-down) in the view.</summary>
        bool TypingInBox()
        {
            var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
            return focused != null && (FindParent<TextBox>(focused) != null || FindParent<ComboBox>(focused) is ComboBox { IsDropDownOpen: true });
        }

        void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Handled) return;
            bool repeat = !keysDown.Add(e.Key);
            if (e.Source is Visual v && (FindParent<TextBox>(v) != null || FindParent<ComboBox>(v) is ComboBox { IsDropDownOpen: true })) return;
            // A focused button takes Enter (and Space) itself: Stop all is pressed from the keyboard, not the selected slot launched.
            if (e.Source is Visual b && e.Key is Key.Enter or Key.Space && FindParent<Button>(b) != null) return;
            var mods = Normalize(e.KeyModifiers);
            // Held keys repeat: a held Enter or scene key launches once (Repeat clips repeat by themselves).
            if (repeat && mods == KeyModifiers.None &&
                (e.Key == Key.Enter && selected != null || e.Key >= Key.D1 && e.Key <= Key.D9 || e.Key >= Key.NumPad1 && e.Key <= Key.NumPad9))
            {
                e.Handled = true;
                return;
            }
            if (HandleKey(e.Key, mods))
                e.Handled = true;
        }

        /// <summary>Runs a keyboard command (Control is Command on macOS); returns whether the key was used.</summary>
        internal bool HandleKey(Key key, KeyModifiers mods)
        {
            bool ctrl = mods == KeyModifiers.Control;
            bool none = mods == KeyModifiers.None;
            var sel = selected;

            if (key == Key.Escape && midi?.IsLearning == true) { midi.CancelLearn(); return true; }

            if (none && key is Key.Left or Key.Right or Key.Up or Key.Down)
            {
                MoveSelection(key);
                return true;
            }
            if (none && key == Key.Space)
            {
                // The main window takes Space first in every view (TransportKeys); the same command.
                TransportCommands.TogglePlaying(buzz);
                return true;
            }
            if (none && (key >= Key.D1 && key <= Key.D9 || key >= Key.NumPad1 && key <= Key.NumPad9))
            {
                LaunchScene(key >= Key.NumPad1 ? key - Key.NumPad1 : key - Key.D1);
                return true;
            }
            if (mods == (KeyModifiers.Control | KeyModifiers.Alt) && key == Key.M) { ToggleMixer(); return true; }
            if (mods == (KeyModifiers.Control | KeyModifiers.Alt) && key == Key.Z) { UndoLaunch(); return true; }
            if (ctrl && key == Key.Z) { layout.Undo(); return true; }
            if ((ctrl && key == Key.Y) || (mods == (KeyModifiers.Control | KeyModifiers.Shift) && key == Key.Z)) { layout.Redo(); return true; }
            if (ctrl && key == Key.I)
            {
                layout.InsertScene(sel is { } s ? s.Scene + 1 : layout.SceneCount);
                return true;
            }

            if (sel is not { } at) return false;
            var clip = layout.ClipAt(at.Track, at.Scene);

            if (none && key == Key.Enter)
            {
                ReleaseHeldKey();
                if (CellAt(at.Track, at.Scene) is SlotCell cell)
                {
                    LaunchSlot(cell);
                    enterHeld = cell.Clip != null ? cell : null;
                }
                return true;
            }
            // Fork (ux-overhaul.md §4): ⌫ deletes in every view: here the clip leaves its slot (⌫ stopped the track; Enter on an
            // empty slot, its ■, or the track menu do that); ⇧⌫ deletes its clip, after asking.
            if (none && key is Key.Back or Key.Delete) { layout.ClearSlot(at.Track, at.Scene); return true; }
            if (mods == KeyModifiers.Shift && key is Key.Back or Key.Delete) { _ = DeleteClip(clip); return true; }
            if (mods == (KeyModifiers.Control | KeyModifiers.Shift) && key == Key.M) { CreateClip(at.Track, at.Scene); return true; }
            if (ctrl && key == Key.D) { DuplicateClip(at.Track, at.Scene); return true; }
            if ((none && key == Key.F2) || (ctrl && key == Key.R)) { _ = RenameClip(clip); return true; }
            return false;
        }

        void MoveSelection(Key key)
        {
            // Over the shown tracks: folded group members are skipped.
            var visible = VisibleTracks();
            if (visible.Count == 0 || sceneCount == 0) return;
            int i = selected is { } cur ? visible.IndexOf(cur.Track) : -1;
            int s = selected?.Scene ?? 0;
            if (i < 0)
            {
                i = 0;
            }
            else
            {
                if (key == Key.Left) i--;
                else if (key == Key.Right) i++;
                else if (key == Key.Up) s--;
                else if (key == Key.Down) s++;
            }
            selected = (visible[Math.Clamp(i, 0, visible.Count - 1)], Math.Clamp(s, 0, sceneCount - 1));
            if (CellAt(selected.Value.Track, selected.Value.Scene) is SlotCell cell)
                cell.BringIntoView();
            RefreshState();
            PublishSelection();
        }

        static T FindParent<T>(Visual v) where T : class
        {
            while (v != null && v is not T)
                v = v.GetVisualParent();
            return v as T;
        }

        // ------------------------------------------------------------------ menus

        /// <summary>The menu opened last (tests pick its items).</summary>
        internal ContextMenu LastMenu { get; private set; }

        /// <summary>
        /// A clip's or an empty slot's menu (UX42, A-039). The words are Title Case; the Tags are the names the tests and the shots look the items up by.
        /// At most 16 rows: the clip's MIDI commands are one submenu, the choice of another clip of the track is one.
        /// </summary>
        internal void ShowSlotMenu(SlotCell cell)
        {
            Select(cell.Track, cell.Scene);
            var menu = new ContextMenu();
            var clip = cell.Clip;
            var machine = cell.Sequence?.Machine;

            if (clip != null)
            {
                bool audio = layout.IsAudioClip(clip);
                menu.Items.Add(Item("Launch", () => LaunchSlot(cell), KeyOf("Enter")));
                menu.Items.Add(Item("Edit Clip", () => OpenClipEditor(cell.Sequence, clip), tag: "Edit clip"));
                menu.Items.Add(Item("Clip Settings", ShowClipPanel, tag: "Clip settings"));
                menu.Items.Add(Item("Rename…", () => _ = RenameClip(clip), KeyOf("Cmd+R")));
                menu.Items.Add(Item("Duplicate", () => DuplicateClip(cell.Track, cell.Scene), KeyOf("Cmd+D")));
                menu.Items.Add(Item("Send to Arrangement", () => SendToArrangement(cell), null, () => buzz.Arrangement != null));
                if (audio)
                {
                    menu.Items.Add(Item("Separate Stems…", () => _ = ReBuzz.Studio.Shell.StemFlow.SeparateClip(clip), tag: "Separate stems"));
                    menu.Items.Add(ReBuzz.Studio.Shell.AutoWarpFlow.Menu(() => new[] { clip }));     // Fork (neo-audio.md, AW5)
                    menu.Items.Add(ReBuzz.Studio.Shell.ConvertFlow.Menu(() => clip));   // Fork (docs/specs/pitch.md section 9)
                    menu.Items.Add(ReBuzz.Studio.Shell.SliceFlow.Menu(() => clip));     // Fork (docs/specs/audio-to-midi.md, SL1)
                }
                menu.Items.Add(ColorMenu("Color", ClipColors.Get(clip), i => layout.SetClipColor(clip, i), MachineColourName, "Colour"));   // wording-ok: the Tag is the name the tests look the item up by
                int notes = layout.RecordedNoteCount(clip);
                if (notes > 0)
                    menu.Items.Add(Item($"Clear Recorded Notes ({notes})", () => layout.ClearRecordedNotes(clip)));
                int moves = layout.RecordedAutomationCount(clip);
                if (moves > 0)
                    menu.Items.Add(Item($"Clear Recorded Automation ({moves})", () => layout.ClearRecordedAutomation(clip)));
            }
            else
            {
                menu.Items.Add(Item("Create Clip", () => CreateClip(cell.Track, cell.Scene), KeyOf("Shift+Cmd+M"), () => machine != null, "Create clip"));
                menu.Items.Add(Item("Record a Take Here", () => RecordInto(cell), null, () => layout.IsArmed(cell.Track), "Record a take here"));
            }

            menu.Items.Add(new Separator());
            if (machine != null)
            {
                var assign = new MenuItem { Header = $"Use Another Clip of {machine.Name}", Tag = "Assign clip" };
                foreach (var p in machine.Clips.ToList())
                {
                    var choice = p;
                    assign.Items.Add(new MenuItem
                    {
                        Header = choice.Name,
                        Tag = choice.Name,
                        ToggleType = MenuItemToggleType.CheckBox,
                        IsChecked = choice == clip,
                        Command = new Command(() => layout.SetSlot(cell.Track, cell.Scene, choice))
                    });
                }
                if (assign.Items.Count == 0)
                    assign.Items.Add(new MenuItem { Header = "This Machine Has No Clips", IsEnabled = false });
                menu.Items.Add(assign);
            }
            AddMidiItems(menu, SessionTarget.Slot, cell.Track, cell.Scene);
            if (clip != null)
            {
                menu.Items.Add(new Separator());
                menu.Items.Add(Item("Remove from Slot", () => layout.ClearSlot(cell.Track, cell.Scene), KeyOf(DeleteKeys), tag: "Remove from slot"));
                menu.Items.Add(Item("Delete Clip…", () => _ = DeleteClip(clip), KeyOf("Shift+" + DeleteKeys), tag: "Delete clip…"));
            }
            OpenMenu(menu, cell);
        }

        static string ClipCellFollow(SessionDocument.FollowSettings f) => SlotCell.FollowSummary(f, false);

        internal void ShowSceneMenu(SceneCell cell)
        {
            var doc = layout.Ensure();
            int scene = cell.Scene;
            var menu = new ContextMenu();
            menu.Items.Add(Item("Launch Scene", () => LaunchScene(scene), scene < 9 ? (scene + 1).ToString() : null, tag: "Launch scene"));
            menu.Items.Add(Item("Rename…", () => _ = RenameScene(scene)));
            menu.Items.Add(ColorMenu("Color", scene < doc.Scenes.Count ? doc.Scenes[scene].ColorIndex : -1, i => layout.SetSceneColor(scene, i), tag: "Colour"));   // wording-ok: the Tag is the name the tests look the item up by
            var info = scene < doc.Scenes.Count ? doc.Scenes[scene] : null;
            menu.Items.Add(Item(info?.Tempo > 0 ? $"Tempo… ({info.Tempo}\u00A0BPM)" : "Tempo…", () => _ = AskSceneTempo(scene), tag: "Tempo…"));
            menu.Items.Add(Item(info?.BeatsPerBar > 0 ? $"Beats per Bar… ({info.BeatsPerBar})" : "Beats per Bar…", () => _ = AskSceneBeats(scene), tag: "Beats per bar…"));
            menu.Items.Add(Item(info?.Follow?.On == true ? $"Follow Action… ({ClipCellFollow(info.Follow)})" : "Follow Action…", () =>
            {
                Select(selected?.Track ?? 0, scene);
                ShowClipPanel();
            }, tag: "Follow action…"));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Insert Scene Above", () => layout.InsertScene(scene), tag: "Insert scene above"));
            menu.Items.Add(Item("Insert Scene Below", () => layout.InsertScene(scene + 1), KeyOf("Cmd+I"), tag: "Insert scene below"));
            menu.Items.Add(Item("Duplicate Scene", () => layout.DuplicateScene(scene), tag: "Duplicate scene"));
            menu.Items.Add(Item("Delete Scene", () => layout.RemoveScene(scene), tag: "Delete scene"));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Insert into Arrangement…", () => _ = InsertSceneIntoArrangement(scene), null,
                () => doc.SceneSlots(scene).Any(), "Insert into arrangement…"));
            menu.Items.Add(new Separator());
            AddMidiItems(menu, SessionTarget.Scene, 0, scene);
            OpenMenu(menu, cell);
        }

        internal void ShowTrackMenu(TrackHeader header)
        {
            var doc = layout.Ensure();
            int track = header.Track;
            var menu = new ContextMenu();
            var machine = header.Machine;
            if (machine != null)
            {
                menu.Items.Add(Item("Open Device Window", () => buzz.UiHost?.OpenGui(machine, null), KeyOf(OperatingSystem.IsMacOS() ? "Alt+Cmd+O" : "Ctrl+Alt+O"), tag: "Open device window"));
                menu.Items.Add(new Separator());
            }
            menu.Items.Add(ColorMenu("Track Color", track < doc.Tracks.Count ? doc.Tracks[track].ColorIndex : -1, i => layout.SetTrackColor(track, i), MachineColourName, "Track colour"));   // wording-ok: the Tag is the name the tests look the item up by
            if (machine != null)
            {
                // The track is its machine's sequence: renaming it renames the machine (undoable).
                menu.Items.Add(Item("Rename…", () => ReBuzz.Studio.Views.Machines.MachineEdits.Rename(machine)));
                menu.Items.Add(Check("Arm", layout.IsArmed(track), () => ToggleArm(track),
                    "Arm for recording: MIDI you play goes to this track's machine and is recorded (the header's ●)"));
                menu.Items.Add(Item("Stop Clips", () => StopTrack(track), tag: "Stop clips"));
                menu.Items.Add(Item("Curve on Clips…", () => ChooseCurve(header), tag: "Curve on clips"));      // #371: the header's ∿, also while the mixer hides it
                menu.Items.Add(new Separator());
                menu.Items.Add(Check("Mute", machine.IsMuted, () => machine.IsMuted = !machine.IsMuted));
                menu.Items.Add(Check("Solo", machine.IsSoloed, () => machine.IsSoloed = !machine.IsSoloed));
                menu.Items.Add(new Separator());
                var remove = Item("Remove Track", () => RemoveTrack(track), tag: "Remove track");
                ToolTip.SetTip(remove, "Removes the machine's track (its sequence, with its arrangement) from the song; the machine stays.\nEdit ▸ Undo brings it back.");
                menu.Items.Add(remove);
            }
            OpenMenu(menu, header);
        }

        /// <summary>Removes a track: its sequence, as the Sequence View's Delete Track does (one step of the song's undo).</summary>
        void RemoveTrack(int track)
        {
            var seq = layout.SequenceOf(track);
            if (seq?.Machine == null) return;
            buzz.SongCore.ActionStack.Do(new global::ReBuzz.Core.DeleteTrackAction(seq));
        }

        void ShowMidiOnlyMenu(Control anchor, SessionTarget target, int track, int scene, string what)
        {
            var menu = new ContextMenu();
            menu.Items.Add(new MenuItem { Header = what, IsEnabled = false });
            AddMidiItems(menu, target, track, scene);
            OpenMenu(menu, anchor);
        }

        /// <summary>The submenu a menu's MIDI commands live in (a path through it may leave it out, see <see cref="ClickMenuItem"/>).</summary>
        const string MidiMapTag = "MIDI Map";

        /// <summary>"MIDI Map ▸ Learn… / Clear Mapping" for one target (UX42, A-039): one row in a menu, whatever the target.</summary>
        void AddMidiItems(ContextMenu menu, SessionTarget target, int track, int scene)
        {
            if (midi == null) return;
            var binding = midi.FindBinding(target, track, scene);
            var map = new MenuItem { Header = "MIDI Map", Tag = MidiMapTag };
            map.Items.Add(Item("Map to a Controller…", () => midi.BeginLearn(target, track, scene), tag: "MIDI learn…")); // wording-ok: the item's name for the tests
            map.Items.Add(Item(binding is MidiBinding b ? $"Clear Mapping ({b.Control})" : "Clear Mapping",
                () => midi.Unbind(target, track, scene), null, () => binding != null, tag: "Clear MIDI mapping"));
            menu.Items.Add(map);
        }

        void NewAudioTrackMade(IMachine machine)
        {
            if (machine == null) return;
            int track = layout.FirstTrackOf(machine);
            if (track >= 0) Select(track, selected?.Scene ?? 0);
        }

        void ShowAddTrackMenu(Control anchor)
        {
            var menu = new ContextMenu();
            // Neo Audio (docs/specs/neo-audio.md): an audio track; drop audio on its slots, or import into one.
            menu.Items.Add(Item("New Audio Track", () => NewAudioTrackMade(layout.NewAudioTrack()), null, () => layout.CanMakeAudioTracks, tag: "New audio track"));
            menu.Items.Add(Item("New Resampling Track (Records the Master)", () => NewAudioTrackMade(layout.NewResamplingTrack()), null, () => layout.CanMakeAudioTracks, tag: "New resampling track"));
            menu.Items.Add(new Separator());
            // UX42 (A-038): a heading, then the machines that have no track (never the Master).
            menu.Items.Add(new MenuItem { Header = "Add a Track for", IsEnabled = false, Tag = "heading" });
            var machines = layout.MachinesWithoutTrack().ToList();
            foreach (var m in machines)
            {
                var machine = m;
                menu.Items.Add(Item(machine.Name, () => layout.AddTrackFor(machine)));
            }
            if (machines.Count == 0)
                menu.Items.Add(new MenuItem { Header = "Every Machine Already Has a Track", IsEnabled = false });
            OpenMenu(menu, anchor);
        }

        /// <summary>
        /// ⚙, the Session Options (UX42, A-040, D8): the song's and the session's settings, each with a line of help under its name. The view toggle that was
        /// here (Show Mixer) is the toolbar's Mixer button; the MIDI commands are one submenu, MIDI Map ▸.
        /// </summary>
        internal void ShowSettingsMenu(Control anchor)
        {
            var doc = layout.Ensure();
            var menu = new ContextMenu();
            menu.Items.Add(new MenuItem { Header = "Session Options", IsEnabled = false, Tag = "heading" });

            // #371: what the view's own bar had.
            string last = (session as SessionCore)?.LastLaunch;
            menu.Items.Add(Described(Item("Undo the Last Launch", UndoLaunch, null, () => last != null, "Undo launch"), "Undo the Last Launch",
                last == null ? $"Nothing launched yet ({ModName}+Alt+Z)." : $"{last} ({ModName}+Alt+Z). The tracks play on what they played before, in step."));
            menu.Items.Add(Described(Check("Follow Actions", doc.FollowActionsEnabled, () => layout.SetFollowActionsEnabled(!(layout.Document?.FollowActionsEnabled ?? true)),
                "On: clips and scenes launch the next one at their follow time. Set them in the clip's settings.", "Follow"), "Follow Actions", "Clips and scenes launch the next one."));
            // "Show Mixer" is not here: the bottom line's Mixer switch is the toggle.
            menu.Items.Add(Described(Check("Show Inputs", doc.ShowMixer && doc.ShowIO, ToggleIO,
                "Each track's inputs under its mixer strip: Audio From, MIDI From, channel, Monitor and the input meter", "Inputs"), "Show Inputs", "Audio From, MIDI From, Monitor and the input meter."));
            menu.Items.Add(new Separator());

            var length = Described(new MenuItem { Tag = "New clip length" }, "New Clip Length", "How long a clip you create is.");
            foreach (int bars in new[] { 1, 2, 4, 8 })
            {
                int b = bars;
                length.Items.Add(Check(b == 1 ? "1 Bar" : $"{b} Bars", doc.ClipBars == b, () => layout.SetClipBars(b), tag: b == 1 ? "1 bar" : $"{b} bars"));
            }
            menu.Items.Add(length);

            // 0.7: recording.
            var takeLength = Described(new MenuItem { Tag = "Record length" }, "Record Length", "How long a take records before it stops.");
            foreach (int bars in new[] { 0, 1, 2, 4, 8 })
            {
                int b = bars;
                takeLength.Items.Add(Check(b == 0 ? "Until Stopped" : b == 1 ? "1 Bar" : $"{b} Bars", doc.RecordBars == b, () => layout.SetRecordBars(b), tag: b == 0 ? "Until stopped" : b == 1 ? "1 bar" : $"{b} bars"));
            }
            menu.Items.Add(takeLength);
            var countIn = Described(new MenuItem { Tag = "Count-in" }, "Count-In", "Bars of click before a take starts.");
            foreach (int bars in new[] { 0, 1, 2 })
            {
                int b = bars;
                countIn.Items.Add(Check(b == 0 ? "None" : b == 1 ? "1 Bar" : $"{b} Bars", doc.CountInBars == b, () => layout.SetCountInBars(b), tag: b == 0 ? "None" : b == 1 ? "1 bar" : $"{b} bars"));
            }
            menu.Items.Add(countIn);
            menu.Items.Add(Described(Check("Scenes Stop Other Clips", doc.ScenesStopOtherClips, () => layout.SetScenesStopOtherClips(!doc.ScenesStopOtherClips),
                "On: launching a scene also stops the tracks it has no clip for (as if its empty slots\n" +
                "had stop buttons). Off: those tracks play on. Saved with the song.", "Scenes stop other clips"), "Scenes Stop Other Clips", "A scene also stops the tracks it has no clip for."));
            if (session is SessionCore core)
            {
                menu.Items.Add(Described(Check("Select on Launch", core.SelectOnLaunch, () => core.SetSelectOnLaunch(!core.SelectOnLaunch),
                    "On: launching a clip or scene (mouse, keys or MIDI) selects it and shows it in the clip panel.", "Select on launch"), "Select on Launch", "Launching a clip or a scene selects it."));
                double ms = buzz.OutputLatencySamples * 1000.0 / Math.Max(1, ReBuzzCore.masterInfo.SamplesPerSec);
                menu.Items.Add(Described(Check("Time Launches to What You Hear",
                    core.LatencyCompensation, () => core.SetLatencyCompensation(!core.LatencyCompensation),
                    "On: a launch pressed just before a beat or bar line, as you hear it, lands on that line, even if\n" +
                    "the engine has already rendered past it (the clip starts in step, skipping what already played).\n" +
                    "Off: launches wait for the next line after what the engine has rendered.", tag: "Time launches to what you hear"),
                    "Time Launches to What You Hear", ms > 0 ? $"A launch just before a beat lands on it ({ms:F0}\u00A0ms latency)." : "A launch just before a beat lands on it."));
            }
            menu.Items.Add(new Separator());
            var routing = new ContextMenu();
            AddSyncMenu(routing);
            AddControllersMenu(routing);
            AddMixerMenuItems(routing, doc);
            foreach (var (tag, title, help) in new[]
            {
                ("Sync", (string)null, "Tempo sync over the network and MIDI clock, in and out."),
                ("Controllers", "Controllers", "Pads and lights of a control surface."),
                ("Return tracks", "Return Tracks", "Effects that tracks send to."),
                ("Cue output", "Cue Output", "Where the Cue buttons play to."),
            })
            {
                var item = routing.Items.OfType<MenuItem>().FirstOrDefault(i => i.Tag as string == tag);
                if (item == null) continue;
                routing.Items.Remove(item);
                Described(item, title ?? (item.Header as string ?? tag), help);
                menu.Items.Add(item);
            }

            if (midi != null)
            {
                menu.Items.Add(new Separator());
                var map = Described(new MenuItem { Tag = MidiMapTag }, "MIDI Map", "Map a controller to the session's own controls.");
                map.Items.Add(Item("Map Play/Stop…", () => midi.BeginLearn(SessionTarget.Transport, 0, 0), tag: "MIDI learn play/stop"));         // wording-ok: the items' names for the tests
                map.Items.Add(Item("Map Launch Quantization…", () => midi.BeginLearn(SessionTarget.Quantization, 0, 0), tag: "MIDI learn launch quantization"));   // wording-ok: the Tag is the name the tests look the item up by
                var move = new MenuItem { Header = "Map Note Grid Moves", IsEnabled = midi.ActiveMap?.Grid != null };
                move.Items.Add(Item("Up…", () => midi.BeginLearn(SessionTarget.GridUp, 0, 0), tag: "Up"));
                move.Items.Add(Item("Down…", () => midi.BeginLearn(SessionTarget.GridDown, 0, 0), tag: "Down"));
                move.Items.Add(Item("Left…", () => midi.BeginLearn(SessionTarget.GridLeft, 0, 0), tag: "Left"));
                move.Items.Add(Item("Right…", () => midi.BeginLearn(SessionTarget.GridRight, 0, 0), tag: "Right"));
                map.Items.Add(move);
                var perform = new MenuItem { Header = "Map Performance Controls" };
                perform.Items.Add(Item("Undo the Last Launch…", () => midi.BeginLearn(SessionTarget.UndoLaunch, 0, 0), tag: "Undo the last launch"));
                perform.Items.Add(Item("Follow Actions On/Off…", () => midi.BeginLearn(SessionTarget.FollowActions, 0, 0), tag: "Follow actions on/off"));
                perform.Items.Add(Item("Tap Tempo…", () => midi.BeginLearn(SessionTarget.TapTempo, 0, 0), tag: "Tap tempo"));
                perform.Items.Add(Item("Nudge Down (Hold)…", () => midi.BeginLearn(SessionTarget.NudgeDown, 0, 0), tag: "Nudge down (hold)"));
                perform.Items.Add(Item("Nudge Up (Hold)…", () => midi.BeginLearn(SessionTarget.NudgeUp, 0, 0), tag: "Nudge up (hold)"));
                perform.Items.Add(Item("Crossfader (a Knob or Fader)…", () => midi.BeginLearn(SessionTarget.Crossfader, 0, 0), tag: "Crossfader (a knob or fader)"));
                map.Items.Add(perform);
                map.Items.Add(new Separator());
                map.Items.Add(Check("Store Mapping in This Song", midi.UsesSongMap, () => midi.SetUseSongMap(!midi.UsesSongMap),
                    "On: this song keeps its own mapping, used instead of yours when it's open.\nOff: the song uses your mapping (shared by all songs).", "Store MIDI mapping in this song"));
                map.Items.Add(Item("Clear All Mappings", () => midi.ClearAll(), null, () => midi.ActiveMap?.IsEmpty == false, "Clear all MIDI mappings"));
                menu.Items.Add(map);
            }

            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Keyboard Shortcuts…", () => Shell.Commands.ShortcutsWindow.Open(TopLevel.GetTopLevel(this) as Window).Search = "Session", tag: "Keyboard shortcuts…"));
            OpenMenu(menu, anchor);
        }

        /// <summary>A menu entry with a line of help under its name (the Session Options).</summary>
        static MenuItem Described(MenuItem item, string title, string help)
        {
            var column = new StackPanel { Spacing = 1 };
            column.Children.Add(new TextBlock { Text = title });
            column.Children.Add(new TextBlock { Text = help, FontSize = 11, Foreground = SessionPalette.DimText });
            item.Header = column;
            Avalonia.Automation.AutomationProperties.SetName(item, title);
            return item;
        }

        /// <summary>Control surfaces (0.8, ported in S7): the controllers the MIDI ports offer, on or off.</summary>
        void AddControllersMenu(ContextMenu menu)
        {
            var controllers = buzz.SessionControllers;
            if (controllers == null) return;
            var item = new MenuItem { Header = "Controllers", Tag = "Controllers" };
            var available = controllers.Available();
            foreach (var candidate in available)
            {
                var script = candidate.Script;
                bool on = controllers.Wanted.Contains(script.Name);
                bool connected = controllers.IsConnected(script.Name);
                item.Items.Add(Check($"{script.Name} ({candidate.InputName})" + (on && !connected ? " (not answering)" : ""), on, () =>
                {
                    if (on) controllers.TurnOff(script);
                    else
                    {
                        string problem = controllers.TurnOn(script);
                        if (problem != null) _ = Dialogs.Info(problem, script.Name);
                    }
                    RefreshState();
                },
                "On: its pads launch the slots in its session ring (the red box), its lights follow the session.\n" +
                "Its MIDI ports are then its own: leave them off in Preferences ▸ MIDI.", tag: script.Name));
            }
            foreach (var name in controllers.Wanted.Where(n => available.All(a => a.Script.Name != n)).ToList())
            {
                var script = controllers.Scripts.FirstOrDefault(s => s.Name == name);
                if (script == null) continue;
                item.Items.Add(Check($"{name} (offline)", true, () => controllers.TurnOff(script), tag: name));
            }
            if (item.Items.Count == 0)
            {
                var none = new MenuItem { Header = "No Controller Found", Tag = "No controller found", IsEnabled = false };
                ToolTip.SetTip(none, "Known: " + string.Join(", ", controllers.Scripts.Select(s => s.Name)) +
                                     ".\nMore can be added as scripts (.dll) in the Controllers folder next to " + Product.Name + ".");
                item.Items.Add(none);
            }
            foreach (var problem in controllers.ScriptProblems)
                item.Items.Add(new MenuItem { Header = "Script Not Loaded: " + problem, IsEnabled = false });
            menu.Items.Add(item);
        }

        /// <summary>Sync (0.8, ported in S7): tempo sync over the network, MIDI clock in and out. Preferences ▸ Sync has them too.</summary>
        void AddSyncMenu(ContextMenu menu)
        {
            var sync = buzz.SessionSync;
            if (sync == null) return;
            var item = new MenuItem { Header = sync.Status.Length > 0 ? $"Sync ({sync.Status})" : "Sync", Tag = "Sync" };
            void Report(string title)
            {
                if (sync.Problem != null) _ = Dialogs.Info(sync.Problem, title);
                RefreshState();
            }
            item.Items.Add(Check(!sync.LinkEnabled ? "Tempo Sync over the Network" : sync.LinkPeers > 0 ? $"Tempo Sync over the Network ({sync.LinkPeers} peer{(sync.LinkPeers == 1 ? "" : "s")})" : "Tempo Sync over the Network (No Peers Yet)",
                sync.LinkEnabled, () => { sync.SetLink(!sync.LinkEnabled); Report("Tempo Sync over the Network"); },
                "On: tempo and bar phase follow the other apps on the network that sync tempo; alone, they follow the session.\n" +
                "A start waits for the next shared bar line, so it lands in step. Runs in a helper program.", tag: "Tempo sync"));
            var startStop = Check("Share Start and Stop", sync.LinkStartStop, () => sync.SetLinkStartStop(!sync.LinkStartStop),
                "On: play and stop are shared with the other apps that have it on too.", "Share start and stop");
            startStop.IsEnabled = sync.LinkEnabled;
            item.Items.Add(startStop);
            item.Items.Add(new Separator());
            item.Items.Add(Check("Follow MIDI Clock In", sync.FollowMidiClock, () => { sync.SetFollowMidiClock(!sync.FollowMidiClock); Report("MIDI clock in"); },
                "On: tempo and beat follow the MIDI clock coming in (any open MIDI input), and so do Start, Continue and Stop.\n" +
                "Turns tempo sync over the network off.", "Follow MIDI clock in"));
            var outs = new MenuItem { Header = "Send MIDI Clock to", Tag = "Send MIDI clock to" };
            var open = sync.Outputs;
            foreach (var (_, name) in open)
            {
                string device = name;
                bool on = sync.ClockOutNames.Contains(device);
                outs.Items.Add(Check(device, on, () => sync.SetClockOut(device, !on)));
            }
            foreach (var missing in sync.ClockOutNames.Where(n => open.All(o => o.Name != n)).ToList())
                outs.Items.Add(Check($"{missing} (not open)", true, () => sync.SetClockOut(missing, false), tag: missing));
            if (outs.Items.Count == 0)
                outs.Items.Add(new MenuItem { Header = "No MIDI Outputs Open (Preferences ▸ MIDI)", IsEnabled = false });
            item.Items.Add(outs);
            menu.Items.Add(new Separator());
            menu.Items.Add(item);
        }

        /// <summary>The no-colour entry of a clip's or a track's menu (P3h): its machine's identity colour is what shows.</summary>
        const string MachineColourName = "Machine's Color";

        MenuItem ColorMenu(string header, int current, Action<int> set, string none = "None", string tag = null)
        {
            var item = new MenuItem { Header = header, Tag = tag ?? header };
            item.Items.Add(Check(none, current < 0, () => set(-1)));
            // Fork (ux-overhaul.md §3.1): the state colours aren't offered (a colour in use stays, ticked).
            int count = SessionPalette.ColorChoices.Length;
            foreach (var (index, name, colour) in SessionPalette.OfferedColours(current))
            {
                var choice = Check(name, current >= 0 && current % count == index, () => set(index));
                choice.Icon = new Border { Width = 14, Height = 14, Background = SessionPalette.BrushOf(colour) };
                item.Items.Add(choice);
            }
            return item;
        }

        /// <summary>
        /// A menu command. Its Tag is its name (what tests look for); a gesture shows on the right,
        /// as text, since some are mouse gestures.
        /// </summary>
        static MenuItem Item(string header, Action action, string gesture = null, Func<bool> canExecute = null, string tag = null)
        {
            object content = header;
            if (gesture != null)
            {
                var row = new DockPanel { LastChildFill = true };
                var g = new TextBlock { Text = gesture, Foreground = SessionPalette.DimText, Margin = new Thickness(24, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(g, Dock.Right);
                row.Children.Add(g);
                row.Children.Add(new TextBlock { Text = header, VerticalAlignment = VerticalAlignment.Center });
                content = row;
            }
            return new MenuItem { Header = content, Tag = tag ?? header, Command = new Command(action, canExecute) };
        }

        static MenuItem Check(string header, bool isChecked, Action action, string tip = null, string tag = null)
        {
            var item = new MenuItem
            {
                Header = header,
                Tag = tag ?? header,
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = isChecked,
                Command = new Command(action),
            };
            if (tip != null) ToolTip.SetTip(item, tip);
            return item;
        }

        void OpenMenu(ContextMenu menu, Control anchor)
        {
            // One menu at a time: the one before it goes, with any submenu (a flyout) it had open (UX42).
            if (LastMenu is { IsOpen: true } before && before != menu) before.Close();
            LastMenu = menu;
            menu.Placement = PlacementMode.Bottom;
            menu.Open(anchor);
        }

        /// <summary>The item Tagged <paramref name="name"/> in <paramref name="items"/>, or in the MIDI Map submenu among them (a path may leave that grouping out).</summary>
        static MenuItem FindItem(IEnumerable<object> items, string name)
        {
            var all = items?.OfType<MenuItem>().ToList();
            if (all == null) return null;
            return all.FirstOrDefault(i => i.Tag as string == name)
                ?? all.Where(i => i.Tag as string == MidiMapTag).Select(i => FindItem(i.Items, name)).FirstOrDefault(i => i != null);
        }

        /// <summary>Runs the item of <see cref="LastMenu"/> named <paramref name="path"/> ("Colour/Red"), as a click would; false when it is missing or disabled.</summary>
        internal bool ClickMenuItem(string path)
        {
            IEnumerable<object> items = LastMenu?.Items;
            MenuItem item = null;
            foreach (var name in path.Split('/'))
            {
                item = FindItem(items, name);
                if (item == null) return false;
                items = item.Items;
            }
            if (item?.Command == null || !item.Command.CanExecute(null)) return false;
            LastMenu.Close();
            item.Command.Execute(null);
            return true;
        }
    }
}
