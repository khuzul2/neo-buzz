// Fork (docs/specs/studio-mvp.md S0, S7): the studio's main window. Menus (the macOS menu bar on a
// Mac, the window's own menu elsewhere: AppMenu), transport bar, one tab per view (StudioViews),
// status line (audio, CPU, dropouts, the agent). Until the engine runs it shows its start-up steps.
// Its size and place are kept in the settings.
// Fork (ux-overhaul.md P1): the menus and keys from one keymap; a problem bar under the transport says what's wrong in
// plain words with a button that fixes it; the status line starts with the audio's health.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Studio.Platform;
using ReBuzz.Studio.Shell.Commands;
using ReBuzz.Studio.Shell.Design;
using ReBuzz.Studio.Shell.Preferences;
using ReBuzz.Studio.Views;
using BuzzCommand = BuzzGUI.Interfaces.BuzzCommand;

namespace ReBuzz.Studio.Shell
{
    internal sealed class MainWindow : Window
    {
        const string PlacementName = "MainWindow";

        readonly StudioHost host;
        readonly TextBlock startup = new TextBlock { Foreground = StudioTokens.TextSecondaryBrush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        readonly DockPanel root = new DockPanel();
        readonly TransportBar transport;
        readonly TextBlock status = new TextBlock { Margin = new Thickness(8, 3), FontSize = 12, Foreground = StudioTokens.TextSecondaryBrush, VerticalAlignment = VerticalAlignment.Center };
        readonly AudioHealthBadge health;
        readonly HintLine hint = new HintLine();
        readonly ProblemBar problems = new ProblemBar();
        readonly TabControl tabs = new TabControl();
        readonly Shell.ViewSwitcher switcher = new Shell.ViewSwitcher();
        readonly DockPanel viewHost = new DockPanel();
        readonly DockPanel body = new DockPanel();
        Views.Browser.BrowserPanel browser;
        Views.Detail.DetailPanel detail;
        Views.Audio.AudioClipPage audioPage;
        Views.Session.SessionView sessionView;
        Views.Sequence.SequenceView sequenceView;
        Avalonia.Controls.Primitives.ToggleButton historyButton;
        Avalonia.Controls.Primitives.ToggleButton notesButton;
        Avalonia.Controls.Primitives.ToggleButton mixerWindowButton;
        Button midiPageButton;
        // #368: which panels are open, on the bottom line.
        readonly Grid frame = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        readonly StackPanel panelSwitches = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(4, 1, 8, 1) };
        Avalonia.Controls.Primitives.ToggleButton clipSwitch, deviceSwitch;
        internal Avalonia.Controls.Primitives.ToggleButton ClipSwitch => clipSwitch;
        internal Avalonia.Controls.Primitives.ToggleButton DeviceSwitch => deviceSwitch;

        Avalonia.Controls.Primitives.ToggleButton PanelSwitch(string text, string command, Action run)
        {
            var b = StudioButtons.KeepFocus(new Avalonia.Controls.Primitives.ToggleButton { Content = text, VerticalAlignment = VerticalAlignment.Center });
            Avalonia.Automation.AutomationProperties.SetName(b, text + " Panel");
            ToolTip.SetTip(b, StudioKeymap.Tip(command));
            b.Click += (s, e) => { run(); SyncToolButtons(); };      // what is open decides, not the click
            return b;
        }
        readonly Grid centre = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        readonly DispatcherTimer refresh = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        readonly Command undo, redo;
        readonly Menu menu;
        int ticks;
        BuzzPerformanceData lastPerformance;
        double? cpu;

        string notice;
        long noticeUntil;

        /// <summary>A line the status bar adds for a few seconds (what a drop did, or why it did not).</summary>
        internal void Notice(string text)
        {
            notice = text;
            noticeUntil = Environment.TickCount64 + 8000;
            status.Text = text;
        }

        public MainWindow(StudioHost host)
        {
            this.host = host;
            Title = StudioHost.AppTitle;
            Width = 1280;
            Height = 820;
            MinWidth = 640;
            MinHeight = 400;
            WindowBounds.Restore(this, host.Registry, PlacementName);
            WindowBounds.KeepOnScreen(this);

            // The selected view first (IStudioEditTarget), then the song's undo history.
            // A focused text box first (FocusedText), then the selected view, then the song's history.
            // Song Notes' editor keeps its edits on the song's history (machine-safety.md §3.5), so its
            // Undo and Redo are the song's.
            undo = new Command(() => { if (FocusedOwnUndo is { } t) t.Undo(); else if (Target?.Undo() != true) Stack?.Undo(); },
                               () => FocusedOwnUndo != null || Target != null || Stack?.CanUndo == true);
            redo = new Command(() => { if (FocusedOwnUndo is { } t) t.Redo(); else if (Target?.Redo() != true) Stack?.Redo(); },
                               () => FocusedOwnUndo != null || Target != null || Stack?.CanRedo == true);
            transport = new TransportBar(host, switcher) { ActiveViewName = () => SelectedTitle };
            transport.Browser.Click += (s, e) => { browser?.Toggle(); SyncToolButtons(); };
            transport.Map.Click += (s, e) => { ToggleMapMode(); SyncToolButtons(); };
            transport.Search.Click += (s, e) => OpenSearch();
            health = new AudioHealthBadge(() => host.Core, () => PreferencesWindow.Open(host, PreferencesWindow.AudioPageName));
            singleKeys = new (string, Action)[]
            {
                ("transport.record", () => transport.ToggleRecord()),
                ("transport.loop", () => transport.ToggleLoop()),
                ("transport.metronome", () => transport.ToggleMetronome()),
                ("transport.start", () => transport.GoToStart()),
            };

            // The macOS menu bar has the menus there; elsewhere they are the window's own.
            if (App.MacMenus)
                NativeMenu.SetMenu(this, AppMenu.ToNativeMenu(MenuModel(mac: true)));
            else
            {
                menu = AppMenu.ToMenu(MenuModel(mac: false));
                DockPanel.SetDock(menu, Dock.Top);
                root.Children.Add(menu);
            }
            DockPanel.SetDock(transport, Dock.Top);
            DockPanel.SetDock(problems, Dock.Top);
            var statusRow = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(health, Dock.Left);
            statusRow.Children.Add(health);
            // #367: what is under the mouse, from the tooltips, fills the line; the engine's figures and the notices keep their room at the right.
            DockPanel.SetDock(status, Dock.Right);
            DockPanel.SetDock(panelSwitches, Dock.Right);
            statusRow.Children.Add(panelSwitches);
            statusRow.Children.Add(status);
            statusRow.Children.Add(hint);
            hint.Watch(this);
            var statusBar = new Border { Child = statusRow, BorderBrush = StudioTokens.SurfaceBorderBrush, BorderThickness = new Thickness(0, 1, 0, 0) };
            Avalonia.Input.KeyboardNavigation.SetTabIndex(statusBar, 4);
            root.Children.Add(transport);
            root.Children.Add(problems);
            root.Children.Add(startup);
            // #368: the bottom line after everything above it, in the tree too: Tab goes the way the eye does.
            Grid.SetRow(statusBar, 1);
            frame.Children.Add(root);
            frame.Children.Add(statusBar);
            Content = frame;
            transport.IsEnabled = false;

            AddKeys();
            AddHandler(KeyDownEvent, (s, e) => StudioKeyboard.Held = e.KeyModifiers, handledEventsToo: true);
            AddHandler(KeyUpEvent, (s, e) => StudioKeyboard.Held = e.KeyModifiers, handledEventsToo: true);
            AddHandler(PointerMovedEvent, (s, e) => StudioKeyboard.Held = e.KeyModifiers, handledEventsToo: true);
            AddHandler(KeyDownEvent, OnViewKey, RoutingStrategies.Bubble);
            AddHandler(KeyDownEvent, OnSingleKey, RoutingStrategies.Bubble);
            AddHandler(KeyDownEvent, OnSessionKey, RoutingStrategies.Tunnel);
            AddHandler(KeyDownEvent, OnNotesKey, RoutingStrategies.Tunnel);
            // Space: play and stop in every view, before a focused button takes it; not while typing.
            _ = new TransportKeys(this, () => tabs.ItemCount > 0 ? host.Core : null, () => detail?.IsOpen == true && InDetail(FocusManager?.GetFocusedElement()));

            Opened += (s, e) => open.Add(this);
            Closed += (s, e) => { open.Remove(this); if (EmptyStates.AddMachine == (Action)AddMachine) EmptyStates.AddMachine = null; };

            refresh.Tick += (s, e) => Refresh();
            if (host.Core != null) OnStarted();
            else host.Started += OnStarted;
        }

        static readonly List<MainWindow> open = new List<MainWindow>();

        /// <summary>The main windows open, oldest first (one in the app; tests open more).</summary>
        internal static IReadOnlyList<MainWindow> OpenWindows => open;

        BuzzGUI.Common.ManagedActionStack Stack => host.Core?.SongCore?.ActionStack;

        /// <summary>
        /// The selected view, when it has edit commands of its own and this is the key window: on a Mac every window has the
        /// menus (ui-gallery.md), and ⌘Z in a machine window undoes in the song, not in the Clip editor behind it.
        /// </summary>
        IStudioEditTarget Target
        {
            get
            {
                if (ActiveWindow != this) return null;
                // The Audio page's waveform, when the keyboard is in it (WM1): Select All, Delete and Deselect are its markers', not the view behind it.
                if (detail?.IsOpen == true && detail.IsAudio && detail.AudioPage is Views.Audio.AudioClipPage audioPage && (audioPage.WaveFocused(FocusManager?.GetFocusedElement()) || audioPage.EnvelopeFocused)) return audioPage;
                if (detail?.IsOpen == true && InDetail(FocusManager?.GetFocusedElement())) return detail.Page as IStudioEditTarget;
                return (tabs.SelectedItem as TabItem)?.Content as IStudioEditTarget;
            }
        }

        /// <summary>Whether this control is in the detail panel's Clip editor.</summary>
        bool InDetail(object element) => detail?.Page is Visual page && element is Visual v && (ReferenceEquals(page, v) || page.IsVisualAncestorOf(v));

        /// <summary>
        /// The text box with the keyboard focus, if any: the Edit commands act on it first, as a Mac app's
        /// act on the first responder (the menu bar's key equivalents may reach the menu before the box).
        /// </summary>
        TextBox FocusedText => FocusManager?.GetFocusedElement() as TextBox;

