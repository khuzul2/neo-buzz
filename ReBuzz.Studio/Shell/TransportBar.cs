// Fork (docs/specs/studio-mvp.md S0): play, stop, record, loop, tempo and where the song is; the
// master meter with its clip indicator and limiting lamp (machine-safety.md §3.3, MasterMeter).
// Fork (ux-overhaul.md §3.1, §4): Play lights in the play green and Record in the record red (both lit the same blue,
// gallery mac-071/072), Loop and the metronome lit plainly when on; go to start and the metronome are here; Record
// lights whenever anything records (the Session View's session record too); the tooltips name the keys, from the keymap.
// Fork (ux-overhaul.md P3g, decision 80): the one global transport: the metronome, the time signature, the tempo (drag it), Tap, where the song is as
// bar.beat.tick and as minutes and seconds, and the master meter. The Session View has no transport of its own any more.

using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using ReBuzz.Core;
using ReBuzz.Core.Actions;
using ReBuzz.Studio.Shell.Commands;
using ReBuzz.Studio.Shell.Design;
using BuzzCommand = BuzzGUI.Interfaces.BuzzCommand;

namespace ReBuzz.Studio.Shell
{
    internal sealed class TransportBar : Border
    {
        /// <summary>
        /// UX23 (A-017), #368: the top bar is always one row. Its children sit left to right; what follows <see cref="RightFrom"/> is held to the right edge.
        /// With too little room the <see cref="Droppable"/> ones go, in order, and the "⋯" panel offers what they do. Nothing wraps, nothing is cut.
        /// </summary>
        internal sealed class OneRow : Panel
        {
            /// <summary>The first child of the right-hand group.</summary>
            internal Avalonia.Controls.Control RightFrom;
            internal readonly System.Collections.Generic.List<Avalonia.Controls.Control> Droppable = new();
            readonly System.Collections.Generic.HashSet<Avalonia.Controls.Control> dropped = new();

            /// <summary>How many of the droppable parts are gone now (tests).</summary>
            internal int DroppedCount => dropped.Count;

            internal bool IsDropped(Avalonia.Controls.Control c) => dropped.Contains(c);

            static double W(Avalonia.Controls.Control c) => c != null && c.IsVisible ? c.DesiredSize.Width : 0;

            protected override Size MeasureOverride(Size available)
            {
                foreach (var c in Children) c.Measure(Size.Infinity);
                dropped.Clear();
                double width = Children.Sum(W);
                foreach (var c in Droppable)
                {
                    if (width <= available.Width) break;
                    dropped.Add(c);
                    width -= W(c);
                }
                double height = Children.Where(c => c.IsVisible && !dropped.Contains(c)).Select(c => c.DesiredSize.Height).DefaultIfEmpty(0).Max();
                return new Size(Math.Min(width, available.Width), height);
            }

            protected override Size ArrangeOverride(Size finalSize)
            {
                double spare = Math.Max(0, finalSize.Width - Children.Where(c => !dropped.Contains(c)).Sum(W));
                double x = 0;
                foreach (var c in Children)
                {
                    if (c == RightFrom) x += spare;
                    bool gone = dropped.Contains(c);
                    c.IsEnabled = !gone;      // out of sight is not a tab stop (the "⋯" panel is the way in)
                    if (!c.IsVisible || gone) { c.Arrange(new Rect(-100000, 0, c.DesiredSize.Width, c.DesiredSize.Height)); continue; }     // out of sight (clipped): a zero rectangle would not keep a control with a MinWidth from drawing
                    double w = c.DesiredSize.Width, h = c.DesiredSize.Height;
                    c.Arrange(new Rect(x, (finalSize.Height - h) / 2, w, h));
                    x += w;
                }
                return finalSize;
            }
        }

