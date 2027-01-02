// Fork (docs/specs/daw-modes.md AR1, §4.1): the arrangement's track headers: real controls, so each
// icon button has a name for assistive tools (AutomationProperties.Name) and the focus order runs
// down the tracks. A track's first lane has its name, mute, solo, arm and level; its mixer row, its
// inputs and the automation buttons show as it grows (docs/specs/ux-overhaul.md SU5): the header that
// was clicked last is open, and dragging a header's bottom edge makes its track taller. Fold, lanes,
// the device window and the heights are in the header's menu (ArrangementHeaders.Menu.cs). The other
// lanes say which lane they are. The Master's rows say Tempo and Markers. A lane the Session View
// has taken over is greyed.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Core.Session;
using ReBuzz.Studio.Shell.Design;

namespace ReBuzz.Studio.Views.Sequence
{
    using Control = Avalonia.Controls.Control;

    internal sealed partial class ArrangementHeaders : Canvas
    {
        readonly ReBuzzCore core;
        readonly ArrangementCanvas timeline;
        readonly List<(ArrangementRow Row, Control Cell)> cells = new();
        readonly Dictionary<IMachine, (ToggleButton Mute, ToggleButton Solo)> switches = new();
        readonly List<(string Machine, ColumnKey Key, ToggleButton Record)> recorders = new();
        readonly Dictionary<IMachine, ToggleButton> arms = new();
        // MX1: the mixer's header density under each track's first lane: the same fader, meter, pan and sends as the mixer's.
        readonly ReBuzz.Studio.Views.Mixer.MixerHeaderHost mixerHost;
        readonly List<ReBuzz.Studio.Views.Mixer.MixerStripView> mixerStrips = new();
        IDisposable ticker;
        bool building;

        /// <summary>The header mixer strips (tests and the gallery).</summary>
        internal IReadOnlyList<ReBuzz.Studio.Views.Mixer.MixerStripView> MixerStrips => mixerStrips;

        public ArrangementHeaders(ReBuzzCore core, ArrangementCanvas timeline)
        {
            this.core = core;
            this.timeline = timeline;
            mixerHost = new ReBuzz.Studio.Views.Mixer.MixerHeaderHost(core);
            ClipToBounds = true;
            Width = SequenceGeometry.HeaderWidth;
            timeline.ViewChanged += Reposition;
            timeline.SelectionChanged += Highlight;
            InitResize();
        }

        void OnSessionChanged() => Avalonia.Threading.Dispatcher.UIThread.Post(Highlight);
        void OnTrackState(ISequence s) => OnSessionChanged();
        void OnSessionProperty(object sender, System.ComponentModel.PropertyChangedEventArgs e) => OnSessionChanged();
        void OnRecorderChanged() => Avalonia.Threading.Dispatcher.UIThread.Post(Highlight);
        void OnThemeChanged() => Avalonia.Threading.Dispatcher.UIThread.Post(Rebuild);

        // The engine's events and the theme's are listened to while the window shows the view (a closed window lets go of them).
        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            StudioTheme.Changed += OnThemeChanged;
            if (core.TrackColours is { } colours) colours.Changed += OnThemeChanged;
            ticker ??= ReBuzz.Studio.Views.Mixer.MixerTicker.Add(f => { foreach (var m in mixerStrips) m.RefreshMeter(f); foreach (var l in levels) l.Refresh(core.SessionLayout?.Document, mixerHost.ReturnSet, f); }, () => { foreach (var m in mixerStrips) { m.Refresh(); Label(m); } });
            if (core.Arrangement?.Recorder is { } recorder) recorder.Changed += OnRecorderChanged;
            if (core.Arrangement?.Takes is { } takes) takes.Changed += OnRecorderChanged;
            if (core.SessionCore is { } session)
            {
                session.TrackStateChanged += OnTrackState;
                session.PropertyChanged += OnSessionProperty;
            }
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            StudioTheme.Changed -= OnThemeChanged;
            if (core.TrackColours is { } colours) colours.Changed -= OnThemeChanged;
            ticker?.Dispose();
            ticker = null;
            if (core.Arrangement?.Recorder is { } recorder) recorder.Changed -= OnRecorderChanged;
            if (core.Arrangement?.Takes is { } takes) takes.Changed -= OnRecorderChanged;
            if (core.SessionCore is { } session)
            {
                session.TrackStateChanged -= OnTrackState;
                session.PropertyChanged -= OnSessionProperty;
            }
            base.OnDetachedFromVisualTree(e);
        }

