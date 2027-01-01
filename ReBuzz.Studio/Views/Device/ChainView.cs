// #369: horizontal device chain for the selected track (note inserts, instrument/source, effects in signal order,
// plus routing card for Goes to / Sends to). ChainModel has no controls so it can be unit-tested on its own.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BuzzGUI.Interfaces;
using ReBuzz.Agent;
using ReBuzz.Core;
using ReBuzz.Core.Session;
using ReBuzz.Core.Tracks;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Shell.Design;
using ReBuzz.Studio.Views.Mixer;

namespace ReBuzz.Studio.Views.Device
{
    using Control = Avalonia.Controls.Control;

    /// <summary>Snapshot of the selected machine's track chain: machines in signal order plus routing targets.</summary>
    internal sealed class ChainInfo
    {
        public static readonly ChainInfo Empty = new()
        {
            Machines = Array.Empty<IMachine>(),
            SendsTo = Array.Empty<(string, IMachine)>(),
            TrackName = "",
        };

        public IReadOnlyList<IMachine> Machines { get; init; } = Array.Empty<IMachine>();
        /// <summary>How many leading machines in <see cref="Machines"/> are note inserts before <see cref="Instrument"/>.</summary>
        public int NoteInsertCount { get; init; }
        /// <summary>The track's note-playing instrument, or null for audio-only tracks, groups, returns, Master or unrouted machines.</summary>
        public IMachine Instrument { get; init; }
        public string TrackName { get; init; } = "";
        /// <summary>Machine whose track color is shown in the header dot (null for Master / Master Chain).</summary>
        public IMachine ColorMachine { get; init; }
        public TrackKind? Kind { get; init; }
        public IMachine GoesToMachine { get; init; }
        public string GoesToLabel { get; init; } = "";
        public IReadOnlyList<(string Name, IMachine Target)> SendsTo { get; init; } = Array.Empty<(string, IMachine)>();

        /// <summary>Whether the chain structure (machines and routing card) matches another snapshot.</summary>
        public bool SameStructure(ChainInfo other)
        {
            if (other == null) return false;
            if (NoteInsertCount != other.NoteInsertCount) return false;
            if (!ReferenceEquals(Instrument, other.Instrument)) return false;
            if (!ReferenceEquals(GoesToMachine, other.GoesToMachine) || GoesToLabel != other.GoesToLabel) return false;
            if (Machines.Count != other.Machines.Count) return false;
            for (int i = 0; i < Machines.Count; i++)
                if (!ReferenceEquals(Machines[i], other.Machines[i])) return false;
            if (SendsTo.Count != other.SendsTo.Count) return false;
            for (int i = 0; i < SendsTo.Count; i++)
                if (SendsTo[i].Name != other.SendsTo[i].Name || !ReferenceEquals(SendsTo[i].Target, other.SendsTo[i].Target)) return false;
            return true;
        }
    }

    /// <summary>Pure chain model (no controls): resolves a machine to its track's note inserts, instrument and effects.</summary>
    internal static class ChainModel
    {
        /// <summary>Sidechain wires (DestinationChannel &gt; 0) never add a box or split a track.</summary>
        internal static bool IsMainAudioWire(IMachineConnection c) => c != null && c.DestinationChannel == 0;

        /// <summary>Builds a TrackModel from main audio wires only, ignoring sidechain inputs.</summary>
        public static TrackModel ComputeTrackModel(SongCore song)
        {
            var graph = new TrackGraph();
            if (song == null) return TrackModel.Compute(graph);
            var machines = song.Machines;
            var nodes = new Dictionary<IMachine, TrackNode>(machines.Count);
            foreach (var m in machines)
            {
                var type = m.DLL?.Info?.Type ?? MachineType.Effect;
                var kind = type == MachineType.Master ? TrackNodeKind.Master
                    : type == MachineType.Generator ? TrackNodeKind.Generator
                    : TrackNodeKind.Effect;
                nodes[m] = graph.Add(m, m.Name, kind, m.IsControlMachine);
            }
            foreach (var m in machines)
                foreach (var c in m.Inputs)
                    if (IsMainAudioWire(c) && c.Source != null && nodes.TryGetValue(c.Source, out var from) && nodes.TryGetValue(m, out var to))
                        graph.Connect(from, to);
            return TrackModel.Compute(graph);
        }