        readonly StudioHost host;
        readonly Button play = new Button { Content = "▶" };
        readonly Button stop = new Button { Content = "■" };
        readonly ToggleButton record = new ToggleButton { Content = "●" };
        readonly ToggleButton overdub = new ToggleButton { Content = "◉" };
        readonly ToggleButton loop = new ToggleButton { Content = "Loop" };
        readonly Button capture = new Button { Content = "⤓" };
        readonly ToggleButton metronome = new ToggleButton { Content = "♩" };
        readonly TempoField bpm = new TempoField { VerticalAlignment = VerticalAlignment.Center };
        readonly Button tap = new Button { Content = "Tap", MinWidth = 48, IsVisible = false };
        readonly TextBlock bpmCaption = new TextBlock { Text = "BPM", VerticalAlignment = VerticalAlignment.Center, Foreground = StudioTokens.TextSecondaryBrush };
        readonly Button clock = new Button { VerticalAlignment = VerticalAlignment.Center };
        readonly ComboBox signature = new ComboBox { Width = 76, VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock position = new TextBlock { FontFamily = new FontFamily("monospace"), FontSize = StudioTokens.FontTitle, VerticalAlignment = VerticalAlignment.Center, MinWidth = 84 };
        readonly TextBlock minutes = new TextBlock { FontFamily = new FontFamily("monospace"), FontSize = StudioTokens.FontTitle, VerticalAlignment = VerticalAlignment.Center, MinWidth = 84, IsVisible = false };
        /// <summary>The transport buttons' height: the map badge's 12 pt, its margin and the glyph.</summary>
        internal const double BadgeClearHeight = 38;
        /// <summary>Under this width the meter's bars are narrower.</summary>
        internal const double CompactBelow = 1200;
        /// <summary>#368: under this width the view names stand closer, the bars are shorter still and Tap is in the "⋯" panel.</summary>
        internal const double TightBelow = 780;
        readonly MasterMeter meter;
        bool updating;

        public TransportBar(StudioHost host, ViewSwitcher views = null)
        {
            this.host = host;
            meter = new MasterMeter(() => host.Core) { Margin = new Thickness(0, 2, 8, 2), VerticalAlignment = VerticalAlignment.Center };
            Padding = new Thickness(8, 4);
            for (int i = 1; i <= 12; i++) signature.Items.Add($"{i}/4");
            Avalonia.Automation.AutomationProperties.SetName(signature, "Time signature");
            Avalonia.Automation.AutomationProperties.SetName(tap, "Tap tempo");
            // Fork (ux-overhaul.md P4a): the transport's buttons are the one "large" size, answer at once (no transition: they are the
            // audio path's), and the glyph ones are named for a screen reader.
            foreach (var (b, name) in new (Button, string)[] { (play, "Play"), (stop, "Stop"), (record, "Record"), (overdub, "Overdub"), (loop, "Loop"), (capture, "Capture MIDI"), (metronome, "Metronome"), (tap, "Tap tempo") })
            {
                b.Classes.Add("large");
                b.Classes.Add("instant");
                Avalonia.Automation.AutomationProperties.SetName(b, name);
            }
            // UX23 (A-024): in map mode a mapped button wears its badge ("N36") on its lower edge. The mappable four are tall enough, and carry their glyph a little
            // high, so the badge sits under the glyph instead of over it (the glyph keeps its size).
            foreach (ContentControl b in new ContentControl[] { play, stop, record, overdub, loop, capture, metronome, tap })
            {
                b.MinHeight = BadgeClearHeight;
                b.VerticalContentAlignment = VerticalAlignment.Top;      // the style's padding stays; the glyph sits in the upper part and the badge has the lower
            }
            Avalonia.Automation.AutomationProperties.SetName(minutes, "Minutes and seconds");
            ToolTip.SetTip(signature, "Time signature: beats in a bar (the bar lines of the Arrangement, Session View, Piano Roll, and the transport's clock).");
            ToolTip.SetTip(tap, "Tap tempo: tap the beat; from the third tap the tempo follows the last four. (Right-click it in the Session View's ⚙ menu to MIDI-learn it.)");
            ToolTip.SetTip(overdub, StudioKeymap.Tip("transport.overdub"));
            ToolTip.SetTip(capture, StudioKeymap.Tip("transport.capture"));
            signature.SelectionChanged += (s, e) =>
            {
                if (updating || Core?.SessionLayout is not { } layout || signature.SelectedIndex < 0) return;
                if (signature.SelectedIndex + 1 != Math.Max(1, Core.SessionCore?.BeatsPerBar ?? 4)) layout.SetBeatsPerBar(signature.SelectedIndex + 1);
            };
            tap.Click += (s, e) => Core?.SessionLayout?.TapTempo();
            record.ContextMenu = RecordMenu();
            BorderBrush = StudioTokens.SurfaceBorderBrush;
            BorderThickness = new Thickness(0, 0, 0, 1);
            ToolTip.SetTip(play, StudioKeymap.Tip("transport.play", "Space plays and stops in every view"));
            ToolTip.SetTip(stop, StudioKeymap.Tip("transport.stop", "Double-click goes back to the start (" + StudioKeymap.Get("transport.start").KeyLabel() + "). Space plays and stops in every view"));
            ToolTip.SetTip(record, StudioKeymap.Tip("transport.record"));
            ToolTip.SetTip(loop, StudioKeymap.Tip("transport.loop"));
            ToolTip.SetTip(metronome, StudioKeymap.Tip("transport.metronome"));
            Lit(play, "AccentButton", () => StudioTokens.Play);
            Lit(record, "ToggleButton", () => StudioTokens.Record, checkedOnly: true);
            Lit(overdub, "ToggleButton", () => StudioTokens.Record, checkedOnly: true);
            Lit(loop, "ToggleButton", () => StudioTokens.TextPrimary, checkedOnly: true);
            Lit(metronome, "ToggleButton", () => StudioTokens.TextPrimary, checkedOnly: true);
            // Fork (MM1): the transport's buttons are mappable commands (map mode outlines them; a controller's pad can play, stop, record, loop).
            Views.Midi.MidiMap.SetTarget(play, () => ReBuzz.Midi.Mapping.MapTarget.Command(ReBuzz.Midi.Mapping.MapCommand.Play));
            Views.Midi.MidiMap.SetTarget(stop, () => ReBuzz.Midi.Mapping.MapTarget.Command(ReBuzz.Midi.Mapping.MapCommand.Stop));
            Views.Midi.MidiMap.SetTarget(record, () => ReBuzz.Midi.Mapping.MapTarget.Command(ReBuzz.Midi.Mapping.MapCommand.Record));
            Views.Midi.MidiMap.SetTarget(loop, () => ReBuzz.Midi.Mapping.MapTarget.Command(ReBuzz.Midi.Mapping.MapCommand.Loop));
            play.Click += (s, e) => Play();
            stop.Click += (s, e) => Stop();
            // The press, not the button's click: it says how many there were.
            bool again = false;
            stop.AddHandler(PointerPressedEvent, (s, e) => again = e.ClickCount == 2, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            stop.AddHandler(PointerReleasedEvent, (s, e) => { if (again) GoToStart(); again = false; }, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
            overdub.Click += (s, e) => { if (!updating) ToggleOverdub(); };
            capture.Click += (s, e) => Capture();
            record.Click += (s, e) => { if (!updating) ToggleRecord(); };
            loop.Click += (s, e) => { if (!updating && Core != null) TransportEdits.SetLooping(Core, loop.IsChecked == true); };
            metronome.Click += (s, e) => { if (!updating) SetMetronome(metronome.IsChecked == true); };
            bpm.Edited += value =>
            {
                if (!updating && Core != null && value != Core.BPM) TransportEdits.SetTempo(Core, value);
            };
            // #368: the position; a click switches between bars and minutes.
            clock.Classes.Add("ghost");
            clock.Content = new Panel { Children = { position, minutes } };
            Avalonia.Automation.AutomationProperties.SetName(clock, "Song position");
            ToolTip.SetTip(clock, "Where the song is, in bars, beats and ticks or in minutes and seconds. Click to switch");
            clock.Click += (s, e) => ShowMinutes(!minutes.IsVisible);
            StudioButtons.KeepFocus(clock);
            ShowMinutes(ReadMinutes());

            // #368: Tap takes the place of the "BPM" caption while the mouse or the keyboard is at the tempo, so nothing beside it moves.
            var tempoEnd = new Panel { Width = 56, VerticalAlignment = VerticalAlignment.Center, Children = { bpmCaption, tap } };
            var tempo = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Background = Brushes.Transparent, Children = { bpm, tempoEnd } };
            void SyncTap()
            {
                bool show = tempo.IsPointerOver || tempo.IsKeyboardFocusWithin;
                tap.IsVisible = show;
                bpmCaption.IsVisible = !show;
            }
            tempo.PointerEntered += (s, e) => SyncTap();
            tempo.PointerExited += (s, e) => SyncTap();
            tempo.PropertyChanged += (s, e) => { if (e.Property == IsKeyboardFocusWithinProperty) SyncTap(); };

            Browser = Tool(new ToggleButton { Content = Glyph("M1.5,2.5 H14.5 V13.5 H1.5 Z M6,2.5 V13.5") }, "Browser", "view.browser");
            Search = Tool(new Button { Content = Glyph("M10.5,6.5 A4,4 0 1 1 2.5,6.5 A4,4 0 1 1 10.5,6.5 M9.5,9.5 L14,14") }, "Search everything", "edit.search");
            Map = Tool(new ToggleButton { Content = "Map" }, "MIDI Map", "edit.mapmode");
            More = StudioButtons.KeepFocus(new Button { Content = "⋯", VerticalAlignment = VerticalAlignment.Center });
            More.Classes.Add("ghost");
            Avalonia.Automation.AutomationProperties.SetName(More, "More");
            ToolTip.SetTip(More, "MIDI target, Lock and keyboard, History, Song Notes and the MIDI page");
            Avalonia.Automation.AutomationProperties.SetName(midiLight, "MIDI activity");
            ToolTip.SetTip(midiLight, "Lights when MIDI arrives");

            var row = new OneRow { ClipToBounds = true, VerticalAlignment = VerticalAlignment.Center };
            T Put<T>(T c, double after = 4) where T : Avalonia.Controls.Control { c.Margin = new Thickness(0, 2, after, 2); row.Children.Add(c); return c; }
            Put(Browser, 10);
            Put(tempo, 4);
            Put(signature);
            Put(metronome, 14);
            Put(play); Put(stop); Put(record); Put(overdub); Put(loop); Put(capture, 10);
            Put(clock, 10);
            // Fork (MM1): "◀ Lead ▶", the track the controllers' knobs and keys drive (its commands are in the menus).
            Tracks = new TrackSelector(() => Core);
            if (views != null)
            {
                views.InBar();
                row.RightFrom = Put(views, 8);
            }
            Put(Map);
            Put(Search, 8);
            Put(meter, 8);
            Put(midiLight, 4);
            Put(More, 0);
            row.RightFrom ??= Map;
            // What goes first when the window is narrow: what has a key, a menu entry and a place in "⋯". The view switch, Play, Stop, Record, the tempo
            // and the meter always stay.
            row.Droppable.AddRange(new Avalonia.Controls.Control[] { Search, capture, overdub, signature, Map, metronome, loop, Browser, clock });
            SizeChanged += (s, e) =>
            {
                meter.Compact = e.NewSize.Width < CompactBelow;
                bool tight = e.NewSize.Width < TightBelow;
                meter.Tight = tight;
                tempoEnd.IsVisible = !tight;
                views?.SetTight(tight);
            };

            // Fork (ux-overhaul.md P6b): ReBuzz.exe's MIDI-focus functions, in the "⋯" panel (#368).
            MidiFocus = new Tools.MidiFocusBar(() => Core);
            Tools = new StackPanel { Spacing = 4 };
            narrow = new StackPanel { Spacing = 4 };
            MorePanel = new StackPanel { Spacing = 6, MinWidth = 250, Children = { MidiFocus, Tools, narrow } };
            var flyout = new Flyout { Content = MorePanel, Placement = PlacementMode.BottomEdgeAlignedRight };
            flyout.Opening += (s, e) => { MidiFocus.Refresh(); FillNarrow(flyout); };
            More.Flyout = flyout;
            Row = row;
            Child = row;
        }

        readonly Avalonia.Controls.Shapes.Ellipse midiLight = new Avalonia.Controls.Shapes.Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
        readonly StackPanel narrow;

        static Avalonia.Controls.Shapes.Path Glyph(string data)
        {
            var p = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(data), Width = 16, Height = 16, StrokeThickness = 1.5, VerticalAlignment = VerticalAlignment.Center };
            p.Bind(Avalonia.Controls.Shapes.Shape.StrokeProperty, p.GetObservable(Avalonia.Controls.Documents.TextElement.ForegroundProperty));
            return p;
        }

        static T Tool<T>(T b, string name, string command) where T : Button
        {
            b.VerticalAlignment = VerticalAlignment.Center;
            b.Classes.Add("ghost");
            Avalonia.Automation.AutomationProperties.SetName(b, name);
            ToolTip.SetTip(b, StudioKeymap.Tip(command));
            return StudioButtons.KeepFocus(b);
        }

        /// <summary>The "⋯" panel's last part: what the bar had no room for.</summary>
        void FillNarrow(Flyout flyout)
        {
            narrow.Children.Clear();
            void Add(Avalonia.Controls.Control c, string text, Action run)
            {
                if (!Row.IsDropped(c)) return;
                var b = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Stretch };
                Avalonia.Automation.AutomationProperties.SetName(b, text);
                ToolTip.SetTip(b, ToolTip.GetTip(c));
                b.Click += (s, e) => { flyout.Hide(); run(); };
                narrow.Children.Add(b);
            }
            void Press(Button b) => b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Add(Browser, "Browser", () => Press(Browser));
            Add(Search, "Search Everything…", () => Press(Search));
            Add(Map, "MIDI Map", () => Press(Map));
            Add(loop, "Loop", ToggleLoop);
            Add(metronome, "Metronome", ToggleMetronome);
            Add(overdub, "Overdub", ToggleOverdub);
            Add(capture, "Capture MIDI", Capture);
            if (Bounds.Width < TightBelow)
            {
                var b = new Button { Content = "Tap Tempo", HorizontalAlignment = HorizontalAlignment.Stretch };      // stays open: it is pressed in time
                Avalonia.Automation.AutomationProperties.SetName(b, "Tap tempo");
                ToolTip.SetTip(b, ToolTip.GetTip(tap));
                b.Click += (s, e) => Press(tap);
                narrow.Children.Add(b);
            }
            if (Row.IsDropped(signature))
            {
                var box = new ComboBox { ItemsSource = signature.Items.ToList(), SelectedIndex = signature.SelectedIndex, HorizontalAlignment = HorizontalAlignment.Stretch };
                Avalonia.Automation.AutomationProperties.SetName(box, "Time signature");
                ToolTip.SetTip(box, ToolTip.GetTip(signature));
                box.SelectionChanged += (s, e) => signature.SelectedIndex = box.SelectedIndex;
                narrow.Children.Add(box);
            }
        }

