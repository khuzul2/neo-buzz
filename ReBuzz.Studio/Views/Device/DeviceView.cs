// Fork (docs/specs/ux-overhaul.md P3e and the parameter panel redesign; AUD3-05): the parameter view of a machine.
//  - Search (⌘F / Ctrl+F, Esc clears), Changed only, Show hidden, Knobs | List, section chips with "+N" overflow;
//  - Compact collapsible Macros & Pinned quick-access strip (at Dock.Left when docked so it steals 0 vertical card height,
//    and Dock.Top when floating);
//  - Neo Plug / Neo Plug FX interactive searchable "Choose Plug-in…" picker when empty, and "Browse All Parameters (N)"
//    searchable >64 parameter browser + slot remapper;
//  - Slim single-line (22 pt) contextual explain bar at the foot (reclaiming 50 pt of vertical docked card room);
//  - Poll timer paused automatically whenever !IsEffectivelyVisible.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Buzz.MachineInterface;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Studio.Shell.Design;

namespace ReBuzz.Studio.Views.Device
{
    using Control = Avalonia.Controls.Control;

    internal sealed class DeviceView : UserControl
    {
        public enum DeviceMode { Knobs, List }

        public const string ModePrefKey = "DeviceMode";
        public const string QuickOpenKey = "DeviceQuickOpen";

        readonly IMachine machine;
        readonly TextBox search;
        readonly TextBlock count;
        readonly Button changedOnlyButton, showHiddenButton, knobsButton, listButton, allParamsChipButton;
        readonly ChipRow chips;
        readonly ScrollViewer scroller;
        readonly DeviceList list;
        readonly DeviceCards cards;
        readonly Border nothing;
        readonly Border quickStrip;
        readonly Button quickToggleButton;
        readonly WrapPanel quickWrap;
        readonly ScrollViewer quickScroller;
        readonly List<DeviceCell> macroCells = new();
        readonly List<DeviceCell> pinnedCells = new();
        readonly List<Visual> watchedAncestors = new();
        readonly Border explain;
        readonly TextBlock explainTitle, explainValue, explainHow, explainSound;
        readonly HashSet<string> collapsed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> activeSections = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly DispatcherTimer poll;
        readonly Control toolbar;
        readonly DockPanel optionsPanel;
        readonly Border optionsBorder;
        readonly Border filterDivider;
        PluginChooserPanel chooserPanel;
        PluginParameterBrowser pluginBrowser;
        DeviceLayout layout;
        string signature;
        bool docked, changedOnly, showHidden, quickOpen, pluginBrowserOpen, attached;
        DeviceMode mode;

        public const double Pad = 12;

        /// <summary>What a Neo Plug with no plug-in loaded says (with the interactive searchable picker beneath it).</summary>
        public const string NothingLoadedText = "Load a plug-in";

        public static string FindKeyLabel => OperatingSystem.IsMacOS() ? "⌘F" : "Ctrl+F";

        /// <summary>Slim single-line (22 pt) contextual explain bar at the foot, keeping card height steady and generous.</summary>
        public const double ExplainHeight = 22;

