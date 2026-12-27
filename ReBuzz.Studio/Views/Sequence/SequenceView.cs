// Fork (docs/specs/studio-mvp.md S4): the Sequence tab, the horizontal sequence editor
// (ReBuzzGUI/ModernSequenceEditorHorizontal, studio-mvp.md §3.5) on Avalonia. The layout of
// SequenceEditor.xaml: the code-drawn timeline (SequenceCanvas) with the add-track button and the
// bar length in its corner, scroll bars, the zoom slider and the clip list on the right. The
// keys, the context menu and the edit commands of SequenceEditor.xaml.cs are here; the edits go
// through SequenceEditing onto the song's undo history.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Shell.Design;

namespace ReBuzz.Studio.Views.Sequence
{
    using Control = Avalonia.Controls.Control;

    /// <summary>The "Arrangement" tab (named "Sequence" before P3a; ShowView still takes that name).</summary>
    internal sealed class SequenceTab : IStudioView
    {
        public string Title => "Arrangement";

        public Control Create(StudioHost host) => new SequenceView(host.Core);

        /// <summary>
        /// A clip was chosen for editing in the sequence editor (a double click on its block, or
        /// Return): the clip editor (S6) shows it. The engine's clip editor clip is set too.
        /// </summary>
        public static event Action<IClip> ClipChosen;

        internal static void RaiseClipChosen(IClip p) => ClipChosen?.Invoke(p);
    }

    internal sealed class SequenceView : UserControl, IStudioEditTarget
    {
        /// <summary>The bar lengths the corner's box offers (cbSteps).</summary>
        static readonly int[] Steps = new[] { 1, 2, 4 }.Concat(Enumerable.Range(0, 22).Select(i => 8 + 4 * i)).Concat(new[] { 128, 192, 256 }).ToArray();