        internal ToggleButton Browser { get; }
        internal Button Search { get; }
        internal ToggleButton Map { get; }
        internal Button More { get; }

        /// <summary>The "⋯" panel, and the place in it for the window's own tools (History, Song Notes, MIDI Page).</summary>
        internal StackPanel MorePanel { get; }
        internal StackPanel Tools { get; }

        const string MinutesKey = "ClockMinutes";

        bool ReadMinutes()
        {
            try { return host.Registry?.Read(MinutesKey, false, "Studio") == true; }
            catch { return false; }
        }

        void ShowMinutes(bool on)
        {
            minutes.IsVisible = on;
            position.IsVisible = !on;
            try { if (ReadMinutes() != on) host.Registry?.Write(MinutesKey, on, "Studio"); }
            catch { /* a setting that can't be saved is not worth a failed click */ }
        }

        /// <summary>The one row of the bar (tests).</summary>
        internal OneRow Row { get; }

        /// <summary>The selected track and the controllers that follow it (MM1).</summary>
        internal TrackSelector Tracks { get; }

        /// <summary>The MIDI focus machine, its lock and the MIDI light (P6b).</summary>
        internal Tools.MidiFocusBar MidiFocus { get; }

        /// <summary>
        /// A button's lit look in a state colour: the Fluent theme's brushes for it (its checked or accent state), on this
        /// control only. The glyph is black or white, whichever reads better on the colour.
        /// </summary>
        internal static void Lit(Avalonia.Controls.Control c, string kind, Func<Color> colour, bool checkedOnly = false)
        {
            // The brushes follow the theme (the colour is the token's in the set in use; the glyph reads on it).
            var fill = StudioTokens.Themed(colour);
            var hover = StudioTokens.Themed(() => Lighten(colour(), 0.12));
            var text = StudioTokens.Themed(() => StudioTokens.TextOn(colour()));
            string state = checkedOnly ? "Checked" : "";
            c.Resources[$"{kind}Background{state}"] = fill;
            c.Resources[$"{kind}Background{state}PointerOver"] = hover;
            c.Resources[$"{kind}Background{state}Pressed"] = fill;
            c.Resources[$"{kind}Foreground{state}"] = text;
            c.Resources[$"{kind}Foreground{state}PointerOver"] = text;
            c.Resources[$"{kind}Foreground{state}Pressed"] = text;
            c.Resources[$"{kind}BorderBrush{state}"] = fill;
            c.Resources[$"{kind}BorderBrush{state}PointerOver"] = hover;
            c.Resources[$"{kind}BorderBrush{state}Pressed"] = fill;
        }