        /// <summary>A track's lane was chosen with its header (the view publishes the machine as the studio's selection).</summary>
        public event Action<ISequence> LaneChosen;

        /// <summary>
        /// UX41 (A-033): the header strip's volume reads "0.0 dB" (the strip writes the bare number, and again at each refresh, so this runs after it), and the small bars say what they are:
        /// "Pan" and the return's letter on the sends; the meter has a tip.
        /// </summary>
        internal static void Label(ReBuzz.Studio.Views.Mixer.MixerStripView strip)
        {
            if (strip.Fader is { } fader && fader.ValueText is { Length: > 0 } text && char.IsDigit(text[^1])) fader.ValueText = text + " dB";
            if (strip.PanBar is { } pan)
            {
                // UX55 (A-033): the bar's own caption sat across the centre tick ("Pa|n"), so the word is written beside the bar and the bar keeps only its tick.
                if (pan.Caption != "") { pan.Caption = ""; pan.InvalidateVisual(); }
                if (pan.Parent is StackPanel row && !row.Children.OfType<TextBlock>().Any(t => (t.Tag as string) == PanLabelTag))
                {
                    var word = new TextBlock { Text = "Pan", Tag = PanLabelTag, FontSize = 11, Foreground = StudioTokens.TextSecondaryBrush, VerticalAlignment = VerticalAlignment.Center };
                    row.Children.Insert(row.Children.IndexOf(pan), word);
                    pan.Width = 24;         // the bar no longer holds the word
                    row.Spacing = 2;        // the row (fader, meter, "Pan", pan, two sends) stays inside the 160 pt header
                }
            }
            for (int i = 0; i < strip.Sends.Count; i++)
            {
                string letter = ReBuzz.Studio.Views.Mixer.MixerModel.ReturnLetter(i);
                if (strip.Sends[i].Caption == letter) continue;
                strip.Sends[i].Caption = letter;
                strip.Sends[i].InvalidateVisual();
            }
            if (strip.Meter is { } meter && ToolTip.GetTip(meter) == null) ToolTip.SetTip(meter, "Level: the track's output meter");
        }

        /// <summary>The Tag of the word "Pan" written beside a header's pan bar (tests, the gallery).</summary>
        internal const string PanLabelTag = "pan-label";

        /// <summary>The gap before the arm switch, in points.</summary>
        internal const double ArmGap = 6;

        /// <summary>A track's arm switch (tests and the gallery).</summary>
        internal ToggleButton ArmOf(IMachine machine) => arms.TryGetValue(machine, out var arm) ? arm : null;

        /// <summary>The "+" of a track: a lane for its machine.</summary>
        public event Action<IMachine> AddLaneRequested;

        public IReadOnlyList<Control> Cells => cells.Select(c => c.Cell).ToList();

        /// <summary>The control with a name (tests and the focus order find buttons by it).</summary>
        public T Find<T>(string name) where T : Control => this.GetVisualDescendants().OfType<T>().FirstOrDefault(c => AutomationProperties.GetName(c) == name);

        /// <summary>Builds the cells again for the timeline's rows (it calls this when they change).</summary>
        public void Rebuild()
        {
            building = true;
            try
            {
                Children.Clear();
                cells.Clear();
                switches.Clear();
                recorders.Clear();
                arms.Clear();
                mixerStrips.Clear();
                levels.Clear();
                mixerHost.Refresh();
                var look = StudioTheme.Sequence;
                foreach (var row in timeline.Rows)
                {
                    var cell = Cell(row, look);
                    cells.Add((row, cell));
                    Children.Add(cell);
                }
            }
            finally
            {
                building = false;
            }
            Reposition();
        }

        void Reposition()
        {
            if (cells.Count != timeline.Rows.Count || cells.Where((c, i) => !ReferenceEquals(c.Row, timeline.Rows[i])).Any())
            {
                Rebuild();
                return;
            }
            foreach (var (row, cell) in cells)
            {
                SetTop(cell, timeline.YOf(row));
                SetLeft(cell, 0);
                cell.Width = SequenceGeometry.HeaderWidth;
                cell.Height = row.Height;
            }
            Highlight();
        }

