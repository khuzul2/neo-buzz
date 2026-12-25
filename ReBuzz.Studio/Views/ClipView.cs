// Fork (docs/specs/studio-mvp.md S6): the Clip tab. As ReBuzz's WPF EditorView does, it shows the
// clip editor machine's control for the machine and clip chosen: the Modern Pattern Editor's
// Avalonia view, which the engine gets from the editor machine (ClipEditorControl). A machine
// chooser and a clip chooser sit above it. Other views pick what it shows with Edit(clip) or
// Edit(machine); the engine tells it when the clip changes (SetClipEditorClip).

using ReBuzz.Studio.Shell.Design;
using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Studio.Shell;
using NeoBuzz.Editor;

namespace ReBuzz.Studio.Views
{
    using Control = Avalonia.Controls.Control;

    internal sealed class ClipView : IStudioView
    {
        public string Title => "Clip";

        public Control Create(StudioHost host) => new ClipPage(host);

        /// <summary>The page shown (the last one made), or null.</summary>
        public static ClipPage Page { get; internal set; }

        /// <summary>Shows a clip in its machine's editor, on the Clip tab (for the machine and sequence views).</summary>
        public static void Edit(IClip clip) => Page?.Edit(clip);

        /// <summary>Shows a machine's clips (the one its editor shows, else its first), on the Clip tab.</summary>
        public static void Edit(IMachine machine) => Page?.Edit(machine);

        /// <summary>Brings the Clip tab to the front, with the keyboard on the editor, showing what it showed.</summary>
        public static void Show() => Page?.Activate();

        /// <summary>The clip shown changed (null: none).</summary>
        public static event Action<IClip> ClipShown;

        internal static void RaiseClipShown(IClip p) => ClipShown?.Invoke(p);
    }

    /// <summary>
    /// The Clip tab's content: the choosers, and the editor's control below them. The shell's Edit
    /// menu and its Undo and Redo keys reach the editor's own undo stack and clipboard through it.
    /// </summary>
    internal sealed class ClipPage : DockPanel, IStudioEditTarget
    {
        readonly ReBuzzCore core;
        readonly ComboBox machineBox = new ComboBox { Width = 180, Margin = new Thickness(4, 2, 12, 2) };
        readonly ComboBox clipBox = new ComboBox { Width = 120, Margin = new Thickness(4, 2) };
        readonly Button newClip = new Button { Content = "New clip", Margin = new Thickness(4, 2) };
        readonly ContentControl editorHost = new ContentControl();
        readonly Detail.TrackerRoll rollView;
        readonly Shell.EmptyState empty;
        readonly List<IMachine> machines = new List<IMachine>();
        IMachine machine;
        IClip clip;
        bool updating;

        public ClipPage(StudioHost host)
        {
            core = host.Core;
            // T2: the Tracker's envelope lanes are the studio's control (the editor finds them through BuzzGUI.Common, not by reference).
            BuzzGUI.Common.ClipLaneHost.Provider = new Detail.TrackerLaneProvider(core);
            // UX20: and its tokens, key text and number field (set before the editor is made, as the lanes' provider is).
            BuzzGUI.Common.ClipEditorHost.Provider ??= new TrackerHost();
            rollView = new Detail.TrackerRoll(core) { IsVisible = false };
            empty = new Shell.EmptyState(core);
            var bar = new WrapPanel { Orientation = Orientation.Horizontal, Background = StudioTokens.SurfacePanelBrush };      // wraps in a narrow window (decision 37)
            bar.Children.Add(Label("Machine:"));
            bar.Children.Add(machineBox);
            bar.Children.Add(Label("Clip:"));
            bar.Children.Add(clipBox);
            bar.Children.Add(newClip);
            SetDock(bar, Dock.Top);
            Children.Add(bar);
            Children.Add(new Panel { Children = { empty, editorHost, rollView } });

            machineBox.SelectionChanged += (s, e) =>
            {
                if (!updating && machineBox.SelectedItem is MachineItem item) Edit(item.Machine);
            };
            clipBox.SelectionChanged += (s, e) =>
            {
                if (!updating && clipBox.SelectedItem is ClipListItem item) Edit(item.Clip);
            };
            newClip.Click += (s, e) => NewClip();

            // A tab that isn't shown leaves the visual tree: undo goes back to the song (the editor set
            // the engine's EditContext when its grid took the keyboard). The page follows the engine while it
            // is in its window's logical tree, its tab shown or not, and lets go when the window closes (a
            // closed window leaves its logical tree).
            DetachedFromVisualTree += (s, e) => core.EditContext = null;
            AttachedToLogicalTree += (s, e) => Attach();
            DetachedFromLogicalTree += (s, e) => Detach();
        }