        static Color Lighten(Color c, double amount)
        {
            byte L(byte v) => (byte)Math.Round(v + (255 - v) * amount);
            return Color.FromRgb(L(c.R), L(c.G), L(c.B));
        }

        ReBuzzCore Core => host.Core;

        public void Play()
        {
            if (Core != null && !Core.PlayRequested) Core.Playing = true;
        }

        public void Stop() => Core?.ExecuteCommand(BuzzCommand.Stop);

        /// <summary>Returns the currently active main view title ("Arrangement", "Session", "Machines"), set by MainWindow.</summary>
        internal Func<string> ActiveViewName { get; set; }

        public void ToggleRecord()
        {
            var core = Core;
            if (core == null) return;
            var takes = core.Arrangement?.Takes;
            if (takes?.IsRecording == true)
            {
                takes.Stop();
                Refresh();
                return;
            }
            if (core.SessionLayout?.IsSessionRecording == true)
            {
                core.SessionLayout.SetSessionRecord(false);
                Refresh();
                return;
            }
            if (core.Recording)
            {
                core.Recording = false;
                Refresh();
                return;
            }

            string active = ActiveViewName?.Invoke();
            if ((active == "Arrangement" || active == "Sequence") && takes != null && core.SongCore?.Machines.Any(m => takes.IsArmed(m)) == true)
            {
                takes.Start(core.Looping && takes.LoopTakes);
                Refresh();
                return;
            }
            if (active == "Session" && core.SessionLayout is { } layout && core.SongCore?.Machines.Any(m => layout.IsMachineArmed(m)) == true)
            {
                layout.SetSessionRecord(true, Views.StudioSelection.For(core).Scene ?? 0);
                Refresh();
                return;
            }
            core.Recording = true;
            Refresh();
        }