        void Highlight()
        {
            var look = StudioTheme.Sequence;
            var session = core.SessionCore;
            foreach (var (row, cell) in cells)
            {
                if (cell is not Border b) continue;
                bool current = row.Lane != null && row.Lane == timeline.CursorLane;
                b.Background = current ? look.HeaderSelected : look.Header;
                b.Opacity = row.Lane != null && session != null && session.IsArrangementOverridden(row.Lane) ? 0.5 : 1.0;
            }
            foreach (var (machine, (mute, solo)) in switches)
            {
                mute.IsChecked = machine.IsMuted;
                solo.IsChecked = machine.IsSoloed;
            }
            foreach (var (machine, key, record) in recorders)
                record.IsChecked = core.Arrangement?.Recorder.IsArmed(machine, key) == true;
            foreach (var (machine, arm) in arms)
                arm.IsChecked = core.Arrangement?.Takes.IsArmed(machine) == true;
        }

        /// <summary>
        /// UX41 (A-032, A-033): every header button is one size, 28 x 24 pt. The kit's icon style (6 pt side padding, 15 pt glyph; tests pin it) left 12 pt in a 24 pt button,
        /// and "M" is wider, so it was drawn as "N"; the button is wider instead.
        /// </summary>
        internal const double ButtonWidth = 28;
        internal const double ButtonHeight = StudioStyles.ControlHeight;

        static void Size(TemplatedControl b)
        {
            b.Width = ButtonWidth;
            b.Height = ButtonHeight;
        }