        readonly ReBuzzCore core;
        readonly SequenceSongState state;
        readonly Shell.EmptyState emptyState;
        readonly DispatcherTimer emptyTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        readonly ScrollBar horizontal = new ScrollBar { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, AllowAutoHide = true, Margin = new Thickness(SequenceGeometry.HeaderWidth, 0, 0, 0) };
        readonly ScrollBar vertical = new ScrollBar { Orientation = Orientation.Vertical, HorizontalAlignment = HorizontalAlignment.Right, AllowAutoHide = true, Margin = new Thickness(0, SequenceGeometry.RulerHeight, 0, 0) };
        readonly Slider zoom = new Slider
        {
            Minimum = SequenceGeometry.MinTickWidth, Maximum = SequenceGeometry.MaxTickWidth, TickFrequency = SequenceGeometry.TickWidthStep,
            IsSnapToTickEnabled = true, Margin = new Thickness(6, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        readonly ComboBox steps = new ComboBox { Width = 58, Margin = new Thickness(2, 0), VerticalAlignment = VerticalAlignment.Center };
        readonly Button addTrack = new Button { Content = "+", Margin = new Thickness(2, 0), VerticalAlignment = VerticalAlignment.Center };
        readonly ToggleButton follow = new ToggleButton { Content = "Follow", Margin = new Thickness(2, 0), VerticalAlignment = VerticalAlignment.Center, IsChecked = true };
        readonly ListBox clipList = new ListBox
        {
            FontSize = 12, BorderThickness = new Thickness(1),
        };
        /// <summary>The right panel's width in Grid mode (where the clip-key list sits); retired in Arrange mode.</summary>
        internal const double RightPanelWidth = 160;
        /// <summary>The top toolbar's height (matching SessionView's top toolbar).</summary>
        internal const double TopBarHeight = 32;
        // Fork (daw-modes.md AR1): the mode switch (Arrange: tracks with lanes and clips; Grid: one row a sequence, edges set the clip's length).
        readonly ToggleButton arrangementMode = new ToggleButton { Content = "Arrange", IsChecked = true, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        readonly ToggleButton trackerMode = new ToggleButton { Content = "Grid", HorizontalContentAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        // Fork (daw-modes.md AR6): the grid's vertical orientation (Buzz's default sequence view: time down, tracks as columns), remembered per user.
        readonly ToggleButton verticalMode = new ToggleButton { Content = "Vertical", VerticalAlignment = VerticalAlignment.Center };
        StackPanel cornerRow, orientationRow;
        StackPanel corner;
        // Fork (daw-modes.md AR5): recording and the way back from the Session View. Shown in the arrangement mode.
        readonly ToggleButton record = new ToggleButton { Content = "● Record", VerticalAlignment = VerticalAlignment.Center };
        readonly ToggleButton loopRecord = new ToggleButton { Content = "Loop record", VerticalAlignment = VerticalAlignment.Center };
        readonly ToggleButton envelopes = new ToggleButton { Content = "Envelopes", VerticalAlignment = VerticalAlignment.Center };
        readonly ToggleButton overdub = new ToggleButton { Content = "Overdub", VerticalAlignment = VerticalAlignment.Center };
        readonly Button backToArrangement = new Button { Content = "Back to arrangement", VerticalAlignment = VerticalAlignment.Center };
        StackPanel recordRows;
        readonly TextBlock clipsCaption = Caption("Clips");
        readonly Button zoomOut = new Button { Content = "\u2212", Width = 24, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        readonly Button zoomIn = new Button { Content = "+", Width = 24, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

        static TextBlock Caption(string text) => new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeight.SemiBold, Margin = new Thickness(6, 4, 4, 2) };

        /// <summary>The zoom's ends: one slider step out or in.</summary>
        void ZoomBy(int steps)
        {
            double w = (isArrangement ? Arrangement.Geometry.TickWidth : Canvas.Geometry.TickWidth) + steps * SequenceGeometry.TickWidthStep;
            if (isArrangement) Arrangement.SetZoom(w, null); else Canvas.SetZoom(w, null);
        }
        readonly TextBlock status = new TextBlock { FontSize = 12, Margin = new Thickness(8, 2), TextTrimming = TextTrimming.CharacterEllipsis, IsVisible = false };
        ArrangementHeaders headers;
        readonly ArrangementRollPanel rollPanel;
        bool isArrangement;
        readonly List<(char Char, IClip Clip)> clips = new List<(char, IClip)>();
        bool syncing;
        bool attached;
        Border topBar;
        DockPanel right, root;
        readonly List<Style> listStates = new List<Style>();

        /// <summary>
        /// Fork (ux-overhaul.md §3.3): the theme's colours for the view's own controls (the canvas draws itself): the top bar, the clip
        /// list and the corner's buttons. The dark theme's are the tokens'; Classic Buzz's are the editor's light ones.
        /// </summary>
        void ApplyLook()
        {
            var look = StudioTheme.Sequence;
            root.Background = right.Background = look.Background;
            topBar.Background = look.Header;
            topBar.BorderBrush = look.ListBorder;
            clipList.Background = Shell.Design.StudioTheme.Solid(look.ClipList);
            clipList.Foreground = look.ListText;
            clipList.BorderBrush = look.ListBorder;
            status.Foreground = look.HeaderText;
            corner.Background = look.Header;      // tracks scrolled up under the toolbar don't show through it (gallery 592)
            clipsCaption.Foreground = look.HeaderText;
            foreach (var c in new TemplatedControl[] { zoomOut, zoomIn, addTrack, steps, follow, trackerMode, arrangementMode, verticalMode, record, loopRecord, overdub, backToArrangement, envelopes })
            {
                c.Background = look.ControlBack;
                c.Foreground = look.ControlText;
                c.BorderBrush = look.ControlBorder;
                c.BorderThickness = new Thickness(1);
            }
            SyncBackToArrangement();
            foreach (var style in listStates) clipList.Styles.Remove(style);
            listStates.Clear();
            ListStates(clipList, look, listStates);
        }

        void SyncBackToArrangement()
        {
            bool launched = core.Arrangement?.Links.AnyLaunched == true;
            backToArrangement.Classes.Set("accent", launched);
            if (launched)
            {
                backToArrangement.Background = StudioTokens.AccentBrush;
                backToArrangement.Foreground = StudioTokens.White;
                backToArrangement.BorderBrush = StudioTokens.AccentBrush;
            }
            else
            {
                var look = StudioTheme.Sequence;
                backToArrangement.Background = look.ControlBack;
                backToArrangement.Foreground = look.ControlText;
                backToArrangement.BorderBrush = look.ControlBorder;
            }
        }

        void OnSessionLinkChanged() => Dispatcher.UIThread.Post(SyncBackToArrangement);
        void OnSessionTrackState(ISequence s) => OnSessionLinkChanged();
        void OnSessionProperty(object sender, System.ComponentModel.PropertyChangedEventArgs e) => OnSessionLinkChanged();

        /// <summary>Fork (ux-overhaul.md P2c): the cursor's track (and clip) is the studio's selection; a track another view selected is the cursor's.</summary>
        void OnCursorChanged()
        {
            RefreshClipList();
            if (Canvas.FollowingSelection || Canvas.CursorSequence?.Machine is not { } machine) return;
            StudioSelection.For(core).Set(machine, Canvas.CursorClip, this);
        }

        void FollowSelection(object source)
        {
            if (source == this) return;
            if (StudioSelection.For(core).Machine is not { } machine) return;
            Canvas.FollowTrackOf(machine);
            if (Arrangement.CursorLane?.Machine != machine && core.Song.Sequences.FirstOrDefault(s => s.Machine == machine) is { } lane)
                Arrangement.MoveCursor(Arrangement.CursorTime, lane);
        }

        /// <summary>The arrangement's selected clip or lane is the studio's selection (its machine, and its clip).</summary>
        void OnArrangementSelection()
        {
            RefreshClipList();
            var lane = Arrangement.Selected?.Sequence ?? Arrangement.CursorLane;
            if (lane?.Machine is { } machine) StudioSelection.For(core).Set(machine, Arrangement.Selected?.Clip, this);
            if (rollPanel.IsVisible && Arrangement.Selected?.Clip is { } shown && shown != rollPanel.Clip) rollPanel.Open(shown);      // the open roll follows the selected clip
        }

        /// <summary>The remembered orientation of the tracker.</summary>
        static bool StoredVertical => SequenceOrientation.Vertical;

        /// <summary>The tracker's orientation (daw-modes.md AR6); <paramref name="remember"/> keeps it for the next session.</summary>
        public void SetVertical(bool on, bool remember)
        {
            verticalMode.IsChecked = on;
            if (remember) SequenceOrientation.Remember(on);
            Canvas.Vertical = on;
            ApplyOrientation();
        }

        /// <summary>The Appearance setting (or an agent) turned the vertical tracker on or off.</summary>
        void OnOrientationSetting(bool on)
        {
            if (Canvas.Vertical != on) SetVertical(on, false);
        }

        /// <summary>Where the corner's controls, the scroll bars and the empty-state card sit: by the grid's orientation (the arrangement is always horizontal).</summary>
        void ApplyOrientation()
        {
            bool on = Canvas.Vertical && !isArrangement;
            var geo = Canvas.Geometry;
            double leadX = on ? geo.LeadX : SequenceGeometry.HeaderWidth, leadY = on ? geo.LeadY : SequenceGeometry.RulerHeight;
            horizontal.Margin = new Thickness(leadX, 0, 0, 0);
            vertical.Margin = new Thickness(0, leadY, 0, 0);
            emptyState.Margin = new Thickness(leadX, leadY, 0, 0);
            // The corner's three controls: above the headers, or (in the vertical grid) in a row of the clip-list panel.
            var holder = on ? cornerRow : corner;
            if (!holder.Children.Contains(addTrack))
            {
                (on ? corner : cornerRow).Children.Clear();
                holder.Children.Add(addTrack);
                holder.Children.Add(steps);
                holder.Children.Add(follow);
            }
            corner.IsVisible = !on;
            cornerRow.IsVisible = on;
            orientationRow.IsVisible = !isArrangement;
            right.IsVisible = !isArrangement;
            right.Width = on ? 168 : RightPanelWidth;
            Sync();
        }

        public bool IsVertical => Canvas.Vertical;
        public ToggleButton VerticalButton => verticalMode;
        public ScrollBar PageScrollBar => vertical;

        /// <summary>Arrange or Grid mode (daw-modes.md AR1): the same song, drawn as tracks of clips or as rows of blocks.</summary>
        public void SetArrangementMode(bool on) => SetArrangementMode(on, remember: false);

        public void SetArrangementMode(bool on, bool remember)
        {
            trackerMode.IsChecked = !on;
            arrangementMode.IsChecked = on;
            if (remember) SequenceMode.Remember(on);
            if (isArrangement == on) return;
            isArrangement = on;
            vertical.AllowAutoHide = !on;      // A-014: the arrangement's tracks scroll, and the bar says so
            Canvas.IsVisible = Canvas.Overlay.IsVisible = !on;
            Arrangement.IsVisible = Arrangement.Overlay.IsVisible = headers.IsVisible = recordRows.IsVisible = on;
            status.IsVisible = on;
            if (!on) rollPanel.Close();
            if (on)
            {
                Arrangement.Changed();
                headers.Rebuild();
                if (attached) Arrangement.Focus();
            }
            else
            {
                Arrangement.Changed();      // hidden: lets go of the song's clips
                Canvas.Changed();
                if (attached) Canvas.Focus();
            }
            ApplyOrientation();
            RefreshClipList();
            SyncBackToArrangement();
            UpdateEmpty();
        }

        /// <summary>The Record button: starts recording on the armed tracks (looped as takes with Loop rec), or stops and writes it.</summary>
        void ToggleRecording()
        {
            var takes = core.Arrangement?.Takes;
            if (takes == null) return;
            string why = takes.IsRecording ? takes.Stop() : takes.Start(loopRecord.IsChecked == true);
            Arrangement.ShowStatus(why ?? takes.Status);
            SyncRecordButtons();
        }

        void SyncRecordButtons()
        {
            var takes = core.Arrangement?.Takes;
            record.IsChecked = takes?.IsRecording == true;
            if (takes != null) overdub.IsChecked = takes.Overdub;
            SyncBackToArrangement();
        }

        void OnRecordingChanged() => Dispatcher.UIThread.Post(() =>
        {
            SyncRecordButtons();
            var takes = core.Arrangement?.Takes;
            if (takes != null && !takes.IsRecording && !string.IsNullOrEmpty(takes.Status)) Arrangement.ShowStatus(takes.Status);
            Arrangement.Changed();
        });

        void OnThemeChanged() => Dispatcher.UIThread.Post(() => { if (root != null) ApplyLook(); });

        public SequenceView(ReBuzzCore core)
        {
            this.core = core;
            state = SequenceSongState.For(core);
            Canvas = new SequenceCanvas(core, state);
            Arrangement = new ArrangementCanvas(core, state) { IsVisible = false };
            Arrangement.Overlay.IsVisible = false;
            headers = new ArrangementHeaders(core, Arrangement) { IsVisible = false, HorizontalAlignment = HorizontalAlignment.Left };
            Arrangement.AttachDropTo(headers);      // DD1: a drop on a track's header is a drop on the track
            rollPanel = new ArrangementRollPanel(core) { IsVisible = false };
            rollPanel.ClipEditorRequested += p => ChooseClip(p, true);
            Focusable = true;

            clipList.Styles.Add(new Style(x => x.OfType<ListBoxItem>())
            {
                Setters =
                {
                    new Setter(TemplatedControl.PaddingProperty, new Thickness(6, 2)),
                    new Setter(MinHeightProperty, 0.0),
                },
            });
            foreach (var s in Steps) steps.Items.Add(s);
            steps.SelectedItem = state.TimeSignatures.GetBarLengthAt(0);
            ToolTip.SetTip(steps, "Bar length (ticks): the cursor's and the selection's step");
            ToolTip.SetTip(addTrack, "Add a track");
            addTrack.Classes.Add("icon");
            Avalonia.Automation.AutomationProperties.SetName(addTrack, "Add track");
            ToolTip.SetTip(follow, "Follow the play position");
            Avalonia.Automation.AutomationProperties.SetName(follow, "Follow the play position");
            ToolTip.SetTip(zoom, "Zoom (Ctrl/Command + wheel)");

            // The corner above the track headers: add track, the bar length, follow.
            corner = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Width = SequenceGeometry.HeaderWidth,
                Height = SequenceGeometry.RulerHeight,
                Children = { addTrack, steps, follow },
            };
            emptyState = new Shell.EmptyState(core) { Margin = new Thickness(SequenceGeometry.HeaderWidth, SequenceGeometry.RulerHeight, 0, 0) };
            // The vertical orientation has no room for them above its headers: they sit in the clip-list panel, in a row of their own.
            cornerRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 2), HorizontalAlignment = HorizontalAlignment.Center, IsVisible = false };
            var timeline = new Panel { Children = { Canvas, Canvas.Overlay, Arrangement, Arrangement.Overlay, headers, emptyState, horizontal, vertical, corner } };
            headers.Margin = new Thickness(0, 0, 0, 0);

            zoom.Width = 96;
            zoom.Margin = new Thickness(4, 0);
            Avalonia.Automation.AutomationProperties.SetName(zoomOut, "Zoom out");
            Avalonia.Automation.AutomationProperties.SetName(zoomIn, "Zoom in");
            ToolTip.SetTip(zoomOut, "Zoom out");
            ToolTip.SetTip(zoomIn, "Zoom in");
            Avalonia.Automation.AutomationProperties.SetName(zoom, "Zoom");
            zoomOut.Classes.Add("icon");
            zoomIn.Classes.Add("icon");
            zoomOut.Click += (s, e) => ZoomBy(-1);
            zoomIn.Click += (s, e) => ZoomBy(1);

            foreach (var (b, name, tip) in new (Control, string, string)[]
            {
                (record, "Record arrangement", "Record: the armed tracks (R in a track's header) write what you play at the play position into a new clip; stop to finish"),
                (loopRecord, "Loop recording", "Loop recording: each pass of the song's loop is a take on a take lane; Shift-drag or C on a take comps it onto the main lane"),
                (overdub, "Overdub", "Overdub: recording over a clip adds the notes to its clip instead of making a new clip"),
                (envelopes, "Envelopes on clips", "Envelopes: every clip draws the curve of the parameter its track's header chose (the ∿ button), read only; a double click on a curve opens the clip's lane in the Detail panel (E)"),
                (backToArrangement, "Back to arrangement", "Back to Arrangement: the tracks the Session View took over play the arrangement again"),
            })
            {
                Avalonia.Automation.AutomationProperties.SetName(b, name);
                ToolTip.SetTip(b, tip);
            }
            Avalonia.Automation.AutomationProperties.SetName(trackerMode, "Grid mode");
            Avalonia.Automation.AutomationProperties.SetName(arrangementMode, "Arrangement mode");
            Avalonia.Automation.AutomationProperties.SetName(verticalMode, "Vertical tracks");
            ToolTip.SetTip(verticalMode, "Vertical: time runs down the page and the tracks are columns, as in Buzz. Remembered");
            ToolTip.SetTip(trackerMode, "Grid: a row for each sequence; a block's edges set its clip's length");
            ToolTip.SetTip(arrangementMode, "Arrange: a track for each machine with lanes; clips you draw, move, copy, trim, loop, split and join");

            // Top 32 px toolbar: Arrange | Grid mode switch, mode controls (Record/Loop/Overdub/Envelopes/Back to arrangement or Vertical), and Zoom on the right.
            orientationRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center, IsVisible = false, Children = { verticalMode } };
            recordRows = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center, IsVisible = false,
                Children = { record, loopRecord, overdub, envelopes, backToArrangement },
            };
            var leftControls = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center,
                Children = { arrangementMode, trackerMode, new Border { Width = 6 }, orientationRow, recordRows },
            };
            var zoomGroup = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center,
                Children = { zoomOut, zoom, zoomIn },
            };
            var barDock = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(zoomGroup, Dock.Right);
            barDock.Children.Add(zoomGroup);
            barDock.Children.Add(leftControls);
            topBar = new Border
            {
                MinHeight = TopBarHeight,
                Padding = new Thickness(6, 4),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = barDock,
            };