        bool InArrangement => ActiveViewName?.Invoke() is "Arrangement" or "Sequence";

        /// <summary>Whether what is played joins the clips: the Arrangement's Overdub there, Session Record everywhere else.</summary>
        public bool OverdubOn => InArrangement ? Core?.Arrangement?.Takes.Overdub == true : Core?.SessionLayout?.IsSessionRecording == true;

        public void ToggleOverdub()
        {
            if (Core is not { } core) return;
            if (InArrangement) { if (core.Arrangement?.Takes is { } takes) takes.Overdub = !takes.Overdub; }
            else core.SessionLayout?.SetSessionRecord(!core.SessionLayout.IsSessionRecording, Views.StudioSelection.For(core).Scene ?? 0);
            Refresh();
        }

        /// <summary>#372: how Record records, on the button's right click: the Arrangement's Loop Recording and Overdub.</summary>
        ContextMenu RecordMenu()
        {
            var menu = new ContextMenu();
            var loops = new MenuItem { Header = "Loop Recording: Each Pass a Take", ToggleType = MenuItemToggleType.CheckBox };
            var over = new MenuItem { Header = "Overdub", ToggleType = MenuItemToggleType.CheckBox };
            ToolTip.SetTip(loops, "While the song loops, each pass of a recording in the Arrangement is a take on a take lane; Shift-drag or C on a take comps it onto the main lane");
            ToolTip.SetTip(over, StudioKeymap.Tip("transport.overdub"));
            loops.Click += (s, e) => { if (Core?.Arrangement?.Takes is { } takes) takes.LoopTakes = !takes.LoopTakes; };
            over.Click += (s, e) => ToggleOverdub();
            menu.Items.Add(loops);
            menu.Items.Add(over);
            menu.Items.Add(new Separator());
            var moves = new MenuItem { Header = "What Moves This…" };
            moves.Click += (s, e) => (TopLevel.GetTopLevel(this) as MainWindow)?.MapLayer?.Open(record);
            menu.Items.Add(moves);
            menu.Opened += (s, e) =>
            {
                loops.IsChecked = Core?.Arrangement?.Takes.LoopTakes == true;
                over.IsChecked = OverdubOn;
            };
            return menu;
        }

