// Fork (docs/specs/ux-overhaul.md P3b, clips.md §8 CU4): the piano roll of the detail panel. The Tracker and the piano roll are two views
// of one clip: this one shows the clip's notes through SongNotes, the one reader and writer of a clip's notes, and edits them on the
// song's history, one undo step a gesture. The clip is the Tracker's: the page that holds both (ClipPage) hands it over, and the
// studio's selection follows it. A machine that takes no notes gets a message.
//
// Fork (daw-modes.md AR2): the same control is the arrangement's piano roll panel (songOnly: the notes the song keeps for the
// machine, as the Session View's clip plays them). Both get a velocity lane or a controller lane (CC, pitch bend) under the
// roll, key and scale (highlight, snap, fold), step input and the ghosts of the other clips.

using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Platform.Storage;
using Buzz.MachineInterface;
using BuzzGUI.Common.Actions.SongActions;
using BuzzGUI.Interfaces;
using ReBuzz.Agent.Model;
using ReBuzz.Core;
using ReBuzz.Core.Notes;
using ReBuzz.Core.Session;
using ReBuzz.Studio.Shell.Design;
using ReBuzz.Studio.Views.Session;

namespace ReBuzz.Studio.Views.Detail
{
    using Control = Avalonia.Controls.Control;

    internal enum RollGridMode { Adaptive, Whole, Half, Quarter, Eighth, Sixteenth, ThirtySecond, SixtyFourth, Off }

    internal sealed class TrackerRoll : DockPanel, IStudioEditTarget
    {
        internal const double ClipBoxWidth = 240;