        bool attached;

        void Attach()
        {
            if (attached) return;
            attached = true;
            ClipView.Page = this;
            core.SetClipEditorControl += OnEditorControl;
            core.SetClipEditorClipChanged += OnClipChanged;
            core.SelectedMachineChanged += OnMachineChanged;
            core.SequenceEditorActivated += OnSequenceEditorActivated;
            core.PropertyChanged += OnCorePropertyChanged;
            core.Song.MachineAdded += OnMachinesChanged;
            core.Song.MachineRemoved += OnMachinesChanged;
            StudioSelection.For(core).Changed += FollowSelection;
            RefreshMachines();
            var start = core.ClipEditorClip ?? machines.Select(m => m.Clips.FirstOrDefault()).FirstOrDefault(p => p != null);
            if (start != null && !start.Machine.Clips.Contains(start)) start = null;
            followingSelection = true;      // what the page starts on isn't something the user selected
            try
            {
                if (start != null) Edit(start, activate: false);
                else Show(machines.FirstOrDefault(m => m.DLL.Info.Type != MachineType.Master) ?? machines.FirstOrDefault(), null);
                FollowSelection(null);
            }
            finally
            {
                followingSelection = false;
            }
        }

        // Fork (ux-overhaul.md P2c): what the user chooses here is the studio's selection; the page shows what the others select.
        bool followingSelection;

        /// <summary>The machine and the clip the page shows (for tests).</summary>
        internal IMachine ShownMachine => machine;
        internal IClip ShownClip => clip;

        void FollowSelection(object source)
        {
            if (source == this || !attached) return;
            var selection = StudioSelection.For(core);
            followingSelection = true;
            try
            {
                if (selection.Clip is { } p)
                {
                    if (p != clip) Edit(p, activate: false);
                }
                else if (selection.Machine is { } m && m != machine)
                {
                    var own = (core.ClipEditorClip != null && core.ClipEditorClip.Machine == m ? core.ClipEditorClip : null) ?? m.Clips.FirstOrDefault();
                    if (own != null) Edit(own, activate: false);
                    else
                    {
                        core.SetClipEditorMachine(m);
                        Show(m, null);
                    }
                }
            }
            finally
            {
                followingSelection = false;
            }
        }

        // A closed window lets go of the editor's control, so another page can show it.
        void Detach()
        {
            if (!attached) return;
            attached = false;
            core.SetClipEditorControl -= OnEditorControl;
            core.SetClipEditorClipChanged -= OnClipChanged;
            core.SelectedMachineChanged -= OnMachineChanged;
            core.SequenceEditorActivated -= OnSequenceEditorActivated;
            core.PropertyChanged -= OnCorePropertyChanged;
            core.Song.MachineAdded -= OnMachinesChanged;
            core.Song.MachineRemoved -= OnMachinesChanged;
            StudioSelection.For(core).Changed -= FollowSelection;
            Follow(null);
            editorHost.Content = null;
            if (ClipView.Page == this) ClipView.Page = null;
        }

        /// <summary>The editor control the page shows now (the Modern Pattern Editor's view), or null.</summary>
        public Control EditorControl => editorHost.Content as Control;

        // Fork (ux-overhaul.md P3b): the Tracker and the piano roll are two views of the clip the choosers name.
        bool rollMode;

        /// <summary>Whether the piano roll is shown instead of the Tracker's grid.</summary>
        public bool IsRollMode => rollMode;