        public DeviceView(IMachine machine, bool docked = false)
        {
            this.machine = machine;
            this.docked = docked;
            quickOpen = DevicePage.Read(QuickOpenKey, true);
            Background = StudioTokens.SurfacePanelBrush;
            layout = DeviceLayout.Build(machine);
            signature = Signature();
            Avalonia.Automation.AutomationProperties.SetName(this, "Device parameters: " + machine.Name);

            // The search and the count: the page's header puts them on its own line so the vertical room goes to the controls.
            search = new TextBox
            {
                Watermark = "Search parameters  (" + FindKeyLabel + ")",
                MinHeight = 0,
                Height = 22,
                MinWidth = 140,
                MaxWidth = 240,
                Padding = new Thickness(7, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                FontSize = StudioTokens.FontBody,
            };
            Avalonia.Automation.AutomationProperties.SetName(search, "Search parameters");
            search.TextChanged += (s, e) => Refill();
            search.KeyDown += SearchKeyDown;

            count = new TextBlock
            {
                FontSize = StudioTokens.FontCaption,
                Foreground = StudioTokens.TextSecondaryBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 2, 0),
            };
            var searchHost = new DockPanel { LastChildFill = true };
            // A canvas modulator's output (ux-overhaul.md P5b): drag it onto a knob, a row here, a machine's editor.
            if (ModulationBoard.Of(machine) is { } modulator)
            {
                var handle = new NeoBuzz.Editor.ModSourceHandle(modulator, NeoBuzz.Editor.KnobModel.ModulationRing, 214) { Margin = new Thickness(8, 0, 0, 0) };
                DockPanel.SetDock(handle, Dock.Right);
                searchHost.Children.Add(handle);
            }
            DockPanel.SetDock(count, Dock.Right);
            searchHost.Children.Add(count);
            searchHost.Children.Add(search);
            toolbar = searchHost;

            // Under the page's header: rounded section filter pills on the left, separated by a vertical divider from Changed only and Knobs | List on the right.
            chips = new ChipRow { VerticalAlignment = VerticalAlignment.Center };
            changedOnlyButton = Pill("Changed only", () => ChangedOnly = !ChangedOnly);
            ToolTip.SetTip(changedOnlyButton, "Show only parameters not at their default");
            showHiddenButton = Pill("Show hidden", () => ShowHidden = !ShowHidden);
            ToolTip.SetTip(showHiddenButton, "Show the parameters you hid on this machine too");
            allParamsChipButton = Pill("All Parameters", () => PluginBrowserOpen = !PluginBrowserOpen);
            ToolTip.SetTip(allParamsChipButton, "Search, audition, and bind all native plug-in parameters into Slot 1..64");
            allParamsChipButton.IsVisible = false;
            knobsButton = Pill("Knobs", () => SetMode(DeviceMode.Knobs, remember: true));
            listButton = Pill("List", () => SetMode(DeviceMode.List, remember: true));
            filterDivider = new Border
            {
                Width = 1,
                Height = 16,
                Background = StudioTokens.SurfaceBorderBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 4, 0),
            };
            var rightOptions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 0, 0),
                Children = { filterDivider, allParamsChipButton, showHiddenButton, changedOnlyButton, knobsButton, listButton },
            };
            DockPanel.SetDock(rightOptions, Dock.Right);
            optionsPanel = new DockPanel { Height = 34, Margin = new Thickness(Pad, 0, Pad, 0), LastChildFill = true };
            optionsPanel.Children.Add(rightOptions);
            optionsPanel.Children.Add(chips);
            optionsBorder = new Border
            {
                Background = StudioTokens.SurfacePanelBrush,
                BorderBrush = StudioTokens.SurfaceBorderBrush,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = optionsPanel,
            };

            // List mode: virtualised rows in columns.
            list = new DeviceList(machine) { Sideways = docked };
            scroller = new ScrollViewer
            {
                Content = list,
                HorizontalScrollBarVisibility = docked ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = docked ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto,
                Focusable = false,
            };
            list.HeaderClicked += s => ToggleSection(s.Name);
            list.TrackAdded += Refresh;
            list.FocusChanged += ShowExplain;
            list.ContextRequested += (p, anchor) => OpenMenu(p, () => list.BeginType(p), anchor);

            // Knobs mode: section cards of knobs and choices.
            cards = new DeviceCards(machine, DeviceColour.Of(machine));
            cards.SetSideways(docked);
            cards.FocusChanged += ShowExplain;
            cards.Changed += () => { RebuildQuickStrip(); Refill(); };
            cards.TrackAdded += Refresh;

            // Compact, collapsible Macros & Pinned quick-access strip (Dock.Left when docked, Dock.Top when floating).
            quickToggleButton = new Button
            {
                FontWeight = FontWeight.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            quickToggleButton.Classes.Add("ghost");
            quickToggleButton.Click += (s, e) => QuickOpen = !QuickOpen;
            quickWrap = new WrapPanel { Orientation = Orientation.Horizontal };
            quickScroller = new ScrollViewer
            {
                Content = quickWrap,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Focusable = false,
            };
            var quickDock = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(quickToggleButton, Dock.Top);
            quickDock.Children.Add(quickToggleButton);
            quickDock.Children.Add(quickScroller);
            quickStrip = new Border
            {
                Background = StudioTokens.SurfaceBaseBrush,
                BorderBrush = StudioTokens.SurfaceBorderBrush,
                Padding = new Thickness(6, 4),
                Child = quickDock,
            };
            Avalonia.Automation.AutomationProperties.SetName(quickStrip, "Macros and Pinned");

            nothing = new Border
            {
                IsVisible = false,
                Padding = new Thickness(Pad, 8),
            };
            RebuildNothingPanel();

            // Slim single-line (22 pt) contextual explain bar at the foot.
            explainTitle = new TextBlock { FontSize = StudioTokens.FontCaption, FontWeight = FontWeight.SemiBold, Foreground = StudioTokens.TextPrimaryBrush, VerticalAlignment = VerticalAlignment.Center };
            explainValue = new TextBlock { FontSize = StudioTokens.FontCaption, Foreground = StudioTokens.AccentBrush, Margin = new Thickness(8, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            explainHow = new TextBlock { FontSize = StudioTokens.FontCaption, Foreground = StudioTokens.TextSecondaryBrush, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            explainSound = new TextBlock { FontSize = StudioTokens.FontCaption, Foreground = StudioTokens.TextSecondaryBrush, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
            var explainRow = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto"),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(explainTitle, 0);
            Grid.SetColumn(explainValue, 1);
            Grid.SetColumn(explainHow, 2);
            Grid.SetColumn(explainSound, 3);
            explainRow.Children.Add(explainTitle);
            explainRow.Children.Add(explainValue);
            explainRow.Children.Add(explainHow);
            explainRow.Children.Add(explainSound);
            explain = new Border
            {
                Background = StudioTokens.SurfaceControlBrush,
                BorderBrush = StudioTokens.SurfaceBorderBrush,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(Pad, 0),
                Height = ExplainHeight,
                ClipToBounds = true,
                Child = explainRow,
            };
            Avalonia.Automation.AutomationProperties.SetName(explain, "Explain");
            ShowExplain(null);

            pluginBrowser = new PluginParameterBrowser(machine) { IsVisible = false };
            pluginBrowser.MappingOrValueChanged += () =>
            {
                Rebuild();
                HostChanged?.Invoke();
            };
            pluginBrowser.CloseRequested += () => PluginBrowserOpen = false;

            var dock = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(optionsBorder, Dock.Top);
            DockPanel.SetDock(explain, Dock.Bottom);
            ApplyQuickStripDock();
            dock.Children.Add(optionsBorder);
            dock.Children.Add(explain);
            dock.Children.Add(quickStrip);
            dock.Children.Add(new Grid { Children = { scroller, cards, nothing, pluginBrowser } });
            Content = dock;

            poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            poll.Tick += (s, e) => Tick();

            AddHandler(KeyDownEvent, OnKeyDownTunnel, Avalonia.Interactivity.RoutingStrategies.Tunnel);

            mode = ReadSavedMode(machine);
            MarkModes();
            RebuildQuickStrip();
            Refill();
        }

        internal static string ModeKey(IMachine m) => ModePrefKey + ":" + (m?.DLL?.Name ?? m?.Name ?? "");

        static DeviceMode ReadSavedMode(IMachine m)
        {
            string s = DevicePage.Read(ModeKey(m), "");
            return Enum.TryParse<DeviceMode>(s, ignoreCase: true, out var parsed) ? parsed : DeviceMode.Knobs;
        }

        public event Action HostChanged;

        /// <summary>A neutral toggle button of the options bar: subtle outline, darker fill when on.</summary>
        internal static Button Pill(string text, Action click)
        {
            var b = StudioButtons.KeepFocus(new Button
            {
                Content = text,
                BorderThickness = new Thickness(1),
            });
            Face(b, false);
            b.Click += (s, e) => click();
            return b;
        }

        internal static void Face(Button b, bool on)
        {
            b.Background = on ? StudioTokens.SelectionFillBrush : StudioTokens.SurfaceControlBrush;
            b.BorderBrush = on ? StudioTokens.ControlTrackBrush : StudioTokens.SurfaceBorderBrush;
            b.BorderThickness = new Thickness(1);
            b.Foreground = on ? StudioTokens.SelectionTextBrush : StudioTokens.TextSecondaryBrush;
        }

        internal static void Mark(Button b, bool on) => Face(b, on);

        public IMachine Machine => machine;
        public DeviceLayout Layout => layout;
        public DeviceList List => list;
        public DeviceCards Cards => cards;
        public ScrollViewer Scroller => scroller;
        public TextBox Search => search;
        public string CountText => count.Text;
        public void SetCountShown(bool shown) => count.IsVisible = shown;
        /// <summary>The search box and parameter count, for the page's header.</summary>
        public Control Toolbar => toolbar;
        /// <summary>The section filter pills and options row inside the view.</summary>
        public DockPanel Options => optionsPanel;
        public ChipRow ChipsRow => chips;
        public IReadOnlyList<Button> Chips => chips.Chips;
        public IReadOnlyList<Control> ChipButtons => chips.Chips.ToList();
        public Button AllFilterPill => chips.AllButton;
        public IReadOnlyCollection<string> ActiveSections => activeSections;
        public bool IsAllSectionsSelected => activeSections.Count == 0;
        public ContextMenu LastMenu => LastMovesPanel?.LastMoreMenu ?? cards.LastMenu;
        public bool NothingLoadedShown => nothing.IsVisible;
        public Button KnobsButton => knobsButton;
        public Button ListButton => listButton;
        public Button ChangedButton => changedOnlyButton;
        public Button AllParametersChipButton => allParamsChipButton;
        /// <summary>The active filter pill (or the All pill when unfiltered).</summary>
        public Button LitChip => chips.LitButton;
        public DeviceMode Mode => mode;

        // Quick strip (Macros & Pinned)
        public Border QuickStrip => quickStrip;
        public Button QuickToggleButton => quickToggleButton;
        public IReadOnlyList<DeviceCell> MacroCells => macroCells;
        public IReadOnlyList<DeviceCell> PinnedCells => pinnedCells;

        public bool QuickOpen
        {
            get => quickOpen;
            set
            {
                if (quickOpen == value) return;
                quickOpen = value;
                DevicePage.Write(QuickOpenKey, value);
                ApplyQuickStripDock();
                RebuildQuickStrip();
            }
        }

        // Plug-in host picker & >64 parameter browser
        public PluginChooserPanel PluginChooser => chooserPanel;
        public PluginParameterBrowser PluginBrowser => pluginBrowser;

        public bool PluginBrowserOpen
        {
            get => pluginBrowserOpen;
            set
            {
                var ph = (machine as MachineCore)?.ManagedMachine as IPluginParameterHost;
                bool next = value && ph?.HasLoadedPlugin == true;
                if (pluginBrowserOpen == next) return;
                pluginBrowserOpen = next;
                if (pluginBrowserOpen) pluginBrowser.Reload();
                MarkModes();
                ApplyContentVisibility();
                if (pluginBrowserOpen) pluginBrowser.SearchBox.Focus();
                HostChanged?.Invoke();
            }
        }

        /// <summary>True only while the poll timer is actively running (paused when !IsEffectivelyVisible).</summary>
        internal bool IsPolling => poll.IsEnabled;

        Midi.MovesPanel lastMovesPanel;

        internal Midi.MovesPanel LastMovesPanel => lastMovesPanel ?? cards.LastMovesPanel;

        void OpenMenu(DeviceParam p, Action type, Control anchor)
        {
            lastMovesPanel = DeviceMenus.OpenMoves(machine, p, type, () => { RebuildQuickStrip(); Refill(); }, anchor);
        }

        /// <summary>Shows only parameters moved off their default.</summary>
        public bool ChangedOnly
        {
            get => changedOnly;
            set
            {
                if (changedOnly == value) return;
                changedOnly = value;
                Face(changedOnlyButton, value);
                Refill();
            }
        }

        /// <summary>Shows the parameters the person hid on this machine too (dimmed, so they can be unhidden).</summary>
        public bool ShowHidden
        {
            get => showHidden;
            set
            {
                if (showHidden == value) return;
                showHidden = value;
                layout.ShowHidden = value;
                Face(showHiddenButton, value);
                Refill();
            }
        }

        public void SetMode(DeviceMode next, bool remember)
        {
            if (remember) DevicePage.Write(ModeKey(machine), next.ToString());
            if (mode == next && !pluginBrowserOpen) return;
            pluginBrowserOpen = false;
            list.CloseEditor();
            mode = next;
            MarkModes();
            Refill();
        }

        void MarkModes()
        {
            Face(knobsButton, !pluginBrowserOpen && mode == DeviceMode.Knobs);
            Face(listButton, !pluginBrowserOpen && mode == DeviceMode.List);
            Face(allParamsChipButton, pluginBrowserOpen);
        }

        /// <summary>Scrolls to a section (or filters to it if hidden by an active filter).</summary>
        public bool JumpTo(DeviceSection section)
        {
            if (section == null) return false;
            if (activeSections.Count > 0 && !activeSections.Contains(section.Name))
            {
                SetSectionFilter(section.Name);
                return true;
            }
            return mode == DeviceMode.Knobs ? cards.JumpTo(section) : list.JumpTo(section);
        }

        /// <summary>Docked in the bottom panel: the cards or columns run sideways and scroll left and right. Floating: they wrap and scroll down.</summary>
        public bool Docked
        {
            get => docked;
            set
            {
                if (docked == value) return;
                docked = value;
                scroller.HorizontalScrollBarVisibility = docked ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
                scroller.VerticalScrollBarVisibility = docked ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
                list.Sideways = docked;
                cards.SetSideways(docked);
                ApplyQuickStripDock();
                RebuildQuickStrip();
                Refill();
            }
        }

        void ApplyQuickStripDock()
        {
            if (docked)
            {
                DockPanel.SetDock(quickStrip, Dock.Left);
                quickStrip.BorderThickness = new Thickness(0, 0, 1, 0);
                quickStrip.Width = quickOpen ? DeviceCell.CellWidth * 2 + 20 : double.NaN;
                quickScroller.MaxHeight = double.PositiveInfinity;
                quickWrap.MaxWidth = quickOpen ? DeviceCell.CellWidth * 2 + 4 : 0;
            }
            else
            {
                DockPanel.SetDock(quickStrip, Dock.Top);
                quickStrip.BorderThickness = new Thickness(0, 0, 0, 1);
                quickStrip.Width = double.NaN;
                quickScroller.MaxHeight = DeviceKnob.FaceHeight + 12;
                quickWrap.MaxWidth = double.PositiveInfinity;
            }
            quickScroller.IsVisible = quickOpen;
        }

        void RebuildQuickStrip()
        {
            macroCells.Clear();
            pinnedCells.Clear();
            quickWrap.Children.Clear();
            if (layout.NothingLoaded || pluginBrowserOpen)
            {
                quickStrip.IsVisible = false;
                return;
            }
            var core = DeviceEdits.CoreOf(machine);
            var pinKeys = core?.PinStore?.Get(machine.Name) ?? Array.Empty<string>();
            var pinned = new List<DeviceParam>();
            foreach (var key in pinKeys)
                if (layout.All.FirstOrDefault(p => p.CanPin && p.MatchesPinKey(key)) is { } dp && !pinned.Contains(dp))
                    pinned.Add(dp);

            if (layout.Macros.Count == 0 && pinned.Count == 0)
            {
                quickStrip.IsVisible = false;
                return;
            }
            quickStrip.IsVisible = true;
            var accent = DeviceColour.Of(machine);

            DeviceCell MakeQuickCell(DeviceParam p) =>
                new DeviceCell(
                    machine, p, core, accent,
                    c => lastMovesPanel = DeviceMenus.OpenMoves(machine, p, c.BeginType, () => { RebuildQuickStrip(); Refill(); }, c),
                    ShowExplain,
                    labelOverride: p.MacroLabel);

            if (quickOpen)
            {
                foreach (var p in layout.Macros)
                {
                    var cell = MakeQuickCell(p);
                    macroCells.Add(cell);
                    quickWrap.Children.Add(cell);
                }
                foreach (var p in pinned)
                {
                    if (macroCells.FirstOrDefault(c => ReferenceEquals(c.Param, p)) is { } existing)
                    {
                        pinnedCells.Add(existing);
                        continue;
                    }
                    var cell = MakeQuickCell(p);
                    pinnedCells.Add(cell);
                    quickWrap.Children.Add(cell);
                }
            }
            string title = pinned.Count > 0
                ? (layout.Macros.Count > 0 ? $"MACROS ({layout.Macros.Count}) · PINNED ({pinned.Count})" : $"PINNED ({pinned.Count})")
                : $"MACROS ({layout.Macros.Count})";
            if (docked && !quickOpen) title = "MACROS";
            quickToggleButton.Content = (quickOpen ? "▾ " : "▸ ") + title;
            quickToggleButton.Foreground = StudioTokens.TextSecondaryBrush;
        }

        void RebuildNothingPanel()
        {
            if ((machine as MachineCore)?.ManagedMachine is IPluginParameterHost ph)
            {
                chooserPanel = new PluginChooserPanel(machine, ph, NothingLoadedText);
                chooserPanel.PluginChosen += () =>
                {
                    Rebuild();
                    HostChanged?.Invoke();
                };
                nothing.Child = chooserPanel;
            }
            else
            {
                chooserPanel = null;
                nothing.Child = new TextBlock
                {
                    Text = NothingLoadedText,
                    FontSize = StudioTokens.FontBody,
                    Foreground = StudioTokens.TextSecondaryBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
            }
        }

        TopLevel top;

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            attached = true;
            var pins = DeviceEdits.CoreOf(machine)?.PinStore;
            if (pins != null) pins.Changed += OnPinStoreChanged;
            machine.PropertyChanged += OnMachinePropertyChanged;
            top = TopLevel.GetTopLevel(this);
            top?.AddHandler(KeyDownEvent, OnTopLevelKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            WatchAncestors();
            UpdatePollState();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            attached = false;
            poll.Stop();
            UnwatchAncestors();
            var pins = DeviceEdits.CoreOf(machine)?.PinStore;
            if (pins != null) pins.Changed -= OnPinStoreChanged;
            machine.PropertyChanged -= OnMachinePropertyChanged;
            top?.RemoveHandler(KeyDownEvent, OnTopLevelKeyDown);
            top = null;
            base.OnDetachedFromVisualTree(e);
        }

        void OnMachinePropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName != "TrackCount") return;
            if (Dispatcher.UIThread.CheckAccess()) Refresh();
            else Dispatcher.UIThread.Post(Refresh);
        }

        void OnTopLevelKeyDown(object sender, KeyEventArgs e)
        {
            if (!IsEffectivelyVisible) return;
            var command = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
            if (e.Key == Key.F && e.KeyModifiers == command)
            {
                FocusSearch();
                e.Handled = true;
            }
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

        void OnPinStoreChanged()
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(OnPinStoreChanged);
                return;
            }
            RebuildQuickStrip();
        }

        int CurrentManifestRevision() =>
            (machine as MachineCore)?.ManagedMachine is IBuzzMachineManifest mm ? mm.ManifestRevision : 0;

        string Signature() =>
            string.Join(",", machine.ParameterGroups.Select(g => g.TrackCount))
            + (machine.HasStereoInput ? "s" : "m")
            + "/" + DeviceLayout.HiddenCount(machine)
            + "/r" + CurrentManifestRevision();

        void Tick()
        {
            if (!IsEffectivelyVisible)
            {
                poll.Stop();
                return;
            }
            if (Signature() != signature) Rebuild();
            else
            {
                if (mode == DeviceMode.Knobs) cards.Poll(); else list.Poll();
                foreach (var c in macroCells) if (!c.Busy) c.Sync();
                foreach (var c in pinnedCells) if (!c.Busy) c.Sync();
                if (changedOnly && !list.Dragging && !cards.Busy) SyncChangedOnly();
                if (focused != null && focusedValue != focused.Value) ShowExplain(focused);
            }
        }

        List<DeviceParam> lastChangedSet;

        void SyncChangedOnly()
        {
            var now = layout.All.Where(p => p.IsChanged).ToList();
            if (lastChangedSet != null && now.SequenceEqual(lastChangedSet)) return;
            Refill();
        }

        public void Rebuild()
        {
            layout = DeviceLayout.Build(machine);
            layout.ShowHidden = showHidden;
            signature = Signature();
            if (chooserPanel != null && layout.NothingLoaded) chooserPanel.ReloadList();
            if (pluginBrowserOpen) pluginBrowser.Reload();
            RebuildQuickStrip();
            Refill();
            HostChanged?.Invoke();
        }

        /// <summary>Polls now (tests).</summary>
        public void Refresh()
        {
            if (Signature() != signature) Rebuild();
            else
            {
                cards.Poll();
                list.Poll();
                foreach (var c in macroCells) if (!c.Busy) c.Sync();
                foreach (var c in pinnedCells) if (!c.Busy) c.Sync();
            }
        }

        public string Query
        {
            get => search.Text ?? "";
            set => search.Text = value;
        }

        public void FocusSearch()
        {
            if (search.Focus())
            {
                search.SelectAll();
                return;
            }
            Dispatcher.UIThread.Post(() =>
            {
                if (search.Focus()) search.SelectAll();
            }, DispatcherPriority.Input);
        }

        void OnKeyDownTunnel(object sender, KeyEventArgs e)
        {
            bool cmd = e.KeyModifiers.HasFlag(OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);
            if (cmd && e.Key == Key.F)
            {
                FocusSearch();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && !list.IsTyping && !cards.Busy && Query.Length > 0)
            {
                search.Text = "";
                if (mode == DeviceMode.List) list.Focus();
                e.Handled = true;
            }
        }

        void SearchKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                if (Query.Length > 0) search.Text = "";
                if (mode == DeviceMode.List) list.Focus();
                e.Handled = true;
            }
            else if (e.Key == Key.Down && mode == DeviceMode.List)
            {
                list.Focus();
                if (list.Focused == null && list.Items.OfType<ParamItem>().FirstOrDefault() is { } first) list.SetFocus(first.Param);
                e.Handled = true;
            }
        }

        public void ToggleSection(string name)
        {
            if (!collapsed.Remove(name)) collapsed.Add(name);
            Refill();
        }

        public bool IsCollapsed(string name) => collapsed.Contains(name);

        void Refill()
        {
            string q = Query;
            bool empty = layout.NothingLoaded;
            var ph = (machine as MachineCore)?.ManagedMachine as IPluginParameterHost;
            if (ph?.HasLoadedPlugin == true && ph.ParameterCount > 0)
            {
                allParamsChipButton.Content = $"All Parameters ({ph.ParameterCount})";
                allParamsChipButton.IsVisible = ph.ParameterCount > ph.SlotCount || pluginBrowserOpen;
            }
            else
            {
                allParamsChipButton.IsVisible = false;
                if (pluginBrowserOpen) pluginBrowserOpen = false;
            }

            ApplyContentVisibility();
            int hidden = layout.HiddenParams;
            showHiddenButton.Content = hidden > 0 ? $"Show hidden ({hidden})" : "Show hidden";
            showHiddenButton.IsVisible = !empty && (hidden > 0 || showHidden);
            if (empty)
            {
                quickStrip.IsVisible = false;
                chips.SetSections(Array.Empty<DeviceSection>(), activeSections, OnFilterAll, OnFilterSection);
                filterDivider.IsVisible = false;
                count.Text = "";
                chooserPanel?.ReloadList();
                return;
            }
            RebuildQuickStrip();
            var availableSections = layout.Chips(q, changedOnly);
            if (activeSections.Count > 0)
            {
                var valid = new HashSet<string>(availableSections.Select(s => s.Name), StringComparer.OrdinalIgnoreCase);
                activeSections.RemoveWhere(name => !valid.Contains(name));
                if (availableSections.Count > 1 && activeSections.Count >= availableSections.Count)
                    activeSections.Clear();
            }
            var filter = activeSections.Count > 0 ? activeSections : null;
            var items = layout.Items(q, collapsed, changedOnly, filter);
            list.SetItems(items);
            cards.SetCards(layout.Cards(q, changedOnly, filter), layout.TableSection, layout.TableColumnsFor(q, changedOnly, filter));
            RebuildChips(availableSections);
            lastChangedSet = changedOnly ? layout.All.Where(p => p.IsChanged).ToList() : null;
            int shown = items.Sum(i => i switch { ParamItem => 1, TableItem t => t.Section.Tracks == 0 ? 0 : t.Columns.Count, _ => 0 });
            int all = layout.Sections.Sum(s => s.IsTable && s.Tracks == 0 ? 0 : s.Params.Count);
            bool filtered = q.Trim().Length > 0 || changedOnly || activeSections.Count > 0;
            count.Text = !filtered ? (all == 1 ? "1 parameter" : $"{all} parameters")
                : shown == 0 ? (changedOnly && q.Trim().Length == 0 && activeSections.Count == 0 ? "All at default" : "No parameter matches")
                : $"{shown} of {all}";
        }

        void ApplyContentVisibility()
        {
            bool empty = layout.NothingLoaded;
            nothing.IsVisible = empty;
            pluginBrowser.IsVisible = !empty && pluginBrowserOpen;
            cards.IsVisible = !empty && !pluginBrowserOpen && mode == DeviceMode.Knobs;
            scroller.IsVisible = !empty && !pluginBrowserOpen && mode == DeviceMode.List;
        }

        void RebuildChips(IReadOnlyList<DeviceSection> sections)
        {
            chips.SetAccentToken(DeviceColour.Of(machine));
            chips.SetSections(sections, activeSections, OnFilterAll, OnFilterSection);
            filterDivider.IsVisible = sections.Count > 1;
        }

        void OnFilterAll() => ClearSectionFilter();

        void OnFilterSection(DeviceSection sec, bool multiSelect)
        {
            if (sec == null) return;
            if (pluginBrowserOpen) PluginBrowserOpen = false;
            ToggleSectionFilter(sec.Name, multiSelect);
        }

        /// <summary>Clears any active section filters so all sections are shown (default).</summary>
        public void ClearSectionFilter()
        {
            if (activeSections.Count == 0 && !pluginBrowserOpen) return;
            if (pluginBrowserOpen) PluginBrowserOpen = false;
            activeSections.Clear();
            ResetScroll();
            Refill();
        }

        /// <summary>Sets the active section filters explicitly (empty = All).</summary>
        public void SetSectionFilter(params string[] names)
        {
            if (pluginBrowserOpen) PluginBrowserOpen = false;
            activeSections.Clear();
            if (names != null)
                foreach (var n in names)
                    if (!string.IsNullOrWhiteSpace(n)) activeSections.Add(n);
            ResetScroll();
            Refill();
        }

        /// <summary>
        /// Toggles a section filter pill: single-click isolates the section (clicking the sole active section resets to All);
        /// Ctrl/Cmd+Click or Shift+Click multi-selects sections.
        /// </summary>
        public void ToggleSectionFilter(string name, bool multiSelect = false)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            if (multiSelect)
            {
                if (!activeSections.Remove(name)) activeSections.Add(name);
            }
            else if (activeSections.Count == 1 && activeSections.Contains(name))
            {
                activeSections.Clear();
            }
            else
            {
                activeSections.Clear();
                activeSections.Add(name);
            }
            collapsed.Remove(name);
            ResetScroll();
            Refill();
        }

        void ResetScroll()
        {
            cards.Scroller.Offset = new Vector(0, 0);
            scroller.Offset = new Vector(0, 0);
        }

        // ------------------------------------------------------------------ the slim 22 pt explain bar

        DeviceParam focused;
        int focusedValue;

        public const string ExplainPrompt = "Click a parameter to see what it does.";

        bool expanded;

        public void ShowExplain(DeviceParam p)
        {
            focused = p;
            if (p == null)
            {
                expanded = false;
                explainTitle.Text = "";
                explainValue.Text = "";
                explainHow.Text = ExplainPrompt;
                explainHow.IsVisible = true;
                explainSound.Text = "";
                explainSound.IsVisible = false;
                ToolTip.SetTip(explain, null);
                return;
            }
            expanded = true;
            focusedValue = p.Value;
            string group = p.Group.Length > 0 && p.Group != DeviceLayout.OneGroup ? p.Group + ": " : "";
            explainTitle.Text = group + p.Label;
            explainValue.Text = p.Describe(focusedValue);
            if (p.HasExplain)
            {
                explainHow.Text = p.How.Length > 0 ? "How: " + p.How : "";
                explainHow.IsVisible = p.How.Length > 0;
                explainSound.Text = p.Sound.Length > 0 ? "Sound: " + p.Sound : "";
                explainSound.IsVisible = p.Sound.Length > 0;
            }
            else
            {
                string d = p.Description.Length > 0 && !string.Equals(p.Description, p.FullName, StringComparison.OrdinalIgnoreCase) ? p.Description : "";
                explainHow.Text = d;
                explainHow.IsVisible = d.Length > 0;
                explainSound.Text = "";
                explainSound.IsVisible = false;
            }
            string tip = string.Join(" — ", new[] { explainTitle.Text + " (" + explainValue.Text + ")", explainHow.Text, explainSound.Text }.Where(s => !string.IsNullOrWhiteSpace(s)));
            ToolTip.SetTip(explain, tip);
        }

        public bool ExplainShown => explain.IsVisible;
        public bool ExplainFocused => focused != null;
        public bool ExplainExpanded => expanded;
        internal void ExplainExpandedNow() => ShowExplain(focused);
        public string ExplainTitle => explainTitle.Text;
        public string ExplainHow => explainHow.IsVisible ? explainHow.Text : null;
        public string ExplainSound => explainSound.IsVisible ? explainSound.Text : null;
    }

    /// <summary>
    /// Option 3A: Device pill filter bar. Shows a filter glyph, an "All" pill (default active),
    /// and rounded filter pills for each section, with a checkable "+N ▾" overflow menu.
    /// Single-click isolates a section; Ctrl/Cmd+Click or Shift+Click multi-selects.
    /// Auto-hides on machines with ≤ 1 section.
    /// </summary>
    internal sealed class FilterPill : Button
    {
        protected override Type StyleKeyOverride => typeof(Button);
    }

    internal sealed class ChipRow : Panel
    {
        const double Gap = 4;
        readonly TextBlock filterIcon;
        readonly Button allButton;
        readonly List<(DeviceSection Section, Button Button)> chips = new();
        readonly Button more;
        Action onAll;
        Action<DeviceSection, bool> onToggle;
        HashSet<string> active = new(StringComparer.OrdinalIgnoreCase);
        NeoBuzz.Editor.NeoColor? accentToken = NeoBuzz.Editor.Tokens.Accent;
        Color accent = StudioTokens.Accent;
        int overflow;
        bool lastClickMulti;

        public ChipRow()
        {
            filterIcon = new TextBlock
            {
                Text = "⧩",
                FontSize = 11,
                Foreground = StudioTokens.TextSecondaryBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 2, 0),
                IsVisible = false,
            };
            Avalonia.Automation.AutomationProperties.SetName(filterIcon, "Filter sections");
            ToolTip.SetTip(filterIcon, "Filter controls by section · Click isolates · Ctrl/Cmd+Click multi-selects");

            allButton = MakeFilterPill("All", () => onAll?.Invoke());
            ToolTip.SetTip(allButton, "Show all parameter sections");
            allButton.IsVisible = false;

            more = MakeFilterPill("+0 ▾", ShowMenu);
            ToolTip.SetTip(more, "More section filters");
            more.IsVisible = false;

            Children.Add(filterIcon);
            Children.Add(allButton);
            Children.Add(more);

            AttachedToVisualTree += (s, e) => { StudioTheme.Changed += OnThemeChanged; RefreshTheme(); };
            DetachedFromVisualTree += (s, e) => StudioTheme.Changed -= OnThemeChanged;
        }

        void OnThemeChanged() => Dispatcher.UIThread.Post(RefreshTheme);

        void RefreshTheme()
        {
            if (accentToken is { } tok) accent = StudioTokens.Of(tok);
            filterIcon.Foreground = StudioTokens.TextSecondaryBrush;
            if (allButton.IsVisible)
            {
                StylePill(allButton, "All", active.Count == 0);
                foreach (var (sec, b) in chips)
                    StylePill(b, sec.Name, active.Contains(sec.Name));
            }
            InvalidateArrange();
        }

        Button MakeFilterPill(string label, Action click)
        {
            var b = StudioButtons.KeepFocus(new FilterPill
            {
                Content = label,
                FontSize = 12,
                Padding = new Thickness(9, 2),
                MinHeight = 22,
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
            });
            Avalonia.Automation.AutomationProperties.SetName(b, label);
            b.AddHandler(PointerPressedEvent, (s, e) =>
            {
                var mods = e.KeyModifiers;
                lastClickMulti = mods.HasFlag(KeyModifiers.Control) || mods.HasFlag(KeyModifiers.Meta) || mods.HasFlag(KeyModifiers.Shift);
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            b.Click += (s, e) => click();
            return b;
        }

        void StylePill(Button b, string rawLabel, bool on)
        {
            Color c = accentToken is { } tok ? StudioTokens.Of(tok) : accent;
            b.Content = on ? "✓ " + rawLabel : rawLabel;
            b.Background = on ? StudioTheme.Solid(c, StudioTheme.IsLight ? (byte)0x30 : (byte)0x3A) : Brushes.Transparent;
            b.BorderBrush = on ? StudioTheme.Solid(c, 0xD8) : StudioTokens.SurfaceBorderBrush;
            b.BorderThickness = new Thickness(1);
            b.Foreground = on ? StudioTokens.TextPrimaryBrush : StudioTokens.TextSecondaryBrush;
            b.FontWeight = on ? FontWeight.SemiBold : FontWeight.Normal;
        }

        public void SetAccentToken(NeoBuzz.Editor.NeoColor token)
        {
            accentToken = token;
            accent = StudioTokens.Of(token);
        }

        public void SetAccent(Color color)
        {
            accentToken = null;
            accent = color;
        }

        public Button AllButton => allButton;

        public IReadOnlyList<Button> Chips => chips.Select(c => c.Button).ToList();

        public Button MoreButton => more;

        public int Overflow => overflow;

        /// <summary>The active filter pill when exactly one section is active, else the All pill when showing all.</summary>
        public Button LitButton => active.Count == 0
            ? (allButton.IsVisible ? allButton : null)
            : chips.FirstOrDefault(c => active.Contains(c.Section.Name)).Button;

        public void SetSections(IReadOnlyList<DeviceSection> sections, ISet<string> activeSections, Action onAllFilter, Action<DeviceSection, bool> onToggleSection)
        {
            onAll = onAllFilter;
            onToggle = onToggleSection;
            active = activeSections != null
                ? new HashSet<string>(activeSections, StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            bool same = sections.Count > 1 && sections.Count == chips.Count
                && Enumerable.Range(0, sections.Count).All(i => string.Equals(chips[i].Section.Name, sections[i].Name, StringComparison.OrdinalIgnoreCase));

            if (!same)
            {
                foreach (var (_, b) in chips) Children.Remove(b);
                chips.Clear();
                if (sections.Count > 1)
                {
                    for (int i = 0; i < sections.Count; i++)
                    {
                        var sec = sections[i];
                        var b = MakeFilterPill(sec.Name, () => onToggle?.Invoke(sec, lastClickMulti));
                        ToolTip.SetTip(b, $"Filter to {sec.Name} · Ctrl/Cmd+Click to multi-select");
                        chips.Add((sec, b));
                        Children.Insert(Children.Count - 1, b);
                    }
                }
            }

            bool showBar = sections.Count > 1;
            IsVisible = showBar;
            filterIcon.IsVisible = showBar;
            allButton.IsVisible = showBar;
            if (showBar)
            {
                StylePill(allButton, "All", active.Count == 0);
                foreach (var (sec, b) in chips)
                    StylePill(b, sec.Name, active.Contains(sec.Name));
            }
            InvalidateMeasure();
        }

        void ShowMenu()
        {
            int from = chips.Count - overflow;
            if (from >= chips.Count) return;
            var items = new List<object>();
            if (active.Count > 0)
            {
                var allItem = new MenuItem { Header = "Show All Sections" };
                allItem.Click += (s, e) => onAll?.Invoke();
                items.Add(allItem);
                items.Add(new Separator());
            }
            for (int i = from; i < chips.Count; i++)
            {
                var sec = chips[i].Section;
                bool isSelected = active.Contains(sec.Name);
                var m = new MenuItem { Header = (isSelected ? "✓ " : "   ") + sec.Name };
                m.Click += (s, e) =>
                {
                    bool multi = Platform.StudioKeyboard.Held.HasFlag(KeyModifiers.Control)
                        || Platform.StudioKeyboard.Held.HasFlag(KeyModifiers.Meta)
                        || Platform.StudioKeyboard.Held.HasFlag(KeyModifiers.Shift);
                    onToggle?.Invoke(sec, multi);
                };
                items.Add(m);
            }
            new ContextMenu { FontSize = 12, ItemsSource = items }.Open(more);
        }

        public IReadOnlyList<string> OverflowNames => chips.Skip(chips.Count - overflow).Select(c => c.Section.Name).ToList();

        /// <summary>Filters to the named section (compatibility helper for tests and keyboard callers).</summary>
        public bool Jump(string name) => SelectFilter(name, multiSelect: false);

        public bool SelectFilter(string name, bool multiSelect = false)
        {
            var hit = chips.FirstOrDefault(c => c.Section.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (hit.Section == null) return false;
            onToggle?.Invoke(hit.Section, multiSelect);
            return true;
        }

        protected override Size MeasureOverride(Size available)
        {
            if (chips.Count == 0)
            {
                filterIcon.Measure(new Size(0, 0));
                allButton.Measure(new Size(0, 0));
                more.Measure(new Size(0, 0));
                return new Size(0, 0);
            }
            var inf = new Size(double.PositiveInfinity, available.Height);
            filterIcon.Measure(inf);
            allButton.Measure(inf);
            foreach (var (_, b) in chips) b.Measure(inf);
            more.Measure(inf);
            double h = Math.Max(allButton.DesiredSize.Height, chips.Max(c => c.Button.DesiredSize.Height));
            double w = filterIcon.DesiredSize.Width + Gap + allButton.DesiredSize.Width + Gap
                + chips.Sum(c => c.Button.DesiredSize.Width) + Math.Max(0, chips.Count - 1) * Gap;
            return new Size(Math.Min(w, double.IsInfinity(available.Width) ? w : available.Width), h);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            if (chips.Count == 0)
            {
                filterIcon.Arrange(new Rect(0, 0, 0, 0));
                allButton.Arrange(new Rect(0, 0, 0, 0));
                more.IsVisible = false;
                more.Arrange(new Rect(0, 0, 0, 0));
                overflow = 0;
                return finalSize;
            }

            double x = 0;
            filterIcon.Arrange(new Rect(x, (finalSize.Height - filterIcon.DesiredSize.Height) / 2, filterIcon.DesiredSize.Width, filterIcon.DesiredSize.Height));
            x += filterIcon.DesiredSize.Width + Gap;

            allButton.Arrange(new Rect(x, (finalSize.Height - allButton.DesiredSize.Height) / 2, allButton.DesiredSize.Width, allButton.DesiredSize.Height));
            x += allButton.DesiredSize.Width + Gap;

            int fit = FitCount(Math.Max(0, finalSize.Width - x));
            overflow = chips.Count - fit;
            for (int i = 0; i < chips.Count; i++)
            {
                var b = chips[i].Button;
                if (i < fit)
                {
                    double w = b.DesiredSize.Width;
                    b.IsHitTestVisible = true;
                    b.Arrange(new Rect(x, (finalSize.Height - b.DesiredSize.Height) / 2, w, b.DesiredSize.Height));
                    x += w + Gap;
                }
                else
                {
                    b.IsHitTestVisible = false;
                    b.Arrange(new Rect(0, 0, 0, 0));
                }
            }

            more.IsVisible = overflow > 0;
            if (overflow > 0)
            {
                int overflowActive = chips.Skip(fit).Count(c => active.Contains(c.Section.Name));
                string label = overflowActive > 0
                    ? $"+{overflow} ({overflowActive}) ▾"
                    : $"+{overflow} ▾";
                StylePill(more, label, overflowActive > 0);
                if (overflowActive > 0) more.Content = label;      // avoid double checkmark on overflow badge
                more.Measure(new Size(double.PositiveInfinity, finalSize.Height));
                double mw = more.DesiredSize.Width;
                more.Arrange(new Rect(Math.Min(x, Math.Max(0, finalSize.Width - mw)), (finalSize.Height - more.DesiredSize.Height) / 2, mw, more.DesiredSize.Height));
            }
            else
            {
                more.Arrange(new Rect(0, 0, 0, 0));
            }
            return finalSize;
        }

        int FitCount(double availableForSections)
        {
            if (chips.Count == 0) return 0;
            double all = chips.Sum(c => c.Button.DesiredSize.Width) + (chips.Count - 1) * Gap;
            if (all <= availableForSections + 0.5) return chips.Count;
            more.Content = $"+{chips.Count} ({chips.Count}) ▾";
            more.Measure(new Size(double.PositiveInfinity, 30));
            double room = Math.Max(0, availableForSections - more.DesiredSize.Width - Gap);
            double x = 0;
            int fit = 0;
            foreach (var (_, b) in chips)
            {
                double next = x + (fit > 0 ? Gap : 0) + b.DesiredSize.Width;
                if (next > room + 0.5) break;
                x = next;
                fit++;
            }
            return fit;
        }
    }
}