        /// <summary>The focused text box when it has an undo history of its own (not Song Notes' editor).</summary>
        TextBox FocusedOwnUndo => FocusedText is { } t && t is not Views.Notes.SongHistoryTextBox ? t : null;

        void Cut() { if (FocusedText is { } t) t.Cut(); else Target?.Cut(); }
        void Copy() { if (FocusedText is { } t) t.Copy(); else Target?.Copy(); }
        void Paste() { if (FocusedText is { } t) t.Paste(); else Target?.Paste(); }

        /// <summary>The views' tabs, once the engine runs.</summary>
        public TabControl Tabs => tabs;

        /// <summary>Retired permanent right-side InspectorPanel (always null; History, Song Notes, MIDI Page, Mixer, and Session Clip Properties live in dedicated locations).</summary>
        internal Views.Inspector.InspectorPanel Inspector => null;
        internal Shell.ViewSwitcher Switcher => switcher;
        internal Avalonia.Controls.Primitives.ToggleButton HistoryButton => historyButton;
        internal Avalonia.Controls.Primitives.ToggleButton NotesButton => notesButton;
        internal Avalonia.Controls.Primitives.ToggleButton MixerWindowButton => mixerWindowButton;
        internal Button MidiPageButton => midiPageButton;
        internal Views.Session.SessionView SessionView => sessionView;
        internal Views.Sequence.SequenceView SequenceView => sequenceView;

        /// <summary>The browser on the left (P3a), once the engine runs.</summary>
        internal Views.Browser.BrowserPanel Browser => browser;

        /// <summary>The detail panel under the view: Clip (Piano Roll / Audio) and Device.</summary>
        internal Views.Detail.DetailPanel Detail => detail;

        public TransportBar Transport => transport;

        Views.Midi.MapLayer mapLayer;
        Views.Midi.MapList mapList;
        Grid bodyHost;

        /// <summary>The MIDI map layer (MM1): map mode, badges, the MIDI button and the "What Moves It" panel (#374).</summary>
        internal Views.Midi.MapLayer MapLayer => mapLayer;

        /// <summary>The "Everything Mapped" list docked at the right while Map mode is on (#374).</summary>
        internal Views.Midi.MapList MapList => mapList;

        /// <summary>Map mode on or off (Edit &gt; MIDI Map).</summary>
        internal void ToggleMapMode() => mapLayer?.Mode.Toggle();

        /// <summary>Turns Map mode on with the list filtered to the requested kind(s) (#374).</summary>
        internal void OpenMapList(bool midi, bool modulation, bool expandAddByName = false, IModulator preselect = null)
        {
            if (mapLayer == null || mapList == null) return;
            mapList.SetFilter(midi, modulation);
            if (!mapLayer.Mode.Active) mapLayer.Mode.Enter();
            if (expandAddByName) mapList.OpenAddByName(preselect);
            mapList.Refresh();
            UpdateMapListLayout();
        }

        /// <summary>The window's own menu (null on a Mac, where the menu bar has it).</summary>
        public Menu WindowMenu => menu;

        /// <summary>The status line's text now (for tests).</summary>
        public string StatusText => status.Text;

        /// <summary>A start-up step, shown until the views replace it.</summary>
        public void ShowStep(string step) => startup.Text = step;

        sealed class SessionClipLink : Views.Session.SessionView.IInspectorLink
        {
            readonly MainWindow window;
            public SessionClipLink(MainWindow window) => this.window = window;

            // #368: Clip can be visible alongside Device, so check ClipShown instead of last-chosen IsClip.
            public bool IsOpen => window.detail is { IsOpen: true, IsSessionClipContext: true, ClipShown: true };

            public void Open() => window.OpenSessionClipView();

            public void Toggle()
            {
                if (IsOpen) window.detail?.Close();
                else Open();
            }
        }

        internal void OpenSessionClipView()
        {
            if (detail == null) return;
            detail.SetSessionClipContext(true);
            detail.IsClipPropertiesCollapsed = false;
            var sel = host.Core != null ? StudioSelection.For(host.Core) : null;
            var clip = sel?.Clip;
            if (clip != null && host.Core?.SessionLayout?.IsAudioClip(clip) == true)
            {
                OpenAudio(clip);
                return;
            }
            detail.LeaveAudio();
            detail.ShowClip(detail.IsMaximised);
            if (clip != null) ClipView.Edit(clip);
            else ClipView.Show();
        }

        void OnSequenceClipChosen(IClip clip)
        {
            if (clip == null || detail == null || host.Core == null) return;
            StudioSelection.For(host.Core).Set(clip.Machine, clip, sequenceView ?? (object)this);
            detail.SetSessionClipContext(false);
            if (host.Core.SessionLayout?.IsAudioClip(clip) == true)
            {
                OpenAudio(clip);
                return;
            }
            detail.LeaveAudio();
            detail.ShowClip(detail.IsMaximised);
            ClipView.Edit(clip);
        }

        void FollowSessionClipSelection(object source)
        {
            if (detail == null || host.Core == null) return;
            var sel = StudioSelection.For(host.Core);
            detail.SetSessionClipContext(sel.FromSession);
            if (sel.FromSession) detail.ClipProperties?.UpdateStatus();
        }

        void SyncToolButtons()
        {
            if (clipSwitch != null) clipSwitch.IsChecked = detail?.IsOpen == true && detail.ClipShown;
            if (deviceSwitch != null) deviceSwitch.IsChecked = detail?.IsOpen == true && detail.DeviceShown;
            transport.Browser.IsChecked = browser?.IsOpen == true;
            transport.Map.IsChecked = mapLayer?.Mode.Active == true;
            if (historyButton != null) historyButton.IsChecked = Views.Inspector.HistoryWindow.IsOpenNow;
            if (notesButton != null) notesButton.IsChecked = Views.Notes.SongNotesWindow.IsOpenNow;
            if (mixerWindowButton != null)
            {
                mixerWindowButton.IsChecked = MixerSwitchIsSession ? host.Core?.SessionLayout?.Document?.ShowMixer == true : Views.Mixer.MixerWindow.IsOpenNow;
                ToolTip.SetTip(mixerWindowButton, StudioKeymap.Tip(MixerSwitchIsSession ? "view.mixer" : "view.mixerwindow"));
            }
        }

        void OnHistoryWindowChanged() => Dispatcher.UIThread.Post(SyncToolButtons);
        void OnNotesWindowChanged() => Dispatcher.UIThread.Post(SyncToolButtons);
        void OnMixerWindowChanged() => Dispatcher.UIThread.Post(SyncToolButtons);