        /// <summary>The piano roll (tests, the window).</summary>
        internal Detail.TrackerRoll Roll => rollView;

        bool panelActive = true;

        /// <summary>Pauses the piano roll's background timers whenever the Detail panel is closed or on another tab.</summary>
        internal void SetPanelActive(bool active)
        {
            panelActive = active;
            rollView.SetActive(active && rollMode);
        }

        /// <summary>Shows the piano roll (true) or the Tracker (false) for the same clip.</summary>
        public void SetRollMode(bool roll)
        {
            if (rollMode == roll) return;
            rollMode = roll;
            editorHost.IsVisible = !roll;
            rollView.IsVisible = roll;
            rollView.SetActive(panelActive && roll);
            if (roll) rollView.Show(clip);
            UpdateEmpty();
        }

        public IMachine Machine => machine;

        public IClip Clip => clip;

        public void Edit(IClip p) => Edit(p, activate: true);

        void Edit(IClip p, bool activate)
        {
            if (p == null) return;
            core.SetClipEditorClip(p);      // the engine links the machine's editor and raises the events below
            Show(p.Machine, p);
            if (!followingSelection) StudioSelection.For(core).Set(p.Machine, p, this);
            if (activate) Activate();
        }

        /// <summary>Shows the clip in the piano roll with the lane of one parameter (EV1: a double click on a curve).</summary>
        internal void EditEnvelope(IClip p, ReBuzz.Core.Session.ColumnKey key)
        {
            SetRollMode(true);
            Edit(p);
            rollView.ShowEnvelope(p, key);
        }

        public void Edit(IMachine m)
        {
            if (m == null) return;
            var p = (core.ClipEditorClip != null && core.ClipEditorClip.Machine == m ? core.ClipEditorClip : null)
                ?? m.Clips.FirstOrDefault();
            if (p != null)
            {
                Edit(p);
                return;
            }
            core.SetClipEditorMachine(m);
            Show(m, null);
            if (!followingSelection) StudioSelection.For(core).SelectMachine(m, this);
            Activate();
        }

        // IStudioEditTarget: the editor's undo stack and clipboard (its IEditContext, from the editor
        // machine's view; the view comes from the editor's own assembly, so it is found by name). With
        // nothing to undo in the editor, the song's undo history takes the command.

        /// <summary>The shown editor's undo stack and clipboard commands, or null.</summary>
        public IEditContext EditContext => EditorControl?.GetType().GetProperty("EditContext")?.GetValue(EditorControl) as IEditContext;

        // Fork (daw-modes.md AR2): the roll on the song's notes edits the song's history, which the shell's Undo reaches when this says no.
        bool SongHistory => (rollMode && (rollView.IsSongLane || rollView.EnvelopesFocused)) || Detail.TrackerLane.Focused != null;     // T2: a lane beside a tracker column edits the song's history too

        public bool CanUndo => !SongHistory && (EditContext?.ActionStack.CanUndo == true || (rollMode && rollView.CanUndoLoop));
        public bool CanRedo => !SongHistory && (EditContext?.ActionStack.CanRedo == true || (rollMode && rollView.CanRedoLoop));

        /// <summary>Undoes the editor's last edit; false when it has none (the song's undo can have it).</summary>
        public bool Undo()
        {
            if (!CanUndo) return false;
            if (rollMode && rollView.UndoLoop()) return true;          // a loop drag, the song's step, comes first when it was the last
            EditContext.ActionStack.Undo();
            if (rollMode) rollView.Poll();
            return true;
        }

        public bool Redo()
        {
            if (!CanRedo) return false;
            if (rollMode && rollView.RedoLoop()) return true;
            EditContext.ActionStack.Redo();
            if (rollMode) rollView.Poll();
            return true;
        }

