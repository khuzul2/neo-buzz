// Fork (docs/specs/studio-mvp.md S5): the Session View on Avalonia, ported from the WPF view
// (ReBuzz/AppViews/Session/SessionView.cs): tracks (sequences) as columns, scenes as rows, scene
// launch buttons on the right, track stop buttons at the bottom, the mixer pinned under the grid
// and the clip panel beside it. Built in code, since its rows and columns follow the song.
// Structure comes from SessionLayout; clip states are polled from ISession. Interaction is in
// SessionView.Actions.cs, the cells in SessionCells.cs, groups, returns and the mixer in
// SessionMixerView.cs, the clip panel in SessionClipPanel.cs.

using ReBuzz.Studio.Shell.Design;
using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Core.Session;
using ReBuzz.Studio.Shell;

namespace ReBuzz.Studio.Views.Session
{
    using Control = Avalonia.Controls.Control;

    /// <summary>The Session View's tab in the main window.</summary>
    internal sealed class SessionStudioView : IStudioView
    {
        public string Title => "Session";

        public Control Create(StudioHost host) => new SessionView(host.Core);
    }

    internal sealed partial class SessionView : UserControl, IStudioEditTarget, ReBuzz.Studio.Views.Mixer.IMixerHost
    {
        /// <summary>The least width the top bar keeps for its left group before the right group drops under it.</summary>
        const double NarrowBarLeft = 300;

        /// <summary>
        /// The least a track's column is wide (fork, ux-overhaul.md §3.2: 116 left the name 36 pt beside 20 pt chips). UX16: the columns
        /// share the width the view has, up to <see cref="MaxColumnWidth"/>, so this is the width of a crowded view (it then scrolls).
        /// </summary>
        const double ColumnWidth = 126;
        const double MaxColumnWidth = 168;
        const double SceneColumnWidth = 140;
        const double RowHeight = 26;
        const double HeaderHeight = 48;       // UX16: the colour bar, the name, the chips (two rows)
        const double Gap = 2;

        readonly ReBuzzCore buzz;
        readonly ISession session;
        readonly SessionLayout layout;
        readonly SessionMidi midi;

        /// <summary>Empty room right of the last track: where a drop that makes a track lands, and a gap before the scenes.</summary>
        const double TrackGutter = 12;