        void OnStarted()
        {
            root.Children.Remove(startup);
            foreach (var view in StudioViews.All)
            {
                Avalonia.Controls.Control content;
                try
                {
                    content = view.Create(host);
                }
                catch (Exception e)
                {
                    host.Log($"The {view.Title} view failed: {e}");
                    content = new TextBlock { Text = $"{view.Title}: {e.Message}", Foreground = StudioTokens.ErrorTextBrush, Margin = new Thickness(12) };
                }
                tabs.Items.Add(new TabItem { Header = view.Title, Content = content });
                switcher.Add(view.Title, ToolTipFor(view.Title), () => ShowView(view.Title));
                sessionView ??= content as Views.Session.SessionView;
                sequenceView ??= content as Views.Sequence.SequenceView;
            }
            ShowView(StudioViews.FirstShown);

            EmptyStates.AddMachine = AddMachine;          // the empty states' "Add machine…" (P3i)
            browser = new Views.Browser.BrowserPanel(host.Core, host.Registry, p => ClipView.Edit(p));
            var clipPage = new ClipPage(host);
            // Fork (neo-audio.md NA3): the Audio editor, shown automatically inside Detail ▸ Clip when an audio clip is selected.
            audioPage = host.Core != null ? new Views.Audio.AudioClipPage(host.Core) { ViewShown = () => SelectedTitle } : null;
            detail = new Views.Detail.DetailPanel(host.Registry, clipPage,
                host.Core != null ? new Views.Device.DeviceDock(host.Core) : null, audioPage);

            if (sessionView != null)
            {
                // Move SessionView's ClipPanel into DetailPanel's collapsible left Session Clip Properties pane.
                detail.SetClipProperties(sessionView.MoveClipPanelToDetail(new SessionClipLink(this)));
                transport.Tools.Children.Add(sessionView.TakeTempoTools());      // #371: nudge and sync bend the whole song's tempo
            }
            Views.Sequence.SequenceTab.ClipChosen += OnSequenceClipChosen;
            Views.Inspector.HistoryWindow.StateChanged += OnHistoryWindowChanged;
            Views.Notes.SongNotesWindow.StateChanged += OnNotesWindowChanged;
            Views.Mixer.MixerWindow.StateChanged += OnMixerWindowChanged;
            if (host.Core?.SessionLayout is { } sessionLayout) sessionLayout.Changed += OnMixerWindowChanged;      // #371: the Mixer switch shows the Session's own mixer

            if (host.Core != null)
            {
                Views.Mixer.MixerView.DeviceOpener = m => ShowDevice();
                Platform.StudioMachineUiHost.MasterOpener = OpenMasterMixer;
                Views.Mixer.TrackColour.Install();
                StudioSelection.For(host.Core).Changed += FollowMasterSelection;
                StudioSelection.For(host.Core).Changed += FollowSessionClipSelection;
            }
            if (audioPage != null)
            {
                Views.Audio.AudioClipPage.Opener = OpenAudio;
                audioPage.ShowSession = () => ShowView("Session");
                audioPage.ShowArrangement = () => ShowView("Arrangement");
                StudioSelection.For(host.Core).Changed += FollowAudioSelection;
            }
            Views.Detail.EnvelopeOpener.Open = OpenEnvelope;
            Platform.StudioMachineUiHost.DeviceOpener = OpenDevice;
            { var weak = new WeakReference<MainWindow>(this); Views.Device.DeviceMenus.ShowArrangement = () => { if (weak.TryGetTarget(out var w)) w.ShowView("Arrangement"); }; }
            clipPage.Reveal = () =>
            {
                detail.LeaveAudio();
                detail.ShowClip(detail.IsMaximised);
            };
            clipPage.ShowSequence = () => ShowView("Arrangement");

            tabs.TemplateApplied += (s, e) =>
            {
                if (e.NameScope.Find<Avalonia.Controls.Control>("PART_ItemsPresenter") is { } strip) strip.IsVisible = false;
            };
            tabs.SelectionChanged += (s, e) => { switcher.Select(SelectedTitle); SyncToolButtons(); };
            switcher.Select(SelectedTitle);

            // #368: Mixer is a switch on the bottom line; History, Song Notes and MIDI Page are in the top bar's "⋯" panel.
            mixerWindowButton = StudioButtons.KeepFocus(new Avalonia.Controls.Primitives.ToggleButton { Content = "Mixer", VerticalAlignment = VerticalAlignment.Center });
            Avalonia.Automation.AutomationProperties.SetName(mixerWindowButton, "Mixer Window");
            ToolTip.SetTip(mixerWindowButton, StudioKeymap.Tip("view.mixerwindow"));
            mixerWindowButton.Click += (s, e) => ToggleMixer();

            historyButton = StudioButtons.KeepFocus(new Avalonia.Controls.Primitives.ToggleButton { Content = "History", HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center });
            Avalonia.Automation.AutomationProperties.SetName(historyButton, "History & Snapshots");
            ToolTip.SetTip(historyButton, StudioKeymap.Tip("view.history"));
            historyButton.Click += (s, e) => ToggleHistory();

            notesButton = StudioButtons.KeepFocus(new Avalonia.Controls.Primitives.ToggleButton { Content = "Song Notes", HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center });
            Avalonia.Automation.AutomationProperties.SetName(notesButton, "Song Notes");
            ToolTip.SetTip(notesButton, StudioKeymap.Tip("view.notes"));
            notesButton.Click += (s, e) => ToggleSongNotes();

            midiPageButton = StudioButtons.KeepFocus(new Button { Content = "MIDI Page", HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center });
            Avalonia.Automation.AutomationProperties.SetName(midiPageButton, "MIDI Controller Page");
            ToolTip.SetTip(midiPageButton, StudioKeymap.Tip("view.midipage"));
            midiPageButton.Click += (s, e) => Views.Inspector.MidiControllerPageWindow.Open(host, this);

            transport.Tools.Children.Clear();
            transport.Tools.Children.AddRange(new Avalonia.Controls.Control[] { historyButton, notesButton, midiPageButton });
            clipSwitch = PanelSwitch("Clip", "view.clip", () => detail?.ToggleClip());
            deviceSwitch = PanelSwitch("Device", "view.device", () => detail?.ToggleDevice());
            panelSwitches.Children.Clear();
            panelSwitches.Children.AddRange(new Avalonia.Controls.Control[] { clipSwitch, deviceSwitch, mixerWindowButton });
            viewHost.Children.Add(tabs);
            Grid.SetRow(viewHost, 0);
            Grid.SetRow(detail, 1);
            centre.Children.Add(viewHost);
            centre.Children.Add(detail);
            body.Children.Add(browser);
            body.Children.Add(centre);
            bodyHost = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            Grid.SetColumn(body, 0);
            bodyHost.Children.Add(body);
            root.Children.Add(bodyHost);
            if (host.Core.MidiMapping != null)
            {
                Views.Midi.SelectionBridge.Attach(host.Core);
                var shell = new Grid();
                Content = null;
                shell.Children.Add(frame);
                mapLayer = new Views.Midi.MapLayer(host.Core, root);
                mapList = new Views.Midi.MapList(host.Core, mapLayer);
                mapLayer.MapList = mapList;
                Grid.SetColumn(mapList, 1);
                bodyHost.Children.Add(mapList);
                mapList.VisibilityChanged += UpdateMapListLayout;
                shell.Children.Add(mapLayer);
                Content = shell;
                mapLayer.Attach(this);
                DockPanel.SetDock(mapLayer.Banner, Dock.Top);
                root.Children.Insert(root.Children.IndexOf(bodyHost), mapLayer.Banner);
                Action<IMachine, Views.Device.DeviceParam> openPopover = (machine, p) => mapLayer?.OpenForTarget(ReBuzz.Core.MidiMapping.TargetOf(p.Parameter, p.Track));
                Views.Device.DeviceMenus.OpenMapPopover = openPopover;
                Closed += (s, e) => { if (Views.Device.DeviceMenus.OpenMapPopover == openPopover) Views.Device.DeviceMenus.OpenMapPopover = null; };
            }
            Avalonia.Input.KeyboardNavigation.SetTabIndex(transport, 1);
            Avalonia.Input.KeyboardNavigation.SetTabIndex(problems, 2);
            Avalonia.Input.KeyboardNavigation.SetTabIndex(body, 3);
            Avalonia.Input.KeyboardNavigation.SetTabIndex(browser, 0);
            Avalonia.Input.KeyboardNavigation.SetTabIndex(centre, 1);
            Avalonia.Input.KeyboardNavigation.SetTabIndex(tabs, 1);
            Avalonia.Input.KeyboardNavigation.SetTabIndex(viewHost, 0);
            Avalonia.Input.KeyboardNavigation.SetTabIndex(detail, 1);
            if (menu != null) Avalonia.Input.KeyboardNavigation.SetTabIndex(menu, 0);
            detail.Changed += ApplyDetailLayout;
            browser.Changed += FitPanels;
            body.SizeChanged += (s, e) => FitPanels();
            SizeChanged += (s, e) => UpdateMapListLayout();
            ApplyDetailLayout();
            SyncToolButtons();
            transport.IsEnabled = true;
            if (host.Agent != null) host.Agent.Changed += Refresh;
            refresh.Start();
            Refresh();
        }

        // ------------------------------------------------------------------ the panels

        /// <summary>The least width the main view keeps; the side panel gives way to it in a narrow window.</summary>
        internal const double MinMainWidth = 360;

        /// <summary>The least height the main view keeps above the detail panel.</summary>
        internal const double MinMainHeight = 160;

        /// <summary>The detail panel docked under the view, or over all of it (maximised).</summary>
        void ApplyDetailLayout()
        {
            if (detail == null) return;
            bool max = detail.IsMaximised;
            centre.RowDefinitions[0].Height = max ? new GridLength(0) : GridLength.Star;
            centre.RowDefinitions[1].Height = max ? GridLength.Star : GridLength.Auto;
            viewHost.IsVisible = !max;
            // #368: the devices under a clip are its machine's, also when nothing was selected since the clip editor opened on its last clip.
            if (detail.BothShown && detail.IsPianoRoll && host.Core != null && StudioSelection.For(host.Core).Machine == null && ClipView.Page?.Clip is { Machine: { } player } shown)
                StudioSelection.For(host.Core).Set(player, shown, this);
            SyncToolButtons();
            sessionView?.InspectorChanged();
            FitPanels();
        }

        /// <summary>
        /// Keeps the main view usable: in a narrow window the browser gives way to MinMainWidth (down to its rail);
        /// in a low window the detail panel is capped to leave MinMainHeight above it.
        /// </summary>
        void FitPanels()
        {
            if (browser == null) return;
            if (body.Bounds.Width > 0)
            {
                double room = body.Bounds.Width - MinMainWidth;
                browser.Fit(browser.IsOpen ? Math.Max(0, room) : double.PositiveInfinity);
            }
            if (detail != null && body.Bounds.Height > 0)
                detail.MaxHeight = detail.IsMaximised ? double.PositiveInfinity : Math.Max(Views.Detail.DetailPanel.BarHeight, body.Bounds.Height - MinMainHeight);
            UpdateMapListLayout();
        }

        /// <summary>#374: docks the Map list at the right (320 px) at 1100 px and wider, or overlays it in narrow windows.</summary>
        void UpdateMapListLayout()
        {
            if (mapList == null || bodyHost == null) return;
            double w = !double.IsNaN(Width) && Width > 0
                ? (Bounds.Width > 0 ? Math.Min(Bounds.Width, Width) : Width)
                : Bounds.Width;
            bool overlay = mapList.IsVisible && w > 0 && w < Views.Midi.MapList.OverlayThreshold;
            mapList.IsOverlay = overlay;
            if (overlay)
            {
                Grid.SetColumn(mapList, 0);
                mapList.HorizontalAlignment = HorizontalAlignment.Right;
                mapList.ZIndex = 10;
            }
            else
            {
                Grid.SetColumn(mapList, 1);
                mapList.HorizontalAlignment = HorizontalAlignment.Stretch;
                mapList.ZIndex = 0;
            }
        }

        // ------------------------------------------------------------------ menus and keys

        // Fork (ux-overhaul.md §4): the menus, the window's keys, the shortcuts window and the tooltips come from one keymap
        // (Commands/StudioKeymap): a key is written once, and ⌘D, ⌫, ⌘A, ⌘R mean the same in every view.

        /// <summary>Command on macOS, Control elsewhere.</summary>
        internal static KeyModifiers CommandModifiers => OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

        static KeyGesture Keys(Key key, KeyModifiers mods = KeyModifiers.None) => new KeyGesture(key, mods);

        static MenuEntry Item(string header, Action run, KeyGesture key = null, Func<bool> can = null, bool nativeKey = true) =>
            new MenuEntry { Header = header, Run = run, Gesture = key, CanRun = can, NativeKey = nativeKey };

        static MenuEntry Sub(string header, Func<IEnumerable<MenuEntry>> items) => new MenuEntry { Header = header, Items = items };

        /// <summary>
        /// A command of the keymap as a menu entry. On a Mac a key the menu bar mustn't take (Space, ⌫, the single-key
        /// transport keys) is written in the item's text instead: "Record (R)".
        /// </summary>
        static MenuEntry Command(string id, bool mac, Action run, Func<bool> can = null, Func<bool> isChecked = null)
        {
            var c = StudioKeymap.Get(id);
            var key = c.Gesture(mac);
            string header = c.Title;
            bool inText = mac && !c.Native && key != null;
            if (inText) header += " (" + KeyText.Of(key, true) + ")";
            return new MenuEntry { Header = header, Run = run, CanRun = can, IsChecked = isChecked, Gesture = key, NativeKey = c.Native, KeyInText = inText, KeySuffix = inText ? header.Substring(c.Title.Length) : null };
        }