        internal static bool PlaysNotes(IMachine m) =>
            m?.DLL?.Info?.Type == MachineType.Generator && !m.IsControlMachine && !SessionLayout.IsClipPlayer(m);

        public static ChainInfo Of(ReBuzzCore core, IMachine selected)
        {
            var song = core?.SongCore;
            if (song == null || selected == null) return ChainInfo.Empty;

            var model = ComputeTrackModel(song);
            var byName = new Dictionary<string, IMachine>(StringComparer.Ordinal);
            foreach (var m in song.Machines) byName[m.Name] = m;

            // Clicking a note insert keeps its instrument's track chain in view (#369).
            IMachine anchor = selected;
            if (core.NoteWires?.State.InstrumentOf(selected.Name) is { } instName && byName.TryGetValue(instName, out var ownerInst))
                anchor = ownerInst;

            // Master selected: show the Master Chain's own machines if any, else Master itself.
            if (anchor.DLL?.Info?.Type == MachineType.Master)
            {
                if (model.MasterChain is { } mc)
                {
                    var mcMachines = mc.Machines.Select(n => n.Tag as IMachine).Where(m => m != null).ToList();
                    return new ChainInfo
                    {
                        Machines = mcMachines,
                        TrackName = "Master",
                        ColorMachine = null,
                        Kind = TrackKind.MasterChain,
                    };
                }
                return new ChainInfo
                {
                    Machines = new[] { anchor },
                    TrackName = anchor.Name,
                    ColorMachine = null,
                    Kind = null,
                };
            }

            var node = model.Graph.Nodes.FirstOrDefault(n => ReferenceEquals(n.Tag, anchor));
            var entry = model.EntryOf(node);

            // Control machine or unrouted machine: chain of itself (plus any note inserts if it is an unrouted instrument).
            if (entry == null)
            {
                var solo = new List<IMachine>();
                int noteCount = 0;
                IMachine inst = null;
                if (PlaysNotes(anchor) && core.NoteWires != null)
                {
                    foreach (var n in core.NoteWires.State.ChainOf(anchor.Name))
                        if (byName.TryGetValue(n, out var ins) && !solo.Contains(ins))
                            solo.Add(ins);
                    noteCount = solo.Count;
                    inst = anchor;
                }
                solo.Add(anchor);
                return new ChainInfo
                {
                    Machines = solo,
                    NoteInsertCount = noteCount,
                    Instrument = inst,
                    TrackName = anchor.Name,
                    ColorMachine = anchor,
                    Kind = null,
                };
            }

            var list = new List<IMachine>();
            int inserts = 0;
            IMachine instrument = null;

            if (entry.Kind == TrackKind.Track)
            {
                var head = entry.Head.Tag as IMachine;
                if (PlaysNotes(head))
                {
                    instrument = head;
                    if (core.NoteWires != null)
                    {
                        foreach (var n in core.NoteWires.State.ChainOf(head.Name))
                            if (byName.TryGetValue(n, out var ins) && !list.Contains(ins))
                                list.Add(ins);
                        inserts = list.Count;
                    }
                }
            }

            foreach (var n in entry.Machines)
                if (n.Tag is IMachine m && !list.Contains(m))
                    list.Add(m);

            IMachine goesTo = null;
            string goesToLabel = "";
            if (entry.Kind != TrackKind.MasterChain)
            {
                if (entry.Parent != null)
                {
                    goesTo = entry.Parent.Head.Tag as IMachine;
                    goesToLabel = entry.Parent.Name;
                }
                else if (model.MasterChain != null)
                {
                    goesTo = model.MasterChain.Head.Tag as IMachine;
                    goesToLabel = "Master Chain";
                }
                else if (model.Master?.Tag is IMachine masterMachine)
                {
                    goesTo = masterMachine;
                    goesToLabel = "Master Chain";
                }
            }

            var sends = new List<(string, IMachine)>();
            foreach (var ret in entry.SendsTo)
                if (ret.Head.Tag is IMachine target)
                    sends.Add((ret.Name, target));

            return new ChainInfo
            {
                Machines = list,
                NoteInsertCount = inserts,
                Instrument = instrument,
                TrackName = entry.Kind == TrackKind.MasterChain ? "Master" : entry.Name,
                ColorMachine = entry.Kind == TrackKind.MasterChain ? null : entry.Head.Tag as IMachine,
                Kind = entry.Kind,
                GoesToMachine = goesTo,
                GoesToLabel = goesToLabel,
                SendsTo = sends,
            };
        }