        static ToggleButton Toggle(string content, string name, string tip)
        {
            var b = new ToggleButton { Content = content, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
            Size(b);
            AutomationProperties.SetName(b, name);
            ToolTip.SetTip(b, tip);
            b.Classes.Add("icon");
            return b;
        }

        static Button PlainButton(string content, string name, string tip)
        {
            var b = new Button { Content = content, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
            Size(b);
            AutomationProperties.SetName(b, name);
            ToolTip.SetTip(b, tip);
            b.Classes.Add("icon");
            return b;
        }

        /// <summary>UX41 (A-034): an armed track is red, the record token, as in the inspector, the Session header and the mixer (not the accent blue of the other switches).</summary>
        static void ArmLook(ToggleButton arm)
        {
            var record = StudioTokens.RecordBrush;
            foreach (var state in new[] { "", "PointerOver", "Pressed" })
            {
                arm.Resources["ToggleButtonBackgroundChecked" + state] = record;
                arm.Resources["ToggleButtonBorderBrushChecked" + state] = record;
                arm.Resources["ToggleButtonForegroundChecked" + state] = StudioTokens.White;
            }
            // The theme's checked rule sets the template's presenter directly, which a resource alone did not beat (the armed R stayed blue in the gallery).
            var armed = new Style(x => x.OfType<ToggleButton>().Class(":checked").Template().OfType<ContentPresenter>());
            armed.Setters.Add(new Setter(ContentPresenter.BackgroundProperty, record));
            armed.Setters.Add(new Setter(ContentPresenter.BorderBrushProperty, record));
            armed.Setters.Add(new Setter(TextElement.ForegroundProperty, StudioTokens.White));
            arm.Styles.Add(armed);
        }

        static void Style(TemplatedControl c, SequenceLook look)
        {
            c.Background = look.ControlBack;
            c.Foreground = look.ControlText;
            c.BorderBrush = look.ControlBorder;
            c.BorderThickness = new Thickness(1);
        }

        /// <summary>The picker of the last "A" button pressed (the Add automation lane flyout's content; tests drive it).</summary>
        public ParameterPicker LastPicker { get; private set; }

        Flyout AutomateFlyout(IMachine machine, Button anchor)
        {
            var flyout = new Flyout { Placement = PlacementMode.RightEdgeAlignedTop };
            flyout.Opening += (s, e) =>
            {
                var picker = new ParameterPicker(machine);
                picker.Chosen += param =>
                {
                    core.Arrangement?.AddParameterLane(machine.Name, param.Key);
                    flyout.Hide();
                };
                LastPicker = picker;
                flyout.Content = picker;
            };
            return flyout;
        }

        /// <summary>The picker of the last curve button pressed (EV1: the parameter a track's clips draw; tests drive it).</summary>
        public ParameterPicker LastCurvePicker { get; private set; }

        Flyout CurveFlyout(IMachine machine)
        {
            var flyout = new Flyout { Placement = PlacementMode.RightEdgeAlignedTop };
            flyout.Opening += (s, e) =>
            {
                var picker = new ParameterPicker(machine, "Show");
                picker.Chosen += param =>
                {
                    core.Arrangement?.SetEnvelopeChoice(machine.Name, param.Key);
                    flyout.Hide();
                };
                LastCurvePicker = picker;
                flyout.Content = picker;
            };
            return flyout;
        }

        /// <summary>The track header's Takes menu (NA4b).</summary>
        MenuFlyout TakesMenu(IMachine machine)
        {
            var flyout = new MenuFlyout { Placement = PlacementMode.RightEdgeAlignedTop };
            flyout.Opening += (s, e) =>
            {
                var editor = new ClipEditor(core);
                var takes = editor.TakesOf(machine);
                var show = new MenuItem { Header = "Take Lanes", ToggleType = MenuItemToggleType.CheckBox, IsChecked = core.Arrangement?.AreTakesHidden(machine.Name) != true };
                AutomationProperties.SetName(show, $"Show take lanes of {machine.Name}");
                show.Click += (_, _) => core.Arrangement?.SetTakesHidden(machine.Name, core.Arrangement.AreTakesHidden(machine.Name) != true);
                var unused = new MenuItem { Header = "Delete Unused Takes", IsEnabled = takes.Any(t => !t.Used) };
                AutomationProperties.SetName(unused, $"Delete unused takes of {machine.Name}");
                unused.Click += (_, _) => { editor.DeleteUnusedTakes(machine); Rebuild(); };
                var flatten = new MenuItem { Header = "Flatten Comp", IsEnabled = takes.Any(t => editor.IsAudio(t.Clip.Clip)) };
                AutomationProperties.SetName(flatten, $"Flatten the comp of {machine.Name}");
                flatten.Click += (_, _) => editor.FlattenComp(machine, null, null, out _);
                flyout.Items.Clear();
                flyout.Items.Add(show);
                flyout.Items.Add(new Separator());
                flyout.Items.Add(unused);
                flyout.Items.Add(flatten);
            };
            return flyout;
        }

        /// <summary>A parameter lane's header: its name, the record switch (knob moves go into the lane while the song plays) and a button that takes the lane away.</summary>
        Control ParameterCell(ArrangementRow row, SequenceLook look, Func<string, bool, TextBlock> label)
        {
            var machine = row.Machine;
            var param = row.Param;
            var name = label(param.Name, false);
            name.MaxWidth = SequenceGeometry.HeaderWidth - 40;
            name.Margin = new Thickness(28, 0, 0, 0);
            var record = Toggle("●", $"Record {param.Name} of {machine.Name}", "Record: while the song plays, moves of this knob are written into the lane");
            var remove = PlainButton("×", $"Remove lane {param.Name} of {machine.Name}", "Take this lane away (the automation stays)");
            foreach (var b in new TemplatedControl[] { record, remove }) Style(b, look);
            record.IsChecked = core.Arrangement?.Recorder.IsArmed(machine.Name, param.Key) == true;
            record.Click += (s, e) => { if (!building) core.Arrangement?.Recorder.SetArmed(machine.Name, param.Key, record.IsChecked == true); };
            remove.Click += (s, e) => core.Arrangement?.RemoveParameterLane(machine.Name, param.Key);
            recorders.Add((machine.Name, param.Key, record));
            var grid = new Grid { Margin = new Thickness(4, 2), RowDefinitions = new RowDefinitions("*,*") };
            Grid.SetRow(name, 0);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24, 0, 0, 0), Children = { record, remove } };
            Grid.SetRow(buttons, 1);
            grid.Children.Add(name);
            grid.Children.Add(buttons);
            return grid;
        }