        /// <summary>
        /// The macOS app menu, whole, as Mac apps have it: About, Preferences… (⌘,), Services, Hide NeoBuzz Live (⌘H),
        /// Hide Others (⌥⌘H), Show All, Quit NeoBuzz Live (⌘Q). Fork (ui-gallery.md): Avalonia's own standard items are
        /// left out (MacOSPlatformOptions.DisableDefaultApplicationMenuItems): their Quit has no name and their Hide
        /// Others is on ⌥⌘Q. Set on the application before Avalonia's exporter starts (App.Initialize), else Avalonia's
        /// "About Avalonia" menu stays.
        /// </summary>
        internal static IEnumerable<MenuEntry> AppMenuModel(StudioHost host) => new[]
        {
            Item("About " + Product.Name, () => AboutWindow.Open()),
            MenuEntry.Separator,
            // Always on: the menu is made before the engine runs, and Preferences opens only once it does.
            Item("Preferences…", () => PreferencesWindow.Open(host), Keys(Key.OemComma, KeyModifiers.Meta)),
            MenuEntry.Separator,
            new MenuEntry { Header = "Services", Items = () => Array.Empty<MenuEntry>(), IsServices = true },
            MenuEntry.Separator,
            Item("Hide " + Product.Name, MacApp.Hide, Keys(Key.H, KeyModifiers.Meta)),
            Item("Hide Others", MacApp.HideOthers, Keys(Key.H, KeyModifiers.Meta | KeyModifiers.Alt)),
            Item("Show All", MacApp.ShowAll),
            MenuEntry.Separator,
            Item("Quit " + Product.Name, Quit, Keys(Key.Q, KeyModifiers.Meta)),
        };

        internal IEnumerable<MenuEntry> AppMenuModel() => AppMenuModel(host);

        /// <summary>Quit: the windows close as they do when the app quits (a changed song asks first).</summary>
        static void Quit()
        {
            if (Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
                desktop.TryShutdown();
        }

        /// <summary>The window the keyboard is in (the key window on a Mac), else this one.</summary>
        Window ActiveWindow => App.Windows.LastOrDefault(w => w.IsActive && w.IsVisible) ?? this;

        /// <summary>
        /// The menus: File, Edit, Transport, View, Window, Help. On a Mac (<paramref name="mac"/>)
        /// About, Preferences and Quit are in the app menu instead.
        /// </summary>
        internal IEnumerable<MenuEntry> MenuModel(bool mac)
        {
            bool running() => host.Core != null;
            // While an export renders, the song is the render's: File, Edit and Transport (the commands that act on it) wait (UI-7).
            yield return Sub("_File", () => MenuEntry.UnlessRendering(FileItems(mac, running)));
            yield return Sub("_Edit", () => MenuEntry.UnlessRendering(EditItems(mac)));
            yield return Sub("_Transport", () => MenuEntry.UnlessRendering(TransportItems(mac, running)));
            yield return Sub("_View", () => ViewItems(mac));
            yield return Sub("_Window", () => WindowItems(mac, running));
            yield return Sub("_Help", () => HelpItems(mac));
        }

        IEnumerable<MenuEntry> FileItems(bool mac, Func<bool> running)
        {
            yield return Command("file.new", mac, () => _ = App.Safely(() => SongFiles.New(), "New Song"), running);
            yield return Command("file.open", mac, () => _ = App.Safely(() => SongFiles.Open(), "Open Song"), running);
            yield return Sub("Open _Recent", () => RecentFiles.Menu(host.Registry));
            yield return MenuEntry.Separator;
            var close = Command("file.close", mac, CloseFromMenu);
            if (ActiveWindow == this) close.Header = "_Close Song";
            yield return close;
            yield return Command("file.save", mac, () => _ = App.Safely(() => SongFiles.Save(), "Save Song"), running);
            yield return Command("file.saveas", mac, () => _ = App.Safely(() => SongFiles.SaveAs(), "Save Song As"), running);
            yield return Command("file.export", mac, () => _ = ExportSheet.Open(host.Core), running);
            // Fork (docs/specs/stem-separation.md): an audio file into stems on new Neo Audio tracks.
            yield return new MenuEntry { Header = "Separate _Stems from Audio File…", Run = () => _ = StemFlow.SeparateFile(), CanRun = running };
            yield return Command("file.revert", mac, () => _ = RevertToSaved(), () => running() && host.Core.SongCore.SongName != null && host.Core.Modified);
            if (!mac)
            {
                yield return MenuEntry.Separator;
                yield return Command("file.exit", mac, Close);
            }
        }

        IEnumerable<MenuEntry> EditItems(bool mac)
        {
            yield return Command("edit.undo", mac, () => undo.Execute(null), () => undo.CanExecute(null));
            yield return Command("edit.redo", mac, () => redo.Execute(null), () => redo.CanExecute(null));
            yield return MenuEntry.Separator;
            yield return Command("edit.cut", mac, Cut);
            yield return Command("edit.copy", mac, Copy);
            yield return Command("edit.paste", mac, Paste);
            yield return Command("edit.duplicate", mac, Duplicate);
            yield return Command("edit.delete", mac, Delete);
            yield return MenuEntry.Separator;
            yield return Command("edit.search", mac, OpenSearch, () => host.Core != null);
            yield return MenuEntry.Separator;
            yield return Command("edit.selectall", mac, SelectAll);
            yield return Command("edit.deselect", mac, DeselectAll);
            yield return MenuEntry.Separator;
            yield return Command("edit.rename", mac, Rename);
            yield return MenuEntry.Separator;
            yield return Command("edit.mapmode", mac, ToggleMapMode, () => host.Core?.MidiMapping != null, () => mapLayer?.Mode.Active == true);
            yield return Command("track.previous", mac, () => transport.Tracks.Step(-1), () => host.Core?.MidiMapping != null);
            yield return Command("track.next", mac, () => transport.Tracks.Step(1), () => host.Core?.MidiMapping != null);
            yield return MenuEntry.Separator;
            yield return Command("edit.songproperties", mac, () => _ = Tools.SongPropertiesDialog.Ask(host.Core), () => host.Core?.SongCore != null);
            if (!mac)
            {
                yield return MenuEntry.Separator;
                yield return Command("edit.preferences", mac, ShowPreferences, () => host.Core != null);
            }
        }

        IEnumerable<MenuEntry> TransportItems(bool mac, Func<bool> running)
        {
            // Space is the window's (TransportKeys), not a menu bar key equivalent, which would take it from text boxes; the
            // single-key transport keys likewise (OnSingleKey): the Mac's menu bar shows them in the text.
            // UX44 (A-071): one Play or Stop item (F5 and F8 stay the window's keys and the buttons' tooltips name them); the single keys follow as right-aligned hints.
            yield return Command("transport.playstop", mac, () => TransportCommands.TogglePlaying(host.Core), running);
            yield return Command("transport.record", mac, () => transport.ToggleRecord(), running, () => transport.Recording);
            yield return MenuEntry.Separator;
            yield return Command("transport.overdub", mac, () => transport.ToggleOverdub(), running, () => transport.OverdubOn);
            yield return Command("transport.capture", mac, () => transport.Capture(), running);
            yield return Command("transport.loop", mac, () => transport.ToggleLoop(), running, () => host.Core?.Looping == true);
            yield return Command("transport.metronome", mac, () => transport.ToggleMetronome(), running, () => transport.MetronomeOn);
            yield return Command("transport.start", mac, () => transport.GoToStart(), running);
            yield return MenuEntry.Separator;
            yield return Command("transport.restartaudio", mac, RestartAudio, running);
        }

        /// <summary>The keymap's command for a view's tab.</summary>
        static string ViewCommand(string title) => title switch
        {
            "Machines" => "view.machines",
            "Arrangement" => "view.sequence",
            "Session" => "view.session",
            "Clip" => "view.clip",
            _ => null,
        };

        IEnumerable<MenuEntry> ViewItems(bool mac)
        {
            foreach (var view in StudioViews.All)
            {
                string title = view.Title;
                string id = ViewCommand(title);
                yield return Command(id, mac, () => ShowView(title), () => tabs.ItemCount > 0, () => SelectedTitle == title);
            }
            // #368: menu ticks reflect each page's actual visibility, not exclusivity.
            yield return Command("view.clip", mac, ShowClipTab, () => detail != null, () => detail?.IsOpen == true && detail.ClipShown);
            yield return Command("view.notes", mac, ShowSongNotes, () => host.Core != null,
                () => Views.Notes.SongNotesWindow.IsOpenNow);
            yield return Command("view.history", mac, ToggleHistory, () => host.Core != null,
                () => Views.Inspector.HistoryWindow.IsOpenNow);
            yield return Command("view.mixerwindow", mac, ToggleMixerWindow, () => host.Core != null,
                () => Views.Mixer.MixerWindow.IsOpenNow);
            yield return MenuEntry.Separator;
            yield return Command("view.browser", mac, () => browser?.Toggle(), () => browser != null, () => browser?.IsOpen == true);
            yield return Command("view.addmachine", mac, AddMachine, () => host.Core != null);
            yield return Command("view.tidyup", mac, TidyUpMachines, () => host.Core?.SongCore != null);
            yield return Command("view.tracks", mac, () => Views.Machines.MachineTracksPreference.On = !Views.Machines.MachineTracksPreference.On, () => host.Core != null, () => Views.Machines.MachineTracksPreference.On);
            yield return Command("view.notewires", mac, () => Views.Machines.NoteWiresPreference.On = !Views.Machines.NoteWiresPreference.On, () => host.Core != null, () => Views.Machines.NoteWiresPreference.On);
            yield return Sub("_Detail", () => DetailItems(mac));
            yield return Command(Shell.Commands.StudioKeymap.MaximizeId, mac, ToggleDetailMaximised, () => detail != null, () => detail?.IsMaximised == true);
            yield return Command("device.find", mac, FindParameter, () => detail?.DevicePage != null);
            yield return Command("device.window", mac, OpenSelectedDeviceWindow, () => SelectedMachineForWindow() != null);
            yield return Command("view.samples", mac, () => Views.Samples.SamplesWindow.Open(this), () => host.Core != null);
            yield return Command("view.modulation", mac, () => OpenMapList(midi: false, modulation: true), () => host.Core?.MidiMapping != null,
                () => mapLayer?.Mode.Active == true && mapList?.ModulationChip.IsChecked == true && mapList?.MidiChip.IsChecked != true);
            // Fork (ux-overhaul.md P6b): ReBuzz.exe's tool windows.
            yield return MenuEntry.Separator;
            yield return Command("view.cpu", mac, () => Tools.CpuMonitorWindow.Open(host, this), () => host.Core?.SongCore != null, () => Tools.CpuMonitorWindow.Current != null);
            yield return Command("view.recorder", mac, () => Tools.HardDiskRecorderWindow.Open(host, this), () => host.Core?.SongCore != null, () => Tools.HardDiskRecorderWindow.Current != null);
            yield return Command("view.console", mac, () => Tools.DebugConsoleWindow.Open(host, this), null, () => Tools.DebugConsoleWindow.Current != null);
            yield return Command("view.midibindings", mac, () => OpenMapList(midi: true, modulation: false), () => host.Core?.MidiMapping != null,
                () => mapLayer?.Mode.Active == true && mapList?.MidiChip.IsChecked == true && mapList?.ModulationChip.IsChecked != true);
            yield return Command("view.midipage", mac, () => Views.Inspector.MidiControllerPageWindow.Open(host, this), () => host.Core?.MidiMapping != null, () => Views.Inspector.MidiControllerPageWindow.Current != null);
            yield return Command("view.pianokeyboard", mac, () => Tools.PianoKeyboardWindow.Open(host, this), () => host.Core?.SongCore != null, () => Tools.PianoKeyboardWindow.Current != null);
        }

        /// <summary>View ▸ Detail: the panel's show and hide, then its two tabs (Clip, Device).</summary>
        IEnumerable<MenuEntry> DetailItems(bool mac)
        {
            yield return Command("view.detail", mac, () => detail?.Toggle(), () => detail != null, () => detail?.IsOpen == true);
            yield return MenuEntry.Separator;
            var clipCmd = StudioKeymap.Get("view.clip");
            yield return new MenuEntry
            {
                Header = clipCmd.Title,
                Run = ShowClipTab,
                CanRun = () => detail != null,
                IsChecked = () => detail?.IsOpen == true && detail.ClipShown,
                Gesture = StudioKeymap.DetailKey(0, mac),
            };
            yield return Command("view.device", mac, ShowDevice, () => detail?.DevicePage != null, () => detail?.IsOpen == true && detail.DeviceShown);
        }

        /// <summary>The song's name as the Window menu lists it: "Night Drive", or "Night Drive — edited" once it has changed.</summary>
        string SongMenuName()
        {
            var core = host.Core;
            if (core?.SongCore == null) return Title;
            string name = core.SongCore.SongName == null ? "Untitled" : Path.GetFileNameWithoutExtension(core.SongCore.SongName);
            return core.Modified ? name + " — edited" : name;
        }

        IEnumerable<MenuEntry> WindowItems(bool mac, Func<bool> running)
        {
            // The key window's, as on a Mac: Preferences minimizes itself.
            yield return Command("window.minimize", mac, () => ActiveWindow.WindowState = WindowState.Minimized);
            yield return Command("window.zoom", mac, () => { var w = ActiveWindow; w.WindowState = w.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; });
            if (mac) yield return Command("window.front", mac, BringAllToFront);
            // The open windows (machine editors, the piano roll, Preferences…), so a window behind another is found again.
            var open = App.Windows.Where(w => w.IsVisible && !string.IsNullOrEmpty(w.Title)).ToList();
            if (open.Count > 0)
            {
                yield return MenuEntry.Separator;
                foreach (var w in open)
                {
                    var window = w;
                    // UX44 (A-073): the song's window by the song's name, not by its title bar ("Night Drive.nbl • — NeoBuzz Live").
                    string name = window == this ? SongMenuName() : window.Title;
                    yield return new MenuEntry { Header = name.Replace("_", "__"), Run = () => window.Activate(), IsChecked = () => window.IsActive };
                }
            }
            yield return MenuEntry.Separator;
            yield return Command("window.agent", mac, ShowAgent, running);
        }

        IEnumerable<MenuEntry> HelpItems(bool mac)
        {
            // UX44 (A-072): the guide, the shortcuts, then the two ways to report a problem.
            yield return Command("help.guide", mac, () => HelpActions.OpenGuide(this));
            yield return Command("help.shortcuts", mac, ShowShortcuts);
            yield return MenuEntry.Separator;
            yield return Command("help.report", mac, () => HelpActions.ReportProblem(this));
            yield return Command("help.logfolder", mac, () => HelpActions.ShowLogFolder(this, LogFolder()), () => HelpActions.HasLogFolder(LogFolder()));
            if (!mac)
            {
                yield return MenuEntry.Separator;
                yield return Command("help.about", mac, () => AboutWindow.Open());
            }
        }

        /// <summary>The keyboard shortcuts as text, one per line (the keymap's, as the shortcuts window lists them).</summary>
        internal static string ShortcutsText(bool mac) =>
            string.Join("\n", ShortcutsWindow.AllRows(mac).Select(r => $"{r.Keys}\t{r.What} ({r.Section})"));

        void ShowShortcuts() => ShortcutsWindow.Open(this, host);

        /// <summary>The folder with the log files (the agent's), or null before the studio has started.</summary>
        string LogFolder()
        {
            try { return host.Agent?.LogFolder; }
            catch (Exception) { return null; }
        }

        void BringAllToFront()
        {
            if (OperatingSystem.IsMacOS()) MacApp.BringAllToFront();
            else foreach (var w in App.Windows.Where(w => w.IsVisible).ToList()) w.Activate();
        }

        /// <summary>The Session View's mixer, shown or hidden (⌥⌘M), from any view.</summary>
        void ToggleSessionMixer()
        {
            var layout = host.Core?.SessionLayout;
            if (layout == null) return;
            layout.SetShowMixer(!layout.Ensure().ShowMixer);
            ShowView("Session");
        }

        // ---- Edit: the focused text box first, then the selected view (IStudioEditTarget)

        bool forwardingKey;

        /// <summary>
        /// A command of the selected view. On a Mac the menu bar takes a key equivalent before the window: when the view
        /// doesn't take the command, the key goes to the focused control as if typed, so the tracker's own ⌘R (randomize)
        /// and ⌘W (rotate) still work. True when something took it.
        /// </summary>
        bool FromMenu(string id, Func<bool> command)
        {
            if (forwardingKey) return false;
            if (command()) return true;
            var key = StudioKeymap.Get(id).Gesture(true);
            if (key == null || MacApp.KeyThatChoseTheMenuItem() != key.Key) return false;
            forwardingKey = true;
            try
            {
                return SendKey(key);
            }
            finally
            {
                forwardingKey = false;
            }
        }

        void Duplicate() => FromMenu("edit.duplicate", () => Target?.Duplicate() == true);

        void Delete()
        {
            if (FocusedText is { IsReadOnly: false } t)
            {
                if (!string.IsNullOrEmpty(t.SelectedText)) t.SelectedText = "";
                return;
            }
            Target?.Delete();
        }

        void SelectAll()
        {
            if (FocusedText is { } t) t.SelectAll();
            else FromMenu("edit.selectall", () => Target?.SelectAll() == true);
        }

        void DeselectAll()
        {
            if (FocusedText is { } t) t.ClearSelection();
            else FromMenu("edit.deselect", () => Target?.DeselectAll() == true);
        }

        void Rename() => FromMenu("edit.rename", () => Target?.Rename() == true);

        /// <summary>Close (⌘W): the window in front; on the main window, closes the song (asking to save first).</summary>
        void CloseFromMenu() => CloseFrontOrSong();

        void CloseFrontOrSong()
        {
            var front = ActiveWindow;
            if (front != this)
            {
                front.Close();
                return;
            }
            if (host.Core != null) _ = App.Safely(() => SongFiles.New(), "New Song");
        }

        /// <summary>Revert to Saved: the saved song again, after asking (the changes since are lost).</summary>
        async System.Threading.Tasks.Task RevertToSaved()
        {
            var core = host.Core;
            string path = core?.SongCore.SongName;
            if (path == null || !core.Modified) return;
            var answer = await Dialogs.Ask($"Revert to the saved “{Path.GetFileNameWithoutExtension(path)}”? The changes made since it was saved are lost.",
                                           Product.Name, ReBuzz.Core.UserButtons.YesNo, DialogChoices.Revert);
            if (answer != ReBuzz.Core.UserAnswer.Yes) return;
            core.Modified = false;
            core.TryOpenSongFile(path);
        }

        /// <summary>A key, as the focused control (else the key window) gets it when typed. True when something took it.</summary>
        bool SendKey(KeyGesture key)
        {
            var window = ActiveWindow;
            var target = window.FocusManager?.GetFocusedElement() as Interactive ?? window;
            var e = new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = key.Key, KeyModifiers = key.KeyModifiers };
            target.RaiseEvent(e);
            return e.Handled;
        }

