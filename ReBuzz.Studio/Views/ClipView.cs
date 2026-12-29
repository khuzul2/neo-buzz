// Fork (UX pass 2): the Clip page (Piano Roll) hosted inside the bottom Detail panel's Clip tab.
// Machine and clip choosers sit above the Piano Roll (TrackerRoll); audio clips switch the same
// Clip tab automatically to AudioClipPage. All Tracker (Modern Pattern Editor) hosting is removed.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Shell.Design;

namespace ReBuzz.Studio.Views
{
    using Control = Avalonia.Controls.Control;

    internal sealed class ClipView : IStudioView
    {
        public string Title => "Clip";

        public Control Create(StudioHost host) => new ClipPage(host);

        /// <summary>The page shown (the last one made), or null.</summary>
        public static ClipPage Page { get; internal set; }

        /// <summary>Shows a clip in the Clip editor (Piano Roll or Audio).</summary>
        public static void Edit(IClip clip) => Page?.Edit(clip);

        /// <summary>Shows a machine's clips (the current or first one) in the Clip editor.</summary>
        public static void Edit(IMachine machine) => Page?.Edit(machine);

        /// <summary>Brings the Detail panel's Clip tab to the front and focuses the Piano Roll.</summary>
        public static void Show() => Page?.Activate();

        /// <summary>The clip shown changed (null: none).</summary>
        public static event Action<IClip> ClipShown;

        internal static void RaiseClipShown(IClip p) => ClipShown?.Invoke(p);
    }

    /// <summary>
    /// The Clip editor's Piano Roll page: machine/clip choosers above the Piano Roll.
    /// Edit commands delegate to the Piano Roll; undo/redo share the song's action stack.
    /// </summary>
    internal sealed class ClipPage : DockPanel, IStudioEditTarget
    {
        readonly ReBuzzCore core;
        readonly ComboBox machineBox = new ComboBox { Width = 180, Margin = new Thickness(4, 2, 12, 2) };
        readonly ComboBox clipBox = new ComboBox { Width = 120, Margin = new Thickness(4, 2) };
        readonly Button newClip = new Button { Content = "New clip", Margin = new Thickness(4, 2) };
        readonly Detail.TrackerRoll rollView;
        readonly Shell.EmptyState empty;
        readonly List<IMachine> machines = new List<IMachine>();
        IMachine machine;
        IClip clip;
        bool updating;

        public ClipPage(StudioHost host)
        {
            core = host.Core;
            rollView = new Detail.TrackerRoll(core) { IsVisible = false };
            empty = new Shell.EmptyState(core);
            var bar = new WrapPanel { Orientation = Orientation.Horizontal, Background = StudioTokens.SurfacePanelBrush };
            Avalonia.Automation.AutomationProperties.SetName(machineBox, "Machine");
            Avalonia.Automation.AutomationProperties.SetName(clipBox, "Clip");
            bar.Children.Add(Label("Machine:"));
            bar.Children.Add(machineBox);
            bar.Children.Add(Label("Clip:"));
            bar.Children.Add(clipBox);
            bar.Children.Add(newClip);
            SetDock(bar, Dock.Top);
            Children.Add(bar);
            Children.Add(new Panel { Children = { empty, rollView } });

            machineBox.SelectionChanged += (s, e) =>
            {
                if (!updating && machineBox.SelectedItem is MachineItem item) Edit(item.Machine);
            };
            clipBox.SelectionChanged += (s, e) =>
            {
                if (!updating && clipBox.SelectedItem is ClipListItem item) Edit(item.Clip);
            };
            newClip.Click += (s, e) => NewClip();

            AttachedToLogicalTree += (s, e) => Attach();
            DetachedFromLogicalTree += (s, e) => Detach();
        }

        bool attached;