        // The notes of the piano roll answer the Edit commands while it is shown (the tracker has its own keys for these).
        public bool Delete() => rollMode && rollView.Delete();
        public bool SelectAll() => rollMode && rollView.SelectAll();
        public bool DeselectAll() => rollMode && rollView.DeselectAll();
        public bool Duplicate() => rollMode && rollView.Duplicate();
        public bool Cut() => rollMode ? rollView.Cut() : Run(EditContext?.CutCommand);
        public bool Copy() => rollMode ? rollView.Copy() : Run(EditContext?.CopyCommand);
        public bool Paste() => rollMode ? rollView.Paste() : Run(EditContext?.PasteCommand);

        static bool Run(System.Windows.Input.ICommand command)
        {
            if (command == null || !command.CanExecute(null)) return false;
            command.Execute(null);
            return true;
        }

        /// <summary>Brings the Clip tab to the front and gives the editor the keyboard (ReBuzz: ActivateClipEditor).</summary>
        /// <summary>Shows the page: the window sets it to open the detail panel (P3a); without it the page is a tab's.</summary>
        internal Action Reveal { get; set; }

        /// <summary>The editor's Return key: to the arrangement; the window sets it, else the tab control's tab is used.</summary>
        internal Action ShowSequence { get; set; }

        internal void Activate()
        {
            // In the studio's window the Tracker is the detail panel's (Reveal opens it); elsewhere a tab.
            if (Reveal != null) Reveal();
            else
            {
                var tab = this.FindLogicalAncestorOfType<TabItem>();
                if (tab != null) tab.IsSelected = true;
            }
            Dispatcher.UIThread.Post(() =>
            {
                if (rollMode) rollView.FocusRoll();
                else if (clip != null) core.ActivateClipEditor();
            });
        }

        void NewClip()
        {
            if (machine == null) return;
            var name = BuzzGUI.Common.InterfaceExtensions.MachineExtensions.GetNewClipName(machine);
            int length = clip?.Length ?? 16;
            core.SongCore.ActionStack.Do(new BuzzGUI.Common.Actions.MachineActions.CreateClipAction(machine, name, length));
            var made = machine.Clips.FirstOrDefault(x => x.Name == name);
            if (made != null) Edit(made);
        }

        void OnEditorControl(object control)
        {
            var c = control as Control;
            if (c != null && c.Parent is ContentControl other && other != editorHost)
                other.Content = null;           // another page had it (a window that isn't closed yet)
            editorHost.Content = c;
            HookBars(c);
            UpdateEmpty();
        }

        /// <summary>
        /// The Tracker's bar rules follow the song's time signature where the clip lies (ux-overhaul.md P3c, decision 55). The
        /// studio doesn't reference the editor, so its grid is found by name (as EditContext is).
        /// </summary>
        void HookBars(Control editor)
        {
            var grid = editor?.GetType().GetProperty("TrackerGrid")?.GetValue(editor);
            grid?.GetType().GetProperty("BarTicksSource")?.SetValue(grid, (Func<int>)(() => Detail.TrackerRoll.BarLengthOf(core, clip)));
        }

        void OnClipChanged(IClip p)
        {
            if (p == null) return;
            // The engine's clip when this runs (S9): a song's loader sets several in a row, and the
            // page shows the last, not each in turn.
            Dispatcher.UIThread.Post(() =>
            {
                var now = core.ClipEditorClip;
                if (now?.Machine == null || !now.Machine.Clips.Contains(now)) now = p;
                Show(now.Machine, now);
            });
        }

        void OnMachineChanged(IMachine m)
        {
            if (m != null && m != machine)
                Dispatcher.UIThread.Post(() => Show(m, m.Clips.Contains(clip) ? clip : null));
        }