        /// <summary>What was played lately on armed tracks becomes a clip, from the selected scene on.</summary>
        public void Capture()
        {
            if (Core is { } core) core.SessionLayout?.CaptureMidi(Views.StudioSelection.For(core).Scene ?? 0);
        }

        public void ToggleLoop()
        {
            if (Core != null) TransportEdits.SetLooping(Core, !Core.Looping);
        }

        /// <summary>The metronome (the session's click on every beat, heard and never recorded).</summary>
        public bool MetronomeOn => Core?.SessionLayout?.Document?.Metronome == true;

        public void SetMetronome(bool on) => Core?.SessionLayout?.SetMetronome(on);

        public void ToggleMetronome() => SetMetronome(!MetronomeOn);

        /// <summary>Go to Start: the song position to its start (the loop start when looping), playing or not.</summary>
        public void GoToStart()
        {
            var core = Core;
            if (core?.SongCore == null) return;
            core.SongCore.PlayPosition = core.Looping ? core.SongCore.LoopStart : 0;
        }

        /// <summary>Whether anything records now: pattern Record, Session record, or Arrangement take recording.</summary>
        public bool Recording => Core is { } c && (c.Recording || c.SessionLayout?.IsSessionRecording == true || c.Arrangement?.Takes.IsRecording == true);