            // Grid-only clip-key list on the right (retired/hidden in Arrange mode so the timeline gets 100% width).
            right = new DockPanel { Width = RightPanelWidth, IsVisible = false };
            DockPanel.SetDock(cornerRow, Dock.Top);
            right.Children.Add(cornerRow);
            DockPanel.SetDock(clipsCaption, Dock.Top);
            right.Children.Add(clipsCaption);
            right.Children.Add(clipList);

            root = new DockPanel();
            DockPanel.SetDock(topBar, Dock.Top);
            root.Children.Add(topBar);
            DockPanel.SetDock(right, Dock.Right);
            DockPanel.SetDock(status, Dock.Bottom);
            root.Children.Add(status);
            DockPanel.SetDock(rollPanel, Dock.Bottom);
            root.Children.Add(rollPanel);
            root.Children.Add(right);
            root.Children.Add(timeline);
            Content = root;
            ApplyLook();
            SetVertical(StoredVertical, false);

            zoom.Value = state.Zoom;
            Canvas.ViewChanged += Sync;
            Canvas.CursorChanged += OnCursorChanged;
            Canvas.TracksChanged += RefreshClipList;
            Canvas.TracksChanged += UpdateEmpty;
            emptyTimer.Tick += (s, e) => UpdateEmpty();
            Canvas.ClipDoubleClicked += p => ChooseClip(p, true);
            Canvas.MenuRequested += p => OpenContextMenu(Canvas);
            horizontal.ValueChanged += (s, e) => { if (syncing) return; if (isArrangement) Arrangement.ScrollTo(e.NewValue, Arrangement.Geometry.ScrollY); else Canvas.ScrollTo(e.NewValue, Canvas.Geometry.ScrollY); };
            vertical.ValueChanged += (s, e) => { if (syncing) return; if (isArrangement) Arrangement.ScrollTo(Arrangement.Geometry.ScrollX, e.NewValue); else Canvas.ScrollTo(Canvas.Geometry.ScrollX, e.NewValue); };
            zoom.ValueChanged += (s, e) => { if (syncing) return; if (isArrangement) Arrangement.SetZoom(e.NewValue, null); else Canvas.SetZoom(e.NewValue, null); };
            verticalMode.Click += (s, e) => SetVertical(verticalMode.IsChecked == true, true);
            trackerMode.Click += (s, e) => SetArrangementMode(false, remember: true);
            arrangementMode.Click += (s, e) => SetArrangementMode(true, remember: true);
            record.Click += (s, e) => ToggleRecording();
            envelopes.Click += (s, e) => Arrangement.Envelopes = envelopes.IsChecked == true;
            Arrangement.EnvelopesChanged += () => { envelopes.IsChecked = Arrangement.Envelopes; SequenceEnvelopes.Remember(Arrangement.Envelopes); };
            Arrangement.EnvelopeOpened += (p, key) => Detail.EnvelopeOpener.Open?.Invoke(p, key);
            Arrangement.Envelopes = SequenceEnvelopes.On;
            overdub.Click += (s, e) => { if (core.Arrangement != null) core.Arrangement.Takes.Overdub = overdub.IsChecked == true; };
            backToArrangement.Click += (s, e) => core.Arrangement?.Links.BackToArrangement();
            Arrangement.ViewChanged += Sync;
            Arrangement.ViewChanged += UpdateEmpty;
            Arrangement.SelectionChanged += OnArrangementSelection;
            Arrangement.ClipDoubleClicked += p => ChooseClip(p, true);
            Arrangement.ClipOpened += OpenPianoRoll;
            Arrangement.MenuRequested += p => OpenArrangementMenu(Arrangement);
            Arrangement.StatusChanged += () => { status.Text = Arrangement.Status ?? ""; };
            headers.LaneChosen += lane => { Arrangement.MoveCursor(Arrangement.CursorTime, lane); Arrangement.Focus(); };
            headers.AddLaneRequested += machine => Canvas.Edits.AddTrack(machine);
            zoom.AddHandler(PointerPressedEvent, (s, e) =>
            {
                // A right click puts the zoom back (WPF: zoomSlider.Value = 2).
                if (e.GetCurrentPoint(zoom).Properties.IsRightButtonPressed)
                {
                    if (isArrangement) Arrangement.SetZoom(SequenceGeometry.DefaultTickWidth, null);
                    else Canvas.SetZoom(SequenceGeometry.DefaultTickWidth, null);
                    e.Handled = true;
                }
            }, RoutingStrategies.Tunnel);
            steps.SelectionChanged += (s, e) =>
            {
                if (syncing || steps.SelectedItem is not int step || step == state.TimeSignatures.GetBarLengthAt(0)) return;
                Canvas.Edits.SetTimeSignature(0, step);
                if (isArrangement) Arrangement.Focus(); else Canvas.Focus();
            };
            follow.IsCheckedChanged += (s, e) => Canvas.Follow = Arrangement.Follow = follow.IsChecked == true;
            addTrack.Click += (s, e) => OpenAddTrackMenu();
            clipList.DoubleTapped += (s, e) => PlaceListedClip();

            AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
            AddHandler(TextInputEvent, OnTextInput, RoutingStrategies.Tunnel);

            // Default to Arrange timeline mode (persisted in RegistryEx).
            bool startArrange = SequenceMode.Arrangement;
            isArrangement = !startArrange;
            SetArrangementMode(startArrange, remember: false);
        }

        public SequenceCanvas Canvas { get; }
        /// <summary>The arrangement mode's canvas (daw-modes.md AR1).</summary>
        public ArrangementCanvas Arrangement { get; }
        public ToggleButton TrackerModeButton => trackerMode;
        public ToggleButton ArrangementModeButton => arrangementMode;
        internal Border TopBar => topBar;
        internal DockPanel RightPanel => right;
        public ArrangementHeaders Headers => headers;
        /// <summary>The piano roll under the arrangement (daw-modes.md AR2): a clip opened shows its notes here.</summary>
        public ArrangementRollPanel RollPanel => rollPanel;
        public bool IsArrangementMode => isArrangement;
        public TextBlock StatusLine => status;
        public Slider ZoomSlider => zoom;
        public Button ZoomOutButton => zoomOut;
        public Button ZoomInButton => zoomIn;
        public ComboBox StepsBox => steps;
        public ListBox ClipList => clipList;
        /// <summary>The list's own background (its items' states draw on it).</summary>
        internal static Color ClipListBackground => StudioTheme.Sequence.ClipList;
        public Button AddTrackButton => addTrack;

        /// <summary>The menu a right click (or the add-track button) opened last (tests click through it).</summary>
        public ContextMenu OpenMenu { get; private set; }

        /// <summary>A clip was chosen for editing here (as <see cref="SequenceTab.ClipChosen"/>).</summary>
        public event Action<IClip> ClipChosen;

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            attached = true;
            StudioTheme.Changed += OnThemeChanged;
            SequenceOrientation.Changed += OnOrientationSetting;
            if (core.Arrangement?.Takes is { } takes) takes.Changed += OnRecordingChanged;
            if (core.SessionCore is { } session)
            {
                session.TrackStateChanged += OnSessionTrackState;
                session.PropertyChanged += OnSessionProperty;
            }
            StudioSelection.For(core).Changed += FollowSelection;
            FollowSelection(null);                  // shown again: on the selection the other views made meanwhile
            ApplyLook();
            state.Changed += OnStateChanged;
            OnStateChanged();
            RefreshClipList();
            SyncRecordButtons();
            UpdateEmpty();
            emptyTimer.Start();
            // Shown (its tab selected): the active timeline takes the keys, unless something in the view has them.
            Dispatcher.UIThread.Post(() => { if (attached && !IsKeyboardFocusWithin) { if (isArrangement) Arrangement.Focus(); else Canvas.Focus(); } });
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            attached = false;
            StudioTheme.Changed -= OnThemeChanged;
            SequenceOrientation.Changed -= OnOrientationSetting;
            if (core.Arrangement?.Takes is { } takes) takes.Changed -= OnRecordingChanged;
            if (core.SessionCore is { } session)
            {
                session.TrackStateChanged -= OnSessionTrackState;
                session.PropertyChanged -= OnSessionProperty;
            }
            StudioSelection.For(core).Changed -= FollowSelection;
            state.Changed -= OnStateChanged;
            emptyTimer.Stop();
            base.OnDetachedFromVisualTree(e);
        }

        /// <summary>The empty state (P3i): no tracks yet, or tracks with nothing arranged.</summary>
        public Shell.EmptyState EmptyState => emptyState;

        internal void RefreshEmpty() => UpdateEmpty();

        void UpdateEmpty()
        {
            var sequences = core.Song.Sequences;
            if (sequences.Count == 0)
            {
                bool bare = Shell.EmptyState.SongIsEmpty(core);
                emptyState.Update(true, bare ? "tracks:bare" : "tracks:gear", "No tracks yet",
                    bare ? "A track plays one machine. Start with a sound, or search every machine."
                         : "A track plays a generator, and the song has none. Add one to get a track.",
                    Shell.EmptyState.AddMachineStep(), bare);
                return;
            }
            bool arranged = sequences.Any(s => s.Events.Count > 0);
            if (isArrangement)
            {
                emptyState.Update(!arranged, "arrange", "Nothing is arranged yet",
                    "Double-click a lane to draw a clip, or launch clips in the Session View.",
                    new (string, Action)[] { ("New clip here", () => { if (Arrangement.CursorLane != null) Arrangement.DrawAt(Arrangement.CursorLane, 0); Arrangement.Focus(); }) }, false);
                return;
            }
            emptyState.Update(!arranged, "arrange", "Nothing is arranged yet",
                "Put a clip on a track: pick a row and press the clip's key, or double-click it in the list on the right. Or launch clips in the Session View.",
                new (string, Action)[] { ("New clip here", () => { Canvas.Edits.CreateClips(Math.Max(0, Canvas.CursorRow), Math.Max(0, Canvas.CursorTime), 1, SequenceCanvas.NewClipLength, false); Canvas.Focus(); }) }, false);
        }

        void OnStateChanged()
        {
            syncing = true;
            try
            {
                steps.SelectedItem = state.TimeSignatures.GetBarLengthAt(0);
                zoom.Value = state.Zoom;
            }
            finally
            {
                syncing = false;
            }
        }

        /// <summary>The scroll bars and the slider follow the timeline.</summary>
        void Sync()
        {
            syncing = true;
            try
            {
                var geo = isArrangement ? Arrangement.Geometry : Canvas.Geometry;
                var extent = isArrangement ? Arrangement.Extent : Canvas.Extent;
                bool vert = Canvas.Vertical && !isArrangement;
                var active = isArrangement ? (Control)Arrangement : Canvas;
                double vw = Math.Max(1, active.Bounds.Width - (vert ? Canvas.Geometry.LeadX : SequenceGeometry.HeaderWidth)), vh = Math.Max(1, active.Bounds.Height - (vert ? Canvas.Geometry.LeadY : SequenceGeometry.RulerHeight));
                horizontal.Maximum = Math.Max(0, extent.Width - vw);
                horizontal.ViewportSize = vw;
                horizontal.Value = geo.ScrollX;
                vertical.Maximum = Math.Max(0, extent.Height - vh);
                vertical.ViewportSize = vh;
                vertical.Value = geo.ScrollY;
                zoom.Value = geo.TickWidth;
            }
            finally
            {
                syncing = false;
            }
        }

        // ------------------------------------------------------------------ the clip list

        /// <summary>Every state of the list's items readable in the theme (4.5:1 and more): text on the list, on the pointer's tint, on the selection.</summary>
        internal static void ListStates(ListBox list, SequenceLook look, List<Style> added = null)
        {
            void State(Func<Selector, Selector> state, IBrush background, IBrush foreground)
            {
                var style = new Style(x => state(x.OfType<ListBoxItem>()).Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"))
                {
                    Setters =
                    {
                        new Setter(ContentPresenter.BackgroundProperty, background),
                        new Setter(ContentPresenter.ForegroundProperty, foreground),
                    },
                };
                list.Styles.Add(style);
                added?.Add(style);
            }
            var white = ReBuzz.Studio.Shell.Design.StudioTokens.White;
            State(x => x, Brushes.Transparent, look.ListText);
            State(x => x.Class(":pointerover"), look.ListHover, look.ListHoverText);
            State(x => x.Class(":pressed"), look.ListPressed, look.ListHoverText);
            State(x => x.Class(":selected"), look.ListSelected, white);
            State(x => x.Class(":selected").Class(":focus"), look.ListSelected, white);
            State(x => x.Class(":selected").Class(":pointerover"), look.ListSelectedHover, white);
            State(x => x.Class(":selected").Class(":pressed"), look.ListSelectedHover, white);
        }

        /// <summary>The n-th clip's key: 0–9, then a–z, then A–Z (TrackHeaderControl.UpdateClipList).</summary>
        static char KeyOf(int i) => i < 10 ? (char)('0' + i) : i < 36 ? (char)('a' + i - 10) : (char)('A' + i - 36);

        /// <summary>The cursor track's clips by name, each with the key that places it.</summary>
        public IReadOnlyList<(char Char, IClip Clip)> Clips => clips;

        void RefreshClipList()
        {
            var machine = isArrangement ? (Arrangement.Selected?.Sequence ?? Arrangement.CursorLane)?.Machine : Canvas.CursorSequence?.Machine;
            var now = machine?.Clips.OrderBy(p => p.Name, StringComparer.Ordinal).Select((p, i) => (KeyOf(i), p)).ToList() ?? new List<(char, IClip)>();
            if (!now.SequenceEqual(clips))
            {
                clips.Clear();
                clips.AddRange(now);
                clipList.ItemsSource = clips.Select(x => $"{x.Char}. {x.Clip.Name}").ToList();
            }
            int index = clips.FindIndex(x => x.Clip == (isArrangement ? Arrangement.Selected?.Clip : Canvas.CursorClip));
            if (clipList.SelectedIndex != index) clipList.SelectedIndex = index;
        }

        /// <summary>A double click in the list places that clip at the cursor (clipListBox).</summary>
        void PlaceListedClip()
        {
            int i = clipList.SelectedIndex;
            if (i < 0 || i >= clips.Count) return;
            Place(clips[i].Clip);
            Canvas.Focus();
        }

        /// <summary>Places a clip at the cursor and moves past it (typing its key).</summary>
        public void Place(IClip p)
        {
            if (isArrangement)
            {
                if (p != null) Arrangement.PlaceAtCursor(p);
                return;
            }
            if (p == null || Canvas.CursorSequence == null) return;
            Canvas.Edits.PlaceClip(Canvas.CursorRow, Canvas.CursorTime, p);
            Canvas.MoveCursor(Canvas.CursorTime + Math.Max(1, p.Length), Canvas.CursorRow);
        }

        // ------------------------------------------------------------------ edit commands

        // The shell's Edit menu (IStudioEditTarget, studio-mvp.md §3.10): sequence edits are on the
        // song's history, so Undo and Redo fall through to it; Cut, Copy, Paste and Delete are the
        // editor's, on the selection (or the block under the cursor) and at the cursor.

        public bool Undo() => false;

        public bool Redo() => false;

        /// <summary>The selection, else the block under the cursor (WPF needs a selection).</summary>
        SequenceRect? Target()
        {
            if (Canvas.Selection.NotEmpty) return Canvas.Selection.Rect(state.TimeSignatures);
            var (time, e) = Canvas.EventAt(Canvas.CursorTime, Canvas.CursorRow);
            if (e == null) return null;
            int end = state.TimeSignatures.Snap(time + SequenceGeometry.SpanOf(e) - 1, int.MaxValue);
            return new SequenceRect(time, Canvas.CursorRow, end + state.TimeSignatures.GetBarLengthAt(end) - time, 1);
        }

        public bool Cut()
        {
            if (isArrangement) return Arrangement.HandleKey(Key.X, KeyModifiers.Control);
            if (Target() is not { } r) return false;
            Canvas.Edits.Cut(r);
            Canvas.Selection.Kill();
            Canvas.Changed();
            return true;
        }

        public bool Copy()
        {
            if (isArrangement) return Arrangement.CopySelected();
            if (Target() is not { } r) return false;
            Canvas.Edits.Copy(r);
            return true;
        }

        public bool Paste()
        {
            if (isArrangement) return Arrangement.PasteAtCursor();
            var edits = Canvas.Edits;
            if (!edits.CanPaste || Canvas.CursorSequence == null) return false;
            edits.Paste(Canvas.CursorTime, Canvas.CursorRow);
            Canvas.Selection.Kill();
            Canvas.Changed();
            return true;
        }

        /// <summary>Clears the selection (or the block under the cursor).</summary>
        public bool Delete()
        {
            if (isArrangement) return Arrangement.DeleteSelected();
            if (Target() is not { } r) return false;
            Canvas.Edits.Clear(r);
            Canvas.Selection.Kill();
            Canvas.Changed();
            return true;
        }

        /// <summary>Duplicate (⌘D): the selection (or the block under the cursor) again right after itself; the selection follows it.</summary>
        public bool Duplicate()
        {
            if (isArrangement) return Arrangement.DuplicateSelected();
            if (Target() is not { } r) return false;
            Canvas.Edits.Duplicate(r);
            if (Canvas.Selection.NotEmpty) Canvas.Selection.Kill();
            Canvas.MoveCursor(r.End, r.Row);
            Canvas.Changed();
            return true;
        }

        /// <summary>Deselect All (⇧⌘A, Esc).</summary>
        public bool DeselectAll()
        {
            if (isArrangement)
            {
                if (Arrangement.Selected == null) return false;
                Arrangement.ClearSelection();
                return true;
            }
            if (!Canvas.Selection.NotEmpty) return false;
            Canvas.Selection.Kill();
            Canvas.Changed();
            return true;
        }

        /// <summary>Rename (⌘R): the track's machine.</summary>
        public bool Rename()
        {
            if ((isArrangement ? Arrangement.CursorLane : Canvas.CursorSequence)?.Machine == null) return false;
            RenameMachine();
            return true;
        }

        /// <summary>
        /// A clip for editing (SelectClipCommand): the engine's clip editor gets it, and
        /// <see cref="SequenceTab.ClipChosen"/> tells the clip editor's tab.
        /// </summary>
        public void ChooseClip(IClip p, bool activate)
        {
            if (p == null) return;
            // NA3: an audio clip has no notes to edit: opening it shows its Audio page.
            if (activate && core.SessionLayout?.IsAudioClip(p) == true && Audio.AudioClipPage.Opener?.Invoke(p) == true) return;
            try
            {
                core.SetClipEditorClip(p);
            }
            catch (Exception e)
            {
                core.DCWriteLine("Arrangement: " + e.Message);
            }
            if (!activate) return;
            ClipChosen?.Invoke(p);
            SequenceTab.RaiseClipChosen(p);
        }

        /// <summary>Opens the piano roll under the arrangement on a clip's clip (a double click on the clip, P): its notes as the machine plays them.</summary>
        public void OpenPianoRoll(IClip p)
        {
            if (p == null) return;
            if (core.SessionLayout?.IsAudioClip(p) == true && Audio.AudioClipPage.Opener?.Invoke(p) == true) return;   // NA3: an audio clip has no notes, its Audio page opens
            try
            {
                core.SetClipEditorClip(p);
            }
            catch (Exception e)
            {
                core.DCWriteLine("Arrangement: " + e.Message);
            }
            rollPanel.Open(p);
        }

        public void SetLoopStart() => Canvas.Edits.SetLoopStart(isArrangement ? state.TimeSignatures.Snap(Arrangement.CursorTime, int.MaxValue) : Canvas.CursorTime);

        public void SetEnd()
        {
            if (!isArrangement) { Canvas.Edits.SetEnd(Canvas.CursorBottomTime); return; }
            int start = state.TimeSignatures.Snap(Arrangement.CursorTime, int.MaxValue);
            Canvas.Edits.SetEnd(start + state.TimeSignatures.GetBarLengthAt(start));
        }

        public void InsertAll() => Canvas.Edits.InsertOrDeleteAll(Canvas.CursorTime, Canvas.CursorSpan, true);

        public void DeleteAll() => Canvas.Edits.InsertOrDeleteAll(Canvas.CursorTime, Canvas.CursorSpan, false);

        public void DeleteTrack()
        {
            Canvas.Edits.DeleteTrack(Canvas.CursorRow);
            Canvas.MoveCursor(Canvas.CursorTime, 0);
        }

        public void MoveTrack(int delta)
        {
            if (Canvas.Edits.MoveTrack(Canvas.CursorRow, delta)) Canvas.MoveCursorDelta(0, delta, int.MaxValue, false);
        }

        public void SetColour(int index)
        {
            var p = Canvas.CursorClip;
            if (p == null) return;
            if (index < 0) state.Remove(p);
            else state.Set(p, index);
        }

        /// <summary>
        /// Set Time Signature... (Ctrl+T): the bar length from the cursor on, asked for (StepEditWindow)
        /// as a time signature ("3/4", "7/8") or in ticks ("12"), checked as it is typed: "4/4" was
        /// silently ignored (gallery mac-336).
        /// </summary>
        public async Task AskTimeSignature()
        {
            int time = isArrangement ? state.TimeSignatures.Snap(Arrangement.CursorTime, int.MaxValue) : Canvas.CursorTime;
            int span = state.TimeSignatures.GetBarLengthAt(time);
            int tpb = Math.Max(1, core.TPB);
            string answer = await Dialogs.AskText("Set Time Signature", TimeSignatureText(span, tpb),
                $"The bar's length from the cursor on: beats/note (4/4, 3/4, 7/8) or in ticks ({tpb} ticks a beat).",
                text => ParseBarLength(text, tpb, out _));
            if (answer != null && ParseBarLength(answer, tpb, out int step) == null) Canvas.Edits.SetTimeSignature(time, step);
            if (isArrangement) Arrangement.Focus(); else Canvas.Focus();
        }

        /// <summary>A bar length as a time signature where it is one (16 ticks at 4 a beat: "4/4"), else in ticks.</summary>
        internal static string TimeSignatureText(int ticks, int tpb) =>
            ticks % tpb == 0 ? $"{ticks / tpb}/4" : ticks * 2 % tpb == 0 ? $"{ticks * 2 / tpb}/8" : ticks.ToString();

        /// <summary>
        /// A bar length typed as beats/note ("3/4": three quarter notes; "7/8") or in ticks ("12"), at
        /// <paramref name="tpb"/> ticks per beat (a quarter note). Null when it is one (in
        /// <paramref name="ticks"/>), else what's wrong with it, to show under the box.
        /// </summary>
        internal static string ParseBarLength(string text, int tpb, out int ticks)
        {
            ticks = 0;
            text = text?.Trim() ?? "";
            var number = System.Globalization.NumberStyles.None;
            var invariant = System.Globalization.CultureInfo.InvariantCulture;
            if (text.Length == 0) return "Type a time signature (4/4) or the bar's length in ticks.";
            int slash = text.IndexOf('/');
            if (slash < 0)
            {
                if (!int.TryParse(text, number, invariant, out ticks)) return $"\"{text}\" isn't a time signature (4/4) or a number of ticks.";
            }
            else
            {
                if (!int.TryParse(text[..slash].Trim(), number, invariant, out int beats) || !int.TryParse(text[(slash + 1)..].Trim(), number, invariant, out int note))
                    return $"\"{text}\" isn't a time signature: beats/note, as 4/4 or 7/8.";
                if (beats < 1) return "A bar has 1 beat or more (the number before the /).";
                if (note is not (1 or 2 or 4 or 8 or 16 or 32)) return "The note (after the /) is 1, 2, 4, 8, 16 or 32.";
                long length = (long)beats * tpb * 4;
                if (length % note != 0) return $"{beats}/{note} isn't a whole number of ticks at {tpb} ticks a beat: give the length in ticks, or raise ticks per beat.";
                ticks = (int)Math.Min(int.MaxValue, length / note);
            }
            if (ticks < 1 || ticks > 1024) return "A bar is 1 to 1024 ticks long.";
            return null;
        }

        void RenameMachine()
        {
            var m = (isArrangement ? Arrangement.CursorLane : Canvas.CursorSequence)?.Machine;
            m?.ShowDialog(MachineDialog.Rename, 0, 0);
        }

        // ------------------------------------------------------------------ keys

        static bool IsMac => OperatingSystem.IsMacOS();

        /// <summary>Command on macOS does what Control does elsewhere.</summary>
        static KeyModifiers Normalize(KeyModifiers mods)
        {
            if (IsMac && mods.HasFlag(KeyModifiers.Meta)) mods = (mods & ~KeyModifiers.Meta) | KeyModifiers.Control;
            return mods;
        }

        // Fork (daw-modes.md AR2): the keys typed in the piano roll under the timeline are the roll's (Delete, S, J, the piano keys of step
        // input…), not the clips'.
        bool TypingInBox(object source) => source is Visual v && (Find<TextBox>(v) != null || Find<ComboBox>(v) is ComboBox { IsDropDownOpen: true } || Find<ArrangementRollPanel>(v) != null);

        static T Find<T>(Visual v) where T : class
        {
            for (var x = v; x != null; x = x.GetVisualParent()) if (x is T t) return t;
            return null;
        }

        void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Handled || TypingInBox(e.Source)) return;
            if (HandleKey(e.Key, Normalize(e.KeyModifiers))) e.Handled = true;
        }

        /// <summary>The editor's keys (SequenceEditor.xaml.cs PreviewKeyDown and InputBindings); Control is Command on a Mac.</summary>
        public bool HandleKey(Key key, KeyModifiers mods)
        {
            if (isArrangement) return HandleArrangementKey(key, mods);
            var c = Canvas;
            bool none = mods == KeyModifiers.None, shift = mods == KeyModifiers.Shift, ctrl = mods == KeyModifiers.Control;
            if (c.CursorSequence == null) return ctrl && key == Key.Return && OpenContextMenu(c);

            if (none || shift)
            {
                // Fork (AR6): in the vertical, Down and Up go through time and Right and Left across the tracks.
                bool v = c.Vertical;
                void Step(int time, int track, int maxTime = int.MaxValue) => c.MoveCursorDelta(time, track, maxTime, shift);
                switch (key)
                {
                    case Key.Right: if (v) Step(0, 1); else Step(1, 0); return true;
                    case Key.Left: if (v) Step(0, -1); else Step(-1, 0); return true;
                    case Key.Down: if (v) Step(1, 0); else Step(0, 1); return true;
                    case Key.Up: if (v) Step(-1, 0); else Step(0, -1); return true;
                    case Key.PageDown: if (v) Step(16, 0); else Step(0, 16); return true;
                    case Key.PageUp: if (v) Step(-16, 0); else Step(0, -16); return true;
                    case Key.Home:
                        // The first track, then (from there) the start of time; the vertical's first stop is the top.
                        if (v ? c.CursorTime > 0 : c.CursorRow > 0) { if (v) Step(-int.MaxValue, 0); else Step(0, -int.MaxValue); }
                        else if (v) Step(0, -int.MaxValue);
                        else Step(-int.MaxValue, 0);
                        return true;
                    case Key.End:
                        int last = state.TimeSignatures.Snap(int.MaxValue, Song.SongEnd);
                        if (c.CursorTime != last) Step(int.MaxValue, 0, Song.SongEnd);
                        else Step(0, int.MaxValue, Song.SongEnd);
                        return true;
                }
            }

            if (none)
            {
                switch (key)
                {
                    case Key.Insert:
                        c.Edits.InsertOrDelete(c.CursorRow, c.CursorTime, c.CursorSpan, true);
                        return true;
                    case Key.Delete:
                        // A selection is cleared; otherwise the bar at the cursor goes and what follows moves up (Buzz).
                        if (c.Selection.NotEmpty) return Delete();
                        c.Edits.InsertOrDelete(c.CursorRow, c.CursorTime, c.CursorSpan, false);
                        return true;
                    case Key.Back:
                        if (c.Selection.NotEmpty) return Delete();
                        int before = c.CursorTime;
                        c.MoveCursorDelta(-1, 0, int.MaxValue, false);
                        if (c.CursorTime < before) c.Edits.Clear(c.CursorRow, c.CursorTime, c.CursorSpan);
                        return true;
                    case Key.Return:
                        ChooseClip(c.CursorClip, true);
                        return true;
                    case Key.Escape:
                        c.Selection.Kill();
                        c.Changed();
                        return true;
                    case Key.M when clips.All(x => x.Char != 'm') && c.CursorSequence.Machine != null:
                        Views.Machines.MachineEdits.Mute(core, new[] { c.CursorSequence.Machine }, !c.CursorSequence.Machine.IsMuted);
                        c.Changed();
                        return true;
                }
            }
            else if (mods == (KeyModifiers.Control | KeyModifiers.Shift) && key is Key.Delete or Key.Back)
            {
                DeleteAll();
                return true;
            }
            else if (shift && key == Key.OemComma)
            {
                c.Edits.SetEvent(c.CursorRow, c.CursorTime, new SequenceEvent(SequenceEventType.Off));
                c.MoveCursorDelta(1, 0, int.MaxValue, false);
                return true;
            }
            else if (ctrl)
            {
                switch (key)
                {
                    case Key.L:
                        if (c.CursorSequence.Machine != null)
                            Views.Machines.MachineEdits.Solo(core, new[] { c.CursorSequence.Machine }, !c.CursorSequence.Machine.IsSoloed);
                        c.Changed();
                        return true;
                    case Key.Return: return OpenContextMenu(c);
                    case Key.Up when !c.Vertical: MoveTrack(-1); return true;
                    case Key.Down when !c.Vertical: MoveTrack(1); return true;
                    case Key.Left when c.Vertical: MoveTrack(-1); return true;
                    case Key.Right when c.Vertical: MoveTrack(1); return true;
                    case Key.Delete: DeleteTrack(); return true;
                    case Key.B: SetLoopStart(); return true;
                    case Key.E: SetEnd(); return true;
                    case Key.T: _ = AskTimeSignature(); return true;
                    case Key.I: InsertAll(); return true;
                    // Fork (ux-overhaul.md §4): ⌘D duplicates in every view; Delete (All Tracks) is ⇧⌘⌫ (⇧⌘⌦).
                    case Key.D: Duplicate(); return true;
                    case Key.R: Rename(); return true;
                    // The shell's Edit menu routes Cut, Copy and Paste here (IStudioEditTarget) but shows their
                    // keys without binding them (MenuItem.InputGesture), so the view takes them itself for now.
                    case Key.X: Cut(); return true;
                    case Key.C: Copy(); return true;
                    case Key.V: Paste(); return true;
                }
            }
            return false;
        }

        ISong Song => core.Song;

        /// <summary>The arrangement's keys: the clip commands, then the song-wide ones the grid mode has too.</summary>
        bool HandleArrangementKey(Key key, KeyModifiers mods)
        {
            if (Arrangement.HandleKey(key, mods)) return true;
            var machine = Arrangement.CursorLane?.Machine;
            if (mods == KeyModifiers.None && key == Key.M && machine != null)
            {
                Views.Machines.MachineEdits.Mute(core, new[] { machine }, !machine.IsMuted);
                return true;
            }
            bool ctrl = mods == KeyModifiers.Control;
            if (!ctrl) return false;
            switch (key)
            {
                case Key.L:
                    if (machine != null) Views.Machines.MachineEdits.Solo(core, new[] { machine }, !machine.IsSoloed);
                    return machine != null;
                case Key.Return: return OpenArrangementMenu(Arrangement);
                case Key.B: SetLoopStart(); return true;
                case Key.E: SetEnd(); return true;
                case Key.T: _ = AskTimeSignature(); return true;
                case Key.R: return Rename();
            }
            return false;
        }

        /// <summary>
        /// The arrangement's context menu (UX42, A-037): the clip commands in Clip ▸, the loop in Loop ▸, the track's in Track ▸; at most 16 rows, so it is never
        /// taller than the window. Each command is also a key.
        /// </summary>
        bool OpenArrangementMenu(Control at)
        {
            var a = Arrangement;
            bool clip = a.Selected != null;
            bool inside = clip && a.CursorTime > a.Selected.Time && a.CursorTime < a.Selected.End;
            bool audio = a.IsAudioSelected;
            bool take = clip && core.Arrangement.RoleOf(a.Selected.Sequence) == LaneRole.Take;
            bool launched = core.Arrangement?.Links.AnyLaunched == true;
            bool lane = a.CursorLane?.Machine != null;
            var items = new List<object>
            {
                Item("Edit Clip", () => ChooseClip(a.Selected?.Clip, true), new KeyGesture(Key.Return), clip),
                Item("Piano Roll", () => OpenPianoRoll(a.Selected?.Clip), new KeyGesture(Key.P), clip),
                Item("Open Device Window", () => { if (a.CursorLane?.Machine is { } m) core.UiHost?.OpenGui(m, null); }, ReBuzz.Studio.Shell.Commands.StudioKeymap.Get("device.window").Gesture(), lane),
                Sub("Clip", clip,
                    Item("Split at Cursor", () => a.SplitAtCursor(), new KeyGesture(Key.S), inside),
                    Item("Join with Next", () => a.JoinWithNext(), new KeyGesture(Key.J), clip),
                    Item(clip && a.Selected.Spec.Loop ? "Turn Loop Off" : "Turn Loop On", () => a.ToggleLoop(), new KeyGesture(Key.L), clip),
                    Item(clip && a.UsesOf(a.Selected.Clip) > 1 ? $"Make Unique ({a.UsesOf(a.Selected.Clip)} Places Use It)" : "Make Unique", () => a.MakeUnique(), new KeyGesture(Key.U), clip),
                    Item("Duplicate", () => a.DuplicateSelected(), Gesture(Key.D), clip),
                    new Separator(),
                    Item("Split at Playhead", () => a.SplitAtPlayhead(), Gesture(Key.E), audio),
                    Item("Consolidate", () => a.ConsolidateSelected(), Gesture(Key.J), audio),
                    Item("Reverse", () => a.ReverseSelected(), new KeyGesture(Key.R), audio),
                    Item("Reset Gain", () => a.ResetGain(), null, audio)),
                // Fork (neo-audio.md, AW5): auto-warp the selected audio clip: follow the beat, to grid, or with options.
                ReBuzz.Studio.Shell.AutoWarpFlow.Menu(() => a.Selected?.Clip is { } ap ? new[] { ap } : System.Array.Empty<IClip>(), null, audio),
            };
            if (take) items.Add(Item("Comp to Main Lane", () => a.CompAtCursor(), new KeyGesture(Key.C)));
            items.Add(Item("Launch in Session", () => a.LaunchSelected(), null, clip));
            items.Add(Item("Send to Session Slot", () => a.SendSelectedToSession(), null, clip));
            if (launched) items.Add(Item("Back to Arrangement", () => core.Arrangement.Links.BackToArrangement()));
            items.Add(new Separator());
            items.Add(Item("Cut", () => Cut(), Gesture(Key.X), clip));
            items.Add(Item("Copy", () => Copy(), Gesture(Key.C), clip));
            items.Add(Item("Paste", () => Paste(), Gesture(Key.V), a.HasClipboard));
            items.Add(Item("Delete", () => a.DeleteSelected(), new KeyGesture(Key.Delete), clip));
            items.Add(new Separator());
            items.Add(Sub("Loop", true,
                Item("Set Loop Start", SetLoopStart, Gesture(Key.B)),
                Item("Set Loop End", SetEnd, Gesture(Key.E))));
            items.Add(TimeSignatureItem());
            items.Add(Sub("Track", true,
                AddTrackMenu(),
                Item("Open Device Window", () => { if (a.CursorLane?.Machine is { } m) core.UiHost?.OpenGui(m, null); }, ReBuzz.Studio.Shell.Commands.StudioKeymap.Get("device.window").Gesture(), lane),
                Item("Add Lane", () => { if (a.CursorLane?.Machine is { } m) Canvas.Edits.AddTrack(m); }, null, lane),
                Item("Rename Machine…", RenameMachine, Gesture(Key.R), lane)));
            var menu = new ContextMenu();
            foreach (var i in items) menu.Items.Add(i);
            OpenMenu?.Close();
            OpenMenu = menu;
            menu.Open(at);
            return true;
        }

        void OnTextInput(object sender, TextInputEventArgs e)
        {
            if (e.Handled || TypingInBox(e.Source) || string.IsNullOrEmpty(e.Text) || e.Text.Length != 1) return;
            if (HandleChar(e.Text[0])) e.Handled = true;
        }

        /// <summary>Typing (PreviewTextInput): a clip's key places it; , break; - mute; _ thru; . clears.</summary>
        public bool HandleChar(char ch)
        {
            var c = Canvas;
            if (c.CursorSequence == null) return false;
            var listed = clips.FirstOrDefault(x => x.Char == ch);
            if (listed.Clip != null)
            {
                Place(listed.Clip);
                return true;
            }
            SequenceEventType? type = ch switch
            {
                ',' => SequenceEventType.Break,
                '-' => SequenceEventType.Mute,
                '_' => SequenceEventType.Thru,
                _ => null,
            };
            if (type is { } t)
            {
                c.Edits.SetEvent(c.CursorRow, c.CursorTime, new SequenceEvent(t));
                c.MoveCursorDelta(1, 0, int.MaxValue, false);
                return true;
            }
            if (ch == '.')
            {
                c.Edits.Clear(c.CursorRow, c.CursorTime, c.CursorSpan);
                c.MoveCursorDelta(1, 0, int.MaxValue, false);
                return true;
            }
            return false;
        }

        // ------------------------------------------------------------------ menus

        /// <summary>Control (Command on a Mac) and a key, shown beside a menu item (InputGestureText).</summary>
        static KeyGesture Gesture(Key key) => new KeyGesture(key, IsMac ? KeyModifiers.Meta : KeyModifiers.Control);

        /// <summary>
        /// A menu item. Its shortcut is written beside it in the platform's notation, through the formatter the app menus use (KeyText.Of: "⇧⌘B" on a Mac,
        /// "Ctrl+Shift+B" elsewhere), not by the control, which writes "Shift+Cmd+B" on a Mac (UX55). The keys themselves are the view's own.
        /// </summary>
        static MenuItem Item(string header, Action run, KeyGesture gesture = null, bool enabled = true)
        {
            object content = header;
            if (gesture != null)
            {
                var row = new DockPanel { LastChildFill = true };
                var hint = new TextBlock { Text = ReBuzz.Studio.Shell.Commands.KeyText.Of(gesture), Foreground = StudioTokens.TextPlaceholderBrush, Margin = new Thickness(24, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(hint, Dock.Right);
                row.Children.Add(hint);
                row.Children.Add(new TextBlock { Text = header, VerticalAlignment = VerticalAlignment.Center });
                content = row;
            }
            var item = new MenuItem { Header = content, IsEnabled = enabled };
            item.Click += (s, e) => run();
            return item;
        }

        /// <summary>A submenu of <paramref name="items"/> (null entries are left out).</summary>
        static MenuItem Sub(string header, bool enabled, params object[] items)
        {
            var m = new MenuItem { Header = header, IsEnabled = enabled };
            foreach (var i in items) if (i != null) m.Items.Add(i);
            return m;
        }

        /// <summary>A line of text over the entries that follow it: not a command, so it is dimmed and never takes a click.</summary>
        static MenuItem Heading(string text) => new MenuItem { Header = text, IsEnabled = false, Tag = "heading" };

        /// <summary>The machines a track can be added for (UX42, A-038): not the Master, and not one that has a track already.</summary>
        IEnumerable<IMachine> MachinesForNewTrack() => core.Song.Machines
            .Where(m => !(m is MachineCore mc && mc.Hidden) && m.DLL?.Info?.Type != MachineType.Master && !core.Song.Sequences.Any(s => s.Machine == m))
            .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase);

        /// <summary>The entries of every "Add Track" menu: the heading, then a machine each.</summary>
        IEnumerable<object> AddTrackItems()
        {
            yield return Heading("Add a Track for");
            bool any = false;
            foreach (var m in MachinesForNewTrack().ToList())
            {
                var machine = m;
                any = true;
                yield return Item(machine.Name, () => Canvas.Edits.AddTrack(machine));
            }
            if (!any) yield return new MenuItem { Header = "Every Machine Already Has a Track", IsEnabled = false };
        }

        MenuItem AddTrackMenu()
        {
            var add = new MenuItem { Header = "Add Track" };
            foreach (var i in AddTrackItems()) add.Items.Add(i);
            return add;
        }

        /// <summary>"Set Time Signature…" (its Tag keeps the name the gallery's dialog shot looks the item up by).</summary>
        MenuItem TimeSignatureItem()
        {
            var item = Item("Set Time Signature…", () => _ = AskTimeSignature(), Gesture(Key.T));
            item.Tag = "Set Time Signature..."; // wording-ok: the item's name for the tests
            return item;
        }

        /// <summary>
        /// The context menu (SequenceEditor.xaml's Grid.ContextMenu, less VU meter target, MIDI export and settings). UX42 (A-037): the track's commands, the time's and
        /// the loop's are submenus, the clip's own are in Clip ▸, so it is 13 rows.
        /// </summary>
        bool OpenContextMenu(Control at)
        {
            var c = Canvas;
            bool hasTrack = c.CursorSequence != null;
            bool audio = c.CursorClip != null && core.SessionLayout?.IsAudioClip(c.CursorClip) == true;

            var colour = new MenuItem { Header = "Color", IsEnabled = c.CursorClip != null };
            var palette = SequenceSongState.Palette;
            int current = c.CursorClip != null ? ReBuzz.Core.Session.ClipColors.Get(c.CursorClip) : -1;
            for (int i = 0; i < palette.Count; i++)
            {
                int index = i;
                // Fork (ux-overhaul.md §3.1): the state colours (play, record, arrangement override) aren't offered; one in use stays.
                if (ReBuzz.Studio.Shell.Design.StudioTokens.IsReservedForState(Color.FromUInt32(palette[i].Argb)) && current % palette.Count != i) continue;
                var item = Item(palette[i].Name, () => SetColour(index));
                item.Icon = new Border { Width = 16, Height = 16, Background = new SolidColorBrush(Color.FromUInt32(palette[i].Argb)) };
                colour.Items.Add(item);
            }
            colour.Items.Add(new Separator());
            colour.Items.Add(Item("Default", () => SetColour(-1)));

            var quick = new MenuItem { Header = "Quick Create Clips", IsEnabled = hasTrack };
            for (int n = 1; n <= 8; n++)
            {
                int count = n;
                quick.Items.Add(Item(n.ToString(), () => c.Edits.CreateClips(c.CursorRow, c.CursorTime, count, SequenceCanvas.NewClipLength, StudioKeyboardHeld(KeyModifiers.Control))));
            }

            bool hasTarget = Target() != null;
            var menu = new ContextMenu
            {
                Items =
                {
                    AddTrackMenu(),
                    Sub("Track", hasTrack,
                        Item("Delete Track", DeleteTrack, Gesture(Key.Delete), hasTrack),
                        Item(c.Vertical ? "Move Track Left" : "Move Track Up", () => MoveTrack(-1), Gesture(c.Vertical ? Key.Left : Key.Up), hasTrack && c.CursorRow > 0),
                        Item(c.Vertical ? "Move Track Right" : "Move Track Down", () => MoveTrack(1), Gesture(c.Vertical ? Key.Right : Key.Down), hasTrack && c.CursorRow < c.Rows - 1),
                        new Separator(),
                        Item("Rename Machine…", RenameMachine, Gesture(Key.R), hasTrack)),
                    new Separator(),
                    TimeSignatureItem(),
                    Sub("Time", hasTrack,
                        Item("Insert Time on All Tracks", InsertAll, Gesture(Key.I), hasTrack),
                        Item("Delete Time on All Tracks", DeleteAll, new KeyGesture(IsMac ? Key.Back : Key.Delete, (IsMac ? KeyModifiers.Meta : KeyModifiers.Control) | KeyModifiers.Shift), hasTrack)),
                    Sub("Loop", true,
                        Item("Set Loop Start", SetLoopStart, Gesture(Key.B)),
                        Item("Set Loop End", SetEnd, Gesture(Key.E))),
                    new Separator(),
                    Sub("Clip", true,
                        colour,
                        quick,
                        new Separator(),
                        // Fork (docs/specs/stem-separation.md): an audio clip into stems on new tracks.
                        Item("Separate Stems…", () => _ = ReBuzz.Studio.Shell.StemFlow.SeparateClip(c.CursorClip), null, audio),
                        // Fork (docs/specs/pitch.md section 9): an audio clip into MIDI on a new track.
                        ReBuzz.Studio.Shell.ConvertFlow.Menu(() => c.CursorClip, audio),
                        // Fork (docs/specs/audio-to-midi.md, SL1): an audio clip cut into slices played from a Neo Sampler on a new MIDI track.
                        ReBuzz.Studio.Shell.SliceFlow.Menu(() => c.CursorClip, audio)),
                    new Separator(),
                    Item("Cut", () => Cut(), Gesture(Key.X), hasTarget),
                    Item("Copy", () => Copy(), Gesture(Key.C), hasTarget),
                    Item("Paste", () => Paste(), Gesture(Key.V), c.Edits.CanPaste && hasTrack),
                    Item("Duplicate", () => Duplicate(), Gesture(Key.D), hasTarget),
                },
            };
            OpenMenu?.Close();
            OpenMenu = menu;
            menu.Open(at);
            return true;
        }

        static bool StudioKeyboardHeld(KeyModifiers m) => ReBuzz.Studio.Platform.StudioKeyboard.Held.HasFlag(m) || (IsMac && m == KeyModifiers.Control && ReBuzz.Studio.Platform.StudioKeyboard.Held.HasFlag(KeyModifiers.Meta));

        /// <summary>The "+" button: a track for one of the song's machines.</summary>
        void OpenAddTrackMenu()
        {
            var menu = new ContextMenu();
            foreach (var i in AddTrackItems()) menu.Items.Add(i);
            OpenMenu?.Close();
            OpenMenu = menu;
            menu.Open(addTrack);
        }
    }
}