        /// <summary>What kind of gear can be added at slot <paramref name="slotIndex"/> (0..Machines.Count), or null if none.</summary>
        public static ChainAddKind? SlotKind(ChainInfo info, int slotIndex)
        {
            if (info == null || info.Machines.Count == 0 || slotIndex < 0 || slotIndex > info.Machines.Count)
                return null;

            // Control machine alone has no audio or note chain slots.
            if (info.Machines.Count == 1 && info.Machines[0].IsControlMachine)
                return null;

            // Master alone (no MasterChain effects yet): only slot 0 before Master accepts audio effects.
            if (info.Machines.Count == 1 && info.Machines[0].DLL?.Info?.Type == MachineType.Master)
                return slotIndex == 0 ? ChainAddKind.AudioEffect : null;

            if (info.Instrument != null)
                return slotIndex <= info.NoteInsertCount ? ChainAddKind.NoteEffect : ChainAddKind.AudioEffect;

            // Non-note generator (e.g. Neo Audio): audio effects only after the generator.
            if (info.Machines[0].DLL?.Info?.Type == MachineType.Generator)
                return slotIndex == 0 ? null : ChainAddKind.AudioEffect;

            // Group / Return / MasterChain: all boxes are effects, so audio effects fit anywhere.
            return ChainAddKind.AudioEffect;
        }

        /// <summary>Picks up to <paramref name="max"/> main controls: macros first, then pinned, then first layout parameters.</summary>
        public static IReadOnlyList<DeviceParam> PickControls(IMachine machine, DeviceLayout layout, ReBuzzCore core, int max = 8)
        {
            var picked = new List<DeviceParam>(max);
            if (layout == null || layout.NothingLoaded) return picked;

            void TryAdd(DeviceParam p)
            {
                if (p != null && picked.Count < max && !picked.Contains(p))
                    picked.Add(p);
            }

            foreach (var p in layout.Macros) TryAdd(p);

            var pinKeys = core?.PinStore?.Get(machine.Name) ?? Array.Empty<string>();
            foreach (var key in pinKeys)
                if (layout.All.FirstOrDefault(p => p.CanPin && p.MatchesPinKey(key)) is { } dp)
                    TryAdd(dp);

            foreach (var s in layout.Sections)
            {
                if (s.IsTable || s.Name == "Inputs") continue;
                foreach (var p in s.Params) TryAdd(p);
                if (picked.Count >= max) break;
            }

            if (picked.Count < max)
                foreach (var p in layout.All) TryAdd(p);

            return picked;
        }
    }