        void AddKeys()
        {
            void Bind(string id, Action run, Func<KeyGesture, bool> which = null)
            {
                foreach (var key in StudioKeymap.Get(id).Gestures())
                    if (which == null || which(key))
                        KeyBindings.Add(new KeyBinding { Gesture = key, Command = new Command(run) });
            }
            static bool Modified(KeyGesture k) => k.KeyModifiers != KeyModifiers.None;
            Bind("file.new", () => _ = App.Safely(() => SongFiles.New(), "New Song"));
            Bind("file.open", () => _ = App.Safely(() => SongFiles.Open(), "Open Song"));
            Bind("file.close", CloseFromMenu);
            Bind("file.save", () => _ = App.Safely(() => SongFiles.Save(), "Save Song"));
            Bind("file.saveas", () => _ = App.Safely(() => SongFiles.SaveAs(), "Save Song As"));
            Bind("file.export", () => _ = ExportSheet.Open(host.Core));
            foreach (var key in StudioKeymap.Get("edit.undo").Gestures()) KeyBindings.Add(new KeyBinding { Gesture = key, Command = undo });
            foreach (var key in StudioKeymap.Get("edit.redo").Gestures()) KeyBindings.Add(new KeyBinding { Gesture = key, Command = redo });
            Bind("edit.cut", Cut);
            Bind("edit.copy", Copy);
            Bind("edit.paste", Paste);
            Bind("edit.duplicate", Duplicate);
            Bind("edit.search", OpenSearch);
            Bind("edit.selectall", SelectAll);
            Bind("edit.deselect", DeselectAll, Modified);
            Bind("edit.rename", Rename);
            Bind("edit.mapmode", ToggleMapMode);
            Bind("track.previous", () => transport.Tracks.Step(-1));
            Bind("track.next", () => transport.Tracks.Step(1));
            Bind("transport.play", () => transport.Play());
            Bind("transport.stop", () => transport.Stop());
            Bind("transport.record", () => transport.ToggleRecord(), Modified2);
            Bind("transport.restartaudio", RestartAudio);
            foreach (var view in StudioViews.All)
            {
                string title = view.Title;
                Bind(ViewCommand(title), () => ShowView(title), k => k.KeyModifiers == CommandModifiers && k.Key >= Key.D1 && k.Key <= Key.D9);
            }
            Bind("view.clip", ShowClipTab);
            Bind("view.notes", ShowSongNotes, k => k.KeyModifiers == CommandModifiers && k.Key == Key.D5);
            Bind("view.history", ToggleHistory);
            Bind("view.mixerwindow", ToggleMixerWindow);
            Bind(Shell.Commands.StudioKeymap.MaximizeId, ToggleDetailMaximised, k => k.Key == Key.F);
            Bind("view.browser", () => browser?.Toggle());
            Bind("view.addmachine", AddMachine);
            Bind("view.inspector", () => detail?.Toggle());
            Bind("view.detail", () => detail?.Toggle());
            Bind("view.device", ShowDevice);
            Bind("device.find", FindParameter);
            Bind("device.window", OpenSelectedDeviceWindow);
            Bind("view.mixer", ToggleSessionMixer);
            Bind("help.shortcuts", ShowShortcuts);
            KeyBindings.Add(new KeyBinding { Gesture = Keys(Key.OemComma, CommandModifiers), Command = new Command(ShowPreferences) });
            if (!OperatingSystem.IsMacOS()) Bind("file.exit", Close);
        }