        // Another view asks for the clip editor (ReBuzz: ActiveView = ClipView, after
        // SetClipEditorClip, as the Session View does for a double-clicked clip): to the front.
        void OnCorePropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ReBuzzCore.ActiveView) && core.ActiveView == BuzzView.ClipView)
                Dispatcher.UIThread.Post(() =>
                {
                    if (attached) Activate();
                });
        }

        void OnSequenceEditorActivated()
        {
            // The editor's Return key: to the sequence editor's tab, if the studio has one.
            if (ShowSequence != null)
            {
                ShowSequence();
                return;
            }
            var tabs = this.FindLogicalAncestorOfType<TabControl>();
            var sequence = tabs?.Items.OfType<TabItem>().FirstOrDefault(t => t.Header as string == "Arrangement");
            if (sequence != null) sequence.IsSelected = true;
        }

        void OnMachinesChanged(IMachine m) => Dispatcher.UIThread.Post(() =>
        {
            RefreshMachines();
            if (machine != null && !machines.Contains(machine)) Show(machines.FirstOrDefault(), null);
            else Show(machine, clip);
        });

        void RefreshMachines()
        {
            machines.Clear();
            machines.AddRange(core.Song.Machines.Where(m => !(m is MachineCore mc && mc.Hidden)).OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase));
        }

        /// <summary>The choosers show a machine and one of its clips (or none).</summary>
        void Show(IMachine m, IClip p)
        {
            if (m != machine) Follow(m);
            clip = p != null && m != null && m.Clips.Contains(p) ? p : null;
            updating = true;
            try
            {
                var items = machines.Select(x => new MachineItem(x)).ToList();
                machineBox.ItemsSource = items;
                machineBox.SelectedItem = items.FirstOrDefault(x => x.Machine == m);
                var clips = m?.Clips.OrderBy(x => x.Name, StringComparer.Ordinal).Select(x => new ClipListItem(x)).ToList() ?? new List<ClipListItem>();
                clipBox.ItemsSource = clips;
                clipBox.SelectedItem = clips.FirstOrDefault(x => x.Clip == clip);
                newClip.IsEnabled = m != null;
            }
            finally
            {
                updating = false;
            }
            if (clip == null && m != null && m.Clips.Count == 0)
                editorHost.Content = null;
            if (rollMode) rollView.Show(clip);
            ShowClipsEditor();
            UpdateEmpty();
            ClipView.RaiseClipShown(clip);
        }

        bool requesting;

        /// <summary>
        /// The clip the choosers name is the one whose editor shows (S9). The engine can hand the page
        /// another machine's editor, or none, after the clip was chosen: a song's loader does, setting
        /// several clips and machines as it opens. Then the tab named a clip above an empty page
        /// until another clip was picked. Only for the
        /// engine's clip editor clip, which the page follows (OnClipChanged), and only by the
        /// newest page (two windows' pages would take the control from each other forever): it settles.
        /// </summary>
        void ShowClipsEditor()
        {
            if (requesting || ClipView.Page != this || clip == null || clip != core.ClipEditorClip
                || clip.Machine is not MachineCore owner || owner.EditorMachine == null) return;
            var control = core.MachineManager.GetClipEditorControl(owner.EditorMachine);
            if (control == null || editorHost.Content == control) return;
            requesting = true;
            try
            {
                core.SetClipEditorClip(clip);      // links the editor and hands its control over (OnEditorControl)
            }
            finally
            {
                requesting = false;
            }
        }

        void Follow(IMachine m)
        {
            if (machine != null)
            {
                machine.ClipAdded -= OnClipsChanged;
                machine.ClipRemoved -= OnClipsChanged;
            }
            machine = m;
            if (machine != null)
            {
                machine.ClipAdded += OnClipsChanged;
                machine.ClipRemoved += OnClipsChanged;
            }
        }

        void OnClipsChanged(IClip p) => Dispatcher.UIThread.Post(() => Show(machine, machine != null && machine.Clips.Contains(clip) ? clip : machine?.Clips.LastOrDefault()));

        /// <summary>The empty state of the Tracker and the piano roll (P3i): no machine, no clip.</summary>
        internal Shell.EmptyState EmptyState => empty;

        void UpdateEmpty()
        {
            // The same for both views of a clip: nothing to show until a machine has a clip chosen.
            bool none = clip == null || (!rollMode && editorHost.Content == null);
            rollView.IsVisible = rollMode && clip != null;
            editorHost.IsVisible = !rollMode && clip != null;       // an editor left from another machine stays out of sight while none is chosen
            string what = rollMode ? "piano roll" : "Tracker";
            if (machine == null || machine.DLL?.Info?.Type == MachineType.Master)
            {
                bool bare = Shell.EmptyState.SongIsEmpty(core);
                empty.Update(none, bare ? "nomachine:bare" : "nomachine", "No machine to edit",
                    bare ? $"The {what} edits a machine's clips. Start with a sound, or search every machine."
                         : $"The {what} edits a machine's clips. Choose a machine above, or select one in the Machine View.",
                    Shell.EmptyState.AddMachineStep(), bare);
            }
            else if (machine.Clips.Count == 0)
                empty.Update(none, "noclip:" + machine.Name, $"{machine.Name} has no clips",
                    machine.DLL.Info.Type == MachineType.Effect
                        ? $"An effect plays no notes: a clip on {machine.Name} holds automation, the changes of its settings over time. Make one and the {what} opens on it."
                        : $"A clip holds the notes {machine.Name} plays. Make one and the {what} opens on it.",
                    new (string, Action)[] { ("New clip", NewClip) }, false);
            else
                empty.Update(none, "choose:" + machine.Name, "Choose a clip",
                    $"Pick one of {machine.Name}'s {machine.Clips.Count} clips in the list above, or make another.",
                    new (string, Action)[] { ("New clip", NewClip) }, false);
        }

        static TextBlock Label(string text) => new TextBlock { Text = text, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = StudioTokens.TextSecondaryBrush };

        sealed class MachineItem
        {
            public MachineItem(IMachine m) => Machine = m;
            public IMachine Machine { get; }
            public override string ToString() => Machine.Name;
        }

        sealed class ClipListItem
        {
            public ClipListItem(IClip p) => Clip = p;
            public IClip Clip { get; }
            public override string ToString() => Clip.Name;
        }
    }

    /// <summary>
    /// UX20: what the studio gives the tracker (BuzzGUI.Common.ClipEditorHost): the design tokens of the theme in use, the keys as this
    /// platform writes them, and the studio's number field.
    /// </summary>
    internal sealed class TrackerHost : BuzzGUI.Common.IClipEditorHost
    {
        public uint Token(string name)
        {
            var set = Tokens.Set;
            var field = typeof(TokenSet).GetField(name) ?? throw new ArgumentException("Not a token: " + name);
            var c = StudioTokens.Of((NeoColor)field.GetValue(set));
            return ((uint)c.A << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
        }

        public string KeyText(string keys) => ReBuzz.Studio.Shell.Commands.KeyText.Of(keys);

        public BuzzGUI.Common.IClipNumberField CreateNumberField(int minimum, int maximum, string tip) => new NumberAdapter(minimum, maximum, tip);

        public object ComposeDialog(string title, IEnumerable<object> content, params object[] buttons) =>
            ReBuzz.Studio.Shell.Design.StudioDialog.Compose(title, content.Cast<Avalonia.Controls.Control>(), buttons.Cast<Avalonia.Controls.Button>().ToArray());

        sealed class NumberAdapter : BuzzGUI.Common.IClipNumberField
        {
            readonly StudioNumberField numberField;

            public NumberAdapter(int minimum, int maximum, string tip)
            {
                numberField = new StudioNumberField { Minimum = minimum, Maximum = maximum, Increment = 1, ShowSteppers = true, Digits = Math.Max(minimum.ToString().Length, maximum.ToString().Length), TextAlignment = HorizontalAlignment.Center };
                ToolTip.SetTip(numberField, tip);
                Avalonia.Automation.AutomationProperties.SetName(numberField, tip);
                numberField.Edited += v => ValueChanged?.Invoke((int)v);
            }

            public object Control => numberField;

            public int Value
            {
                get => (int)(numberField.Value ?? 0);
                set => numberField.Value = value;
            }

            public bool IsEnabled
            {
                get => numberField.IsEnabled;
                set => numberField.IsEnabled = value;
            }

            public void SetRange(int minimum, int maximum)
            {
                numberField.Minimum = minimum;
                numberField.Maximum = maximum;
            }

            public event Action<int> ValueChanged;
        }
    }
}