        readonly ReBuzzCore core;
        readonly ScrollViewer scroll;
        readonly TextBlock summary, message;
        readonly ClipTitleBar titleBar = new ClipTitleBar();
        readonly ToolPalette toolPalette = new ToolPalette();
        readonly NotesPanel notesPanel;
        readonly DockPanel contentArea = new DockPanel { LastChildFill = true };
        readonly Panel contentHost = new Panel();
        Control emptyOverlay;
        IMachine contextMachine;
        readonly ToggleButton clipBoxToggle, tripletBox;
        readonly ComboBox gridBox;
        readonly Panel body;
        readonly Border clipBoxBorder, clipBoxSwatch, sessionDivider, sessionHost;
        readonly DockPanel clipHeader;
        readonly TextBlock clipBoxTitle, clipBoxMeta, loopStartLabel, loopLengthLabel;
        readonly StackPanel clipFieldsBody;
        readonly CheckBox clipLoopCheck;
        readonly TextBox lengthBox, startBox, endBox, loopStartBox, loopLengthBox;
        readonly Button halveButton, doubleButton;
        bool loadingClipBox;
        string clipBoxSig;
        readonly DispatcherTimer timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(80) };
        PianoRoll roll;
        RollRuler ruler;
        VelocityLane lane;
        readonly PlayheadLine playhead = new PlayheadLine();
        readonly DispatcherTimer playTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(33) };
        readonly ToggleButton followBox;
        readonly Grid rollGrid = new Grid();
        readonly EnvelopeStack envelopes;          // EV1: the clip's envelope lanes under the roll
        readonly RollAxis axis;
        int shownPlay = int.MinValue;
        bool loopUndoable, loopRedoable;
        INoteSource source;
        readonly bool songOnly;
        readonly Button slideButton;               // FU2b: the per-note Slide flag of the selection
        readonly ComboBox keyBox, scaleBox, foldBox, ghostBox, lowerBox;
        readonly ToggleButton stepBox, snapBox;
        ControllerLane ctrl;
        MidiControllers controllers;
        int lowerController = -1;                 // -1: the velocity lane; else the controller the lane under the roll shows
        // TM1: a machine that plays a sample per note: the picker over the roll, the Sample lane (lowerController SampleLaneId), colour by sample.
        const int SampleLaneId = -2;
        readonly SamplePicker picker = new SamplePicker();
        readonly ToggleButton colourBox;
        SampleLane sampleLane;
        NoteSampleContext sampleContext;
        bool settingLower;
        (int, int, long) ghostSeen;
        (int Count, long Sum) ctrlSeen;
        IClip clip;
        (int Count, long Sum) seen;
        int rowTime = ClipNotes.TimeBase;

        /// <summary>Raised when rows above or below the note grid (such as envelope lanes) change height and may require the host panel to grow.</summary>
        public event Action HeightNeeded;

        public TrackerRoll(ReBuzzCore core, bool songOnly = false)
        {
            this.core = core;
            this.songOnly = songOnly;
            Background = StudioTokens.SurfaceViewBrush;
            AutomationProperties.SetName(this, songOnly ? "Arrangement piano roll" : "Piano roll");

            clipBoxToggle = StudioButtons.KeepFocus(new ToggleButton { Content = "Clip", IsChecked = true });
            AutomationProperties.SetName(clipBoxToggle, "Clip Box");
            ToolTip.SetTip(clipBoxToggle, "Show or hide the left Clip Box (Loop, Length, ÷2 / ×2, Start, End)");
            clipBoxToggle.IsCheckedChanged += (s, e) => { clipBoxBorder.IsVisible = clipBoxToggle.IsChecked == true; roll?.Focus(); };

            gridBox = new ComboBox { FontSize = StudioTokens.FontBody };
            AutomationProperties.SetName(gridBox, "Grid");
            ToolTip.SetTip(gridBox, "Snap grid division");
            foreach (var label in GridLabels) gridBox.Items.Add(label);
            RollToolbar.FitWidth(gridBox);
            gridBox.SelectedIndex = (int)RollGridMode.Sixteenth;
            gridBox.SelectionChanged += (s, e) => { ApplyGrid(); roll?.Focus(); };

            tripletBox = StudioButtons.KeepFocus(new ToggleButton { Content = "T", MinWidth = 26, HorizontalContentAlignment = HorizontalAlignment.Center });
            AutomationProperties.SetName(tripletBox, "Triplet grid");
            ToolTip.SetTip(tripletBox, "Triplet grid: divide each musical step into triplets (3 per division)");
            tripletBox.IsCheckedChanged += (s, e) => { ApplyGrid(); roll?.Focus(); };

            // UX19: the status text sits right-aligned in the upper Loop lane of the dual-zone ruler (no hits, never overlaps lower Bar labels).
            summary = new TextBlock
            {
                VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Right, IsHitTestVisible = false,
                Foreground = StudioTokens.TextSecondaryBrush, Margin = new Thickness(0, 1, 8, 0), Padding = new Thickness(6, 0), FontSize = StudioTokens.FontCaption,
                Background = StudioTokens.SurfaceViewBrush, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis,
            };
            AutomationProperties.SetName(summary, "Piano roll summary");
            string mod = Views.Session.SessionView.ModName;
            var tools = titleBar.Toolbar;
            slideButton = Tool("Slide", "Slide: the selected notes glide into their pitch from the note before (L). Neo Poly glides at its Slide time, whatever its Slide mode but Never; other machines play them as plain notes", () => roll?.ToggleSlide(), closeAfter: true);
            followBox = StudioButtons.KeepFocus(new ToggleButton { Content = "Follow", IsChecked = true });
            ToolTip.SetTip(followBox, "Scroll with the playhead while the clip plays");
            Avalonia.Automation.AutomationProperties.SetName(followBox, "Follow playhead");

            keyBox = Combo("Key", "Key: Off", "Key: C", "Key: C#", "Key: D", "Key: D#", "Key: E", "Key: F", "Key: F#", "Key: G", "Key: G#", "Key: A", "Key: A#", "Key: B");
            ToolTip.SetTip(keyBox, "Key for scale highlighting and snapping");
            scaleBox = Combo("Scale", Scale.All.Select(sc => sc.Name).ToArray());
            ToolTip.SetTip(scaleBox, "Scale for highlighting, snapping, and folding");
            scaleBox.SelectedIndex = 0;
            foldBox = Combo("Fold", "Fold: Off", "Fold: Used", "Fold: Scale");
            // Fork (daw-modes.md §8.9, NM1): Fold: Playable (the keys that make a sound on this machine); disabled while the machine reports none.
            playableItem = new ComboBoxItem { Content = "Fold: Playable", IsEnabled = false };
            foldBox.Items.Add(playableItem);
            RollToolbar.FitWidth(foldBox);
            UpdatePlayable();
            snapBox = StudioButtons.KeepFocus(new ToggleButton { Content = "Snap" });
            ToolTip.SetTip(snapBox, "Snap to scale: new notes and moved ones land on the scale's pitches (needs a key)");
            AutomationProperties.SetName(snapBox, "Snap to scale");
            stepBox = StudioButtons.KeepFocus(new ToggleButton { Content = "Step" });
            ToolTip.SetTip(stepBox, "Step input: the piano keys (Z S X D C…) write notes at the cursor and step on by the grid; hold keys for a chord, Right (or Space) rests, Left (or Backspace) steps back, * and / change the octave");
            AutomationProperties.SetName(stepBox, "Step input");
            ghostBox = Combo("Ghosts", "Ghosts: Off", "Ghosts: This Track", "Ghosts: All Tracks");
            ToolTip.SetTip(ghostBox, "Show ghost notes from other clips");
            ghostBox.SelectedIndex = 1;
            lowerBox = Combo("Lane under the roll", "Velocity");
            ToolTip.SetTip(lowerBox, "Choose the lane shown under the piano roll");
            keyBox.SelectionChanged += (s, e) => ApplyScale();
            scaleBox.SelectionChanged += (s, e) => ApplyScale();
            foldBox.SelectionChanged += (s, e) => ApplyScale();
            snapBox.IsCheckedChanged += (s, e) => { if (roll != null) roll.SnapToScale = snapBox.IsChecked == true; };
            stepBox.IsCheckedChanged += (s, e) => { if (roll != null) roll.StepInput = stepBox.IsChecked == true; roll?.Focus(); };
            ghostBox.SelectionChanged += (s, e) => { RefreshGhosts(force: true); roll?.Focus(); };
            lowerBox.SelectionChanged += (s, e) => { if (!settingLower) ChooseLower(); roll?.Focus(); };

            // #371: Title bar main row: Clip picker + quiet track/length (already in ClipTitleBar), then Grid, Triplet, Snap, Key, Scale.
            tools.Add(gridBox);
            tools.Add(tripletBox);
            tools.Add(snapBox);
            tools.Add(keyBox);
            tools.Add(scaleBox);

            // #371: Overflow ("⋯" / More Clip Tools): Fold, Ghosts, lane chooser, Follow, Step, Color by sample, Zoom out/in, Clip Box toggle, and note actions.
            tools.AddMore(foldBox);
            tools.AddMore(ghostBox);
            tools.AddMore(lowerBox);
            tools.AddMore(followBox);
            tools.AddMore(stepBox);
            colourBox = StudioButtons.KeepFocus(new ToggleButton { Content = "Color: by sample", IsChecked = true, IsVisible = false });
            ToolTip.SetTip(colourBox, "Color every note by its sample, so a re-sequenced break reads at a glance");
            AutomationProperties.SetName(colourBox, "Color by sample");
            colourBox.IsCheckedChanged += (s, e) => { if (sampleContext != null) sampleContext.ColourBySample = colourBox.IsChecked == true; roll?.InvalidateVisual(); roll?.Focus(); };
            tools.AddMore(colourBox);
            tools.AddMore(Tool("−", $"Zoom out ({mod}+wheel)", () => Zoom(0.8)));
            tools.AddMore(Tool("+", $"Zoom in ({mod}+wheel)", () => Zoom(1.25)));
            tools.AddMore(clipBoxToggle);
            tools.AddMore(Tool("Quantize", "Quantize the selected notes (or all) to the grid (Q)", () => roll?.Quantize()));
            tools.AddMore(slideButton);
            tools.AddMore(Tool("Vel −", $"Softer ({mod}+Down)", () => roll?.ChangeVelocity(-8)));
            tools.AddMore(Tool("Vel +", $"Louder ({mod}+Up)", () => roll?.ChangeVelocity(8)));
            tools.AddMore(Tool("Select All", $"Select every note ({mod}+A)", () => roll?.SelectAll()));
            tools.AddMore(Tool("Delete", "Delete the selected notes (Delete)", () => roll?.DeleteSelected(), closeAfter: true));
            SetDock(titleBar, Dock.Top);
            Children.Add(titleBar);

            // #371: Left sidebar switches between Clip Box (no selection) and NotesPanel (notes selected) at fixed ClipBoxWidth.
            notesPanel = new NotesPanel(core);
            clipBoxSwatch = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
            clipBoxTitle = new TextBlock { Text = "No clip", FontWeight = FontWeight.SemiBold, FontSize = StudioTokens.FontBody, Foreground = StudioTokens.TextPrimaryBrush, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            clipBoxMeta = new TextBlock { Text = "", FontSize = StudioTokens.FontCaption, Foreground = StudioTokens.TextSecondaryBrush, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            clipHeader = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 6) };
            DockPanel.SetDock(clipBoxSwatch, Dock.Left);
            DockPanel.SetDock(clipBoxMeta, Dock.Right);
            clipHeader.Children.Add(clipBoxSwatch);
            clipHeader.Children.Add(clipBoxMeta);
            clipHeader.Children.Add(clipBoxTitle);

            clipLoopCheck = new CheckBox { Content = "Loop", FontSize = StudioTokens.FontBody, Foreground = StudioTokens.TextPrimaryBrush, Margin = new Thickness(0, 0, 0, 4) };
            AutomationProperties.SetName(clipLoopCheck, "Clip loop");
            ToolTip.SetTip(clipLoopCheck, "Repeat the clip's loop region continuously");
            clipLoopCheck.IsCheckedChanged += (s, e) =>
            {
                if (loadingClipBox || clip == null) return;
                ClipBoxEdits.SetRegion(core, clip, loop: clipLoopCheck.IsChecked == true);
                loopUndoable = true;
                loopRedoable = false;
                RefreshBars();
            };

            lengthBox = ClipField("Clip length", "Clip length in bars.beats.ticks (e.g. 2.0.0 = 2 bars, 4b = 4 beats, 16t = 16 ticks)", 56, CommitClipBoxLength);
            halveButton = StudioButtons.KeepFocus(new Button { Content = "÷2", VerticalAlignment = VerticalAlignment.Center });
            AutomationProperties.SetName(halveButton, "Halve clip length");
            ToolTip.SetTip(halveButton, "Halve clip length (÷2)");
            halveButton.Click += (s, e) => { HalveClipLength(); roll?.Focus(); };

            doubleButton = StudioButtons.KeepFocus(new Button { Content = "×2", VerticalAlignment = VerticalAlignment.Center });
            AutomationProperties.SetName(doubleButton, "Double clip length");
            ToolTip.SetTip(doubleButton, "Double clip length and duplicate notes and envelopes (×2)");
            doubleButton.Click += (s, e) => { DoubleClipLength(); roll?.Focus(); };

            var lengthGroup = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, VerticalAlignment = VerticalAlignment.Center, Children = { lengthBox, halveButton, doubleButton } };
            startBox = ClipField("Clip start", "Start marker in bar.beat.tick (1.1.1 is the clip start)", 76, CommitClipBoxMarkers);
            endBox = ClipField("Clip end", "End / Loop End marker in bar.beat.tick", 76, CommitClipBoxMarkers);
            loopStartBox = ClipField("Loop start", "Loop start position in bar.beat.tick", 76, CommitClipBoxMarkers);
            loopLengthBox = ClipField("Loop length", "Loop length in bars.beats.ticks (e.g. 1.0.0 = 1 bar)", 76, CommitClipBoxLoopLength);
            loopStartLabel = ClipFieldLabel("Loop Start");
            loopLengthLabel = ClipFieldLabel("Loop Len");

            clipFieldsBody = new StackPanel
            {
                Spacing = 3,
                Children =
                {
                    new TextBlock { Text = "CLIP", FontSize = StudioTokens.FontCaption, FontWeight = FontWeight.SemiBold, Foreground = StudioTokens.TextSecondaryBrush, Margin = new Thickness(0, 2, 0, 2) },
                    clipLoopCheck,
                    ClipRow(ClipFieldLabel("Length"), lengthGroup),
                    ClipRow(ClipFieldLabel("Start"), startBox),
                    ClipRow(ClipFieldLabel("End"), endBox),
                    ClipRow(loopStartLabel, loopStartBox),
                    ClipRow(loopLengthLabel, loopLengthBox),
                },
            };

            sessionDivider = new Border { Height = 1, Background = StudioTokens.SurfaceBorderBrush, Margin = new Thickness(0, 8, 0, 4), IsVisible = false };
            sessionHost = new Border { IsVisible = false };

            var clipBoxScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false,
                Content = new StackPanel
                {
                    Margin = new Thickness(10, 8, 10, 8),
                    Children = { clipHeader, clipFieldsBody, notesPanel, sessionDivider, sessionHost },
                },
            };
            clipBoxBorder = new Border
            {
                Width = ClipBoxWidth,
                Background = StudioTokens.SurfacePanelBrush,
                BorderBrush = StudioTokens.SurfaceBorderBrush,
                BorderThickness = new Thickness(0, 0, 1, 0),
                Child = clipBoxScroll,
                IsVisible = true,
            };
            AutomationProperties.SetName(clipBoxBorder, "Clip Box");
            SetDock(clipBoxBorder, Dock.Left);
            contentArea.Children.Add(clipBoxBorder);

            // #371: Tool palette sits at the right edge of the roll (40 pt wide).
            toolPalette.ToolChanged += t =>
            {
                if (roll != null) roll.Tool = t;
                roll?.Focus();
            };
            SetDock(toolPalette, Dock.Right);
            contentArea.Children.Add(toolPalette);

            scroll = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Background = StudioTokens.SurfaceViewBrush,
                AllowAutoHide = false,
            };
            scroll.ScrollChanged += (s, e) => UpdateViewport();
            scroll.PropertyChanged += (s, e) => { if (e.Property == BoundsProperty) UpdateViewport(); };
            scroll.AddHandler(PointerWheelChangedEvent, (s, e) =>
            {
                if (!Views.Session.SessionView.Normalize(e.KeyModifiers).HasFlag(KeyModifiers.Control)) return;
                Zoom(e.Delta.Y > 0 ? 1.25 : 0.8);
                e.Handled = true;
            }, RoutingStrategies.Tunnel);
            message = new TextBlock
            {
                Foreground = StudioTokens.TextSecondaryBrush, FontSize = StudioTokens.FontBody, TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16), IsVisible = false,
            };
            // The grid under the ruler, the velocity lane under it; the playhead's line over the viewer.
            body = new Panel { Children = { scroll, playhead, message, picker } };
            picker.Closed += () => roll?.Focus();
            picker.LoadSample = () => _ = LoadSampleAsync();
            picker.OpenSampler = OpenSampler;
            // A press anywhere but in the picker closes it (it is a menu).
            body.AddHandler(PointerPressedEvent, (s, e) =>
            {
                if (picker.IsVisible && !IsInside(e.Source as Visual, picker)) picker.Close();
            }, RoutingStrategies.Tunnel);
            rollGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            rollGrid.RowDefinitions.Add(new RowDefinition(GridLength.Star));
            rollGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            Grid.SetRow(body, 1);
            rollGrid.RowDefinitions[1].MinHeight = MinGridHeight;
            rollGrid.Children.Add(body);
            {
                axis = new RollAxis(this);
                envelopes = new EnvelopeStack(core, axis);
                envelopes.LaneEdited += OnEnvelopeEdited;
                envelopes.LanesChanged += () => HeightNeeded?.Invoke();
                rollGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                Grid.SetRow(envelopes, 3);
                rollGrid.Children.Add(envelopes);
                SizeChanged += (s, e) => envelopes.MaxLanesHeight = e.NewSize.Height * 0.45;
            }
            contentArea.Children.Add(rollGrid);
            contentHost.Children.Add(contentArea);
            Children.Add(contentHost);

            timer.Tick += (s, e) => Poll();
            playTimer.Tick += (s, e) => UpdatePlayhead();
            Action names = () => Dispatcher.UIThread.Post(() => { roll?.InvalidateVisual(); UpdateSummary(); });
            AttachedToVisualTree += (s, e) => { attached = true; WatchClip(clip); SyncTimers(); BuzzGUI.Common.NoteNames.Changed += names; };
            DetachedFromVisualTree += (s, e) => { attached = false; UnwatchClip(); SyncTimers(); BuzzGUI.Common.NoteNames.Changed -= names; };
            PropertyChanged += (s, e) => { if (e.Property == IsVisibleProperty) SyncTimers(); };
        }

        static TextBlock ClipFieldLabel(string text) => new TextBlock
        {
            Text = text,
            FontSize = StudioTokens.FontCaption,
            Foreground = StudioTokens.TextSecondaryBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Width = 66,
        };

        static DockPanel ClipRow(TextBlock label, Control control)
        {
            var row = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 1, 0, 1) };
            DockPanel.SetDock(label, Dock.Left);
            row.Children.Add(label);
            DockPanel.SetDock(control, Dock.Left);
            row.Children.Add(control);
            return row;
        }

        TextBox ClipField(string name, string tip, double width, Action commit)
        {
            var box = new TextBox
            {
                Width = width,
                MinHeight = 24,
                FontSize = StudioTokens.FontBody,
                Padding = new Thickness(4, 2, 4, 2),
                VerticalAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetName(box, name);
            ToolTip.SetTip(box, tip);
            box.AddHandler(KeyDownEvent, (s, e) =>
            {
                if (e.Key == Key.Enter) { commit(); roll?.Focus(); e.Handled = true; }
                else if (e.Key == Key.Escape) { RefreshClipBox(force: true); roll?.Focus(); e.Handled = true; }
            }, RoutingStrategies.Tunnel);
            box.LostFocus += (s, e) => commit();
            return box;
        }

        bool attached, hostActive = true;

        /// <summary>Pauses or wakes the roll's polling and playhead timers when its host panel hides or shows it.</summary>
        internal void SetActive(bool active)
        {
            if (hostActive == active) return;
            hostActive = active;
            SyncTimers();
            if (active && attached && IsVisible) { Poll(); UpdatePlayhead(); }
        }

        internal bool TimersRunning => timer.IsEnabled || playTimer.IsEnabled;

        void SyncTimers()
        {
            bool run = attached && IsVisible && hostActive;
            if (run) { if (!timer.IsEnabled) timer.Start(); if (!playTimer.IsEnabled) playTimer.Start(); }
            else { if (timer.IsEnabled) timer.Stop(); if (playTimer.IsEnabled) playTimer.Stop(); }
        }

        /// <summary>The least height of the note grid in the Arrangement's roll panel.</summary>
        public const double MinGridHeight = 120;

        static readonly string[] GridLabels =
        {
            "Grid: Adaptive",
            "Grid: 1/1",
            "Grid: 1/2",
            "Grid: 1/4",
            "Grid: 1/8",
            "Grid: 1/16",
            "Grid: 1/32",
            "Grid: 1/64",
            "Grid: Off",
        };

        ComboBox Combo(string name, params string[] items)
        {
            var box = new ComboBox { FontSize = StudioTokens.FontBody };
            AutomationProperties.SetName(box, name);
            foreach (var item in items) box.Items.Add(item);
            box.SelectedIndex = 0;
            RollToolbar.FitWidth(box);
            return box;
        }

        Button Tool(string label, string tip, Action action, bool closeAfter = false)
        {
            var b = StudioButtons.KeepFocus(new Button { Content = label });
            ToolTip.SetTip(b, tip);
            AutomationProperties.SetName(b, label == "−" ? "Zoom out" : label == "+" ? "Zoom in" : label);
            b.Click += (s, e) => { action(); if (closeAfter) titleBar.Toolbar.CloseOverflow(); roll?.Focus(); };
            return b;
        }

        /// <summary>The clip in a window of its own (UX45): one per clip, the roll of the detail panel floated. Null when there is no clip.</summary>
        public FloatingRoll Float(Window owner) => FloatingRoll.Show(owner, core, clip);

        /// <summary>The roll showing the clip now, or null (no clip, or its machine has no Note column).</summary>
        public PianoRoll Roll => roll;

        /// <summary>The notes the roll shows (tests); null when it shows a message.</summary>
        internal System.Collections.Generic.IReadOnlyList<ClipNote> Notes() => roll?.Notes;

        public IClip Clip => clip;

        public ScrollViewer Scroll => scroll;

        /// <summary>Scrolls the grid so the clip's notes are in view.</summary>
        public void ScrollToNotes()
        {
            if (roll == null || scroll.Viewport.Height <= 0) return;
            scroll.Offset = new Vector(scroll.Offset.X, Math.Max(0, roll.FocusOffset(scroll.Viewport.Height)));
        }

        /// <summary>The height the roll needs to show everything and still keep its note grid at MinGridHeight: toolbar, ruler, lanes (each row's tallest), envelopes.</summary>
        public double NeededHeight()
        {
            double barH = titleBar.Bounds.Height > 0 ? titleBar.Bounds.Height : RollToolbar.RowHeight;
            double sbH = scroll.Bounds.Height > 0 && scroll.Viewport.Height > 0
                ? Math.Max(0, scroll.Bounds.Height - scroll.Viewport.Height)
                : 16;
            double need = barH + MinGridHeight + sbH;
            double availW = Math.Max(rollGrid.Bounds.Width, 600);
            foreach (var group in rollGrid.Children.OfType<Control>().Where(c => c.IsVisible && Grid.GetRow(c) != 1).GroupBy(c => Grid.GetRow(c)))
            {
                double rowH = 0;
                foreach (var c in group)
                {
                    if (c == envelopes) c.Measure(new Size(availW, double.PositiveInfinity));
                    rowH = Math.Max(rowH, Math.Max(c.DesiredSize.Height, c.Bounds.Height));
                }
                need += rowH;
            }
            return need;
        }

        /// <summary>The one-row toolbar (tests, hosts).</summary>
        internal RollToolbar Toolbar => titleBar.Toolbar;

        /// <summary>The single-row clip title bar (#371).</summary>
        internal ClipTitleBar TitleBar => titleBar;

        /// <summary>The right-edge tool palette (#371).</summary>
        internal ToolPalette ToolPalette => toolPalette;

        /// <summary>The left-panel selected-notes inspector (#371).</summary>
        internal NotesPanel NotesPanel => notesPanel;

        internal void SetContextMachine(IMachine m)
        {
            contextMachine = m;
            if (clip == null)
                titleBar.UpdateClip(contextMachine, null, 0, TicksPerBeat, BeatsPerBar);
        }

        internal void SetEmptyOverlay(Control overlay)
        {
            if (emptyOverlay != null) contentHost.Children.Remove(emptyOverlay);
            emptyOverlay = overlay;
            if (emptyOverlay != null) contentHost.Children.Add(emptyOverlay);
        }

        internal bool IsRollBodyVisible => contentArea.IsVisible;

        internal void SetEmptyVisible(bool show)
        {
            contentArea.IsVisible = !show;
        }

        public ComboBox GridBox => gridBox;
        public ToggleButton TripletBox => tripletBox;
        public ToggleButton ClipBoxToggle => clipBoxToggle;
        internal CheckBox ClipLoopBox => clipLoopCheck;
        internal TextBox ClipLengthBox => lengthBox;
        internal Button HalveLengthButton => halveButton;
        internal Button DoubleLengthButton => doubleButton;
        internal TextBox ClipStartBox => startBox;
        internal TextBox ClipEndBox => endBox;
        internal TextBox ClipLoopStartBox => loopStartBox;
        internal TextBox ClipLoopLengthBox => loopLengthBox;
        internal ContextMenu OpenRollMenu { get; private set; }

        public bool IsClipBoxOpen
        {
            get => clipBoxBorder.IsVisible;
            set
            {
                clipBoxBorder.IsVisible = value;
                if (clipBoxToggle.IsChecked != value) clipBoxToggle.IsChecked = value;
            }
        }

        internal bool IsSessionPanelVisible => sessionHost.Child != null && sessionHost.IsVisible && clipBoxBorder.IsVisible;

        /// <summary>Mounts or detaches the Session Clip Properties (Launch / Follow Action / Scene) cleanly inside the unified left sidebar.</summary>
        internal void SetSessionPanel(SessionView.ClipPanel panel, bool show)
        {
            if (panel == null || !show)
            {
                if (sessionHost.Child is SessionView.ClipPanel old)
                {
                    old.SetHideRegion(false);
                    sessionHost.Child = null;
                }
                sessionDivider.IsVisible = false;
                sessionHost.IsVisible = false;
                return;
            }
            if (!ReferenceEquals(sessionHost.Child, panel))
            {
                if (panel.Parent is Decorator parentDecorator && !ReferenceEquals(parentDecorator, sessionHost))
                    parentDecorator.Child = null;
                panel.SetHideRegion(true);
                sessionHost.Child = panel;
            }
            sessionDivider.IsVisible = true;
            sessionHost.IsVisible = true;
        }

        /// <summary>What the roll says instead of notes (no clip, no Note column), or null.</summary>
        public string Message => message.IsVisible ? message.Text : null;

        public string SummaryText => summary.Text;

        IClip watchedClip;

        void WatchClip(IClip p)
        {
            if (ReferenceEquals(watchedClip, p)) return;
            UnwatchClip();
            if (p == null) return;
            watchedClip = p;
            watchedClip.PropertyChanged += OnClipPropertyChanged;
        }

        void UnwatchClip()
        {
            if (watchedClip == null) return;
            watchedClip.PropertyChanged -= OnClipPropertyChanged;
            watchedClip = null;
        }

        void OnClipPropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(IClip.Length) or nameof(IClip.Name) or null or "")
                Dispatcher.UIThread.Post(() => { if (attached && ReferenceEquals(clip, sender)) RefreshBars(); });
        }

        /// <summary>Shows a clip's notes in the Piano Roll, or explains when its machine takes no notes.</summary>
        public void Show(IClip p)
        {
            if (roll != null && ReferenceEquals(clip, p) && source?.IsLive == true)
            {
                WatchClip(p);
                Poll();
                return;
            }
            clip = p;
            if (attached) WatchClip(p);
            DropRoll();
            RefreshClipBox(force: true);
            if (p == null)
            {
                Say("No clip. Choose one above, or double-click an empty slot or lane to create one.");
                ShowEnvelopes();
                return;
            }
            source = SongNotes.For(core, p);
            if (source == null)
            {
                ShowEnvelopes();
                Say($"{p.Machine?.Name} takes no notes, so there is no piano roll for its clips.");
                return;
            }
            message.IsVisible = false;
            scroll.IsVisible = true;
            rowTime = source.RowTime;
            roll = new PianoRoll(core, source, null) { Grid = rowTime, AltBypassesGrid = true, RowHeight = 13 };
            SetUpSamples(p);
            AutomationProperties.SetName(roll, songOnly ? "Arrangement piano roll notes" : "Piano roll");
            roll.Changed += UpdateSummary;
            roll.MapChanged += OnMapChanged;
            roll.ContextMenuRequested += OpenRollContextMenu;
            roll.Tool = toolPalette.ActiveTool;
            roll.ToolChanged += OnRollToolChanged;
            notesPanel.Bind(roll);
            UpdatePlayable();
            roll.StepOctave = Math.Clamp(p.Machine?.BaseOctave ?? 4, 0, 9);
            roll.SnapToScale = snapBox.IsChecked == true;
            roll.StepInput = stepBox.IsChecked == true;
            controllers = SongNotes.IsMidi(source) ? new MidiControllers(core, p) : null;
            scroll.Content = roll;
            ApplyScale();
            BuildFurniture();
            RefreshBars();
            ApplyGrid();
            UpdateSummary();
            seen = Signature();
            scroll.Offset = new Vector(0, Math.Max(0, roll.FocusOffset(scroll.Viewport.Height > 0 ? scroll.Viewport.Height : 320)));
            UpdateViewport();
            RefreshGhosts(force: true);
            ShowEnvelopes();
        }

        // ---- Option 6A: Left Clip Box (Loop, Length, ÷2 / ×2, Start, End, Loop Start, Loop Length) & Roll Context Menu

        int BeatsPerBar => Math.Max(1, core.Session?.BeatsPerBar ?? 4);
        int TicksPerBeat => Math.Max(1, core.TPB);

        void OnRollToolChanged(RollTool t)
        {
            if (toolPalette.ActiveTool != t) toolPalette.ActiveTool = t;
        }

        void SyncLeftPanelMode()
        {
            bool hasSelection = roll != null && roll.Selection.Count > 0;
            notesPanel.IsVisible = hasSelection;
            clipHeader.IsVisible = !hasSelection;
            clipFieldsBody.IsVisible = !hasSelection && clip != null;
            if (hasSelection) notesPanel.Refresh();
        }

        void RefreshClipBox(bool force = false)
        {
            if (clip == null)
            {
                clipBoxSwatch.IsVisible = false;
                clipBoxTitle.Text = "No clip";
                clipBoxMeta.Text = "";
                clipFieldsBody.IsVisible = false;
                notesPanel.IsVisible = false;
                clipHeader.IsVisible = true;
                clipBoxSig = null;
                titleBar.UpdateClip(contextMachine, null, 0, TicksPerBeat, BeatsPerBar);
                return;
            }
            var reg = ClipBoxEdits.ReadRegion(core, clip);
            titleBar.UpdateClip(clip.Machine ?? contextMachine, clip, reg.Length, TicksPerBeat, BeatsPerBar);
            string sig = $"{clip.Machine?.Name}|{clip.Name}|{reg.Length}|{reg.Loop}|{reg.Start}|{reg.LoopStart}|{reg.LoopEnd}|{TicksPerBeat}|{BeatsPerBar}";
            if (!force && sig == clipBoxSig) return;
            clipBoxSig = sig;
            loadingClipBox = true;
            try
            {
                bool hasSelection = roll != null && roll.Selection.Count > 0;
                clipHeader.IsVisible = !hasSelection;
                clipFieldsBody.IsVisible = !hasSelection;
                notesPanel.IsVisible = hasSelection;
                var swatchBrush = SessionPalette.ColorBrush(ClipColors.Get(clip)) ?? SessionPalette.DefaultFill(clip.Machine);
                clipBoxSwatch.Background = swatchBrush;
                clipBoxSwatch.IsVisible = swatchBrush != null;
                clipBoxTitle.Text = clip.Name;
                clipBoxMeta.Text = Shell.TimeText.Length(reg.Length, TicksPerBeat, BeatsPerBar);
                clipLoopCheck.IsChecked = reg.Loop;
                if (!lengthBox.IsFocused) lengthBox.Text = ClipBoxEdits.FormatLength(reg.Length, TicksPerBeat, BeatsPerBar);
                if (!startBox.IsFocused) startBox.Text = Shell.TimeText.Position(reg.Start, TicksPerBeat, BeatsPerBar);
                if (!endBox.IsFocused) endBox.Text = Shell.TimeText.Position(reg.LoopEnd, TicksPerBeat, BeatsPerBar);
                if (!loopStartBox.IsFocused) loopStartBox.Text = Shell.TimeText.Position(reg.LoopStart, TicksPerBeat, BeatsPerBar);
                int loopLen = Math.Max(1, reg.LoopEnd - reg.LoopStart);
                if (!loopLengthBox.IsFocused) loopLengthBox.Text = ClipBoxEdits.FormatLength(loopLen, TicksPerBeat, BeatsPerBar);
                loopStartBox.IsEnabled = reg.Loop;
                loopLengthBox.IsEnabled = reg.Loop;
                loopStartLabel.Opacity = reg.Loop ? 1.0 : 0.45;
                loopLengthLabel.Opacity = reg.Loop ? 1.0 : 0.45;
                halveButton.IsEnabled = reg.Length > ClipBoxEdits.MinLengthTicks;
                doubleButton.IsEnabled = reg.Length < ClipBoxEdits.MaxLengthTicks;
            }
            finally { loadingClipBox = false; }
        }

        internal void CommitClipBoxLength()
        {
            if (loadingClipBox || clip == null) return;
            if (!ClipBoxEdits.TryParseLength(lengthBox.Text, TicksPerBeat, BeatsPerBar, out int ticks))
            {
                RefreshClipBox(force: true);
                return;
            }
            if (ticks != clip.Length)
            {
                ClipBoxEdits.SetLength(core, clip, ticks);
                loopUndoable = true;
                loopRedoable = false;
                AfterClipLengthChanged();
            }
            else RefreshClipBox(force: true);
        }

        internal void HalveClipLength()
        {
            if (clip == null) return;
            ClipBoxEdits.HalveLength(core, clip);
            loopUndoable = true;
            loopRedoable = false;
            AfterClipLengthChanged();
        }

        internal void DoubleClipLength()
        {
            if (clip == null) return;
            ClipBoxEdits.DoubleLength(core, clip);
            loopUndoable = true;
            loopRedoable = false;
            AfterClipLengthChanged();
        }

        internal void CommitClipBoxMarkers()
        {
            if (loadingClipBox || clip == null) return;
            bool okStart = Shell.TimeText.TryParsePosition(startBox.Text, TicksPerBeat, BeatsPerBar, out int s);
            bool okEnd = Shell.TimeText.TryParsePosition(endBox.Text, TicksPerBeat, BeatsPerBar, out int end);
            bool okLoopStart = Shell.TimeText.TryParsePosition(loopStartBox.Text, TicksPerBeat, BeatsPerBar, out int ls);
            if (!okStart || !okEnd || !okLoopStart)
            {
                RefreshClipBox(force: true);
                return;
            }
            ClipBoxEdits.SetRegion(core, clip, start: s, loopStart: ls, loopEnd: Math.Max(1, end));
            loopUndoable = true;
            loopRedoable = false;
            RefreshBars();
        }

        internal void CommitClipBoxLoopLength()
        {
            if (loadingClipBox || clip == null) return;
            if (!ClipBoxEdits.TryParseLength(loopLengthBox.Text, TicksPerBeat, BeatsPerBar, out int span))
            {
                RefreshClipBox(force: true);
                return;
            }
            var reg = ClipBoxEdits.ReadRegion(core, clip);
            int targetEnd = Math.Clamp(reg.LoopStart + span, reg.LoopStart + 1, Math.Max(1, clip.Length));
            ClipBoxEdits.SetRegion(core, clip, loopEnd: targetEnd);
            loopUndoable = true;
            loopRedoable = false;
            RefreshBars();
        }

        void OpenRollContextMenu(Point p)
        {
            if (roll == null) return;
            var gridMenu = new MenuItem { Header = "Grid" };
            int currentGrid = gridBox.SelectedIndex;
            for (int i = 0; i < GridLabels.Length; i++)
            {
                int idx = i;
                string label = GridLabels[i].StartsWith("Grid: ", StringComparison.Ordinal) ? GridLabels[i][6..] : GridLabels[i];
                var item = new MenuItem
                {
                    Header = label,
                    ToggleType = MenuItemToggleType.Radio,
                    IsChecked = currentGrid == idx,
                };
                item.Click += (_, _) => { gridBox.SelectedIndex = idx; };
                gridMenu.Items.Add(item);
            }
            gridMenu.Items.Add(new Separator());
            var tripletItem = new MenuItem
            {
                Header = "Triplet Grid",
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = tripletBox.IsChecked == true,
                IsEnabled = tripletBox.IsEnabled,
            };
            tripletItem.Click += (_, _) => { tripletBox.IsChecked = !(tripletBox.IsChecked == true); };
            gridMenu.Items.Add(tripletItem);

            var doubleItem = new MenuItem { Header = "Double Clip Length (×2)", IsEnabled = clip != null };
            doubleItem.Click += (_, _) => DoubleClipLength();
            var halveItem = new MenuItem { Header = "Halve Clip Length (÷2)", IsEnabled = clip != null && clip.Length > 1 };
            halveItem.Click += (_, _) => HalveClipLength();
            var quantizeItem = new MenuItem { Header = "Quantize" };
            quantizeItem.Click += (_, _) => roll?.Quantize();
            var selectAllItem = new MenuItem { Header = "Select All" };
            selectAllItem.Click += (_, _) => roll?.SelectAll();
            var deleteItem = new MenuItem { Header = "Delete", IsEnabled = roll.Selection.Count > 0 };
            deleteItem.Click += (_, _) => roll?.DeleteSelected();

            var menu = new ContextMenu();
            menu.Items.Add(gridMenu);
            menu.Items.Add(new Separator());
            menu.Items.Add(doubleItem);
            menu.Items.Add(halveItem);
            menu.Items.Add(new Separator());
            menu.Items.Add(quantizeItem);
            menu.Items.Add(selectAllItem);
            menu.Items.Add(deleteItem);

            OpenRollMenu?.Close();
            OpenRollMenu = menu;
            menu.Open(roll);
        }

        // ---- Fork (daw-modes.md EV1): the envelope lanes

        /// <summary>The envelopes of the clip the roll shows: under the roll's own time axis, or under a ruler of their own when the clip's machine takes no notes.</summary>
        public EnvelopeStack Envelopes => envelopes;

        void ShowEnvelopes(ColumnKey? focus = null)
        {
            if (envelopes == null) return;
            envelopes.ShowRuler = roll == null;
            envelopes.Show(clip, focus);
            axis.Raise();
        }

        /// <summary>Shows the clip with the lane of a parameter (a double click on a curve in the Arrangement or the Session).</summary>
        internal void ShowEnvelope(IClip p, ColumnKey key)
        {
            if (envelopes == null) return;
            if (!ReferenceEquals(clip, p)) Show(p);
            ShowEnvelopes(key);
            envelopes.LaneFor(key)?.Focus();
        }

        void OnEnvelopeEdited()
        {
            // The song's history holds the step: the roll's Undo goes there first (as for a loop drag).
            loopUndoable = true;
            loopRedoable = false;
        }

        /// <summary>Whether the keyboard is in an envelope lane (Undo and Redo are the song's then).</summary>
        internal bool EnvelopesFocused => envelopes?.OwnsFocus == true;

        readonly ComboBoxItem playableItem;

        const string NoPlayableTip = "This machine reports no playable keys";
        const string PlayableTip = "Show only the keys that make a sound on this machine (and any key that holds notes)";

        /// <summary>Whether Fold: Playable can be chosen: the machine reports its keys (a Neo machine, a hosted plug-in's note names, a manifest's map).</summary>
        public bool CanFoldPlayable => roll?.Map is { IsEmpty: false };

        /// <summary>The playable item follows the machine's note map: enabled with a map, with the reason in a tooltip when there is none.</summary>
        void UpdatePlayable()
        {
            bool can = CanFoldPlayable;
            playableItem.IsEnabled = can;
            ToolTip.SetTip(playableItem, can ? PlayableTip : NoPlayableTip);
            ToolTip.SetTip(foldBox, can ? null : NoPlayableTip);
            if (!can && foldBox.SelectedIndex == (int)FoldMode.Playable) foldBox.SelectedIndex = 0;   // the machine changed: all the keys again
        }

        /// <summary>The machine's key names changed (or arrived): the fold choice, the key column and the lanes that follow it.</summary>
        void OnMapChanged()
        {
            UpdatePlayable();
            ApplyScale();
            if (ruler != null) ruler.InvalidateVisual();
            if (ctrl != null) ctrl.InvalidateVisual();
            UpdateSummary();
        }

        /// <summary>The key and scale the boxes name, and the fold, applied to the roll.</summary>
        void ApplyScale()
        {
            if (roll == null) return;
            roll.Scale = keyBox.SelectedIndex <= 0 || scaleBox.SelectedIndex < 0 ? null : new NoteScale(keyBox.SelectedIndex - 1, Scale.All[scaleBox.SelectedIndex]);
            roll.Fold = (FoldMode)Math.Max(0, foldBox.SelectedIndex);
            FitRows();
            roll.InvalidateVisual();
            scroll.Offset = new Vector(scroll.Offset.X, Math.Max(0, Math.Min(scroll.Offset.Y, Math.Max(0, roll.Rows == null ? 128 * roll.RowHeight : roll.Rows.Count * roll.RowHeight))));
            UpdateViewport();
        }

        /// <summary>The key and scale, the fold, step input and snap (tests set them as the boxes do).</summary>
        public ComboBox KeyBox => keyBox;
        public ComboBox ScaleBox => scaleBox;
        public ComboBox FoldBox => foldBox;
        public ComboBox GhostBox => ghostBox;
        public ComboBox LowerBox => lowerBox;
        public Button SlideButton => slideButton;
        public ToggleButton StepBox => stepBox;
        public ToggleButton SnapBox => snapBox;

        /// <summary>Whether the roll shows the notes the song keeps (what the Session View's clip plays) and edits them on the song's history.</summary>
        public bool IsSongLane => source != null;

        public ControllerLane Controller => ctrl;

        /// <summary>The other clips' notes the roll shows faintly now.</summary>
        internal System.Collections.Generic.IReadOnlyList<ClipNote> Ghosts => roll?.Ghosts;

        void RefreshGhosts(bool force = false)
        {
            if (roll == null || (!force && ghostBox.SelectedIndex == 0)) return;
            var stack = core.SongCore?.ActionStack;
            int? anchor = ghostBox.SelectedIndex > 0 ? Anchor() : null;
            var key = (stack?.Actions.Count() ?? 0, (stack?.CanRedo == true ? 1 : 0) + 2 * (ghostBox.SelectedIndex), (long)(anchor ?? int.MinValue));
            if (!force && key == ghostSeen) return;
            ghostSeen = key;
            roll.Ghosts = anchor == null ? null : SongNotes.Ghosts(core, clip, anchor.Value, otherTracks: ghostBox.SelectedIndex == 2);
        }

        // The lane under the roll: the velocity of the notes, or one controller of the MIDI column (a machine whose notes are in its tracks has none).
        void FillLower()
        {
            settingLower = true;
            lowerBox.Items.Clear();
            lowerBox.Items.Add("Velocity");
            if (sampleContext != null) lowerBox.Items.Add("Sample");
            if (controllers != null)
            {
                var ids = controllers.Present().Union(ControllerPoint.Usual).OrderBy(c => c == ControllerPoint.PitchBend ? 999 : c).ToList();
                foreach (int c in ids) lowerBox.Items.Add(ControllerPoint.NameOf(c));
                lowerIds = ids;
            }
            else
                lowerIds = new System.Collections.Generic.List<int>();
            int first = sampleContext != null ? 2 : 1;
            int at = lowerController == SampleLaneId ? (sampleContext != null ? 1 : 0) : lowerController < 0 ? 0 : lowerIds.IndexOf(lowerController) + first;
            if (lowerController >= 0 && !lowerIds.Contains(lowerController)) at = 0;
            lowerBox.SelectedIndex = at > 0 ? at : 0;
            RollToolbar.FitWidth(lowerBox, 170);
            if (at <= 0) lowerController = -1;
            settingLower = false;
        }

        System.Collections.Generic.List<int> lowerIds = new System.Collections.Generic.List<int>();
        bool lowerChosen;

        void ChooseLower()
        {
            int i = lowerBox.SelectedIndex;
            int first = sampleContext != null ? 2 : 1;
            lowerChosen = true;
            lowerController = i == 1 && sampleContext != null ? SampleLaneId : i < first || i - first >= lowerIds.Count ? -1 : lowerIds[i - first];
            ShowLower();
        }

        void ShowLower()
        {
            if (ctrl != null) { ctrl.Edited -= OnControllerEdited; rollGrid.Children.Remove(ctrl); ctrl = null; }
            if (roll == null) return;
            if (lowerController >= 0 && controllers != null)
            {
                ctrl = new ControllerLane(roll, controllers, lowerController) { OffsetX = scroll.Offset.X };
                Grid.SetRow(ctrl, 2);
                rollGrid.Children.Add(ctrl);
                ctrl.Edited += OnControllerEdited;
            }
            if (lane != null) lane.IsVisible = ctrl == null && lowerController != SampleLaneId;
            if (sampleLane != null) sampleLane.IsVisible = lowerController == SampleLaneId && sampleContext != null;
            ctrlSeen = ControllerSignature();
        }

        void OnControllerEdited()
        {
            loopUndoable = loopRedoable = false;
            ctrlSeen = ControllerSignature();
            UpdateSummary();
        }

        (int Count, long Sum) ControllerSignature()
        {
            if (controllers == null) return (0, 0);
            var points = controllers.Points();
            long sum = 0;
            foreach (var q in points) sum = sum * 31 + q.Time * 7 + q.Controller * 131 + q.Value;
            return (points.Count, sum);
        }

        void DropRoll()
        {
            picker.Close();
            if (roll != null)
            {
                roll.Changed -= UpdateSummary;
                roll.MapChanged -= OnMapChanged;
                roll.PickerRequested -= OnPickerRequested;
                roll.ContextMenuRequested -= OpenRollContextMenu;
                roll.ToolChanged -= OnRollToolChanged;
            }
            notesPanel.Bind(null);
            SyncLeftPanelMode();
            if (source != null) source.Changed -= OnSourceEdited;
            ClearFurniture();
            slideButton.IsEnabled = false;
            roll = null;
            source = null;
            scroll.Content = null;
        }

        void Say(string text)
        {
            scroll.IsVisible = false;
            message.Text = text;
            message.IsVisible = true;
            summary.Text = "";
        }

        internal static int ComputeGridStep(RollGridMode mode, bool triplet, int beatUnits, int barUnits, double tickWidth)
        {
            if (mode == RollGridMode.Off) return 1;
            int step;
            if (mode == RollGridMode.Adaptive)
            {
                int[] candidates =
                {
                    Math.Max(1, beatUnits / 16), // 1/64
                    Math.Max(1, beatUnits / 8),  // 1/32
                    Math.Max(1, beatUnits / 4),  // 1/16
                    Math.Max(1, beatUnits / 2),  // 1/8
                    Math.Max(1, beatUnits),      // 1/4
                    Math.Max(1, beatUnits * 2),  // 1/2
                    Math.Max(1, barUnits),       // 1/1
                };
                step = candidates[^1];
                double pxPerUnit = Math.Max(0.01, tickWidth) / ClipNotes.TimeBase;
                foreach (int c in candidates)
                {
                    int s = triplet && c < barUnits ? Math.Max(1, c * 2 / 3) : c;
                    if (s * pxPerUnit >= 14.0) { step = s; break; }
                }
                return Math.Max(1, step);
            }
            step = mode switch
            {
                RollGridMode.Whole => Math.Max(1, barUnits),
                RollGridMode.Half => Math.Max(1, beatUnits * 2),
                RollGridMode.Quarter => Math.Max(1, beatUnits),
                RollGridMode.Eighth => Math.Max(1, beatUnits / 2),
                RollGridMode.Sixteenth => Math.Max(1, beatUnits / 4),
                RollGridMode.ThirtySecond => Math.Max(1, beatUnits / 8),
                RollGridMode.SixtyFourth => Math.Max(1, beatUnits / 16),
                _ => Math.Max(1, beatUnits / 4),
            };
            if (triplet && mode != RollGridMode.Whole)
                step = Math.Max(1, step * 2 / 3);
            return step;
        }

        void ApplyGrid()
        {
            var mode = (RollGridMode)Math.Clamp(gridBox.SelectedIndex, 0, GridLabels.Length - 1);
            tripletBox.IsEnabled = mode != RollGridMode.Off && mode != RollGridMode.Whole;
            if (roll == null) return;
            int beat = Math.Max(1, core.TPB) * ClipEvent.TimeBase;
            roll.Grid = ComputeGridStep(mode, tripletBox.IsChecked == true, beat, roll.BarTime, roll.TickWidth);
            roll.InvalidateVisual();
            axis?.Raise();
        }

        void Zoom(double factor)
        {
            if (roll == null) return;
            roll.TickWidth = Math.Clamp(roll.TickWidth * factor, 3, 160);
            if ((RollGridMode)Math.Clamp(gridBox.SelectedIndex, 0, GridLabels.Length - 1) == RollGridMode.Adaptive)
                ApplyGrid();
            roll.InvalidateMeasure();
            roll.InvalidateVisual();
            UpdateViewport();
            ruler?.InvalidateVisual();
            lane?.InvalidateVisual();
            sampleLane?.InvalidateVisual();
            ctrl?.InvalidateVisual();
            PlaceHead();
            axis?.Raise();
        }

        void UpdateViewport()
        {
            if (roll == null) return;
            FitRows();
            roll.Viewport = new Rect(scroll.Offset.X, scroll.Offset.Y, scroll.Viewport.Width, scroll.Viewport.Height);
            roll.InvalidateVisual();
            if (ruler != null) { ruler.OffsetX = scroll.Offset.X; ruler.InvalidateVisual(); }
            if (lane != null) lane.OffsetX = scroll.Offset.X;
            if (sampleLane != null) sampleLane.OffsetX = scroll.Offset.X;
            if (ctrl != null) ctrl.OffsetX = scroll.Offset.X;
            PlaceHead();
            axis?.Raise();
        }

        /// <summary>Follows external edits (undo, Session View, agent) to notes, controllers, and clip length/markers.</summary>
        internal void Poll()
        {
            if (envelopes != null && IsEffectivelyVisible) envelopes.Refresh();
            if (roll == null || !IsEffectivelyVisible) return;       // a roll that isn't shown doesn't read the clip
            if (!source.IsLive)
            {
                Show(clip);
                return;
            }
            // TM1: the machine's Mode changed (a sample per note, or not): the roll is made again for the notes' other store.
            if (MachinePlaysPerNote() != (sampleContext != null))
            {
                var again = clip;
                clip = null;
                Show(again);
                return;
            }
            if (sampleContext != null && sampleContext.Refresh())
            {
                roll.InvalidateVisual();
                sampleLane?.InvalidateVisual();
                picker.Reload();
            }
            var now = Signature();
            if (now != seen)
            {
                seen = now;
                roll.Reload();
                FitRows();
                loopUndoable = loopRedoable = false;
            }
            // The controllers are in the notes' own column: while its version stands, they stand (no read of the whole column every 80 ms).
            if (controllers != null && (now.Count >= 0 || now != ctrlVersion))
            {
                ctrlVersion = now;
                var c = ControllerSignature();
                if (c != ctrlSeen)
                {
                    ctrlSeen = c;
                    ctrl?.Reload();
                    loopUndoable = loopRedoable = false;
                }
            }
            RefreshGhosts();
            RefreshBars();
        }

        (int Count, long Sum) ctrlVersion;

        /// <summary>
        /// What the notes are now, to tell a change by: the source's version (UI-25: no read of the clip's notes while nothing wrote to its
        /// lanes) as (-1, version), else a hash of the notes themselves for a source that cannot tell.
        /// </summary>
        (int Count, long Sum) Signature()
        {
            long version = source.Version;
            if (version >= 0) return (-1, version);
            var notes = source.Notes();
            long sum = 0;
            foreach (var n in notes) sum = sum * 31 + n.Time * 7 + n.Duration * 3 + n.Note * 131 + n.Velocity + n.Sample * 17 + n.Offset * 29 + n.Tune * 37;
            return (notes.Count, sum);
        }

        void UpdateSummary()
        {
            if (roll == null) return;
            FitRows();          // a fold's rows follow the notes
            int count = roll.Notes.Count, sel = roll.Selection.Count;
            slideButton.IsEnabled = roll.CanSlide && sel > 0;
            summary.Text = roll.Refusal is string why ? why
                : roll.Source.WhyNotEditable is string waiting ? waiting
                : count == 0 ? "No notes yet: double-click to draw one."
                : sel == 0 ? $"{count} note{(count == 1 ? "" : "s")}"
                : $"{sel} of {count} selected" + (sel == 1 ? $" · {ClipNotes.Name(roll.Notes[roll.Selection.First()].Note)}, velocity {roll.Notes[roll.Selection.First()].Velocity}" + SampleSummary(roll.Notes[roll.Selection.First()]) : "");
            SyncLeftPanelMode();
            seen = Signature();
            lane?.InvalidateVisual();
            sampleLane?.InvalidateVisual();
            if (stepBox.IsChecked == true) roll.InvalidateVisual();
        }

        // ---- TM1: a sample per note

        bool MachinePlaysPerNote() => clip?.Machine is MachineCore { ManagedMachine: INoteSampleProvider { PlaysSamplePerNote: true } };

        bool PerNoteNow() => clip?.Machine is MachineCore { ManagedMachine: INoteSampleProvider { PlaysSamplePerNote: true } } && source is TrackerColumnNotes { PerNoteSamples: true };

        /// <summary>When the machine plays a sample per note and the notes carry one: the roll gets the samples (chips, picker, colour), the Sample lane is offered.</summary>
        void SetUpSamples(IClip p)
        {
            picker.Close();
            sampleContext = null;
            colourBox.IsVisible = false;
            if (PerNoteNow() && p.Machine is MachineCore { ManagedMachine: INoteSampleProvider provider })
            {
                sampleContext = new NoteSampleContext(provider) { ColourBySample = colourBox.IsChecked == true };
                roll.Samples = sampleContext;
                roll.RowHeight = 30;
                roll.PickerRequested += OnPickerRequested;
                colourBox.IsVisible = true;
                if (!lowerChosen) lowerController = SampleLaneId;      // the lane to look at when notes name their samples
            }
            else if (lowerController == SampleLaneId) lowerController = -1;
        }

        string SampleSummary(ClipNote n) =>
            sampleContext == null ? "" : n.Sample > 0 ? $", sample {SampleColours.Label(n.Sample)} {sampleContext.NameOf(n.Sample)}" : ", sample: key map";

        /// <summary>The picker, over the roll at the chip (or the lane's chip) it was asked from.</summary>
        void OnPickerRequested(Control from, Rect anchor)
        {
            if (sampleContext == null) return;
            sampleContext.Refresh();
            var at = from.TranslatePoint(anchor.BottomLeft, body) ?? new Point(40, 40);
            double w = SamplePicker.PickerWidth;
            double maxList = Math.Max(120, Math.Min(280, body.Bounds.Height - 190));
            picker.MaxListHeight = maxList;
            picker.Open(roll);
            picker.Measure(new Size(w, double.PositiveInfinity));
            double h = picker.DesiredSize.Height;
            double x = Math.Clamp(at.X, 4, Math.Max(4, body.Bounds.Width - w - 4));
            double y = at.Y + 4;
            if (y + h > body.Bounds.Height - 4)
            {
                // No room below the chip: above it, else as low as it fits.
                var above = from.TranslatePoint(anchor.TopLeft, body) ?? at;
                y = above.Y - h - 4 >= 4 ? above.Y - h - 4 : Math.Max(4, body.Bounds.Height - h - 4);
            }
            picker.Margin = new Thickness(x, Math.Max(4, y), 0, 0);
        }

        /// <summary>The picker for the selected notes, as S asks (tests).</summary>
        public SamplePicker Picker => picker;

        /// <summary>The Sample lane under the roll, when it is the one shown (tests).</summary>
        internal SampleLane Samples => sampleLane;

        /// <summary>The samples the notes can name, when the machine plays one per note (tests); null otherwise.</summary>
        internal NoteSampleContext SampleContext => sampleContext;

        public ToggleButton ColourBox => colourBox;

        /// <summary>The standard lane height of the roll; the one a fold goes back to.</summary>
        const double BaseRowHeight = 13;

        /// <summary>The tallest lane a fold grows to: readable, not a wall (UX45, the playable kit's seven lanes).</summary>
        public const double MaxFoldRowHeight = 40;

        bool rowsFitted;

        /// <summary>
        /// Row height to the room there is: more of the picture when a fold leaves few rows (as the canvas draws it), never under what a chip needs.
        /// With Fold on, the lanes grow to fill the view up to <see cref="MaxFoldRowHeight"/>; with it off they are the standard height again.
        /// </summary>
        void FitRows()
        {
            if (roll == null) return;
            double h = scroll.Viewport.Height;
            int n = roll.Rows?.Count ?? 0;
            double want;
            if (roll.PerNoteSamples) want = n > 0 && h > 0 ? Math.Clamp(Math.Floor(h / n), 30, 56) : 30;
            else if (roll.Fold != FoldMode.Off && n > 0 && h > 0) want = Math.Clamp(Math.Floor(h / n), BaseRowHeight, MaxFoldRowHeight);
            else if (rowsFitted) want = BaseRowHeight;
            else return;
            rowsFitted = want != BaseRowHeight;
            if (Math.Abs(want - roll.RowHeight) < 0.5) return;
            roll.RowHeight = want;
            roll.InvalidateMeasure();
        }

        static bool IsInside(Visual v, Visual ancestor)
        {
            for (; v != null; v = v.GetVisualParent())
                if (ReferenceEquals(v, ancestor)) return true;
            return false;
        }

        void OpenSampler()
        {
            if (clip?.Machine is not IMachine machine) return;
            ReBuzz.Studio.Views.StudioSelection.For(core).SelectMachine(machine, this);
            ReBuzz.Studio.Views.Mixer.MixerView.DeviceOpener?.Invoke(machine);
        }

        /// <summary>Loads a sample file into the song's first empty wave slot (one undo step) for the picker: its row is there when it is done.</summary>
        async System.Threading.Tasks.Task LoadSampleAsync()
        {
            System.Collections.Generic.IReadOnlyList<string> files = LoadChooser?.Invoke();
            if (files == null && LoadChooser == null && TopLevel.GetTopLevel(this)?.StorageProvider is { } storage)
            {
                var picked = await storage.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
                {
                    Title = "Load a sample",
                    AllowMultiple = false,
                    FileTypeFilter = new[] { new Avalonia.Platform.Storage.FilePickerFileType("Audio files") { Patterns = ReBuzz.Agent.WaveEdits.Extensions.Select(e => "*" + e).ToList() } },
                });
                files = picked.Select(f => f.TryGetLocalPath()).Where(f => f != null).ToList();
            }
            if (files == null || files.Count == 0) return;
            // The file is read on a worker (outside the audio lock); the roll says it is loading, and a second Load waits for the first.
            if (sampleLoading) { summary.Text = "Still loading the last sample."; return; }
            sampleLoading = true;
            summary.Text = $"Loading {System.IO.Path.GetFileName(files[0])}…";
            string refusal;
            try { (refusal, _) = await ReBuzz.Agent.WaveEdits.LoadAsync(core, files[0], -1, null, false); }
            finally { sampleLoading = false; }
            summary.Text = refusal ?? $"Loaded {System.IO.Path.GetFileName(files[0])} as a new sample.";
            sampleContext?.Refresh();
            picker.Reload();
        }

        bool sampleLoading;

        /// <summary>True while the picker's Load sample… is reading a file.</summary>
        internal bool IsLoadingSample => sampleLoading;

        /// <summary>Tests choose the file the picker's Load sample… loads (null: the system's file dialog).</summary>
        internal Func<System.Collections.Generic.IReadOnlyList<string>> LoadChooser { get; set; }

        // The Edit commands, when the keyboard is in the roll.
        public bool Delete() { if (envelopes?.OwnsFocus == true) return envelopes.Delete(); if (roll == null) return false; roll.DeleteSelected(); return true; }
        public bool SelectAll() { if (envelopes?.OwnsFocus == true) return envelopes.SelectAll(); if (roll == null) return false; roll.SelectAll(); return true; }
        public bool DeselectAll() { if (envelopes?.OwnsFocus == true) return envelopes.DeselectAll(); if (roll == null) return false; roll.DeselectAll(); return true; }
        public bool Duplicate() { if (roll == null) return false; roll.DuplicateSelected(); return true; }
        public bool Undo()
        {
            var stack = core.SongCore?.ActionStack;
            if (stack?.CanUndo != true) return false;
            stack.Undo();
            Poll();
            return true;
        }
        public bool Redo()
        {
            var stack = core.SongCore?.ActionStack;
            if (stack?.CanRedo != true) return false;
            stack.Redo();
            Poll();
            return true;
        }
        public bool Cut() { if (envelopes?.OwnsFocus == true) return envelopes.Cut(); if (roll == null) return false; roll.CutSelected(); return true; }
        public bool Copy() { if (envelopes?.OwnsFocus == true) return envelopes.Copy(); if (roll == null) return false; roll.CopySelected(); return true; }
        public bool Paste() { if (envelopes?.OwnsFocus == true) return envelopes.Paste(); if (roll == null) return false; roll.Paste(); return true; }

        // ---- Fork (P3b2): the ruler, the loop brace, the playhead and the velocity lane

        public RollRuler Ruler => ruler;
        public VelocityLane Velocities => lane;
        public PlayheadLine Playhead => playhead;
        public ToggleButton FollowBox => followBox;

        void BuildFurniture()
        {
            ruler = new RollRuler(roll);
            ruler.LoopSet += OnRulerLoopSet;
            ruler.LoopToggled += OnRulerLoopToggled;
            ruler.StartSet += OnRulerStartSet;
            ruler.EndSet += OnRulerEndSet;
            ruler.LengthSet += OnRulerLengthSet;
            Grid.SetRow(summary, 0);
            lane = new VelocityLane(roll);
            Grid.SetRow(ruler, 0);
            Grid.SetRow(lane, 2);
            rollGrid.Children.Add(ruler);
            rollGrid.Children.Remove(summary);
            rollGrid.Children.Add(summary);         // UX19: the status text over the ruler's right end
            rollGrid.Children.Add(lane);
            if (sampleContext != null)
            {
                sampleLane = new SampleLane(roll) { IsVisible = false, OffsetX = scroll.Offset.X };
                Grid.SetRow(sampleLane, 2);
                rollGrid.Children.Add(sampleLane);
            }
            source.Changed += OnSourceEdited;
            shownPlay = int.MinValue;
            FillLower();
            ShowLower();
        }

        void ClearFurniture()
        {
            if (ruler != null)
            {
                ruler.LoopSet -= OnRulerLoopSet;
                ruler.LoopToggled -= OnRulerLoopToggled;
                ruler.StartSet -= OnRulerStartSet;
                ruler.EndSet -= OnRulerEndSet;
                ruler.LengthSet -= OnRulerLengthSet;
                rollGrid.Children.Remove(ruler);
            }
            rollGrid.Children.Remove(summary);
            if (lane != null) rollGrid.Children.Remove(lane);
            if (sampleLane != null) { rollGrid.Children.Remove(sampleLane); sampleLane = null; }
            if (ctrl != null) { ctrl.Edited -= OnControllerEdited; rollGrid.Children.Remove(ctrl); }
            ruler = null;
            lane = null;
            ctrl = null;
            controllers = null;
            playhead.LineX = -1;
            loopUndoable = loopRedoable = false;
        }

        // An edit of the notes ends the song-loop undo the roll was holding (the notes' undo comes first again).
        void OnSourceEdited() { loopUndoable = false; loopRedoable = false; RefreshGhosts(force: true); }

        /// <summary>The song's tick where this clip's first tick lies: its event that plays now, else its first in the song; null if it isn't in the song.</summary>
        internal int? Anchor() => AnchorOf(core, clip);

        /// <summary>Anchor for any clip.</summary>
        internal static int? AnchorOf(ReBuzzCore core, IClip clip)
        {
            var song = core.Song;
            if (song == null || clip == null) return null;
            int? first = null;
            int pos = core.SongCore?.PlayPosition ?? 0;
            foreach (var seq in song.Sequences)
            {
                if (seq.Machine != clip.Machine) continue;
                foreach (var kv in seq.Events)
                {
                    var e = kv.Value;
                    if (e.Type != SequenceEventType.PlayClip || !ReferenceEquals(e.Clip, clip)) continue;
                    int a = kv.Key - e.PlayedOffset;
                    if (pos >= kv.Key && pos < kv.Key + Math.Max(1, e.Span)) return a;
                    if (first == null || a < first) first = a;
                }
            }
            return first;
        }

        /// <summary>The bar length in ticks the song's list has where the clip lies (the first bar's when it isn't in the song).</summary>
        internal int BarLength() => BarLengthOf(core, clip);

        internal static int BarLengthOf(ReBuzzCore core, IClip clip) => Math.Max(1, core.SongMeter.GetBarLengthAt(Math.Max(0, AnchorOf(core, clip) ?? 0)));

        /// <summary>The bars, clip markers, loop brace and clip length the ruler and Clip Box show.</summary>
        internal void RefreshBars()
        {
            RefreshClipBox();
            if (roll == null || ruler == null) return;
            int tpb = Math.Max(1, core.TPB);
            int bar = BarLength();
            roll.BarTicks = bar;
            ruler.BarTicks = bar;
            ruler.Tpb = tpb;
            var reg = ClipBoxEdits.ReadRegion(core, clip);
            int lenTicks = Math.Max(1, clip?.Length ?? (roll.Source.Length / ClipNotes.TimeBase));
            bool changed = ruler.LengthTicks != lenTicks
                || ruler.ClipStartTick != reg.Start
                || ruler.LoopStartTick != reg.LoopStart
                || ruler.LoopEndTick != reg.LoopEnd
                || ruler.LoopOn != reg.Loop
                || !ruler.CanSetLoop;
            ruler.LengthTicks = lenTicks;
            ruler.ClipStartTick = reg.Start;
            ruler.LoopStartTick = reg.LoopStart;
            ruler.LoopEndTick = reg.LoopEnd;
            ruler.LoopOn = reg.Loop;
            ruler.CanSetLoop = clip != null;
            if (roll.ActiveStartTick != reg.Start || roll.ActiveEndTick != reg.LoopEnd)
            {
                roll.ActiveStartTick = reg.Start;
                roll.ActiveEndTick = reg.LoopEnd;
                roll.InvalidateVisual();
            }
            if (changed)
            {
                roll.InvalidateMeasure();
                ruler.InvalidateVisual();
            }
            if ((RollGridMode)Math.Clamp(gridBox.SelectedIndex, 0, GridLabels.Length - 1) is RollGridMode.Whole or RollGridMode.Adaptive)
                ApplyGrid();
            axis?.Raise();
        }

        void OnRulerLoopSet(int startTick, int endTick, bool enableLoop)
        {
            if (clip == null) return;
            ClipBoxEdits.SetRegion(core, clip, loop: enableLoop ? true : null, loopStart: startTick, loopEnd: endTick);
            loopUndoable = true;
            loopRedoable = false;
            RefreshBars();
        }

        void OnRulerLoopToggled(bool on)
        {
            if (clip == null) return;
            ClipBoxEdits.SetRegion(core, clip, loop: on);
            loopUndoable = true;
            loopRedoable = false;
            RefreshBars();
        }

        void OnRulerStartSet(int startTick)
        {
            if (clip == null) return;
            ClipBoxEdits.SetRegion(core, clip, start: startTick);
            loopUndoable = true;
            loopRedoable = false;
            RefreshBars();
        }

        void OnRulerEndSet(int endTick)
        {
            if (clip == null) return;
            ClipBoxEdits.SetRegion(core, clip, loopEnd: endTick);
            loopUndoable = true;
            loopRedoable = false;
            RefreshBars();
        }

        void OnRulerLengthSet(int newLengthTicks)
        {
            if (clip == null) return;
            ClipBoxEdits.SetLength(core, clip, newLengthTicks);
            loopUndoable = true;
            loopRedoable = false;
            AfterClipLengthChanged();
        }

        void AfterClipLengthChanged()
        {
            roll?.Reload();
            roll?.InvalidateMeasure();
            roll?.InvalidateVisual();
            RefreshBars();
            UpdateViewport();
            UpdateSummary();
            envelopes?.Refresh();
        }

        /// <summary>Undoes the last clip/loop edit when it is the last thing done in the roll; false otherwise.</summary>
        internal bool UndoLoop()
        {
            var stack = core.SongCore?.ActionStack;
            if (!loopUndoable || stack?.CanUndo != true) return false;
            stack.Undo();
            loopUndoable = false;
            loopRedoable = true;
            AfterClipLengthChanged();
            return true;
        }

        internal bool RedoLoop()
        {
            var stack = core.SongCore?.ActionStack;
            if (!loopRedoable || stack?.CanRedo != true) return false;
            stack.Redo();
            loopRedoable = false;
            loopUndoable = true;
            AfterClipLengthChanged();
            return true;
        }

        internal bool CanUndoLoop => loopUndoable && core.SongCore?.ActionStack?.CanUndo == true;
        internal bool CanRedoLoop => loopRedoable && core.SongCore?.ActionStack?.CanRedo == true;

        /// <summary>Moves the playhead with the clip's own play position (Tracker's row marker), and the viewer with it when Follow is on.</summary>
        internal void UpdatePlayhead()
        {
            if (clip == null) return;
            if (roll == null)
            {
                // No roll (the machine takes no notes): the envelope lanes draw the play position.
                int at = clip.PlayPosition;
                if (at != shownPlay) { shownPlay = at; envelopes?.Invalidate(); }
                return;
            }
            int pos = clip.PlayPosition;
            if (pos == shownPlay) return;
            shownPlay = pos;
            int time = pos == int.MinValue ? -1 : pos;
            roll.PlayheadTime = time;
            envelopes?.Invalidate();
            if (ruler != null) { ruler.Playhead = time; ruler.InvalidateVisual(); }
            if (time >= 0 && followBox.IsChecked == true) Follow(time);
            PlaceHead();
        }

        void Follow(int time)
        {
            double x = roll.X(time);
            double left = scroll.Offset.X + roll.KeyColumn, right = scroll.Offset.X + scroll.Viewport.Width - 24;
            if (scroll.Viewport.Width <= 0 || (x >= left && x <= right)) return;
            scroll.Offset = new Vector(Math.Max(0, x - roll.KeyColumn - 24), scroll.Offset.Y);
        }

        void PlaceHead()
        {
            if (roll == null) { playhead.LineX = -1; return; }
            playhead.Left = roll.KeyColumn;
            playhead.LineX = roll.PlayheadTime < 0 ? -1 : roll.X(roll.PlayheadTime) - scroll.Offset.X;
            playhead.InvalidateVisual();
        }

        /// <summary>Gives the keyboard to the roll.</summary>
        internal void FocusRoll() => roll?.Focus();

        /// <summary>
        /// The roll's time axis for the envelope lanes (EV1): its zoom, horizontal scroll, grid, bars and loop. Without a roll (a machine that takes no
        /// notes) the axis has a zoom and a scroll of its own, and the ruler of the lanes.
        /// </summary>
        sealed class RollAxis : IEnvelopeAxis
        {
            readonly TrackerRoll host;
            double ownWidth = 24, ownOffset;

            public RollAxis(TrackerRoll host) => this.host = host;

            public event Action Changed;

            public void Raise() => Changed?.Invoke();

            PianoRoll Roll => host.roll;

            public double Gutter => Roll?.KeyColumn ?? PianoRoll.KeysWidth;

            public double X(int time) => Roll != null ? Roll.X(time) - host.scroll.Offset.X : Gutter + time / (double)ClipNotes.TimeBase * ownWidth - ownOffset;

            public int TimeAt(double x) => Roll != null
                ? Roll.TimeAt(x + host.scroll.Offset.X)
                : (int)Math.Round(Math.Max(0, x + ownOffset - Gutter) / ownWidth * ClipNotes.TimeBase);

            public int GridUnits => Roll?.Grid ?? ClipNotes.TimeBase;

            public int BeatUnits => Math.Max(1, host.core.TPB) * ClipNotes.TimeBase;

            public int BarUnits => Roll != null ? Roll.BarTime : Math.Max(1, host.clip == null ? 1 : BarLengthOf(host.core, host.clip)) * ClipNotes.TimeBase;

            public (int From, int To)? Loop =>
                host.ruler is { LoopStartTick: >= 0 } r && r.LoopEndTick > r.LoopStartTick ? (r.LoopStartTick * ClipNotes.TimeBase, r.LoopEndTick * ClipNotes.TimeBase) : null;

            public int Playhead => Roll != null ? Roll.PlayheadTime : host.clip is { } p && p.PlayPosition != int.MinValue ? p.PlayPosition : -1;

            public void Zoom(double factor)
            {
                if (Roll != null) host.Zoom(factor);
                else
                {
                    ownWidth = Math.Clamp(ownWidth * factor, 3, 160);
                    Raise();
                }
            }

            public void ScrollBy(double pixels)
            {
                if (Roll != null) host.scroll.Offset = new Vector(Math.Max(0, host.scroll.Offset.X + pixels), host.scroll.Offset.Y);
                else
                {
                    ownOffset = Math.Max(0, ownOffset + pixels);
                    Raise();
                }
            }
        }
    }

    /// <summary>
    /// UX45: the piano roll in a window of its own, the detail panel's roll floated (the Session's old roll window is gone: one roll everywhere).
    /// One window per clip; it closes with the song it belongs to.
    /// </summary>
    internal sealed class FloatingRoll : Window
    {
        static readonly System.Collections.Generic.Dictionary<IClip, FloatingRoll> open = new();

        readonly TrackerRoll roll;

        /// <summary>Shows the clip's roll in a window (bringing an open one to the front).</summary>
        public static FloatingRoll Show(Window owner, ReBuzzCore core, IClip clip)
        {
            if (clip == null || core == null) return null;
            if (open.TryGetValue(clip, out var existing))
            {
                existing.Activate();
                return existing;
            }
            var window = new FloatingRoll(core, clip);
            open[clip] = window;
            window.Closed += (s, e) => open.Remove(clip);
            if (owner != null) window.Show(owner);
            else window.Show();
            return window;
        }

        internal static System.Collections.Generic.IEnumerable<FloatingRoll> OpenWindows => open.Values.ToList();

        FloatingRoll(ReBuzzCore core, IClip clip)
        {
            Title = $"Piano Roll — {clip.Machine?.Name} · {clip.Name}";
            Width = 960;
            Height = 560;
            Background = StudioTokens.SurfaceViewBrush;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            roll = new TrackerRoll(core);
            Content = roll;
            ReBuzz.Studio.Shell.Tools.StudioWindowShortcuts.Attach(this, () => core, () => roll);
            roll.Show(clip);
            Opened += (s, e) => roll.FocusRoll();
            // A new or opened song, or deleting the clip or its machine, closes the window.
            Action reset = () => Dispatcher.UIThread.Post(Close);
            var layout = core.SessionLayout;
            var song = core.Song;
            var machine = clip.Machine;
            Action<IMachine> onMachineRemoved = m => { if (ReferenceEquals(m, machine)) reset(); };
            Action<IClip> onClipRemoved = p => { if (ReferenceEquals(p, clip)) reset(); };
            if (layout != null) layout.Resetting += reset;
            if (song != null) song.MachineRemoved += onMachineRemoved;
            if (machine != null) machine.ClipRemoved += onClipRemoved;
            Closed += (s, e) =>
            {
                if (layout != null) layout.Resetting -= reset;
                if (song != null) song.MachineRemoved -= onMachineRemoved;
                if (machine != null) machine.ClipRemoved -= onClipRemoved;
            };
        }

        internal TrackerRoll Roll => roll;
    }
}