    /// <summary>Horizontal device chain view for the selected track (#369).</summary>
    internal sealed class ChainView : UserControl
    {
        readonly ReBuzzCore core;
        readonly StudioSelection selection;
        readonly Border colorDot;
        readonly TextBlock trackName;
        readonly Button foldAllButton;
        readonly StackPanel row;
        readonly ScrollViewer scroller;
        readonly DispatcherTimer poll;
        readonly List<ChainBox> boxes = new();
        readonly List<Button> addButtons = new();
        readonly List<Button> routingButtons = new();
        readonly List<Visual> watchedAncestors = new();
        readonly StackPanel pageBar = new() { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
        readonly Border cardHost = new() { Margin = new Thickness(0, 6, 8, 6), IsVisible = false };
        readonly Panel center = new();
        ModulatorCard card;
        ChainPagePanel pagePanel;
        string trackId, pageKey;
        bool onPage;                 // a page of controls is in front instead of the devices ("Main")
        int ticks;

        ChainInfo info = ChainInfo.Empty;
        IMachine selectedMachine;
        bool attached;
        bool songSubscribed;

        public ChainView(ReBuzzCore core)
        {
            this.core = core;
            selection = StudioSelection.For(core);
            Background = StudioTokens.SurfacePanelBrush;
            AutomationProperties.SetName(this, "Device chain");

            colorDot = new Border
            {
                Width = 10,
                Height = 10,
                CornerRadius = new CornerRadius(5),
                Background = StudioTokens.TextSecondaryBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
            };
            trackName = new TextBlock
            {
                FontSize = StudioTokens.FontBody,
                FontWeight = FontWeight.SemiBold,
                Foreground = StudioTokens.TextPrimaryBrush,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var left = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { colorDot, trackName, pageBar },
            };

            foldAllButton = StudioButtons.KeepFocus(new Button { Content = "Fold All", BorderThickness = new Thickness(1) });
            DeviceView.Face(foldAllButton, false);
            AutomationProperties.SetName(foldAllButton, "Fold All");
            ToolTip.SetTip(foldAllButton, "Fold every device in this chain");
            foldAllButton.Click += (s, e) => ToggleFoldAll();

            var bar = new DockPanel
            {
                Height = 32,
                Margin = new Thickness(8, 0, 8, 0),
                LastChildFill = true,
            };
            DockPanel.SetDock(foldAllButton, Dock.Right);
            bar.Children.Add(foldAllButton);
            bar.Children.Add(left);

            var barBorder = new Border
            {
                Background = StudioTokens.SurfacePanelBrush,
                BorderBrush = StudioTokens.SurfaceBorderBrush,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = bar,
            };

            row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                Margin = new Thickness(8, 6),
                VerticalAlignment = VerticalAlignment.Stretch,
            };
            scroller = new ScrollViewer
            {
                Content = row,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false,
            };

            var root = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(barBorder, Dock.Top);
            root.Children.Add(barBorder);
            DockPanel.SetDock(cardHost, Dock.Right);
            root.Children.Add(cardHost);
            center.Children.Add(scroller);
            root.Children.Add(center);
            Content = root;

            // One poll timer for the whole chain, never per box (#369).
            poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            poll.Tick += (s, e) => Tick();
        }

        public event Action<IMachine> OpenFullRequested;

        /// <summary>The modulator opened beside the chain, or null.</summary>
        public ModulatorCard Card => card;

        /// <summary>The page of controls in front, or null while the devices are ("Main").</summary>
        public ChainPagePanel PagePanel => pagePanel;

        /// <summary>"Main", one per page, then "+".</summary>
        public IReadOnlyList<Button> PageButtons => pageBar.Children.OfType<Button>().ToList();

        /// <summary>Opens a modulator beside the chain; it stays open while other tracks are selected, so its handle reaches their controls too.</summary>
        internal void OpenModulator(IModulator modulator)
        {
            if (modulator == null || ReferenceEquals(card?.Source, modulator)) { CloseCard(); return; }
            card = new ModulatorCard(modulator);
            card.CloseRequested += CloseCard;
            card.ShowAll += m => OpenFullRequested?.Invoke(m);
            cardHost.Child = card;
            cardHost.IsVisible = true;
            RefreshModulators();
        }

        void CloseCard()
        {
            card = null;
            cardHost.Child = null;
            cardHost.IsVisible = false;
        }

        void RefreshModulators()
        {
            if (card != null && core.SongCore?.Machines.Contains(card.Source.Machine) != true) CloseCard();
            foreach (var b in boxes) b.RefreshModulators();
        }