        void Attach()
        {
            if (attached) return;
            attached = true;
            ClipView.Page = this;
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
            followingSelection = true;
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

        bool followingSelection;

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

        void Detach()
        {
            if (!attached) return;
            attached = false;
            core.SetClipEditorClipChanged -= OnClipChanged;
            core.SelectedMachineChanged -= OnMachineChanged;
            core.SequenceEditorActivated -= OnSequenceEditorActivated;
            core.PropertyChanged -= OnCorePropertyChanged;
            core.Song.MachineAdded -= OnMachinesChanged;
            core.Song.MachineRemoved -= OnMachinesChanged;
            StudioSelection.For(core).Changed -= FollowSelection;
            Follow(null);
            if (ClipView.Page == this) ClipView.Page = null;
        }

        /// <summary>The Piano Roll control.</summary>
        internal Detail.TrackerRoll Roll => rollView;

        bool panelActive = true;

        /// <summary>Pauses the piano roll's background timers whenever the Detail panel is closed or on another tab.</summary>
        internal void SetPanelActive(bool active)
        {
            panelActive = active;
            rollView.SetActive(active);
            if (active && clip != null) rollView.Show(clip);
        }

        public IMachine Machine => machine;
        public IClip Clip => clip;

        public void Edit(IClip p) => Edit(p, activate: true);

        void Edit(IClip p, bool activate)
        {
            if (p == null) return;
            core.SetClipEditorClip(p);
            Show(p.Machine, p);
            if (!followingSelection) StudioSelection.For(core).Set(p.Machine, p, this);
            if (activate) Activate();
        }

        /// <summary>Shows the clip in the piano roll with the envelope lane of one parameter.</summary>
        internal void EditEnvelope(IClip p, ReBuzz.Core.Session.ColumnKey key)
        {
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

        // IStudioEditTarget: loop edits undo locally when active; song edits fall through to the song stack.
        public bool Undo() => rollView.UndoLoop();
        public bool Redo() => rollView.RedoLoop();
        public bool Delete() => rollView.Delete();
        public bool SelectAll() => rollView.SelectAll();
        public bool DeselectAll() => rollView.DeselectAll();
        public bool Duplicate() => rollView.Duplicate();
        public bool Cut() => rollView.Cut();
        public bool Copy() => rollView.Copy();
        public bool Paste() => rollView.Paste();

        /// <summary>Shows the page: the window sets it to open the Detail panel's Clip tab.</summary>
        internal Action Reveal { get; set; }

        /// <summary>Returns focus to the Arrangement tab when requested.</summary>
        internal Action ShowSequence { get; set; }

        internal void Activate()
        {
            if (Reveal != null) Reveal();
            else
            {
                var tab = this.FindLogicalAncestorOfType<TabItem>();
                if (tab != null) tab.IsSelected = true;
            }
            Dispatcher.UIThread.Post(() => rollView.FocusRoll());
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

        void OnClipChanged(IClip p)
        {
            if (p == null) return;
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
            rollView.Show(clip);
            UpdateEmpty();
            ClipView.RaiseClipShown(clip);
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

        internal Shell.EmptyState EmptyState => empty;

        void UpdateEmpty()
        {
            bool none = clip == null;
            rollView.IsVisible = !none;
            if (machine == null || machine.DLL?.Info?.Type == MachineType.Master)
            {
                bool bare = Shell.EmptyState.SongIsEmpty(core);
                empty.Update(none, bare ? "nomachine:bare" : "nomachine", "No machine to edit",
                    bare ? "The piano roll edits a machine's clips. Start with a sound, or search every machine."
                         : "The piano roll edits a machine's clips. Choose a machine above, or select one in the Machines view.",
                    Shell.EmptyState.AddMachineStep(), bare);
            }
            else if (machine.Clips.Count == 0)
                empty.Update(none, "noclip:" + machine.Name, $"{machine.Name} has no clips",
                    machine.DLL.Info.Type == MachineType.Effect
                        ? $"An effect plays no notes: a clip on {machine.Name} holds automation, the changes of its settings over time. Make one and the Clip editor opens on it."
                        : $"A clip holds the notes {machine.Name} plays. Make one and the piano roll opens on it.",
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
}