        /// <summary>An F-key (F7: record), which the window binds; the single keys are OnSingleKey's.</summary>
        static bool Modified2(KeyGesture k) => k.KeyModifiers != KeyModifiers.None || (k.Key >= Key.F1 && k.Key <= Key.F24);

        /// <summary>
        /// The single-key transport keys (R record, C loop, K metronome, Home go to start; ux-overhaul.md §4), after the views
        /// (a bubble handler), in the views that don't type letters, never while typing in a box.
        /// </summary>
        void OnSingleKey(object sender, KeyEventArgs e)
        {
            if (e.Handled || tabs.ItemCount == 0 || e.KeyModifiers != KeyModifiers.None || !SingleKeysWork || TransportKeys.KeepsSpace(e.Source)) return;
            foreach (var (id, run) in singleKeys)
            {
                if (StudioKeymap.Get(id).Gestures().Any(g => g.Key == e.Key && g.KeyModifiers == KeyModifiers.None))
                {
                    run();
                    e.Handled = true;
                    return;
                }
            }
        }

        (string Id, Action Run)[] singleKeys;

        /// <summary>Whether the selected view leaves single letters to the transport: Machines and Session, outside the detail editor.</summary>
        bool SingleKeysWork => SelectedTitle is "Machines" or "Session" && !InDetail(FocusManager?.GetFocusedElement());

        void OnViewKey(object sender, KeyEventArgs e)
        {
            if (e.Handled || tabs.ItemCount == 0 || e.KeyModifiers != KeyModifiers.None) return;
            string title = e.Key switch { Key.F3 => "Machines", Key.F4 => "Arrangement", _ => null };
            if (title == null) return;
            ShowView(title);
            e.Handled = true;
        }

        /// <summary>Ctrl+Tab: the Session View, and back to the arrangement.</summary>
        void OnSessionKey(object sender, KeyEventArgs e)
        {
            if (tabs.ItemCount == 0 || e.KeyModifiers != KeyModifiers.Control || e.Key != Key.Tab) return;
            ShowView(SelectedTitle == "Session" && detail?.IsMaximised != true ? "Arrangement" : "Session");
            e.Handled = true;
        }

        /// <summary>
        /// F10: Song Notes, as Buzz's Info view (machine-safety.md §3.5). Before the window's menu,
        /// which takes F10 to open itself elsewhere.
        /// </summary>
        void OnNotesKey(object sender, KeyEventArgs e)
        {
            if (tabs.ItemCount == 0 || e.KeyModifiers != KeyModifiers.None || e.Key != Key.F10) return;
            ShowSongNotes();
            e.Handled = true;
        }

        /// <summary>Song Notes: opens the Song Notes window and focuses its editor.</summary>
        internal void ShowSongNotes()
        {
            if (host.Core == null) return;
            var w = Views.Notes.SongNotesWindow.Open(host, this);
            w.NotesView.Editor.Focus();
            SyncToolButtons();
        }

        internal void ToggleSongNotes()
        {
            if (host.Core == null) return;
            Views.Notes.SongNotesWindow.Toggle(host, this);
            if (Views.Notes.SongNotesWindow.Current is { } w) w.NotesView.Editor.Focus();
            SyncToolButtons();
        }

        internal void ShowHistory()
        {
            if (host.Core == null) return;
            Views.Inspector.HistoryWindow.Open(host, this);
            SyncToolButtons();
        }

        internal void ToggleHistory()
        {
            if (host.Core == null) return;
            Views.Inspector.HistoryWindow.Toggle(host, this);
            SyncToolButtons();
        }

        /// <summary>Opens the dedicated Full Mixer window (Option 7A).</summary>
        internal void ShowMixer()
        {
            if (host.Core == null) return;
            Views.Mixer.MixerWindow.Open(host, this);
            SyncToolButtons();
        }

        /// <summary>
        /// The bottom line's Mixer switch (#371): with the Session in front, the mixer under its grid; anywhere else the mixer window. An open mixer
        /// window is always what it closes.
        /// </summary>
        bool MixerSwitchIsSession => SelectedTitle == "Session" && !Views.Mixer.MixerWindow.IsOpenNow;

        internal void ToggleMixer()
        {
            if (!MixerSwitchIsSession) { ToggleMixerWindow(); return; }
            ToggleSessionMixer();
            SyncToolButtons();
        }

        internal void ToggleMixerWindow()
        {
            if (host.Core == null) return;
            Views.Mixer.MixerWindow.Toggle(host, this);
            SyncToolButtons();
        }

        /// <summary>A view tab's tooltip: its name and its key.</summary>
        static string ToolTipFor(string title) => ViewCommand(title) is { } id ? $"{title} ({Commands.StudioKeymap.Get(id).KeyLabel()})" : title;

        string SelectedTitle => (tabs.SelectedItem as TabItem)?.Header as string;

        /// <summary>Selects a view's tab.</summary>
        public void ShowView(string title)
        {
            title = ViewNames.Canonical(title);
            if (title == Views.Notes.SongNotesTab.TabTitle)
            {
                ShowSongNotes();
                return;
            }
            if (title == "Clip")
            {
                ShowClipTab();
                return;
            }
            var tab = tabs.Items.OfType<TabItem>().FirstOrDefault(t => t.Header as string == title);
            if (tab != null)
            {
                detail?.Restore();
                tabs.SelectedItem = tab;
            }
        }

        /// <summary>Opens the unified Detail ▸ Clip tab (auto-selecting Audio editor or Piano Roll for the current clip).</summary>
        internal void ShowClipTab()
        {
            if (detail == null) return;
            var sel = host.Core != null ? StudioSelection.For(host.Core) : null;
            if (sel?.Clip != null && host.Core?.SessionLayout?.IsAudioClip(sel.Clip) == true)
            {
                ShowAudioPage();
                return;
            }
            ShowPianoRoll();
        }

        /// <summary>The detail panel on its Device tab, following the selected machine.</summary>
        internal void ShowDevice()
        {
            if (detail?.DevicePage is not Views.Device.DeviceDock dock) return;
            detail.ShowDevice(detail.IsMaximised);
            dock.Follow();
        }

        /// <summary>A double click on the Master: opens the dedicated Full Mixer window and reveals Master.</summary>
        bool OpenMasterMixer(IMachine master)
        {
            if (host.Core == null) return false;
            masterClick?.Stop();
            StudioSelection.For(host.Core).SelectMachine(master, this);
            var w = Views.Mixer.MixerWindow.Open(host, this);
            w.RevealMaster();
            SyncToolButtons();
            return true;
        }

        /// <summary>A click that selects the Master in Machines view opens/reveals the dedicated Mixer window.</summary>
        void FollowMasterSelection(object source)
        {
            if (host.Core == null || source is Views.Mixer.MixerStripView or Views.Mixer.MixerView) return;
            var selected = StudioSelection.For(host.Core).Machine;
            if (selected?.DLL?.Info?.Type != MachineType.Master) { masterClick?.Stop(); return; }
            if (source is not Views.Machines.MachineCanvas) return;
            if (Views.Mixer.MixerWindow.Current is { } openWin) { openWin.RevealMaster(); return; }
            masterSource = source as Views.Machines.MachineCanvas;
            masterAt = selected.Position;
            masterClick ??= new Avalonia.Threading.DispatcherTimer();
            masterClick.Stop();
            masterClick.Interval = MasterClickDelay;
            masterClick.Tick -= OnMasterClickTimer;
            masterClick.Tick += OnMasterClickTimer;
            masterClick.Start();
        }

        /// <summary>How long a click on the Master waits for a second one before opening MixerWindow (for tests).</summary>
        internal static TimeSpan MasterClickDelay { get; set; } = TimeSpan.FromMilliseconds(320);

        Avalonia.Threading.DispatcherTimer masterClick;
        Views.Machines.MachineCanvas masterSource;
        Tuple<float, float> masterAt;

        void OnMasterClickTimer(object sender, EventArgs e)
        {
            masterClick?.Stop();
            if (masterSource?.IsDragging == true) { masterClick?.Start(); return; }
            if (host.Core == null) return;
            var master = StudioSelection.For(host.Core).Machine;
            if (master?.DLL?.Info?.Type != MachineType.Master) return;
            if (!Equals(master.Position, masterAt)) return;
            var w = Views.Mixer.MixerWindow.Open(host, this);
            w.RevealMaster();
            SyncToolButtons();
        }

        /// <summary>⌘F: the Device page's search box.</summary>
        internal void FindParameter()
        {
            ShowDevice();
            (detail?.DevicePage as Views.Device.DeviceDock)?.FullPage()?.Parameters.FocusSearch();
        }

        IMachine SelectedMachineForWindow()
        {
            if (host.Core == null) return null;
            var m = StudioSelection.For(host.Core).Machine ?? host.Core.MIDIFocusMachine;
            return m?.DLL?.Info?.Type == MachineType.Master ? null : m;
        }