        /// <summary>The page buttons and the page in front follow the track and its pages, which a controller can turn too.</summary>
        void SyncPages()
        {
            string id = core.MidiMapping?.EntryOf(selectedMachine)?.Id;
            var names = ChainPageEdits.Names(core, id);
            int current = id == null ? 0 : core.MidiMapping.PagesOf(id)?.Current ?? 0;
            if (id == null || names.Count == 0) onPage = false;
            string key = id + "\n" + onPage + "\n" + current + "\n" + string.Join("\n", names);
            if (key == pageKey) return;
            pageKey = key;
            if (pagePanel != null && (!onPage || id != trackId)) { center.Children.Remove(pagePanel); pagePanel = null; }
            trackId = id;
            if (onPage && pagePanel == null) center.Children.Add(pagePanel = new ChainPagePanel(core, id) { Margin = new Thickness(8, 6) });
            pagePanel?.Poll();
            scroller.IsVisible = pagePanel == null;

            pageBar.Children.Clear();
            pageBar.IsVisible = id != null;
            if (id == null) return;
            Add("Main", "Main", "The track's devices", !onPage, () => onPage = false);
            for (int i = 0; i < names.Count; i++)
            {
                int page = i;
                var b = Add(names[i], "Page of controls: " + names[i], "Controls from any device of this track, on one page. A controller's knobs move the same ones.", onPage && current == i, () =>
                {
                    onPage = true;
                    core.MidiMapping.SelectPage(id, page);
                });
                var remove = new MenuItem { Header = "Remove Page", IsEnabled = names.Count > 1 };
                remove.Click += (s, e) => { core.MidiMapping.RemovePage(id, page); SyncPages(); };
                b.ContextMenu = new ContextMenu { ItemsSource = new[] { remove } };
            }
            Add("+", "Add a page of controls", "Add a page, then right-click any control and choose Add to Page", false, () =>
            {
                bool first = names.Count == 0;
                core.MidiMapping.AddPage(id);
                if (first) core.MidiMapping.RemovePage(id, 1);      // a track's first page comes with its first edit: one press, one page
                onPage = true;
                core.MidiMapping.SelectPage(id, Math.Max(0, ChainPageEdits.Names(core, id).Count - 1));
            });

            Button Add(string text, string name, string tip, bool lit, Action press)
            {
                var b = StudioButtons.KeepFocus(new Button { Content = text, BorderThickness = new Thickness(1) });
                DeviceView.Face(b, lit);
                AutomationProperties.SetName(b, name);
                ToolTip.SetTip(b, tip);
                b.Click += (s, e) => { press(); SyncPages(); };
                pageBar.Children.Add(b);
                return b;
            }
        }

        public ChainInfo Info => info;
        public IReadOnlyList<ChainBox> Boxes => boxes;
        public IReadOnlyList<Button> AddButtons => addButtons;
        public IReadOnlyList<Button> RoutingButtons => routingButtons;
        public Button FoldAllButton => foldAllButton;
        public string TrackTitle => trackName.Text ?? "";
        internal bool IsPolling => poll.IsEnabled;
        internal int RebuildCount { get; private set; }

        /// <summary>Updates the chain for <paramref name="selected"/>; rebuilds only when the machine list or routing changed.</summary>
        public void Show(IMachine selected)
        {
            selectedMachine = selected;
            // #373: keep the "+" anchor button attached while Pick in Place is open and auditioning devices.
            if (ActivePickInPlace?.IsOpen == true) return;
            var next = ChainModel.Of(core, selected);
            trackName.Text = next.TrackName;
            colorDot.Background = next.ColorMachine != null
                ? TrackColour.BrushOf(next.ColorMachine) ?? StudioTokens.TextSecondaryBrush
                : StudioTokens.TextSecondaryBrush;

            if (next.SameStructure(info) && boxes.Count == next.Machines.Count)
            {
                info = next;
                foreach (var b in boxes)
                {
                    b.SetSelected(ReferenceEquals(b.Machine, selectedMachine));
                    b.Refresh();
                }
                UpdateFoldAllButton();
                SyncPages();
                return;
            }

            info = next;
            RebuildRow();
            SyncPages();
        }

        void RebuildRow()
        {
            RebuildCount++;
            row.Children.Clear();
            boxes.Clear();
            addButtons.Clear();
            routingButtons.Clear();

            for (int i = 0; i < info.Machines.Count; i++)
            {
                if (ChainModel.SlotKind(info, i) is { } slotKind)
                    AddPlusButton(i, slotKind);

                var m = info.Machines[i];
                var box = new ChainBox(core, m, ReferenceEquals(m, selectedMachine), OpenModulator);
                box.SelectRequested += target => selection.SelectMachine(target, this);
                box.OpenFullRequested += target => OpenFullRequested?.Invoke(target);
                box.FoldChanged += UpdateFoldAllButton;
                boxes.Add(box);
                row.Children.Add(box);
            }

            if (info.Machines.Count > 0 && ChainModel.SlotKind(info, info.Machines.Count) is { } endKind)
                AddPlusButton(info.Machines.Count, endKind);

            if (info.GoesToMachine != null || info.SendsTo.Count > 0)
                row.Children.Add(BuildRoutingCard());

            UpdateFoldAllButton();
        }