        bool clockKnown;
        (int, int, double, long, long, long, int) lastClock;

        /// <summary>The transport's state now (the main window calls it ten times a second).</summary>
        public void Refresh()
        {
            var core = Core;
            if (core == null) return;
            MidiFocus.Refresh();
            midiLight.Fill = MidiFocus.Active ? StudioTokens.PlayBrush : StudioTokens.ControlTrackBrush;
            Tracks.Refresh();
            updating = true;
            try
            {
                play.Classes.Set("accent", core.PlayRequested);
                record.IsChecked = Recording;
                overdub.IsChecked = OverdubOn;
                loop.IsChecked = core.Looping;
                metronome.IsChecked = MetronomeOn;
                if (!bpm.Busy) bpm.Value = core.BPM;
                int beatsPerBar = Math.Max(1, core.SessionCore?.BeatsPerBar ?? 4);
                if (!signature.IsDropDownOpen && signature.SelectedIndex != Math.Min(beatsPerBar, 12) - 1) signature.SelectedIndex = Math.Min(beatsPerBar, 12) - 1;
                // UI-32: the clock's texts are made again only when a figure of them has moved (idle, none has).
                var session = core.SessionCore;
                var clockKey = (core.SongCore.PlayPosition, core.TPB, core.BPM, session?.Clock ?? -1L, session?.GridOrigin ?? 0L, session?.GridOriginBar ?? 0L, session?.BeatsPerBar ?? 4);
                if (!clockKnown || clockKey != lastClock)
                {
                    position.Text = PositionOf(core);
                    minutes.Text = TimeText.Clock(core.SongCore.PlayPosition, core.TPB, core.BPM);
                    lastClock = clockKey;
                    clockKnown = true;
                }
                meter.Refresh();
            }
            finally
            {
                updating = false;
            }
        }

        /// <summary>
        /// Where the music is as bar.beat.tick: the Session View's clock while it plays (bars count on from where a scene last changed the time
        /// signature, 0.5), else the song position. What the Session View's own bar showed before there was one transport.
        /// </summary>
        internal static string PositionOf(ReBuzzCore core)
        {
            int tpb = Math.Max(1, core.TPB);
            var session = core.SessionCore;
            long clock = session?.Clock ?? -1;
            if (session == null || clock < 0) return TimeText.Position(core.SongCore.PlayPosition, tpb, session?.BeatsPerBar ?? 4);
            int bpb = Math.Max(1, session.BeatsPerBar);
            long rel = clock - session.GridOrigin, originBar = session.GridOriginBar;
            if (rel < 0) { rel = clock; originBar = 0; }
            return $"{originBar + rel / (tpb * bpb) + 1}.{rel / tpb % bpb + 1}.{rel % tpb + 1}";
        }

        /// <summary>The position's text now (for tests).</summary>
        public string PositionText => position.Text;

        /// <summary>The minutes and seconds (tests).</summary>
        public string MinutesText => minutes.Text;

        /// <summary>The tempo's field, the time signature's box and the Tap button (tests).</summary>
        internal TempoField Tempo => bpm;
        internal ComboBox SignatureBox => signature;
        internal Button TapButton => tap;

        /// <summary>The master meter, clip indicator and limiting lamp.</summary>
        public MasterMeter Meter => meter;

        internal Button PlayButton => play;
        internal Button StopButton => stop;
        internal ToggleButton RecordButton => record;
        internal ToggleButton LoopButton => loop;
        internal ToggleButton MetronomeButton => metronome;
        internal ToggleButton OverdubButton => overdub;
        internal Button CaptureButton => capture;
        internal Button ClockButton => clock;
    }
}