        readonly Grid grid = new Grid { Background = SessionPalette.Window, Margin = new Thickness(6, 6, TrackGutter, 6), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        // The scene column and the master strip: permanently pinned at the right edge (SessionBody).
        readonly Grid sceneGrid = new Grid { Background = SessionPalette.Window, Margin = new Thickness(6, 6, 6, 6), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        // UX16 (A-009): the Stop row is pinned under the grid (it never scrolls away): the tracks' stop buttons scroll sideways with the grid, Stop all stays under the scenes.
        readonly Grid stopGrid = new Grid { Background = SessionPalette.Window, Margin = new Thickness(6, 0, TrackGutter, 0), HorizontalAlignment = HorizontalAlignment.Left };
        readonly Border stopAllHolder = new Border { Width = SceneColumnWidth + Gap, Margin = new Thickness(6, 0, 6, 0), HorizontalAlignment = HorizontalAlignment.Left };
        readonly ScrollViewer stopPanel;
        readonly Grid mixerGrid = new Grid { Background = SessionPalette.Window, Margin = new Thickness(6, 0, TrackGutter, 4), HorizontalAlignment = HorizontalAlignment.Left };
        readonly Border masterHolder = new Border { Width = SceneColumnWidth + Gap, Margin = new Thickness(6, 0, 6, 4), HorizontalAlignment = HorizontalAlignment.Left };
        readonly ScrollViewer scroll;
        readonly ScrollViewer sceneScroll;
        readonly SessionBody body;
        int spareRows;                    // empty rows under the last scene, as many as fit (FitRows)
        readonly ScrollViewer mixerPanel;
        readonly FlatButton mixerButton;
        readonly FlatButton ioButton;
        readonly FlatButton clipButton;
        readonly ClipPanel clipPanel;
        internal ClipPanel ClipPanelView => clipPanel;

        /// <summary>
        /// Link between SessionView's [Clip] button and the Detail panel's Session Clip Properties pane.
        /// </summary>
        internal interface IInspectorLink
        {
            bool IsOpen { get; }
            void Toggle();
            void Open();
        }

        IInspectorLink inspectorLink;

        /// <summary>
        /// Moves the Session Clip Properties pane out of SessionView's right dock into the bottom Detail panel
        /// beside Piano Roll / Tracker / Audio.
        /// </summary>
        internal ClipPanel MoveClipPanelToDetail(IInspectorLink link) => MoveClipPanelToInspector(link);

        /// <summary>Moves the clip panel into an external host (Detail panel).</summary>
        internal ClipPanel MoveClipPanelToInspector(IInspectorLink link)
        {
            if (inspectorLink != null) return clipPanel;
            inspectorLink = link;
            if (clipPanel.Parent is Panel parent) parent.Children.Remove(clipPanel);
            clipPanel.UseInDetail();
            InspectorChanged();
            return clipPanel;
        }

        /// <summary>The clip view host opened or closed: the Clip button follows.</summary>
        internal void InspectorChanged() =>
            clipButton.SetLit(inspectorLink?.IsOpen == true ? SessionPalette.On : null);

        void FollowClip(bool force = false)
        {
            clipPanel.Follow(selected, force);
        }
        readonly Control topBar;
        readonly Shell.EmptyState hintText;
        readonly TextBlock statusText;
        readonly Border statusBar;
        readonly FlatButton stopAllButton;
        readonly FlatButton backButton;
        readonly FlatButton overdubButton;       // 0.7: Session Record
        readonly FlatButton captureButton;
        readonly FlatButton undoButton;
        readonly FlatButton redoButton;
        readonly FlatButton undoLaunchButton;
        readonly FlatButton followButton;
        readonly FlatButton nudgeDownButton;
        readonly FlatButton nudgeUpButton;
        readonly FlatButton addSceneButton;
        readonly FlatButton addTrackButton;
        readonly FlatButton settingsButton;
        readonly TextBlock syncText;          // 0.8: Link, MIDI clock
        string shownSync, shownSyncTip;
        readonly List<Border> ringBoxes = new List<Border>();     // 0.8: controllers' session rings
        string shownRings;
        string shownLastLaunch = "";
        readonly ComboBox quantizeBox;
        readonly DispatcherTimer timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(50) };

        readonly List<SlotCell> slots = new List<SlotCell>();
        readonly List<SceneCell> scenes = new List<SceneCell>();
        readonly List<TrackHeader> headers = new List<TrackHeader>();
        readonly List<(int Track, FlatButton Button)> trackStops = new List<(int, FlatButton)>();
        FlatButton stopAllCell;
        double vBarWidth;                     // ... and the vertical one's
        double hBarHeight;                    // UX16: the room the grid's sideways scrollbar takes (SyncBars)
        double columnWidth = ColumnWidth;     // UX16: what the width of the view makes of the columns (FitColumns)
        int trackCount;
        int sceneCount;
        int blinkPhase;
        int structureCheck;
        bool syncingSettings;
        bool attached;
        (int Track, int Scene)? selected;
        (int Track, int Scene)? dropTarget;

        static readonly (LaunchQuantization Value, string Label)[] QuantizeChoices =
        {
            (LaunchQuantization.None, "None"),
            (LaunchQuantization.Sixteenth, "1/16"),
            (LaunchQuantization.Eighth, "1/8"),
            (LaunchQuantization.Beat, "1 beat"),
            (LaunchQuantization.HalfNote, "2 beats"),
            (LaunchQuantization.Bar, "1 bar"),
            (LaunchQuantization.TwoBars, "2 bars"),
            (LaunchQuantization.FourBars, "4 bars"),
            (LaunchQuantization.EightBars, "8 bars"),
        };

        internal SessionView(ReBuzzCore buzz)
        {
            this.buzz = buzz;
            session = buzz.Session;
            layout = buzz.SessionLayout;
            midi = buzz.SessionMidi;

            Background = SessionPalette.Window;
            Foreground = SessionPalette.Text;
            FontSize = 12;
            Focusable = true;
            FocusAdorner = null;

            // ---- top bar
            // The left group wraps onto a second row when the view is narrow; the right group stays put.
            var bar = new Grid { Background = SessionPalette.Bar };
            topBar = bar;
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var left = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 4, 6, 4) };
            stopAllButton = new FlatButton("■  Stop all", () => session.StopAll(), "Stop every clip at the next launch point");
            left.Children.Add(stopAllButton);
            overdubButton = new FlatButton("◉ Overdub", ToggleSessionRecord,
                "Session record: tracks armed with ● in their header record what you play into their clips.\n" +
                "A track playing a clip overdubs it; a track playing none records a new take into its first empty slot\n" +
                "from the selected scene. Off ends every recording. Each pass is one undo step.\n" +
                "An armed track's empty slots also have their own ● to record a take there.");
            left.Children.Add(overdubButton);
            captureButton = new FlatButton("⤓ Capture", Capture,
                "Capture MIDI: what you played lately on armed tracks, recording or not, becomes a clip\n" +
                "in their first empty slot from the selected scene, from the bar line before the first note\n" +
                "(1, 2, 4 or 8 bars), and plays on at once in phase.");
            left.Children.Add(captureButton);
            backButton = new FlatButton("To arrangement", () => session.BackToArrangement(), "Back to arrangement. Lit while the session has taken over tracks: gives every track back to the arrangement");
            left.Children.Add(backButton);
            // UX16 (A-026): named for what it does (the "Launch" beside the combo was the quantization: one word, two things).
            undoLaunchButton = new FlatButton("Undo launch", UndoLaunch, "");
            OnRightClick(undoLaunchButton, () => ShowMidiOnlyMenu(undoLaunchButton, SessionTarget.UndoLaunch, 0, 0, "Undo the Last Launch"));
            left.Children.Add(undoLaunchButton);
            followButton = new FlatButton("Follow", () => layout.SetFollowActionsEnabled(!(layout.Document?.FollowActionsEnabled ?? true)), "");
            OnRightClick(followButton, () => ShowMidiOnlyMenu(followButton, SessionTarget.FollowActions, 0, 0, "Follow Actions On/Off"));
            left.Children.Add(followButton);
            quantizeBox = new ComboBox
            {
                Width = 80,
                Margin = new Thickness(0, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 12,
            };
            ToolTip.SetTip(quantizeBox,
                "Launch quantization: launches and stops wait for the next beat or bar line you hear.\n" +
                "None starts on the next tick (a tick is 1/ticks-per-beat of a beat, 1/16 note at 4 TPB):\n" +
                "Buzz machines change on ticks, so raise ticks per beat for finer timing (1/16 and 1/8 need it).\n" +
                "A clip can have its own (clip panel).");
            foreach (var q in QuantizeChoices) quantizeBox.Items.Add(q.Label);
            quantizeBox.SelectionChanged += (s, e) =>
            {
                if (!syncingSettings && quantizeBox.SelectedIndex >= 0)
                    layout.SetLaunchQuantization(QuantizeChoices[quantizeBox.SelectedIndex].Value);
            };
            OnRightClick(quantizeBox, () => ShowMidiOnlyMenu(quantizeBox, SessionTarget.Quantization, 0, 0, "Launch Quantization"));
            left.Children.Add(Labelled("Quantize", quantizeBox));      // a label wraps with its box
            // Tempo (0.6): nudge while held (Live's), MIDI-learnable. The tempo itself and Tap are the top bar's (P3g, decision 80).
            nudgeDownButton = HoldButton("◀", -1, SessionTarget.NudgeDown, "Nudge Down");
            nudgeUpButton = HoldButton("▶", 1, SessionTarget.NudgeUp, "Nudge Up");
            // Sync (0.8): Link or MIDI clock, when on; the tooltip says how far off the clock the session is.
            syncText = new TextBlock
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 14, 0),
                Foreground = SessionPalette.DimText,
                IsVisible = false
            };
            // One group, so a narrow view wraps it whole.
            left.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { nudgeDownButton, nudgeUpButton, syncText }
            });
            UpdateBarTips();

            bar.Children.Add(left);

            // Fork (ux-overhaul.md P4a): a wrap panel, so the group that dropped under the left one wraps too in a view narrower than it (640 pt window).
            var right = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 4, 6, 4), VerticalAlignment = VerticalAlignment.Top };
            undoButton = new FlatButton("↶", () => layout.Undo(), $"Undo the last edit ({Shell.Commands.KeyText.Of("Cmd+Z")})", "Undo") { Padding = new Thickness(6, 3, 6, 3), Margin = new Thickness(0, 0, 2, 0) };
            redoButton = new FlatButton("↷", () => layout.Redo(), $"Redo the last edit ({Shell.Commands.KeyText.Of(OperatingSystem.IsMacOS() ? "Shift+Cmd+Z" : "Cmd+Y")})", "Redo") { Padding = new Thickness(6, 3, 6, 3) };
            // Fork (ux-overhaul.md §3.2): the ↶ ↷ glyphs at 16 pt (they drew about 6 pt tall, gallery mac-012).
            Avalonia.Controls.Documents.TextElement.SetFontSize(undoButton, 16);
            Avalonia.Controls.Documents.TextElement.SetFontSize(redoButton, 16);
            right.Children.Add(undoButton);
            right.Children.Add(redoButton);
            addSceneButton = new FlatButton("+ Scene", () => layout.InsertScene(layout.SceneCount), $"Add a scene row at the bottom ({Shell.Commands.KeyText.Of("Cmd+I")} inserts one below the selection)");
            right.Children.Add(addSceneButton);
            addTrackButton = new FlatButton("+ Track", () => ShowAddTrackMenu(addTrackButton), "Add a track for a machine that has none");
            right.Children.Add(addTrackButton);
            clipButton = new FlatButton("Clip", () =>
                {
                    if (inspectorLink != null) inspectorLink.Toggle();
                    else layout.SetShowClipPanel(!layout.Ensure().ShowClipPanel);
                },
                "Show or hide the clip panel: how the selected clip launches (mode, quantization, legato, loop region, velocity)");
            right.Children.Add(clipButton);
            mixerButton = new FlatButton("Mixer", ToggleMixer, MixerTip);
            right.Children.Add(mixerButton);
            ioButton = new FlatButton("I/O", ToggleIO, "Show or hide each track's inputs under its mixer strip: Audio From, MIDI From, channel, Monitor and the input meter");
            right.Children.Add(ioButton);
            settingsButton = new FlatButton("⚙", () => ShowSettingsMenu(settingsButton), "New clip length, recording, sync, controllers, mixer returns and cue output, MIDI mapping, keyboard shortcuts", "Settings") { Margin = new Thickness(0) };
            right.Children.Add(settingsButton);
            Grid.SetColumn(right, 1);
            bar.Children.Add(right);
            // Fork (ux-overhaul.md decision 37): in a narrow view (640 pt window: ~400 pt) the right group drops to a row of
            // its own under the left one instead of overlapping it.
            bar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            bar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            bar.SizeChanged += (s, e) =>
            {
                right.Measure(Size.Infinity);
                bool below = e.NewSize.Width > 0 && e.NewSize.Width - right.DesiredSize.Width < NarrowBarLeft;
                if (below == (Grid.GetRow(right) == 1)) return;
                Grid.SetRow(right, below ? 1 : 0);
                Grid.SetColumn(right, below ? 0 : 1);
                Grid.SetColumnSpan(right, below ? 2 : 1);
                right.HorizontalAlignment = below ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            };

            // Status line under the top bar (MIDI learn), hidden when empty.
            statusText = new TextBlock
            {
                Foreground = SessionPalette.DarkText,
                FontWeight = FontWeight.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(10, 3, 10, 3)
            };
            statusBar = new Border { Background = SessionPalette.Learn, Child = statusText, IsVisible = false };

            // ---- grid
            // UX16 (A-025): centred over the grid area, as every other empty state (the body lays it over the tracks' rows, left of the scenes).
            hintText = new Shell.EmptyState(buzz)
            {
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Background = SessionPalette.Window,      // over empty slots: they don't show through its text
                CornerRadius = new CornerRadius(8)
            };
            scroll = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = grid,
                Background = SessionPalette.Window,
                Focusable = false,
                AllowAutoHide = false             // UX16 (A-030): a scrollbar that stays, where the tracks (or the scenes) don't fit
            };
            // The scene column scrolls up and down with the grid, never sideways.
            sceneScroll = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
                Content = sceneGrid,
                Background = SessionPalette.Window,
                Focusable = false
            };

            stopPanel = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = stopGrid,
                Background = SessionPalette.Window,
                Focusable = false
            };

            // Mixer: pinned under the grid, scrolled sideways with it.
            mixerPanel = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = mixerGrid,
                Background = SessionPalette.Window,
                Focusable = false,
                Padding = new Thickness(0, 4, 0, 0)
            };
            var mixerBorder = new Border { BorderBrush = SessionPalette.Header, BorderThickness = new Thickness(0, 1, 0, 0), Child = mixerPanel };
            var masterBorder = new Border
            {
                BorderBrush = SessionPalette.Header,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Background = SessionPalette.Window,
                Padding = new Thickness(0, 4, 0, 0),
                Child = masterHolder
            };
            scroll.ScrollChanged += (s, e) =>
            {
                mixerPanel.Offset = new Vector(scroll.Offset.X, 0);
                stopPanel.Offset = new Vector(scroll.Offset.X, 0);
                SyncBars();
                if (sceneScroll.Offset.Y != scroll.Offset.Y) sceneScroll.Offset = new Vector(0, scroll.Offset.Y);
            };
            sceneScroll.ScrollChanged += (s, e) =>
            {
                if (scroll.Offset.Y != sceneScroll.Offset.Y) scroll.Offset = new Vector(scroll.Offset.X, sceneScroll.Offset.Y);
            };
            clipPanel = new ClipPanel(this);
            body = new SessionBody(this, scroll, sceneScroll, stopPanel, stopAllHolder, mixerBorder, masterBorder, hintText) { Background = SessionPalette.Window };

            // The clip panel first: full height beside the grid and the mixer (gallery mac-043).
            var root = new DockPanel();
            DockPanel.SetDock(bar, Dock.Top);
            root.Children.Add(bar);
            DockPanel.SetDock(statusBar, Dock.Top);
            root.Children.Add(statusBar);
            DockPanel.SetDock(clipPanel, Dock.Right);
            root.Children.Add(clipPanel);
            root.Children.Add(WithDropOverlay(body));      // DD1 (SessionView.Drop.cs)
            mixerSection = mixerBorder;
            masterSection = masterBorder;
            Content = root;

            timer.Tick += (s, e) => RefreshState();

            AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
            AddHandler(KeyUpEvent, OnKeyUp, RoutingStrategies.Tunnel);
            BindShortcuts();
            AddHandler(PointerPressedEvent, (s, e) =>
            {
                // A press anywhere but in a box takes the keys (and commits a box being typed in).
                if (e.Source is Visual v && (FindParent<TextBox>(v) != null || FindParent<ComboBox>(v) != null)) return;
                Focus();
            }, RoutingStrategies.Tunnel, handledEventsToo: true);
            LostFocus += (s, e) => { if (!IsKeyboardFocusWithin) ReleaseHeldKey(); };
        }

        static readonly FontFamily Mono = new FontFamily("Menlo, Consolas, DejaVu Sans Mono, monospace");

        /// <summary>The Control key's name here: Command on macOS (as the shell's shortcuts).</summary>
        internal static string ModName => OperatingSystem.IsMacOS() ? "⌘" : "Ctrl";

        /// <summary>Command on macOS does what Control does elsewhere: the view's keys see Control.</summary>
        internal static KeyModifiers Normalize(KeyModifiers mods)
        {
            if (OperatingSystem.IsMacOS() && mods.HasFlag(KeyModifiers.Meta))
                mods = (mods & ~KeyModifiers.Meta) | KeyModifiers.Control;
            return mods;
        }

        static void OnRightClick(Control control, Action action)
        {
            control.AddHandler(PointerReleasedEvent, (s, e) =>
            {
                if (e.InitialPressMouseButton != MouseButton.Right) return;
                action();
                e.Handled = true;
            }, RoutingStrategies.Bubble, handledEventsToo: true);
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            attached = true;
            // Hidden views (another tab) don't follow the song: they rebuild when shown (0.6.3).
            layout.Changed += RebuildWhenSeen;
            if (buzz.TrackColours is { } trackColours) trackColours.Changed += OnTrackColours;
            layout.RecordingChanged += OnRecordingChanged;
            if (buzz.Arrangement is { } store) store.Changed += RebuildWhenSeen;
            StudioTheme.Changed += RebuildWhenSeen;       // P4b: the cells took their text colours from the old theme
            if (midi != null)
            {
                midi.Changed += RebuildWhenSeen;
                midi.Launched += OnMidiLaunched;
            }
            session.PropertyChanged += OnSessionChanged;
            Rebuild();
            StudioSelection.For(buzz).Changed += FollowSelection;
            FollowSelection(null);                  // shown again: on the selection the other views made meanwhile
            timer.Start();
            // Shown (its tab selected): the view takes the keys, unless something in it has them.
            Dispatcher.UIThread.Post(() => { if (attached && !IsKeyboardFocusWithin) Focus(); });
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            attached = false;
            StudioSelection.For(buzz).Changed -= FollowSelection;
            timer.Stop();
            layout.Changed -= RebuildWhenSeen;
            if (buzz.TrackColours is { } trackColours) trackColours.Changed -= OnTrackColours;
            layout.RecordingChanged -= OnRecordingChanged;
            if (buzz.Arrangement is { } store2) store2.Changed -= RebuildWhenSeen;
            StudioTheme.Changed -= RebuildWhenSeen;
            if (midi != null)
            {
                midi.Changed -= RebuildWhenSeen;
                midi.Launched -= OnMidiLaunched;
            }
            session.PropertyChanged -= OnSessionChanged;
            UpdateMetering();
            base.OnDetachedFromVisualTree(e);
        }

        void OnRecordingChanged()
        {
            if (attached) RefreshState();
        }

        void OnMidiLaunched(int track, int scene)
        {
            if (attached && SelectOnLaunch) SelectLaunched(track, scene);
        }

        void OnSessionChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e) => SyncSettings();

        /// <summary>A tempo nudge button: slower or faster while the pointer holds it (0.6).</summary>
        FlatButton HoldButton(string label, int direction, SessionTarget target, string what)
        {
            FlatButton button = null;
            button = new FlatButton(label, () => (session as SessionCore)?.Nudge(direction), "", what)
            { Padding = new Thickness(5, 3, 5, 3), Margin = new Thickness(0, 0, 2, 0) };
            button.AddHandler(PointerPressedEvent, (s, e) =>
            {
                if (e.GetCurrentPoint(button).Properties.IsLeftButtonPressed) e.Pointer.Capture(button);
            }, RoutingStrategies.Bubble, handledEventsToo: true);
            button.PointerReleased += (s, e) => (session as SessionCore)?.Nudge(0);
            button.PointerCaptureLost += (s, e) => (session as SessionCore)?.Nudge(0);
            OnRightClick(button, () => ShowMidiOnlyMenu(button, target, 0, 0, what));
            return button;
        }

        /// <summary>Tooltips of the top bar's performance controls, with their MIDI mappings.</summary>
        void UpdateBarTips()
        {
            ToolTip.SetTip(followButton, Tip("Follow actions on or off for the whole song: clips and scenes\n" +
                                             "launch the next one at their follow time when lit. Set them in the clip panel.", SessionTarget.FollowActions, 0, 0));
            ToolTip.SetTip(nudgeDownButton, Tip("Nudge down: plays 4% slower while held, to bring the session back in step with\n" +
                                                "another source; the tempo stays as it is.", SessionTarget.NudgeDown, 0, 0));
            ToolTip.SetTip(nudgeUpButton, Tip("Nudge up: plays 4% faster while held; the tempo stays as it is.", SessionTarget.NudgeUp, 0, 0));
            shownLastLaunch = null;   // the undo button's tip, on the next refresh
        }

        void UndoLaunch()
        {
            if (session is SessionCore core)
                core.UndoLaunch();
            RefreshState();
        }

        static StackPanel Labelled(string text, Control control) => new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                new TextBlock
                {
                    Text = text,
                    Foreground = SessionPalette.DimText,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(4, 0, 4, 0)
                },
                control,
            },
        };

        // ------------------------------------------------------------------ structure

        void OnTrackColours() => Dispatcher.UIThread.Post(RebuildWhenSeen);

        internal void RebuildWhenSeen()
        {
            if (attached) Rebuild();
        }

        readonly Dictionary<IMachine, ReBuzz.Core.Session.ColumnKey?> curveKeys = new();

        /// <summary>The parameter a track's slots draw as a curve (EV1: the song's choice for the track, else the first with data).</summary>
        internal ReBuzz.Core.Session.ColumnKey? CurveKey(IMachine machine)
        {
            if (machine == null) return null;
            if (!curveKeys.TryGetValue(machine, out var key)) curveKeys[machine] = key = ClipEnvelopes.ChoiceOf(buzz, machine);
            return key;
        }

        /// <summary>The picker of the last curve chip pressed (tests drive it).</summary>
        internal Sequence.ParameterPicker LastCurvePicker { get; private set; }

        internal void ChooseCurve(TrackHeader header)
        {
            var machine = header.Machine;
            if (machine == null) return;
            var picker = new Sequence.ParameterPicker(machine, "Show");
            var flyout = new Flyout { Content = picker, Placement = Avalonia.Controls.PlacementMode.BottomEdgeAlignedLeft };
            picker.Chosen += param =>
            {
                buzz.Arrangement?.SetEnvelopeChoice(machine.Name, param.Key);
                flyout.Hide();
            };
            LastCurvePicker = picker;
            flyout.ShowAt(header);
        }

        /// <summary>Rebuilds the grid from the layout (auto-filling one for songs without).</summary>
        internal void Rebuild()
        {
            curveKeys.Clear();
            var doc = layout.Ensure();
            SyncSettings();

            grid.Children.Clear();
            sceneGrid.Children.Clear();
            stopGrid.Children.Clear();
            stopGrid.ColumnDefinitions.Clear();
            stopAllHolder.Child = null;
            ringBoxes.Clear();                // 0.8: drawn again on the new grid
            shownRings = null;
            grid.RowDefinitions.Clear();
            grid.ColumnDefinitions.Clear();
            sceneGrid.RowDefinitions.Clear();
            sceneGrid.ColumnDefinitions.Clear();
            slots.Clear();
            scenes.Clear();
            headers.Clear();
            trackStops.Clear();
            groupSlots.Clear();
            groupHeaders.Clear();

            trackCount = doc.Tracks.Count;
            sceneCount = doc.Scenes.Count;
            // P3i: no tracks: the starters; tracks and not one clip: how to make one.
            bool anyClip = Enumerable.Range(0, sceneCount).Any(s => doc.SceneSlots(s).Any());
            if (trackCount == 0)
            {
                bool bare = Shell.EmptyState.SongIsEmpty(buzz);
                hintText.Update(true, bare ? "tracks:bare" : "tracks:gear", "No tracks yet",
                    bare ? "A track plays one machine. Start with a sound, or search every machine." : "Every sequence of the song is a track, and the song has no generator. Add one to get a track.",
                    Shell.EmptyState.AddMachineStep(), bare);
            }
            else
                hintText.Update(!anyClip, "clips", "No clips yet",
                    "Double-click a slot to create a clip, then launch it with its ▶. Or arm a track with ● and play a take.",
                    new (string, Action)[] { ("Create a clip", () => CreateClip(0, 0)) }, false);
            PlanColumns(doc);
            for (int c = 0; c < columns.Count; c++)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(columnWidth + Gap) });
                stopGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(columnWidth + Gap) });
            }
            sceneGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(SceneColumnWidth + Gap) });
            foreach (var g in new[] { grid, sceneGrid })
            {
                g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(HeaderHeight + Gap) });
                for (int s = 0; s < sceneCount; s++)
                    g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(RowHeight + Gap) });
                g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(spareRows * (RowHeight + Gap)) });
            }
            // Columns: track headers, slots and stop buttons; groups; returns
            for (int c = 0; c < columns.Count; c++)
            {
                var col = columns[c];
                if (col.Kind == ColumnKind.Group)
                {
                    PlaceGroupColumn(doc, col, c);
                    continue;
                }
                if (col.Kind == ColumnKind.Return)
                {
                    PlaceReturnColumn(col, c);
                    continue;
                }

                int t = col.Track;
                var seq = layout.SequenceOf(t);
                string name = seq?.Machine?.Name ?? doc.Tracks[t].Machine;
                var header = new TrackHeader(this, t, seq?.Machine, name, doc.Tracks[t].ColorIndex);
                headers.Add(header);
                Place(header, 0, c);

                int track = t;
                var stop = new FlatButton("■", () => StopTrack(track), Tip("Stop this track (Enter on its empty slot does too)", SessionTarget.TrackStop, t, 0), "Stop track " + (t + 1))
                {
                    Margin = new Thickness(0, 6, Gap, 0),
                    HorizontalContentAlignment = HorizontalAlignment.Center
                };
                OnRightClick(stop, () => ShowMidiOnlyMenu(stop, SessionTarget.TrackStop, track, 0, "This Track's Stop Button"));
                trackStops.Add((t, stop));
                PlaceStop(stop, c);
                Place(new SpareSlots(this, t), sceneCount + 1, c);

                for (int s = 0; s < sceneCount; s++)
                {
                    var clip = layout.ClipAt(t, s);
                    var cell = new SlotCell(this, t, s, seq, clip, midi?.Describe(SessionTarget.Slot, t, s), clip == null ? null : layout.ClipOf(clip));
                    slots.Add(cell);
                    Place(cell, s + 1, c);
                }
            }

            // Scene column header and Stop all
            PlaceScene(new Border
            {
                Background = SessionPalette.Header,
                Margin = new Thickness(0, 0, 0, Gap),
                Padding = new Thickness(6, 0, 6, 0),
                Child = new TextBlock { Text = "Scenes", Foreground = SessionPalette.DimText, VerticalAlignment = VerticalAlignment.Center }
            }, 0);
            stopAllCell = new FlatButton("■  Stop all clips", () => session.StopAll(), Tip("Stop every clip", SessionTarget.StopAll, 0, 0)) { Margin = new Thickness(0, 6, 0, 0) };
            OnRightClick(stopAllCell, () => ShowMidiOnlyMenu(stopAllCell, SessionTarget.StopAll, 0, 0, "Stop All Clips"));
            stopAllHolder.Child = stopAllCell;
            PlaceScene(new SpareSlots(this, -1, scenesColumn: true), sceneCount + 1);

            // Scene buttons
            for (int s = 0; s < sceneCount; s++)
            {
                var scene = new SceneCell(this, s, doc.Scenes[s], midi?.Describe(SessionTarget.Scene, 0, s));
                scenes.Add(scene);
                PlaceScene(scene, s + 1);
            }

            // Outline of the MIDI note grid (Live's "session ring"), when its tracks are shown.
            var ring = midi?.ActiveMap?.Grid;
            int firstColumn = -1, lastColumn = -1;
            if (ring != null && ring.OriginTrack >= 0 && ring.OriginTrack < trackCount && ring.Columns > 0)
            {
                firstColumn = trackColumn[ring.OriginTrack];
                lastColumn = trackColumn[Math.Min(trackCount, ring.OriginTrack + ring.Columns) - 1];
            }
            if (ring != null && ring.OriginScene < sceneCount && firstColumn >= 0 && lastColumn >= firstColumn)
            {
                var outline = new Border
                {
                    BorderBrush = SessionPalette.Ring,
                    BorderThickness = new Thickness(2),
                    Margin = new Thickness(-2, -2, 0, 0),
                    IsHitTestVisible = false,
                    ZIndex = 1
                };
                Grid.SetRowSpan(outline, Math.Min(ring.Rows, sceneCount - ring.OriginScene));
                Grid.SetColumnSpan(outline, lastColumn - firstColumn + 1);
                Place(outline, ring.OriginScene + 1, firstColumn);
            }

            if (selected is { } sel && (sel.Track >= trackCount || sel.Scene >= sceneCount || trackColumn[sel.Track] < 0))
                selected = null;
            BuildMixer(doc);
            // The body measures its parts unconstrained to place the scene column: a rebuilt grid or
            // mixer re-measured within its old size wouldn't tell it that the natural size changed.
            body.InvalidateMeasure();
            UpdateBarTips();
            followButton.SetLit(doc.FollowActionsEnabled ? SessionPalette.On : null);
            if (inspectorLink == null) clipPanel.IsVisible = doc.ShowClipPanel;
            clipButton.SetLit((inspectorLink?.IsOpen ?? doc.ShowClipPanel) ? SessionPalette.On : null);
            FollowClip(force: true);
            RefreshState();
        }

        string Tip(string text, SessionTarget target, int track, int scene)
        {
            string m = midi?.Describe(target, track, scene);
            return m == null ? text + "\nright-click: MIDI Map" : text + "\n" + m;
        }

        /// <summary>Each connected controller's session ring, as a red box round its slots (0.8, Live's).</summary>
        void UpdateRings()
        {
            var rings = buzz.SessionControllers?.Rings.ToList() ?? new List<(int, int, int, int)>();
            // MM2: the window the MIDI mapping's bank and scenes cover (a clip-grid controller's, or a moved bank).
            if (buzz.MidiMapping is { } bank) rings.AddRange(bank.BankWindow);
            string key = string.Join(";", rings);
            if (key == shownRings) return;
            shownRings = key;
            foreach (var box in ringBoxes) grid.Children.Remove(box);
            ringBoxes.Clear();
            foreach (var (track, scene, width, height) in rings)
            {
                var cells = slots.Where(c => c.Track >= track && c.Track < track + width && c.Scene >= scene && c.Scene < scene + height).ToList();
                if (cells.Count == 0) continue;
                int r0 = cells.Min(Grid.GetRow), r1 = cells.Max(Grid.GetRow);
                int c0 = cells.Min(Grid.GetColumn), c1 = cells.Max(Grid.GetColumn);
                var box = new Border
                {
                    BorderBrush = SessionPalette.ControllerRing,
                    BorderThickness = new Thickness(2),
                    Margin = new Thickness(-1, -1, Gap - 1, Gap - 1),
                    IsHitTestVisible = false,
                    ZIndex = 50
                };
                Grid.SetRow(box, r0);
                Grid.SetRowSpan(box, r1 - r0 + 1);
                Grid.SetColumn(box, c0);
                Grid.SetColumnSpan(box, c1 - c0 + 1);
                grid.Children.Add(box);
                ringBoxes.Add(box);
            }
        }

        /// <summary>
        /// The tracks' scrollbars take room that the parts scrolling with them don't have (the scenes beside the grid, the Stop row and the
        /// mixer under it): they get as much on their far side, so their scroll ranges end together, and the fades show where tracks are hidden.
        /// </summary>
        void SyncBars()
        {
            double barH = scroll.Viewport.Height > 0 ? Math.Max(0, Math.Round(scroll.Bounds.Height - scroll.Viewport.Height)) : 0;
            double barW = scroll.Viewport.Width > 0 ? Math.Max(0, Math.Round(scroll.Bounds.Width - scroll.Viewport.Width)) : 0;
            if (barH != hBarHeight || barW != vBarWidth)
            {
                hBarHeight = barH;
                vBarWidth = barW;
                sceneGrid.Margin = new Thickness(6, 6, 6, 6 + barH);
                stopGrid.Margin = new Thickness(6, 0, TrackGutter + barW, 0);
                mixerGrid.Margin = new Thickness(6, 0, TrackGutter + barW, 4);
                body.InvalidateMeasure();
            }
            double max = Math.Max(0, scroll.Extent.Width - scroll.Viewport.Width);
            body.SetFades(scroll.Offset.X > 1, body.ScenesFrozen && scroll.Offset.X < max - 1);
        }

        void Place(Control element, int row, int column)
        {
            Grid.SetRow(element, row);
            Grid.SetColumn(element, column);
            grid.Children.Add(element);
        }

        /// <summary>A stop button of the pinned Stop row, under its column.</summary>
        void PlaceStop(Control element, int column)
        {
            Grid.SetColumn(element, column);
            stopGrid.Children.Add(element);
        }

        void PlaceScene(Control element, int row)
        {
            Grid.SetRow(element, row);
            sceneGrid.Children.Add(element);
        }

        /// <summary>
        /// UX16 (A-003, A-025): the tracks' columns share the width the view gives them (SessionBody, before it measures the grid), between
        /// <see cref="ColumnWidth"/> and <see cref="MaxColumnWidth"/>: the names are read whole and no right part of the view is blank.
        /// </summary>
        void FitColumns(double width)
        {
            int n = columns.Count;
            if (n == 0) return;
            double w = Math.Clamp(Math.Floor((width - grid.Margin.Left - grid.Margin.Right) / n) - Gap, ColumnWidth, MaxColumnWidth);
            if (Math.Abs(w - columnWidth) < 0.5) return;
            columnWidth = w;
            for (int c = 0; c < n && c < grid.ColumnDefinitions.Count; c++)
                grid.ColumnDefinitions[c].Width = new GridLength(w + Gap);
            for (int c = 0; c < n && c < mixerGrid.ColumnDefinitions.Count; c++)
                mixerGrid.ColumnDefinitions[c].Width = new GridLength(w + Gap);
            for (int c = 0; c < n && c < stopGrid.ColumnDefinitions.Count; c++)
                stopGrid.ColumnDefinitions[c].Width = new GridLength(w + Gap);
            foreach (var strip in strips)
                if (strip.Kind != ReBuzz.Studio.Views.Mixer.StripKind.Master) strip.Width = w;
        }

        /// <summary>
        /// The grid's height is known (SessionBody, before it measures the grid): spare empty rows
        /// under the last scene fill what's left above the Stop row, so hiding the mixer gives
        /// the grid more rows (gallery mac-044). None when the scenes don't fit.
        /// </summary>
        void FitRows(double height, bool scrollsSideways)
        {
            double used = 12 + HeaderHeight + Gap + sceneCount * (RowHeight + Gap);      // the Stop row is not in the grid (pinned under it)
            int rows = Math.Max(0, (int)Math.Floor((height - used - hBarHeight) / (RowHeight + Gap)));
            int spare = sceneCount + 1;
            if (grid.RowDefinitions.Count <= spare || sceneGrid.RowDefinitions.Count <= spare) return;
            if (rows == spareRows && grid.RowDefinitions[spare].Height.Value == rows * (RowHeight + Gap)) return;
            spareRows = rows;
            var h = new GridLength(rows * (RowHeight + Gap));
            grid.RowDefinitions[spare].Height = h;
            sceneGrid.RowDefinitions[spare].Height = h;
        }

        /// <summary>The horizontal position of the right-pinned Scenes column in the Session body (tests).</summary>
        internal double ScenesLeft => body.ScenesLeft;

        /// <summary>The Session body's arranged width (tests).</summary>
        internal double BodyWidth => body.Bounds.Width;

        /// <summary>The right-pinned Scenes scroll host's arranged bounds (tests).</summary>
        internal Rect ScenesBounds => sceneScroll.Bounds;

        /// <summary>A spare row double-clicked: adds scenes down to it, creates a clip in the slot, and opens Detail ▸ Clip immediately.</summary>
        internal void UseSpareRow(int track, int scene)
        {
            layout.AddScenesTo(scene + 1);
            if (track >= 0 && CreateClip(track, scene) is { } made)
                OpenClipEditor(layout.SequenceOf(track), made);
        }

        void SyncSettings()
        {
            syncingSettings = true;
            try
            {
                int q = Array.FindIndex(QuantizeChoices, c => c.Value == session.LaunchQuantization);
                quantizeBox.SelectedIndex = q;
            }
            finally
            {
                syncingSettings = false;
            }
        }

        // ------------------------------------------------------------------ state (polled)

        /// <summary>Updates clip states, progress, blinking, the clock and the learn status.</summary>
        internal void RefreshState()
        {
            blinkPhase = (blinkPhase + 1) % 8;
            bool blinkOn = blinkPhase < 4;   // ~200 ms on, ~200 ms off at 50 ms ticks
            var learn = midi?.LearnTarget;

            foreach (var cell in slots)
            {
                IBrush border = null;
                if (learn is { } l && l.Target == SessionTarget.Slot && l.Track == cell.Track && l.Scene == cell.Scene)
                    border = blinkOn ? SessionPalette.Learn : null;
                else if (dropTarget == (cell.Track, cell.Scene) || selected == (cell.Track, cell.Scene))
                    border = SessionPalette.Selection;
                cell.Refresh(session, blinkOn, border);
            }
            foreach (var cell in groupSlots)
                cell.Refresh(session, blinkOn);
            UpdateRings();
            foreach (var scene in scenes)
                scene.Refresh(learn is { } l && l.Target == SessionTarget.Scene && l.Scene == scene.Scene && blinkOn ? SessionPalette.Learn : null);
            foreach (var (t, stop) in trackStops)
                stop.BorderBrush = learn is { } l && l.Target == SessionTarget.TrackStop && l.Track == t && blinkOn ? SessionPalette.Learn : SessionPalette.Transparent;
            if (stopAllCell != null)
                stopAllCell.BorderBrush = learn is { } la && la.Target == SessionTarget.StopAll && blinkOn ? SessionPalette.Learn : SessionPalette.Transparent;
            foreach (var h in headers)
                h.Refresh();
            RefreshMixer();
            if (inspectorLink == null && clipPanel.IsVisible)
                clipPanel.Follow(selected);

            // Machine groups change without an event the layout hears: look now and then.
            if (++structureCheck >= 20)
            {
                structureCheck = 0;
                if (layout.Document != null && StructureKey() != structureKey)
                {
                    Rebuild();
                    return;
                }
            }

            bool overridden = session.IsAnyArrangementOverridden;
            backButton.IsEnabled = overridden;
            backButton.SetLit(overridden ? SessionPalette.Override : null);
            layout.PollTakes();                                       // 0.7: takes whose first pass is over finish
            overdubButton.SetLit(layout.IsSessionRecording ? SessionPalette.Record : null);
            undoButton.IsEnabled = layout.UndoStack.CanUndo;
            redoButton.IsEnabled = layout.UndoStack.CanRedo;
            RefreshPerformance(learn, blinkOn);
            statusText.Text = learn is { } target ? $"MIDI Map: press a pad, key or knob for {Describe(target.Target, target.Track, target.Scene)}  ·  Esc cancels" : "";
            statusBar.IsVisible = learn != null;
        }

        /// <summary>Undo-launch, tempo and learn highlights of the top bar (0.6).</summary>
        void RefreshPerformance((SessionTarget Target, int Track, int Scene)? learn, bool blinkOn)
        {
            string last = (session as SessionCore)?.LastLaunch;
            if (last != shownLastLaunch)
            {
                shownLastLaunch = last;
                undoLaunchButton.Opacity = last != null ? 1.0 : 0.4;   // stays enabled: right-click learns
                ToolTip.SetTip(undoLaunchButton, Tip(last == null
                    ? $"Undo the last launch ({ModName}+Alt+Z): nothing launched yet"
                    : $"Undo the last launch ({ModName}+Alt+Z): {last}.\nA launch still waiting is canceled; one that has started gives the track(s)\n" +
                      "back what they played before, in step, as if it had never happened.", SessionTarget.UndoLaunch, 0, 0));
            }
            string sync = buzz.SessionSync?.Status ?? "";
            if (sync != shownSync)
            {
                shownSync = sync;
                syncText.Text = sync;
                syncText.IsVisible = sync.Length > 0;
            }
            bool following = buzz.SyncClock.IsFollowing;
            syncText.Foreground = following ? SessionPalette.Text : SessionPalette.DimText;
            double error = buzz.SyncClock.ErrorMicros;
            string tip = following && !double.IsNaN(error)
                ? $"Following: the session is {Math.Abs(error) / 1000:0.0} ms {(error >= 0 ? "ahead of" : "behind")} the clock."
                : "Sync: tempo sync over the network, MIDI clock in and out.";
            if (tip != shownSyncTip)
            {
                shownSyncTip = tip;
                ToolTip.SetTip(syncText, tip);
            }
            foreach (var (button, target) in new[] {
                (undoLaunchButton, SessionTarget.UndoLaunch), (followButton, SessionTarget.FollowActions),
                (nudgeDownButton, SessionTarget.NudgeDown), (nudgeUpButton, SessionTarget.NudgeUp) })
                button.BorderBrush = learn is { } l && l.Target == target && blinkOn ? SessionPalette.Learn : SessionPalette.Transparent;
        }

        static string Describe(SessionTarget target, int track, int scene) => target switch
        {
            SessionTarget.Slot => $"track {track + 1}, scene {scene + 1}",
            SessionTarget.Scene => $"scene {scene + 1}",
            SessionTarget.TrackStop => $"track {track + 1} stop",
            SessionTarget.StopAll => "Stop all clips",
            SessionTarget.Quantization => "launch quantization",
            SessionTarget.Transport => "play/stop",
            SessionTarget.GridUp => "move the note grid up",
            SessionTarget.GridDown => "move the note grid down",
            SessionTarget.GridLeft => "move the note grid left",
            SessionTarget.GridRight => "move the note grid right",
            SessionTarget.UndoLaunch => "undo the last launch",
            SessionTarget.TapTempo => "tap tempo",
            SessionTarget.NudgeDown => "nudge the tempo down",
            SessionTarget.NudgeUp => "nudge the tempo up",
            SessionTarget.Crossfader => "the crossfader",
            SessionTarget.FollowActions => "follow actions on/off",
            _ => target.ToString()
        };

        // ------------------------------------------------------------------ for tests

        internal IReadOnlyList<SlotCell> Slots => slots;
        internal IReadOnlyList<SceneCell> Scenes => scenes;
        internal IReadOnlyList<TrackHeader> Headers => headers;

        /// <summary>The empty state: no tracks (the starters), or tracks and no clip (P3i).</summary>
        internal Shell.EmptyState EmptyState => hintText;
        internal (int Track, int Scene)? Selected => selected;
        internal SlotCell SlotAt(int track, int scene) => CellAt(track, scene);
        internal FlatButton StopAllButton => stopAllButton;
        internal FlatButton OverdubButton => overdubButton;
        internal FlatButton BackButton => backButton;
        internal FlatButton UndoButton => undoButton;
        internal FlatButton RedoButton => redoButton;
        internal FlatButton MixerButton => mixerButton;
        internal FlatButton IOButton => ioButton;
        internal FlatButton ClipButton => clipButton;
        internal FlatButton FollowButton => followButton;
        internal FlatButton UndoLaunchButton => undoLaunchButton;
        internal FlatButton AddSceneButton => addSceneButton;
        internal FlatButton AddTrackButton => addTrackButton;
        internal FlatButton SettingsButton => settingsButton;
        internal FlatButton NudgeUpButton => nudgeUpButton;
        internal ComboBox QuantizeBox => quantizeBox;
        /// <summary>The level the mixer has, with what each level measured (test messages).</summary>
        internal string MixerFitText => $"{mixerFit} full={fullMixerHeight} tight={tightMixerHeight} room={lastRoom} body={body.Bounds.Height} minGrid={MinGridHeight} bar={hBarHeight}";
        /// <summary>The top bar, whose height says whether the toolbar is one row (tests).</summary>
        internal Control TopBar => topBar;
        internal ScrollViewer GridScroll => scroll;
        internal ScrollViewer SceneScroll => sceneScroll;
        internal bool ScenesFrozen => body.ScenesFrozen;
        /// <summary>Whether the edge fades are drawn: tracks out of view to the left or to the right (tests).</summary>
        internal (bool Left, bool Right) Fades => (body.FadeLeftShown, body.FadeRightShown);
        internal int SpareRows => spareRows;
        internal FlatButton StopAllCell => stopAllCell;
        /// <summary>The Stop row's buttons of the tracks, in column order (tests).</summary>
        internal IReadOnlyList<FlatButton> TrackStops => trackStops.Select(t => t.Button).ToList();
        internal SpareSlots SpareSlotsOf(int track) => grid.Children.OfType<SpareSlots>().FirstOrDefault(s => s.Track == track);
        internal Control SceneColumn => sceneScroll;
        internal string StatusLine => statusBar.IsVisible ? statusText.Text : "";
    }
}