        void AddPlusButton(int slotIndex, ChainAddKind kind)
        {
            string kindLabel = kind == ChainAddKind.NoteEffect ? "Note Effect" : "Audio Effect";
            string tip = kind == ChainAddKind.NoteEffect ? "Add a note effect here" : "Add an audio effect here";
            var b = StudioButtons.Icon(StudioButtons.KeepFocus(new Button
            {
                Content = "+",
                VerticalAlignment = VerticalAlignment.Center,
            }), "Add " + kindLabel, tip);
            b.Tag = (slotIndex, kind);
            b.Click += (s, e) => OpenAddFlyout(b, slotIndex, kind);
            addButtons.Add(b);
            row.Children.Add(b);
        }

        internal ScrollViewer Scroller => scroller;
        internal ChainAddFlyout ActiveAddFlyout { get; private set; }
        internal PickInPlacePopup ActivePickInPlace { get; private set; }

        void OpenAddFlyout(Button anchor, int slotIndex, ChainAddKind kind)
        {
            ActivePickInPlace = PickInPlace.Open(anchor, core, info, slotIndex, kind, () =>
            {
                ActivePickInPlace = null;
                if (attached && selection.Machine is { } m)
                    Show(m);
            });
            ActiveAddFlyout = ActivePickInPlace.AsChainAddFlyout();
        }

