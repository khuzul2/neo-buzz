// Fork (docs/specs/studio-mvp.md S4, daw-modes.md AR1): the Arrangement view. A horizontal
// timeline of tracks, lanes, and clips (ArrangementCanvas) with track headers (ArrangementHeaders),
// corner controls (add track, bar length, follow), a compact top toolbar (recording, envelopes,
// back to arrangement, zoom), and scroll bars. Opening a clip opens the single unified bottom
// Detail ▸ Clip panel.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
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
        /// A clip was chosen for editing in the arrangement (double-click, Enter, or P):
        /// the single bottom Detail ▸ Clip panel shows it.
        /// </summary>
        public static event Action<IClip> ClipChosen;

        internal static void RaiseClipChosen(IClip p) => ClipChosen?.Invoke(p);
    }

    internal sealed class SequenceView : UserControl, IStudioEditTarget
    {
        /// <summary>The bar lengths the corner's box offers (cbSteps).</summary>
        static readonly int[] Steps = new[] { 1, 2, 4 }.Concat(Enumerable.Range(0, 22).Select(i => 8 + 4 * i)).Concat(new[] { 128, 192, 256 }).ToArray();

        /// <summary>The top toolbar's height (matching SessionView's top toolbar).</summary>
        internal const double TopBarHeight = 32;

        readonly ReBuzzCore core;
        readonly SequenceSongState state;
        readonly SequenceEditing edits;
        readonly Shell.EmptyState emptyState;
        readonly DispatcherTimer emptyTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        readonly ScrollBar horizontal = new ScrollBar { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, AllowAutoHide = true, Margin = new Thickness(SequenceGeometry.HeaderWidth, 0, 0, 0) };
        readonly ScrollBar vertical = new ScrollBar { Orientation = Orientation.Vertical, HorizontalAlignment = HorizontalAlignment.Right, AllowAutoHide = false, Margin = new Thickness(0, SequenceGeometry.RulerHeight, 0, 0) };
        readonly Slider zoom = new Slider
        {
            Minimum = SequenceGeometry.MinTickWidth, Maximum = SequenceGeometry.MaxTickWidth, TickFrequency = SequenceGeometry.TickWidthStep,
            IsSnapToTickEnabled = true, Margin = new Thickness(6, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        readonly ComboBox steps = new ComboBox { Width = 58, Margin = new Thickness(2, 0), VerticalAlignment = VerticalAlignment.Center };
        readonly Button addTrack = new Button { Content = "+", Margin = new Thickness(2, 0), VerticalAlignment = VerticalAlignment.Center };
        readonly ToggleButton follow = new ToggleButton { Content = "Follow", Margin = new Thickness(2, 0), VerticalAlignment = VerticalAlignment.Center, IsChecked = true };
        readonly ToggleButton record = new ToggleButton { Content = "● Record", VerticalAlignment = VerticalAlignment.Center };
        readonly ToggleButton loopRecord = new ToggleButton { Content = "Loop record", VerticalAlignment = VerticalAlignment.Center };
        readonly ToggleButton envelopes = new ToggleButton { Content = "Envelopes", VerticalAlignment = VerticalAlignment.Center };
        readonly ToggleButton overdub = new ToggleButton { Content = "Overdub", VerticalAlignment = VerticalAlignment.Center };
        readonly Button backToArrangement = new Button { Content = "Back to arrangement", VerticalAlignment = VerticalAlignment.Center };
        readonly Button zoomOut = new Button { Content = "\u2212", Width = 24, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        readonly Button zoomIn = new Button { Content = "+", Width = 24, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock status = new TextBlock { FontSize = 12, Margin = new Thickness(8, 2), TextTrimming = TextTrimming.CharacterEllipsis, IsVisible = true };
        readonly ArrangementHeaders headers;
        readonly StackPanel corner;
        readonly Border topBar;
        readonly DockPanel root;
        bool syncing;
        bool attached;

        void ZoomBy(int delta)
        {
            double w = Arrangement.Geometry.TickWidth + delta * SequenceGeometry.TickWidthStep;
            Arrangement.SetZoom(w, null);
        }

        void ApplyLook()
        {
            var look = StudioTheme.Sequence;
            root.Background = look.Background;
            topBar.Background = look.Header;
            topBar.BorderBrush = look.ListBorder;
            status.Foreground = look.HeaderText;
            corner.Background = look.Header;      // tracks scrolled up under the toolbar don't show through it (gallery 592)
            foreach (var c in new TemplatedControl[] { zoomOut, zoomIn, addTrack, steps, follow, record, loopRecord, overdub, backToArrangement, envelopes })
            {
                c.Background = look.ControlBack;
                c.Foreground = look.ControlText;
                c.BorderBrush = look.ControlBorder;
                c.BorderThickness = new Thickness(1);
            }
            SyncBackToArrangement();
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

        void FollowSelection(object source)
        {
            if (source == this) return;
            if (StudioSelection.For(core).Machine is not { } machine) return;
            if (Arrangement.CursorLane?.Machine != machine && core.Song.Sequences.FirstOrDefault(s => s.Machine == machine) is { } lane)
                Arrangement.MoveCursor(Arrangement.CursorTime, lane);
        }

        /// <summary>The arrangement's selected clip or lane is the studio's selection (its machine, and its clip).</summary>
        void OnArrangementSelection()
        {
            var lane = Arrangement.Selected?.Sequence ?? Arrangement.CursorLane;
            if (lane?.Machine is { } machine) StudioSelection.For(core).Set(machine, Arrangement.Selected?.Clip, this);
        }

        /// <summary>
        /// #367: a highlighted track is a selected one. With nothing selected (another view cleared it, its machine was deleted, a song was
        /// loaded) the canvas still highlights a track, and the Device panel said "No machine selected" under it. The track that gets the
        /// MIDI input comes first, so this never moves the input to another machine when that one has a track.
        /// </summary>
        void SelectHighlighted()
        {
            if (!attached || StudioSelection.For(core).Machine != null) return;
            if (!core.MIDIFocusLocked && core.MIDIFocusMachine is { } focus && Arrangement.CursorLane?.Machine != focus
                && core.Song.Sequences.FirstOrDefault(s => s.Machine == focus) is { } lane)
                Arrangement.MoveCursor(Arrangement.CursorTime, lane);   // raises SelectionChanged, which selects it
            else OnArrangementSelection();
        }

        /// <summary>The Record button: starts recording on the armed tracks (looped as takes with Loop record), or stops and writes it.</summary>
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
            edits = new SequenceEditing(core.Song, core.SongCore.ActionStack, state.TimeSignatures, new SequenceClipboard());
            Arrangement = new ArrangementCanvas(core, state);
            headers = new ArrangementHeaders(core, Arrangement) { HorizontalAlignment = HorizontalAlignment.Left };
            Arrangement.AttachDropTo(headers);      // DD1: a drop on a track's header is a drop on the track
            Focusable = true;

            foreach (var s in Steps) steps.Items.Add(s);
            steps.SelectedItem = state.TimeSignatures.GetBarLengthAt(0);
            ToolTip.SetTip(steps, "Bar length (ticks): the cursor's and the selection's step");
            ToolTip.SetTip(addTrack, "Add a track");
            addTrack.Classes.Add("icon");
            Avalonia.Automation.AutomationProperties.SetName(addTrack, "Add track");
            ToolTip.SetTip(follow, "Follow the play position");
            Avalonia.Automation.AutomationProperties.SetName(follow, "Follow the play position");
            ToolTip.SetTip(zoom, "Zoom (Ctrl/Command + wheel)");

            // The corner above the track headers: add track, bar length, follow.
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
            var timeline = new Panel { Children = { Arrangement, Arrangement.Overlay, headers, emptyState, horizontal, vertical, corner } };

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

            // Top 32 px toolbar: recording controls, envelopes, back to arrangement, and zoom on the right.
            var leftControls = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center,
                Children = { record, loopRecord, overdub, envelopes, backToArrangement },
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

            root = new DockPanel();
            DockPanel.SetDock(topBar, Dock.Top);
            root.Children.Add(topBar);
            DockPanel.SetDock(status, Dock.Bottom);
            root.Children.Add(status);
            root.Children.Add(timeline);
            Content = root;
            ApplyLook();

            zoom.Value = state.Zoom;
            emptyTimer.Tick += (s, e) => { UpdateEmpty(); SelectHighlighted(); };
            horizontal.ValueChanged += (s, e) => { if (!syncing) Arrangement.ScrollTo(e.NewValue, Arrangement.Geometry.ScrollY); };
            vertical.ValueChanged += (s, e) => { if (!syncing) Arrangement.ScrollTo(Arrangement.Geometry.ScrollX, e.NewValue); };
            zoom.ValueChanged += (s, e) => { if (!syncing) Arrangement.SetZoom(e.NewValue, null); };
            Shell.TransportBar.Lit(record, "ToggleButton", () => StudioTokens.Record, checkedOnly: true);   // #367: red, as the transport's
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
            Arrangement.ClipOpened += p => ChooseClip(p, true);
            Arrangement.MenuRequested += p => OpenArrangementMenu(Arrangement);
            Arrangement.StatusChanged += () => { status.Text = Arrangement.Status ?? ""; };
            headers.LaneChosen += lane => { Arrangement.MoveCursor(Arrangement.CursorTime, lane); Arrangement.Focus(); };
            headers.AddLaneRequested += machine => edits.AddTrack(machine);
            zoom.AddHandler(PointerPressedEvent, (s, e) =>
            {
                if (e.GetCurrentPoint(zoom).Properties.IsRightButtonPressed)
                {
                    Arrangement.SetZoom(SequenceGeometry.DefaultTickWidth, null);
                    e.Handled = true;
                }
            }, RoutingStrategies.Tunnel);
            steps.SelectionChanged += (s, e) =>
            {
                if (syncing || steps.SelectedItem is not int step || step == state.TimeSignatures.GetBarLengthAt(0)) return;
                edits.SetTimeSignature(0, step);
                Arrangement.Focus();
            };
            follow.IsCheckedChanged += (s, e) => Arrangement.Follow = follow.IsChecked == true;
            addTrack.Click += (s, e) => OpenAddTrackMenu();

            AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);

            Arrangement.Changed();
            headers.Rebuild();
            SyncBackToArrangement();
            UpdateEmpty();
        }

        /// <summary>The arrangement timeline canvas.</summary>
        public ArrangementCanvas Arrangement { get; }
        internal SequenceEditing Edits => edits;
        internal Border TopBar => topBar;
        public ArrangementHeaders Headers => headers;
        public ScrollBar PageScrollBar => vertical;
        public TextBlock StatusLine => status;
        public Slider ZoomSlider => zoom;
        public Button ZoomOutButton => zoomOut;
        public Button ZoomInButton => zoomIn;
        public ComboBox StepsBox => steps;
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
            if (core.Arrangement?.Takes is { } takes) takes.Changed += OnRecordingChanged;
            if (core.SessionCore is { } session)
            {
                session.TrackStateChanged += OnSessionTrackState;
                session.PropertyChanged += OnSessionProperty;
            }
            StudioSelection.For(core).Changed += FollowSelection;
            FollowSelection(null);
            SelectHighlighted();
            ApplyLook();
            state.Changed += OnStateChanged;
            OnStateChanged();
            SyncRecordButtons();
            UpdateEmpty();
            emptyTimer.Start();
            Dispatcher.UIThread.Post(() => { if (attached && !IsKeyboardFocusWithin) Arrangement.Focus(); });
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            attached = false;
            StudioTheme.Changed -= OnThemeChanged;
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
            emptyState.Update(!arranged, "arrange", "Nothing is arranged yet",
                "Double-click a lane to draw a clip, or launch clips in the Session View.",
                new (string, Action)[] { ("New clip here", () => { if (Arrangement.CursorLane != null) Arrangement.DrawAt(Arrangement.CursorLane, 0); Arrangement.Focus(); }) }, false);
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
                var geo = Arrangement.Geometry;
                var extent = Arrangement.Extent;
                double vw = Math.Max(1, Arrangement.Bounds.Width - SequenceGeometry.HeaderWidth);
                double vh = Math.Max(1, Arrangement.Bounds.Height - SequenceGeometry.RulerHeight);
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

        /// <summary>Places a clip at the cursor on the active lane.</summary>
        public void Place(IClip p)
        {
            if (p != null) Arrangement.PlaceAtCursor(p);
        }

        // ------------------------------------------------------------------ edit commands

        public bool Undo() => false;

        public bool Redo() => false;

        public bool Cut() => Arrangement.HandleKey(Key.X, KeyModifiers.Control);

        public bool Copy() => Arrangement.CopySelected();

        public bool Paste() => Arrangement.PasteAtCursor();

        public bool Delete() => Arrangement.DeleteSelected();

        public bool Duplicate() => Arrangement.DuplicateSelected();

        public bool DeselectAll()
        {
            if (Arrangement.Selected == null) return false;
            Arrangement.ClearSelection();
            return true;
        }

        public bool Rename()
        {
            if (Arrangement.CursorLane?.Machine == null) return false;
            RenameMachine();
            return true;
        }

        /// <summary>
        /// Opens a clip for editing in the unified bottom Detail ▸ Clip panel (Piano Roll or Audio).
        /// </summary>
        public void ChooseClip(IClip p, bool activate)
        {
            if (p == null) return;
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

        /// <summary>Opens the clip in the unified bottom Detail ▸ Clip panel.</summary>
        public void OpenPianoRoll(IClip p) => ChooseClip(p, true);

        public void SetLoopStart() => edits.SetLoopStart(state.TimeSignatures.Snap(Arrangement.CursorTime, int.MaxValue));

        public void SetEnd()
        {
            int start = state.TimeSignatures.Snap(Arrangement.CursorTime, int.MaxValue);
            edits.SetEnd(start + state.TimeSignatures.GetBarLengthAt(start));
        }

        /// <summary>Set Time Signature… (Ctrl+T): the bar length from the cursor on.</summary>
        public async Task AskTimeSignature()
        {
            int time = state.TimeSignatures.Snap(Arrangement.CursorTime, int.MaxValue);
            int span = state.TimeSignatures.GetBarLengthAt(time);
            int tpb = Math.Max(1, core.TPB);
            string answer = await Dialogs.AskText("Set Time Signature", TimeSignatureText(span, tpb),
                $"The bar's length from the cursor on: beats/note (4/4, 3/4, 7/8) or in ticks ({tpb} ticks a beat).",
                text => ParseBarLength(text, tpb, out _));
            if (answer != null && ParseBarLength(answer, tpb, out int step) == null) edits.SetTimeSignature(time, step);
            Arrangement.Focus();
        }

        /// <summary>A bar length as a time signature where it is one (16 ticks at 4 a beat: "4/4"), else in ticks.</summary>
        internal static string TimeSignatureText(int ticks, int tpb) =>
            ticks % tpb == 0 ? $"{ticks / tpb}/4" : ticks * 2 % tpb == 0 ? $"{ticks * 2 / tpb}/8" : ticks.ToString();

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
            var m = Arrangement.CursorLane?.Machine;
            m?.ShowDialog(MachineDialog.Rename, 0, 0);
        }

        // ------------------------------------------------------------------ keys

        static bool IsMac => OperatingSystem.IsMacOS();

        static KeyModifiers Normalize(KeyModifiers mods)
        {
            if (IsMac && mods.HasFlag(KeyModifiers.Meta)) mods = (mods & ~KeyModifiers.Meta) | KeyModifiers.Control;
            return mods;
        }

        bool TypingInBox(object source) => source is Visual v && (Find<TextBox>(v) != null || Find<ComboBox>(v) is ComboBox { IsDropDownOpen: true });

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

        /// <summary>The arrangement's keys; Control is Command on a Mac.</summary>
        public bool HandleKey(Key key, KeyModifiers mods)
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
        /// The arrangement's context menu: clip commands in Clip ▸, track commands in Track ▸.
        /// Loop start/end are edited directly in the dual-zone top ruler (no Loop ▸ submenu).
        /// </summary>
        public void SetColour(int index)
        {
            var p = Arrangement.Selected?.Clip;
            if (p == null) return;
            if (index < 0) state.Remove(p);
            else state.Set(p, index);
            Arrangement.InvalidateVisual();
        }

        bool OpenArrangementMenu(Control at)
        {
            var a = Arrangement;
            var selectedClip = a.Selected?.Clip;
            bool clip = a.Selected != null;
            bool inside = clip && a.CursorTime > a.Selected.Time && a.CursorTime < a.Selected.End;
            bool audio = a.IsAudioSelected;
            bool take = clip && core.Arrangement.RoleOf(a.Selected.Sequence) == LaneRole.Take;
            bool launched = core.Arrangement?.Links.AnyLaunched == true;
            bool lane = a.CursorLane?.Machine != null;

            var colour = new MenuItem { Header = "Color", IsEnabled = selectedClip != null };
            var palette = SequenceSongState.Palette;
            int currentColour = selectedClip != null ? ReBuzz.Core.Session.ClipColors.Get(selectedClip) : -1;
            for (int i = 0; i < palette.Count; i++)
            {
                int index = i;
                if (StudioTokens.IsReservedForState(Color.FromUInt32(palette[i].Argb)) && currentColour % palette.Count != i) continue;
                var item = Item(palette[i].Name, () => SetColour(index));
                item.Icon = new Border { Width = 16, Height = 16, Background = new SolidColorBrush(Color.FromUInt32(palette[i].Argb)) };
                colour.Items.Add(item);
            }
            colour.Items.Add(new Separator());
            colour.Items.Add(Item("Default", () => SetColour(-1)));

            var items = new List<object>
            {
                Item("Edit Clip", () => ChooseClip(a.Selected?.Clip, true), new KeyGesture(Key.Return), clip),
                Item("Open Device Window", () => { if (a.CursorLane?.Machine is { } m) core.UiHost?.OpenGui(m, null); }, ReBuzz.Studio.Shell.Commands.StudioKeymap.Get("device.window").Gesture(), lane),
                Sub("Clip", clip,
                    Item("Split at Cursor", () => a.SplitAtCursor(), new KeyGesture(Key.S), inside),
                    Item("Join with Next", () => a.JoinWithNext(), new KeyGesture(Key.J), clip),
                    Item(clip && a.Selected.Spec.Loop ? "Turn Loop Off" : "Turn Loop On", () => a.ToggleLoop(), new KeyGesture(Key.L), clip),
                    Item(clip && a.UsesOf(a.Selected.Clip) > 1 ? $"Make Unique ({a.UsesOf(a.Selected.Clip)} Places Use It)" : "Make Unique", () => a.MakeUnique(), new KeyGesture(Key.U), clip),
                    Item("Duplicate", () => a.DuplicateSelected(), Gesture(Key.D), clip),
                    colour,
                    new Separator(),
                    Item("Split at Playhead", () => a.SplitAtPlayhead(), Gesture(Key.E), audio),
                    Item("Consolidate", () => a.ConsolidateSelected(), Gesture(Key.J), audio),
                    Item("Reverse", () => a.ReverseSelected(), new KeyGesture(Key.R), audio),
                    Item("Reset Gain", () => a.ResetGain(), null, audio),
                    new Separator(),
                    Item("Separate Stems…", () => _ = ReBuzz.Studio.Shell.StemFlow.SeparateClip(a.Selected?.Clip), null, audio),
                    ReBuzz.Studio.Shell.ConvertFlow.Menu(() => a.Selected?.Clip, audio),
                    ReBuzz.Studio.Shell.SliceFlow.Menu(() => a.Selected?.Clip, audio)),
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
            items.Add(TimeSignatureItem());
            items.Add(Sub("Track", true,
                AddTrackMenu(),
                Item("Open Device Window", () => { if (a.CursorLane?.Machine is { } m) core.UiHost?.OpenGui(m, null); }, ReBuzz.Studio.Shell.Commands.StudioKeymap.Get("device.window").Gesture(), lane),
                Item("Add Lane", () => { if (a.CursorLane?.Machine is { } m) edits.AddTrack(m); }, null, lane),
                Item("Rename Machine…", RenameMachine, Gesture(Key.R), lane)));
            var menu = new ContextMenu();
            foreach (var i in items) menu.Items.Add(i);
            OpenMenu?.Close();
            OpenMenu = menu;
            menu.Open(at);
            return true;
        }

        // ------------------------------------------------------------------ menus

        static KeyGesture Gesture(Key key) => new KeyGesture(key, IsMac ? KeyModifiers.Meta : KeyModifiers.Control);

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

        static MenuItem Sub(string header, bool enabled, params object[] items)
        {
            var m = new MenuItem { Header = header, IsEnabled = enabled };
            foreach (var i in items) if (i != null) m.Items.Add(i);
            return m;
        }

        static MenuItem Heading(string text) => new MenuItem { Header = text, IsEnabled = false, Tag = "heading" };

        IEnumerable<IMachine> MachinesForNewTrack() => core.Song.Machines
            .Where(m => !(m is MachineCore mc && mc.Hidden) && m.DLL?.Info?.Type != MachineType.Master && !core.Song.Sequences.Any(s => s.Machine == m))
            .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase);

        IEnumerable<object> AddTrackItems()
        {
            yield return Heading("Add a Track for");
            bool any = false;
            foreach (var m in MachinesForNewTrack().ToList())
            {
                var machine = m;
                any = true;
                yield return Item(machine.Name, () => edits.AddTrack(machine));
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