        /// <summary>Ctrl+Alt+O / ⌥⌘O: opens the selected track's plug-in UI or device editor window.</summary>
        internal void OpenSelectedDeviceWindow()
        {
            if (SelectedMachineForWindow() is { } m)
                host.Core.UiHost?.OpenGui(m, null);
        }

        /// <summary>A double click on a machine with no editor: selects it and shows its device (true when the panel took it).</summary>
        bool OpenDevice(IMachine machine)
        {
            if (detail?.DevicePage is not Views.Device.DeviceDock || host.Core == null) return false;
            StudioSelection.For(host.Core).SelectMachine(machine, this);
            ShowDevice();
            return true;
        }

        /// <summary>A double click on an audio clip: selects it and shows the Audio editor inside Detail ▸ Clip.</summary>
        bool OpenAudio(IClip clip)
        {
            if (audioPage == null || detail == null || host.Core == null || clip?.Machine == null) return false;
            if (host.Core.SessionLayout?.IsAudioClip(clip) != true) return false;
            StudioSelection.For(host.Core).Set(clip.Machine, clip, this);
            detail.ShowAudio(detail.IsMaximised);
            audioPage.Refresh(force: true);
            return true;
        }

        /// <summary>A double click on a clip's curve: the clip opens in Detail ▸ Clip with the lane of that parameter.</summary>
        bool OpenEnvelope(IClip clip, ReBuzz.Core.Session.ColumnKey key)
        {
            if (detail == null || host.Core == null || clip?.Machine == null) return false;
            if (host.Core.SessionLayout?.IsAudioClip(clip) == true && audioPage != null)
            {
                StudioSelection.For(host.Core).Set(clip.Machine, clip, this);
                detail.ShowAudio(detail.IsMaximised);
                audioPage.Refresh(force: true);
                audioPage.ShowEnvelope(key);
                return true;
            }
            if (ClipView.Page is not { } page) return false;
            detail.LeaveAudio();
            detail.ShowClip(detail.IsMaximised);
            page.EditEnvelope(clip, key);
            return true;
        }

        /// <summary>
        /// Auto-switches the Detail ▸ Clip tab between Piano Roll (note clips) and Audio editor (audio clips).
        /// </summary>
        void FollowAudioSelection(object source)
        {
            // #368: auto-switch Clip between Piano Roll and Audio whenever Clip is visible, even if Device is also shown.
            if (detail == null || host.Core == null || !detail.IsOpen || !detail.ClipShown) return;
            var selection = StudioSelection.For(host.Core);
            bool audioClip = selection.Clip != null && host.Core.SessionLayout?.IsAudioClip(selection.Clip) == true;
            if (audioClip && !detail.IsAudio)
            {
                detail.SetAudioMode(true);
                audioPage?.Refresh(force: true);
            }
            else if (!audioClip && detail.IsAudio && selection.Clip != null)
            {
                detail.LeaveAudio();
            }
        }

        /// <summary>Opens Detail ▸ Clip on the Audio editor for the selected audio clip.</summary>
        internal void ShowAudioPage()
        {
            if (detail?.AudioPage == null || audioPage == null) return;
            detail.ShowAudio(detail.IsMaximised);
            audioPage.Refresh(force: true);
        }

        /// <summary>Opens Detail ▸ Clip on the Piano Roll.</summary>
        internal void ShowPianoRoll()
        {
            if (detail == null) return;
            detail.LeaveAudio();
            detail.ShowClip(detail.IsMaximised);
            ClipView.Show();
            ClipView.Page?.Roll?.Poll();
        }

        /// <summary>⇧⌘F: stretches the Detail panel over the whole window, and back.</summary>
        void ToggleDetailMaximised()
        {
            if (detail == null) return;
            detail.ToggleMaximised();
            if (detail.IsMaximised && detail.IsPianoRoll) ClipView.Show();
        }

        void ShowPreferences() => PreferencesWindow.Open(host);

        void ShowAgent() => PreferencesWindow.Open(host, PreferencesWindow.AgentPageName);

        /// <summary>F12, as ReBuzz.exe's Reset Audio: the device opens again.</summary>
        void RestartAudio()
        {
            var core = host.Core;
            if (core?.AudioEngine?.SelectedOutDevice != null) AudioPage.Reopen(core, core.SelectedAudioDriver);
        }

        // ------------------------------------------------------------------ status

        void Refresh()
        {
            var core = host.Core;
            if (core == null) return;
            transport.Refresh();
            SyncToolButtons();
            if (detail?.IsClipPropertiesVisible == true) detail.ClipProperties?.UpdateStatus();
            mapLayer?.Refresh();
            mapList?.Refresh();
            if (detail?.IsAudio == true && detail.IsOpen) audioPage?.Refresh();
            browser?.Refresh();
            undo.Refresh();
            redo.Refresh();
            // UI-32: the title and the status line are built again only when what they say has changed (this runs ten times a second, idle or not).
            string songName = core.SongCore.SongName;
            bool modified = core.Modified;
            if (!titleKnown || !ReferenceEquals(songName, titleSong) || modified != titleModified)
            {
                string name = songName == null ? "Untitled" : Path.GetFileName(songName);
                Title = $"{name}{(modified ? " •" : "")} — {StudioHost.AppTitle}";
                titleKnown = true;
                titleSong = songName;
                titleModified = modified;
            }
            var device = core.AudioEngine?.SelectedOutDevice;
            if (ticks++ % 10 == 0) MeasureCpu(core);
            // Without an output the audio-health badge before it says so (it was said twice, ux-overhaul.md P1).
            // UX23 (A-087): "48 kHz · 256 frames · CPU 7%" through ValueFormat, and one dropout count: the status line's (the badge says that it dropped out, amber, without a number).
            health.Refresh();
            string agent = host.Agent?.Status;
            string showNotice = Environment.TickCount64 < noticeUntil ? notice : null;
            var key = new StatusKey(device?.Name, core.SelectedAudioDriverSampleRate, device != null ? core.AudioEngine.CurrentDriver?.BufferSize ?? 0 : 0, cpu,
                ReBuzzCore.DeadlineMisses, VisibleMachineCount(core), SafetyKey(core), agent, showNotice);
            if (!statusKnown || key != statusKey)
            {
                string audio = device != null ? DeviceNames.Display(device.Name) + " · " + AudioStatusText(core.SelectedAudioDriverSampleRate, core.AudioEngine.CurrentDriver?.BufferSize ?? 0, cpu) + " · " : "";
                string dropouts = $"dropouts {ReBuzzCore.DeadlineMisses} · ";
                status.Text = $"{audio}{dropouts}{MachineCountText(core)}" + SafetyText(core) + (string.IsNullOrEmpty(agent) ? "" : " · " + agent)
                              + (showNotice != null ? " · " + showNotice : "");
                statusKey = key;
                statusKnown = true;
            }
            if (ticks % 5 == 1) RefreshProblems();
        }

        bool titleKnown, titleModified, statusKnown;
        string titleSong;
        StatusKey statusKey;

        /// <summary>What the status line is made of: it is rebuilt only when one of these changes.</summary>
        readonly record struct StatusKey(string Device, int Rate, int Frames, double? Cpu, long Misses, int Machines, int Safety, string Agent, string Notice);

        /// <summary>The count of machines the status line shows (the machine view's: not the Master, not hidden or unready ones), without a list or an enumerator.</summary>
        static int VisibleMachineCount(ReBuzzCore core)
        {
            var list = core.SongCore.MachinesList;
            int count = 0;
            for (int i = 0; i < list.Count; i++)
            {
                var m = list[i];
                if (m != null && !m.Hidden && m.Ready && m.DLL?.Info?.Type != MachineType.Master) count++;
            }
            return count;
        }

        /// <summary>A number that changes when <see cref="SafetyText"/> would: which machines are diverged (and why) or stopped, and the guard.</summary>
        static int SafetyKey(ReBuzzCore core)
        {
            var list = core.SongCore.MachinesList;
            int h = ReBuzz.Audio.MachineGuard.Enabled ? 1 : 2;
            for (int i = 0; i < list.Count; i++)
            {
                var m = list[i];
                if (m == null) continue;
                if (m.IsDiverged) h = h * 31 + (m.Name?.GetHashCode() ?? 0) * 7 + (m.DivergedReason?.GetHashCode() ?? 0) + 1;
                if (core.IsReportedCrashed(m)) h = h * 31 + (m.Name?.GetHashCode() ?? 0) + 3;
            }
            return h;
        }

        /// <summary>The problem bar now (the window's timer does it twice a second).</summary>
        internal void RefreshProblems()
        {
            var core = host.Core;
            if (core == null) return;
            // UI-32: the actions the problems carry are made once per engine, not on every tick.
            if (problemActionsFor != core)
            {
                problemActionsFor = core;
                problemShow = ShowMachines;
                problemOpen = m => Views.Machines.MachineEdits.OpenParameters(m);
                problemUnmute = m => Views.Machines.MachineEdits.Mute(core, new[] { m }, false);
                problemLimiter = on => { core.SafeMaster.LimiterOn = on; core.SafeMaster.Save(host.Registry); };
            }
            problems.Show(ProblemBar.Find(core, problemShow, problemOpen, problemUnmute, problemLimiter));
        }

        ReBuzzCore problemActionsFor;
        Action<IReadOnlyList<MachineCore>> problemShow;
        Action<MachineCore> problemOpen, problemUnmute;
        Action<bool> problemLimiter;

        /// <summary>Add Machine… (decision 58): the Machine View, with the machine browser open on it, as a double click on empty canvas does.</summary>
        internal void AddMachine()
        {
            ShowView("Machines");
            tabs.Items.OfType<TabItem>().Select(t => t.Content).OfType<Views.Machines.MachineView>().FirstOrDefault()?.OpenBrowser();
        }

        /// <summary>#373: View ▸ Tidy Up: arranges machines left to right in the Machines view.</summary>
        internal void TidyUpMachines()
        {
            ShowView("Machines");
            tabs.Items.OfType<TabItem>().Select(t => t.Content).OfType<Views.Machines.MachineView>().FirstOrDefault()?.Canvas.TidyUp();
        }

        // ---- search everything (#367)

        Commands.SearchBox search;
        Panel searchLayer;

        /// <summary>The search box while it is open (tests), or null.</summary>
        internal Commands.SearchBox SearchBox => searchLayer != null ? search : null;