        Control BuildRoutingCard()
        {
            var stack = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Top };
            if (info.GoesToMachine != null)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = "Goes to",
                    FontSize = StudioTokens.FontCaption,
                    Foreground = StudioTokens.TextSecondaryBrush,
                });
                var target = info.GoesToMachine;
                var label = info.GoesToLabel;
                var b = StudioButtons.KeepFocus(new Button
                {
                    Content = label,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    BorderThickness = new Thickness(1),
                });
                DeviceView.Face(b, false);
                AutomationProperties.SetName(b, "Goes to " + label);
                ToolTip.SetTip(b, "Select " + label);
                b.Click += (s, e) => selection.SelectMachine(target, this);
                routingButtons.Add(b);
                stack.Children.Add(b);
            }
            if (info.SendsTo.Count > 0)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = "Sends to",
                    FontSize = StudioTokens.FontCaption,
                    Foreground = StudioTokens.TextSecondaryBrush,
                    Margin = info.GoesToMachine != null ? new Thickness(0, 4, 0, 0) : default,
                });
                foreach (var (name, target) in info.SendsTo)
                {
                    var ret = target;
                    var b = StudioButtons.KeepFocus(new Button
                    {
                        Content = name,
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Left,
                        BorderThickness = new Thickness(1),
                    });
                    DeviceView.Face(b, false);
                    AutomationProperties.SetName(b, "Send to " + name);
                    ToolTip.SetTip(b, "Select return " + name);
                    b.Click += (s, e) => selection.SelectMachine(ret, this);
                    routingButtons.Add(b);
                    stack.Children.Add(b);
                }
            }
            return new Border
            {
                Background = StudioTokens.SurfaceBaseBrush,
                BorderBrush = StudioTokens.SurfaceBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8),
                MinWidth = 136,
                VerticalAlignment = VerticalAlignment.Stretch,
                Child = stack,
            };
        }

        void ToggleFoldAll()
        {
            bool fold = !AllFolded();
            foreach (var b in boxes) b.SetFolded(fold);
            UpdateFoldAllButton();
        }

        bool AllFolded() => boxes.Count > 0 && boxes.All(b => b.IsFolded);

        void UpdateFoldAllButton()
        {
            bool allFolded = AllFolded();
            string text = allFolded ? "Unfold All" : "Fold All";
            foldAllButton.Content = text;
            AutomationProperties.SetName(foldAllButton, text);
            ToolTip.SetTip(foldAllButton, allFolded ? "Unfold every device in this chain" : "Fold every device in this chain");
            foldAllButton.IsEnabled = boxes.Count > 0;
        }

        public void Refresh()
        {
            foreach (var b in boxes) b.Refresh();
        }

        void Tick()
        {
            if (!IsEffectivelyVisible)
            {
                poll.Stop();
                return;
            }
            Refresh();
            card?.Poll();
            pagePanel?.Poll();
            // What moves what, and the pages, change by hand: twice a second is soon enough.
            if (++ticks % 5 == 0) { RefreshModulators(); SyncPages(); }
        }

        internal void TickForTests(int times) { for (int i = 0; i < times; i++) Tick(); }

        // ------------------------------------------------------------------ lifecycle & song events

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            if (attached) return;
            attached = true;
            SubscribeSong();
            WatchAncestors();
            UpdatePollState();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            if (!attached) return;
            attached = false;
            poll.Stop();
            UnwatchAncestors();
            UnsubscribeSong();
        }

        public void Release()
        {
            poll.Stop();
            UnwatchAncestors();
            UnsubscribeSong();
        }

        void SubscribeSong()
        {
            if (songSubscribed || core == null) return;
            songSubscribed = true;
            if (core.SongCore is { } s)
            {
                s.MachineAdded += OnSongMachineChanged;
                s.MachineRemoved += OnSongMachineChanged;
                s.ConnectionAdded += OnSongConnectionChanged;
                s.ConnectionRemoved += OnSongConnectionChanged;
            }
            if (core.NoteWires != null) core.NoteWires.Changed += OnGraphChanged;
            if (core.PinStore != null) core.PinStore.Changed += OnPinsChanged;
            if (core.TrackColours != null) core.TrackColours.Changed += OnTrackColoursChanged;
        }

        void UnsubscribeSong()
        {
            if (!songSubscribed || core == null) return;
            songSubscribed = false;
            if (core.SongCore is { } s)
            {
                s.MachineAdded -= OnSongMachineChanged;
                s.MachineRemoved -= OnSongMachineChanged;
                s.ConnectionAdded -= OnSongConnectionChanged;
                s.ConnectionRemoved -= OnSongConnectionChanged;
            }
            if (core.NoteWires != null) core.NoteWires.Changed -= OnGraphChanged;
            if (core.PinStore != null) core.PinStore.Changed -= OnPinsChanged;
            if (core.TrackColours != null) core.TrackColours.Changed -= OnTrackColoursChanged;
        }

        void OnSongMachineChanged(IMachine _) => OnGraphChanged();
        void OnSongConnectionChanged(IMachineConnection _) => OnGraphChanged();

        void OnGraphChanged()
        {
            if (!attached) return;
            void Run()
            {
                if (!attached || !IsEffectivelyVisible) return;
                var m = selection.Machine;
                if (m != null) Show(m);
            }
            if (Dispatcher.UIThread.CheckAccess()) Run();
            else Dispatcher.UIThread.Post(Run);
        }

        void OnPinsChanged()
        {
            if (!attached) return;
            void Run()
            {
                if (!attached || !IsEffectivelyVisible) return;
                foreach (var b in boxes) b.RebuildCells();
            }
            if (Dispatcher.UIThread.CheckAccess()) Run();
            else Dispatcher.UIThread.Post(Run);
        }

        void OnTrackColoursChanged()
        {
            if (!attached) return;
            void Run()
            {
                if (!attached) return;
                colorDot.Background = info.ColorMachine != null
                    ? TrackColour.BrushOf(info.ColorMachine) ?? StudioTokens.TextSecondaryBrush
                    : StudioTokens.TextSecondaryBrush;
            }
            if (Dispatcher.UIThread.CheckAccess()) Run();
            else Dispatcher.UIThread.Post(Run);
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == IsVisibleProperty)
                UpdatePollState();
        }

        void WatchAncestors()
        {
            UnwatchAncestors();
            foreach (var v in this.GetVisualAncestors().OfType<Visual>())
            {
                v.PropertyChanged += OnAncestorPropertyChanged;
                watchedAncestors.Add(v);
            }
        }

        void UnwatchAncestors()
        {
            foreach (var v in watchedAncestors)
                v.PropertyChanged -= OnAncestorPropertyChanged;
            watchedAncestors.Clear();
        }

        void OnAncestorPropertyChanged(object sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == IsVisibleProperty)
                UpdatePollState();
        }

        void UpdatePollState()
        {
            bool visible = attached && IsEffectivelyVisible;
            if (visible)
            {
                if (!poll.IsEnabled)
                {
                    poll.Start();
                    Refresh();
                }
            }
            else if (poll.IsEnabled)
            {
                poll.Stop();
            }
        }
    }
}