        Control Cell(ArrangementRow row, SequenceLook look)
        {
            var border = new Border { Background = look.Header, BorderBrush = look.TrackLine.ToImmutable(), BorderThickness = new Thickness(0, 0, 0, 1), Width = SequenceGeometry.HeaderWidth, Height = row.Height };
            var label = (string text, bool bold) => new TextBlock { Text = text, Foreground = look.HeaderText, FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(4, 0) };
            switch (row.Kind)
            {
                case ArrangementRowKind.Tempo:
                    border.Child = new StackPanel { Margin = new Thickness(6, 0), VerticalAlignment = VerticalAlignment.Center, Children = { label("Master", true), label("Tempo", false) } };
                    return border;
                case ArrangementRowKind.Markers:
                    border.Child = label("Markers", false);
                    return border;
                case ArrangementRowKind.Parameter:
                    border.Child = ParameterCell(row, look, label);
                    return border;
            }

            var machine = row.Machine;
            // #372: a header shows more as its track grows: the mixer row from one row more than the name and the switches, then the inputs.
            bool hasTakes = row.IsFirstLane && row.Lanes.Any(l => core.Arrangement?.RoleOf(l) == LaneRole.Take);
            double least = ArrangementLayout.LaneHeight + (hasTakes ? ArrangementLayout.TakesRowExtra : 0) + (row.Param != null ? ArrangementLayout.AutomationRowHeight : 0);
            bool mixer = row.IsFirstLane && !row.Folded && row.Height >= least + ArrangementLayout.MixerRowHeight;
            bool inputs = mixer && SessionLayout.CanArm(machine) && row.Height >= least + ArrangementLayout.MixerRowHeight + ArrangementLayout.InputRowHeight;
            var grid = new Grid { Margin = new Thickness(4, 1), RowDefinitions = new RowDefinitions(row.Folded ? "*" : row.IsFirstLane ? (mixer && hasTakes ? "24" : "16") + ",Auto,Auto,Auto,Auto" : "*") };
            if (row.IsFirstLane)
            {
                var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), VerticalAlignment = VerticalAlignment.Center };
                var name = label(machine.Name, true);
                name.Margin = new Thickness(2, 0, 0, 0);
                ToolTip.SetTip(name, $"{machine.Name}\nClick: show its level, pan, sends and inputs · Double-click: open its window · Right-click: fold, lanes, height");
                top.Children.Add(name);
                grid.Children.Add(top);
                if (row.Folded)
                {
                    var unfold = PlainButton("\u25B8", $"Unfold {machine.Name}", "Unfold: show this track's lanes");
                    Style(unfold, look);
                    unfold.Click += (s, e) => core.Arrangement?.SetFolded(machine.Name, false);
                    Grid.SetColumn(unfold, 1);
                    top.Children.Add(unfold);
                }
                else
                {
                    var mute = Toggle("M", $"Mute {machine.Name}", "Mute this machine");
                    var solo = Toggle("S", $"Solo {machine.Name}", "Solo this machine");
                    var arm = Toggle("R", $"Arm {machine.Name} for recording", "Arm for recording: the machine plays the keyboard, and Record writes what is played into this track (daw-modes.md AR5)");
                    foreach (var b in new TemplatedControl[] { mute, solo, arm }) Style(b, look);
                    ArmLook(arm);
                    arm.Margin = new Thickness(ArmGap, 0, 0, 0);
                    arm.IsChecked = core.Arrangement?.Takes.IsArmed(machine) == true;
                    mute.Click += (s, e) => { if (!building) ReBuzz.Studio.Views.Mixer.MixerEdits.SetMute(core, machine, mute.IsChecked == true); };
                    solo.Click += (s, e) => { if (!building) ReBuzz.Studio.Views.Mixer.MixerEdits.SetSolo(core, machine, solo.IsChecked == true); };
                    arm.Click += (s, e) => { if (!building) core.Arrangement?.Takes.SetArmed(machine, arm.IsChecked == true); };
                    switches[machine] = (mute, solo);
                    arms[machine] = arm;
                    var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Children = { mute, solo, arm } };
                    if (mixer)
                    {
                        var auto = PlainButton("A", $"Add automation lane for {machine.Name}", "Automation: add a lane that draws one parameter of this machine over time");
                        auto.Flyout = AutomateFlyout(machine, auto);
                        var curve = PlainButton("\u223F", $"Clip curve of {machine.Name}", "Clip curves: choose the parameter this track's clips draw as a curve (E), and its curve in Automation mode");
                        curve.Flyout = CurveFlyout(machine);
                        foreach (var b in new TemplatedControl[] { auto, curve }) Style(b, look);
                        auto.Margin = new Thickness(2, 0, 0, 0);
                        buttons.Children.Add(auto);
                        buttons.Children.Add(curve);
                    }
                    else
                    {
                        // The track's level, until the header is tall enough for the mixer row, which has its own meter.
                        var meter = new ReBuzz.Studio.Views.Mixer.MeterBar(sideways: true) { Width = hasTakes ? 18 : 46, Height = 10, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                        AutomationProperties.SetName(meter, $"Level of {machine.Name}");
                        levels.Add(new HeaderLevel(machine, meter));
                        buttons.Children.Add(meter);
                    }
                    Grid.SetRow(buttons, 1);
                    grid.Children.Add(buttons);
                    if (hasTakes)
                    {
                        // NA4b: the takes menu: show or collapse the take lanes, delete the takes the comp doesn't play, flatten the comp.
                        var takes = PlainButton("\u2026", $"Takes of {machine.Name}", "Takes: show the take lanes, delete the unused takes, flatten the comp");
                        Style(takes, look);
                        takes.Flyout = TakesMenu(machine);
                        Grid.SetColumn(takes, 1);
                        if (mixer) top.Children.Add(takes);
                        else
                        {
                            takes.Margin = new Thickness(2, 0, 0, 0);
                            buttons.Children.Insert(3, takes);
                        }
                    }
                    if (row.Param is { } shown)
                    {
                        var choice = CurveRow(machine, shown, look);
                        Grid.SetRow(choice, 2);
                        grid.Children.Add(choice);
                    }
                    if (mixer)
                    {
                        var spec = new ReBuzz.Studio.Views.Mixer.StripSpec { Kind = ReBuzz.Studio.Views.Mixer.StripKind.Track, Id = "track:" + machine.Name, Machine = machine, Name = machine.Name, Subtitle = "track" };
                        var strip = new ReBuzz.Studio.Views.Mixer.MixerStripView(mixerHost, spec, ReBuzz.Studio.Views.Mixer.MixerDensity.Header) { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) };
                        Label(strip);
                        mixerStrips.Add(strip);
                        Grid.SetRow(strip, 3);
                        grid.Children.Add(strip);
                    }
                    if (inputs)
                    {
                        // The input choosers and the meter (docs/specs/neo-audio.md "Inputs and arm"): one state with the other views'.
                        var input = new Views.Session.TrackInputView(core, machine, Views.Session.InputLayoutKind.Compact) { VerticalAlignment = VerticalAlignment.Top };
                        Grid.SetRow(input, 4);
                        grid.Children.Add(input);
                    }
                }
            }
            else
            {
                var role = core.Arrangement?.RoleOf(row.Lane) ?? LaneRole.Main;
                var text = label($"Lane {row.LaneNumber}" + (role == LaneRole.Main ? "" : $" ({role.ToString().ToLowerInvariant()})"), false);
                text.Margin = new Thickness(28, 0, 0, 0);
                Grid.SetRow(text, 0);
                grid.Children.Add(text);
            }
            Control content = grid;
            if (machine != null && !look.IsClassic && ReBuzz.Studio.Views.Mixer.TrackColour.Of(machine) is { } identity)
            {
                // P3h: the machine's identity colour, a strip at the header's left edge.
                var strip = new Border { Background = ReBuzz.Studio.Views.Session.SessionPalette.BrushOf(identity) };
                var both = new Grid { ColumnDefinitions = new ColumnDefinitions("4,*") };
                Grid.SetColumn(grid, 1);
                both.Children.Add(strip);
                both.Children.Add(grid);
                content = both;
            }
            border.Child = content;
            border.PointerPressed += (s, e) =>
            {
                var lane = row.Lane ?? row.Lanes.FirstOrDefault();
                bool left = e.GetCurrentPoint(border).Properties.IsLeftButtonPressed && !(OperatingSystem.IsMacOS() && e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Control));
                // The first click may open this header and move the ones under it, so a double click is the track's that was clicked first.
                bool twice = e.ClickCount == 2 && left && lastPressed != null;
                var target = twice ? lastPressed : machine;
                lastPressed = left ? machine : null;
                if (twice)
                {
                    StudioSelection.For(core).SelectMachine(target, this);
                    core.UiHost?.OpenGui(target, null);
                    e.Handled = true;
                    return;
                }
                if (lane != null) LaneChosen?.Invoke(lane);
                if (left && row.IsFirstLane && !row.Folded) timeline.OpenTrackHeader(machine);
                if (!left) e.Handled = true;
            };
            border.PointerReleased += (s, e) =>
            {
                bool right = e.InitialPressMouseButton == Avalonia.Input.MouseButton.Right
                    || (OperatingSystem.IsMacOS() && e.InitialPressMouseButton == Avalonia.Input.MouseButton.Left && e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Control));
                if (!right) return;
                OpenMenu(machine, border);
                e.Handled = true;
            };
            return border;
        }
    }
}