        /// <summary>Edit ▸ Search Everything…: one box over the window that finds and runs anything; again, Esc or a click beside it closes it.</summary>
        internal void OpenSearch()
        {
            if (searchLayer != null) { CloseSearch(); return; }
            if (host.Core == null || Avalonia.Controls.Primitives.OverlayLayer.GetOverlayLayer(this) is not { } overlay) return;
            var before = FocusManager?.GetFocusedElement();
            search = new Commands.SearchBox(SearchItems) { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(16, 72, 16, 16) };
            var layer = new Panel { Background = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Colors.Black, 0.4), Children = { search } };
            layer.Bind(WidthProperty, overlay.GetObservable(BoundsProperty, b => b.Width));
            layer.Bind(HeightProperty, overlay.GetObservable(BoundsProperty, b => b.Height));
            layer.PointerPressed += (s, e) => { if (e.Source == layer) { CloseSearch(); e.Handled = true; } };
            search.Closed += () =>
            {
                CloseSearch();
                before?.Focus();   // so that Cut, Delete and the like act where they would have
            };
            searchLayer = layer;
            overlay.Children.Add(layer);
            UpdateLayout();
            search.Open();
        }

        void CloseSearch()
        {
            if (searchLayer == null) return;
            (searchLayer.Parent as Panel)?.Children.Remove(searchLayer);
            searchLayer = null;
            search = null;
        }

        /// <summary>Everything the search finds, read as it opens: the menus first, then the song, what can be added, the settings, and the machines' controls.</summary>
        internal IReadOnlyList<Commands.SearchItem> SearchItems()
        {
            bool mac = App.MacMenus;
            var menus = MenuModel(mac).ToList();
            if (mac) menus.Add(Sub(Product.Name, () => AppMenuModel()));
            // The commands that have a key or a button and no menu entry.
            menus.Add(Sub("Transport", () => MenuEntry.UnlessRendering(new[]
            {
                Command("transport.play", mac, () => transport.Play(), () => host.Core != null),
                Command("transport.stop", mac, () => transport.Stop(), () => host.Core != null),
            })));
            menus.Add(Sub("Session", () => new[] { Command("view.mixer", mac, ToggleSessionMixer, () => host.Core?.SessionLayout != null) }));
            var items = new List<Commands.SearchItem>(Commands.SearchModel.FromMenus(menus).Where(i => i.Title != StudioKeymap.Get("edit.search").Text));
            var core = host.Core;
            if (core?.SongCore == null) return items;
            void ShowMachine(IMachine m)
            {
                StudioSelection.For(core).SelectMachine(m, this);
                ShowDevice();
            }
            items.AddRange(Commands.SearchSources.Machines(core, ShowMachine));
            items.AddRange(Commands.SearchSources.Sounds(Views.Browser.MachineBrowserModel.For(core, host.Registry), ShowMachine));
            items.AddRange(Commands.SearchSources.Settings(host.Agent != null ? new PrefsModel(host.Agent.Host.AppControl) : null, page => PreferencesWindow.Open(host, page)));
            items.AddRange(Commands.SearchSources.Controls(core, (m, name) =>
            {
                ShowMachine(m);
                if ((detail?.DevicePage as Views.Device.DeviceDock)?.FullPage()?.Parameters is { } controls) controls.Query = name;
            }));
            return items;
        }

        /// <summary>The Machine View, with these machines selected.</summary>
        void ShowMachines(IReadOnlyList<MachineCore> machines)
        {
            ShowView("Machines");
            var view = tabs.Items.OfType<TabItem>().Select(t => t.Content).OfType<Views.Machines.MachineView>().FirstOrDefault();
            view?.Canvas.Select(machines);
        }

        /// <summary>The problem bar (tests).</summary>
        internal ProblemBar Problems => problems;

        /// <summary>The MIDI focus controls at the right of the status line (tests).</summary>
        internal Tools.MidiFocusBar MidiFocus => transport.MidiFocus;

        /// <summary>The audio-health badge (tests).</summary>
        internal AudioHealthBadge Health => health;

        /// <summary>The hint line (tests).</summary>
        internal HintLine Hint => hint;

        /// <summary>
        /// The song's machines as the user sees them in the Machine View: not the Master, not the
        /// hidden clip-editor machines (the demo song said "15 machines" for 10, gallery mac-020),
        /// in the singular for one ("1 machines", mac-010).
        /// </summary>
        /// <summary>UX23: the audio's figures for the status line, "48 kHz · 256 frames · CPU 7%": the rate, the buffer and the load (when measured), in ValueFormat's units.</summary>
        internal static string AudioStatusText(int sampleRate, int frames, double? cpuPercent)
        {
            var parts = new System.Collections.Generic.List<string>();
            if (sampleRate > 0) parts.Add(NeoBuzz.Dsp.ValueFormat.Hz(sampleRate, 0, sampleRate % 1000 == 0 ? 0 : 1));
            if (frames > 0) parts.Add(frames + " frames");
            if (cpuPercent is double load) parts.Add("CPU " + NeoBuzz.Dsp.ValueFormat.Percent(load));
            return string.Join(" · ", parts);
        }

        internal static string MachineCountText(ReBuzzCore core)
        {
            int count = core.Song.Machines.Count(m => m.DLL?.Info?.Type != MachineType.Master);
            return count == 0 ? "no machines" : count == 1 ? "1 machine" : $"{count} machines";
        }

        /// <summary>
        /// Fork (machine-safety.md §3.2): machines whose guard tripped ("Diverged: muted: Bass (NaN)"),
        /// and the guard when it's off; empty when all is well.
        /// </summary>
        internal static string SafetyText(ReBuzzCore core)
        {
            // Fork (ux-overhaul.md P1): plain words ("diverged" was the guard's jargon); the problem bar has the whole story.
            var diverged = core.SongCore.MachinesList.Where(m => m.IsDiverged).Select(m => $"{m.Name} ({m.DivergedReason})").ToList();
            string text = diverged.Count > 0 ? " · Muted to protect your ears: " + string.Join(", ", diverged) : "";
            // Fork: machines that stopped working (a host that hung or exited, gallery win-704), named.
            var stopped = core.SongCore.MachinesList.Where(core.IsReportedCrashed).Select(m => m.Name).ToList();
            if (stopped.Count > 0) text += " · Stopped working: " + string.Join(", ", stopped);
            if (!ReBuzz.Audio.MachineGuard.Enabled) text += " · machine guard off";
            return text;
        }

        /// <summary>
        /// The engine's load once a second: the audio engine's time over the wall clock's since the
        /// last snapshot, as ReBuzz.exe's CPU monitor reckons its total.
        /// </summary>
        void MeasureCpu(ReBuzzCore core)
        {
            if (core.AudioEngine?.SelectedOutDevice == null)
            {
                cpu = null;
                lastPerformance = null;
                return;
            }
            core.TakePerformanceDataSnapshot();
            var now = core.PerformanceData;
            if (lastPerformance != null && now.PerformanceCount > lastPerformance.PerformanceCount)
                cpu = Math.Clamp(100.0 * (now.EnginePerformanceCount - lastPerformance.EnginePerformanceCount) / (now.PerformanceCount - lastPerformance.PerformanceCount), 0, 999);
            lastPerformance = now;
        }

        /// <summary>The status line and the problem bar now, as the window's timer would (tests).</summary>
        internal void RefreshNow()
        {
            Refresh();
            RefreshProblems();
        }

        /// <summary>The engine's load in percent (null without an audio device), for tests.</summary>
        internal double? CpuLoad => cpu;

        // ------------------------------------------------------------------ closing

        protected override void OnClosing(WindowClosingEventArgs e)
        {
            base.OnClosing(e);
            if (e.Cancel) return;
            if (host.Core == null || !host.Core.Modified || quitting)
            {
                // Closing for real: its size and place while it still has them.
                WindowBounds.Save(this, host.Registry, PlacementName);
                return;
            }
            // Unsaved changes: ask first, then close for real; guard against stacked re-entrant close prompts.
            e.Cancel = true;
            if (closingPromptOpen) return;
            closingPromptOpen = true;
            Dispatcher.UIThread.Post(() => _ = App.Safely(async () =>
            {
                try
                {
                    if (await SongFiles.ConfirmDiscard())
                    {
                        quitting = true;
                        Close();
                    }
                }
                finally
                {
                    closingPromptOpen = false;
                }
            }, "Close Song"));
        }

        bool quitting;
        bool closingPromptOpen;

        internal bool IsClosingPromptOpen => closingPromptOpen;

        protected override void OnClosed(EventArgs e)
        {
            refresh.Stop();
            mapList?.Detach();
            mapLayer?.Detach();
            browser?.Dispose();
            Views.Sequence.SequenceTab.ClipChosen -= OnSequenceClipChosen;
            Views.Inspector.HistoryWindow.StateChanged -= OnHistoryWindowChanged;
            Views.Notes.SongNotesWindow.StateChanged -= OnNotesWindowChanged;
            Views.Mixer.MixerWindow.StateChanged -= OnMixerWindowChanged;
            if (host.Core?.SessionLayout is { } sessionLayout) sessionLayout.Changed -= OnMixerWindowChanged;
            if (Platform.StudioMachineUiHost.DeviceOpener == (Func<IMachine, bool>)OpenDevice) Platform.StudioMachineUiHost.DeviceOpener = null;
            if (Views.Detail.EnvelopeOpener.Open == (Func<IClip, ReBuzz.Core.Session.ColumnKey, bool>)OpenEnvelope) Views.Detail.EnvelopeOpener.Open = null;
            if (Platform.StudioMachineUiHost.MasterOpener == (Func<IMachine, bool>)OpenMasterMixer) Platform.StudioMachineUiHost.MasterOpener = null;
            masterClick?.Stop();
            masterSource = null;
            if (Views.Mixer.MixerView.DeviceOpener != null) Views.Mixer.MixerView.DeviceOpener = null;
            if (host.Core != null)
            {
                StudioSelection.For(host.Core).Changed -= FollowMasterSelection;
                StudioSelection.For(host.Core).Changed -= FollowSessionClipSelection;
            }
            if (audioPage != null)
            {
                if (Views.Audio.AudioClipPage.Opener == (Func<IClip, bool>)OpenAudio) Views.Audio.AudioClipPage.Opener = null;
                if (host.Core != null) StudioSelection.For(host.Core).Changed -= FollowAudioSelection;
                audioPage.Dispose();
            }
            if (host.Agent != null) host.Agent.Changed -= Refresh;
            base.OnClosed(e);
        }
    }
}
