// Fork (docs/specs/ux-overhaul.md P3a): the inspector, the main window's panel on the right. It shows what is selected
// (StudioSelection, one for every view): a machine, a clip, or the song. The Session View's clip panel lives in it
// (the Clip and Scene sections), Song Notes are its Song tab. It collapses to a rail, remembers whether it is open and its
// width, and is the same in every main view.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Core.Session;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Shell.Design;
using ReBuzz.Studio.Views.Notes;
using ReBuzz.Studio.Views.Session;

namespace ReBuzz.Studio.Views.Inspector
{
    internal sealed class InspectorPanel : Border, SessionView.IInspectorLink
    {
        public const string SelectionTab = "Selection";
        public const string SongTab = "Song";
        public const string HistoryTabName = "History";

        // The settings (section "Studio"): whether it is open and its width. The tab is not kept: it opens on the selection.
        internal const string RegistrySection = "Studio";
        internal const string OpenKey = "InspectorOpen";
        internal const string WidthKey = "InspectorWidth";

        public const double DefaultWidth = 288;
        public const double MinPanelWidth = 240;
        public const double MaxPanelWidth = 560;
        public const double RailWidth = 28;

        readonly ReBuzzCore core;
        readonly IRegistryEx registry;
        readonly StudioSelection selection;
        readonly Action<string> showView;
        readonly SessionView session;
        readonly SessionView.ClipPanel clipCard;
        readonly SongNotesView notes;

        readonly Border grip;
        readonly Button selectionButton, songButton, historyButton, collapseButton, railButton, clipButton, notesButton, audioButton;
        readonly Grid frame;
        readonly DockPanel full;
        readonly Avalonia.Controls.Control rail;
        readonly Grid selectionPage;
        readonly ScrollViewer scroller;
        readonly Border fade;
        readonly StackPanel column, headBlock, machineHost;
        readonly SectionState sections;
        readonly InspectorSection detailsSection;
        bool arranged, clipFirst;
        readonly Avalonia.Controls.Control songPage;
        readonly HistoryTab historyPage;
        readonly TextBlock heading, subtitle, hint;
        readonly InspectorDevice device;
        readonly NoteChainSection noteChain;   // fork (NW1): the selected machine's note chain and note wires
        readonly WireOutputsSection wireOutputs;   // fork (docs/specs/multi-output.md): the From output picker of each wire from a several-output machine
        readonly MidiPageSection midiPage;      // fork (MM1): the selected track's MIDI page
        // Fork (docs/specs/neo-audio.md "Inputs and arm"): the Input section of a machine that can be armed.
        readonly StackPanel inputSection = new() { Margin = new Thickness(0, 6, 0, 0), IsVisible = false };
        IMachine inputFor;
        readonly Grid facts;
        // Explain (neo-learn.md §5.3): the focused control of a machine whose editor has Explain text.
        readonly Border explain;
        readonly TextBlock explainTitle, explainBadge, explainHow, explainSound;
        string lastExplain;

        bool open;
        double width;
        string tab;
        string lastFacts;
        bool disposed;

        /// <summary>The Input section: what the selected machine's tracks listen to (the same choosers as the other views), for a machine that can be armed.</summary>
        void ShowInput(IMachine machine)
        {
            var armable = machine != null && SessionLayout.CanArm(machine) ? machine : null;
            if (armable == inputFor) return;
            inputFor = armable;
            inputSection.Children.Clear();
            inputSection.IsVisible = armable != null;
            if (armable == null) return;
            inputSection.Children.Add(new InspectorSection("Input", "INPUT", new TrackInputView(core, armable, InputLayoutKind.Full), sections));
            AutomationProperties.SetName(inputSection, "Input");
        }

        internal Avalonia.Controls.Control InputSection => inputSection;

        /// <summary>The MIDI page of the selected track (MM1).</summary>
        internal MidiPageSection MidiPage => midiPage;
        internal NoteChainSection NoteChain => noteChain;

        internal WireOutputsSection WireOutputs => wireOutputs;

        public InspectorPanel(ReBuzzCore core, IRegistryEx registry, Action<string> showView, SessionView session, SongNotesView notes)
        {
            this.core = core;
            this.registry = registry;
            this.showView = showView;
            this.session = session;
            this.notes = notes;
            selection = StudioSelection.For(core);

            open = Read(OpenKey, true);
            width = Math.Clamp(Read(WidthKey, DefaultWidth), MinPanelWidth, MaxPanelWidth);
            tab = SelectionTab;

            Background = StudioTokens.SurfacePanelBrush;
            BorderBrush = StudioTokens.SurfaceBorderBrush;
            BorderThickness = new Thickness(1, 0, 0, 0);
            ClipToBounds = true;
            AutomationProperties.SetName(this, "Inspector");

            // The header: the two tabs and the collapse button.
            selectionButton = TabButton(SelectionTab);
            songButton = TabButton(SongTab);
            historyButton = TabButton(HistoryTabName);
            collapseButton = IconButton("›", "Hide the inspector", "Hide inspector", Close);
            DockPanel.SetDock(collapseButton, Dock.Right);
            var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { selectionButton, songButton, historyButton } };
            var header = new DockPanel { Margin = new Thickness(8, 8, 8, 8), LastChildFill = true, Children = { collapseButton, tabs } };
            DockPanel.SetDock(header, Dock.Top);

            // The Selection tab: what is selected, then the Session's Clip and Scene sections.
            heading = new TextBlock { FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = StudioTokens.TextPrimaryBrush, TextTrimming = TextTrimming.CharacterEllipsis };
            subtitle = new TextBlock { FontSize = 11, Foreground = StudioTokens.TextSecondaryBrush, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
            sections = new SectionState(registry);
            facts = new Grid { Margin = new Thickness(0, 2, 0, 0), ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            detailsSection = new InspectorSection("Details", "DETAILS", facts, sections);
            hint = new TextBlock { FontSize = 12, Foreground = StudioTokens.TextSecondaryBrush, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
            clipButton = ActionButton("Open in Tracker", "Edit this clip in the Tracker", () => showView("Clip"));
            notesButton = ActionButton("Song notes", "Write about the song: the Song tab", () => ShowTab(SongTab, focus: true));
            audioButton = ActionButton("Audio settings…", "Warp, tempo, pitch, gain, fades and warp markers of this audio clip: the detail panel's Audio page", () => ShowAudio?.Invoke());
            audioButton.IsVisible = false;
            explainTitle = new TextBlock { FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = StudioTokens.TextPrimaryBrush, TextWrapping = TextWrapping.Wrap };
            explainBadge = new TextBlock { FontSize = 11, Foreground = StudioTokens.AccentBrush, Margin = new Thickness(0, 2, 0, 0) };
            explainHow = new TextBlock { FontSize = 12, Foreground = StudioTokens.TextPrimaryBrush, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
            explainSound = new TextBlock { FontSize = 12, Foreground = StudioTokens.TextSecondaryBrush, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
            explain = new Border
            {
                Margin = new Thickness(0, 10, 0, 0),
                Padding = new Thickness(8),
                BorderBrush = StudioTokens.SurfaceBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                IsVisible = false,
                Child = new StackPanel { Children = { explainTitle, explainBadge, explainHow, explainSound } },
            };
            AutomationProperties.SetName(explain, "Explain");
            device = new InspectorDevice(core, sections);
            midiPage = new MidiPageSection(core, sections);
            noteChain = new NoteChainSection(core);
            wireOutputs = new WireOutputsSection(core);
            // UX18: one scrolling column. What was clicked comes first: the clip's or scene's section above the machine's, else below it.
            headBlock = new StackPanel { Children = { heading, subtitle } };
            machineHost = new StackPanel { Children = { detailsSection, device, inputSection, wireOutputs, noteChain, explain, hint, clipButton, audioButton, notesButton, midiPage } };
            column = new StackPanel { Margin = new Thickness(12, 0, 12, 8) };

            // The clip panel of the Session View moves in here (the view keeps working without a window around it).
            clipCard = session?.MoveClipPanelToInspector(this);
            if (clipCard != null) clipCard.Margin = new Thickness(0, 6, 0, 0);
            Arrange(clipFirst: false);

            scroller = new ScrollViewer
            {
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                Content = column,
            };
            // The cue that there is more below: a fade at the foot while the content runs past the panel.
            fade = new Border { Height = 28, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false, IsVisible = false };
            AutomationProperties.SetName(fade, "More below");
            scroller.ScrollChanged += (s, e) => UpdateFade();
            selectionPage = new Grid { Children = { scroller, fade } };

            songPage = notes;
            if (songPage != null) songPage.IsVisible = false;

            historyPage = new HistoryTab(core) { IsVisible = false };

            var pages = new Panel();
            pages.Children.Add(historyPage);
            pages.Children.Add(selectionPage);
            if (songPage != null) pages.Children.Add(songPage);

            full = new DockPanel { LastChildFill = true };
            full.Children.Add(header);
            full.Children.Add(pages);

            // Collapsed, a rail with the button that opens it again.
            railButton = IconButton("‹", "Show the inspector (" + Shell.Commands.StudioKeymap.Get("view.inspector").KeyLabel() + ")", "Show inspector", Open);
            railButton.Margin = new Thickness(2, 8, 2, 0);
            railButton.VerticalAlignment = VerticalAlignment.Top;
            rail = new Border { Child = railButton };

            // The grip on the left edge sizes it.
            grip = new Border { Width = 5, Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.SizeWestEast), HorizontalAlignment = HorizontalAlignment.Left };
            AutomationProperties.SetName(grip, "Resize inspector");
            grip.PointerPressed += GripPressed;
            grip.PointerMoved += GripMoved;
            grip.PointerReleased += GripReleased;

            frame = new Grid();
            frame.Children.Add(full);
            frame.Children.Add(rail);
            frame.Children.Add(grip);
            Child = frame;

            DockPanel.SetDock(this, Dock.Right);
            ApplyOpen();
            ApplyTab(focus: false);

            selection.Changed += OnSelectionChanged;
            if (core.SessionLayout != null) core.SessionLayout.Changed += OnLayoutChanged;
            Refresh();
        }

        // ------------------------------------------------------------------ the column

        /// <summary>Lays the Selection tab's sections out: the head, then the clip's section first or last.</summary>
        void Arrange(bool clipFirst)
        {
            if (arranged && clipFirst == this.clipFirst) return;
            arranged = true;
            this.clipFirst = clipFirst;
            column.Children.Clear();
            column.Children.Add(headBlock);
            if (clipFirst && clipCard != null) column.Children.Add(clipCard);
            column.Children.Add(machineHost);
            if (!clipFirst && clipCard != null) column.Children.Add(clipCard);
            // A new order starts from the top: the section that was clicked is the one in view.
            if (scroller != null) scroller.Offset = default;
        }

        void UpdateFade()
        {
            bool more = scroller.Extent.Height > scroller.Viewport.Height + 1 && scroller.Offset.Y < scroller.Extent.Height - scroller.Viewport.Height - 1;
            if (more)
            {
                var c = StudioTokens.SurfacePanel;
                fade.Background = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                    GradientStops = { new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 0), new GradientStop(c, 1) },
                };
            }
            fade.IsVisible = more;
        }

        /// <summary>Whether the fade at the foot is drawn: the content runs past the panel (tests).</summary>
        internal bool ShowsMoreBelow => fade.IsVisible;

        /// <summary>The scroller of the Selection tab (tests).</summary>
        internal ScrollViewer Scroller => scroller;

        /// <summary>The Selection tab's sections are in this order: true when the clip's or scene's comes before the machine's (tests).</summary>
        internal bool ClipSectionFirst => clipFirst;

        /// <summary>The Details section (the facts rows), collapsible (tests).</summary>
        internal InspectorSection Details => detailsSection;

        // ------------------------------------------------------------------ state

        /// <summary>The layout around it changed: the window fits the panels to its width.</summary>
        public event Action Changed;

        /// <summary>
        /// The room the window leaves it (a narrow window): less than its least width, it shows as the rail while it is open
        /// (the setting is unchanged), else it is as wide as the room if that is less than its width.
        /// </summary>
        public void Fit(double available)
        {
            if (available == fit) return;
            fit = available;
            ApplyOpen(notify: false);
        }

        double fit = double.PositiveInfinity;

        /// <summary>Open and squeezed into the rail by a narrow window.</summary>
        public bool IsSqueezed => open && fit < MinPanelWidth;

        /// <summary>The width it takes now.</summary>
        public double EffectiveWidth => open && !IsSqueezed ? Math.Min(width, fit) : RailWidth;

        /// <summary>Shown (as opposed to the rail only).</summary>
        public bool IsOpen => open;

        /// <summary>Shows the selected audio clip on the detail panel's Audio page (set by the window).</summary>
        public Action ShowAudio { get; set; }

        /// <summary>Whether the window shows the Session View now (its clips are the point there; set by the window).</summary>
        public Func<bool> SessionShown { get; set; }

        /// <summary>The tab shown: <see cref="SelectionTab"/> or <see cref="SongTab"/>.</summary>
        public string CurrentTab => tab;

        /// <summary>The width when open (a rail when closed); remembered.</summary>
        public double PanelWidth
        {
            get => width;
            set
            {
                value = Math.Clamp(value, MinPanelWidth, MaxPanelWidth);
                if (value == width) return;
                width = value;
                Write(WidthKey, width);
                ApplyOpen();
            }
        }

        public SongNotesView SongNotes => notes;
        public SessionView.ClipPanel ClipPanel => clipCard;

        // For tests: the controls, as a user would use them.
        internal Button SelectionTabButton => selectionButton;
        internal Button SongTabButton => songButton;
        internal Button HistoryTabButton => historyButton;
        internal HistoryTab History => historyPage;
        internal Button CollapseButton => collapseButton;
        internal Button RailButton => railButton;
        internal Button ClipButton => clipButton;
        internal Button NotesButton => notesButton;
        internal Avalonia.Controls.Control Grip => grip;
        internal string HeadingText => heading.Text;
        internal string SubtitleText => subtitle.Text;
        internal string HintText => hint.Text;

        /// <summary>The selected machine's macros and pinned parameters.</summary>
        internal InspectorDevice Device => device;

        /// <summary>The facts rows, as "label: value" (the clip panel's own sections are not among them).</summary>
        internal IReadOnlyList<(string Label, string Value)> Facts =>
            Enumerable.Range(0, facts.Children.Count / 2)
                .Select(i => (((TextBlock)facts.Children[2 * i]).Text, ((TextBlock)facts.Children[2 * i + 1]).Text)).ToList();

        public void Open()
        {
            ShowTab(SelectionTab);
            SetOpen(true);
        }

        public void Close() => SetOpen(false);

        public void Toggle() => SetOpen(!open);

        void SessionView.IInspectorLink.Toggle() => Toggle();
        void SessionView.IInspectorLink.Open() => Open();

        /// <summary>Opens the inspector on a tab (the Song tab with the editor focused: Song Notes).</summary>
        public void ShowTab(string name, bool focus = false)
        {
            tab = name == SongTab ? SongTab : name == HistoryTabName ? HistoryTabName : SelectionTab;
            SetOpen(true);
            ApplyTab(focus);
        }

        void SetOpen(bool value)
        {
            if (open == value) return;
            open = value;
            Write(OpenKey, open);
            ApplyOpen();
            session?.InspectorChanged();
            if (open) Refresh();
        }

        void ApplyOpen(bool notify = true)
        {
            bool shown = open && !IsSqueezed;
            full.IsVisible = shown;
            rail.IsVisible = !shown;
            grip.IsVisible = shown;
            Width = EffectiveWidth;
            if (notify) Changed?.Invoke();
        }

        void ApplyTab(bool focus)
        {
            bool song = tab == SongTab && songPage != null;
            bool history = tab == HistoryTabName;
            selectionPage.IsVisible = !song && !history;
            if (songPage != null) songPage.IsVisible = song;
            historyPage.IsVisible = history;
            Mark(selectionButton, !song && !history);
            Mark(songButton, song);
            Mark(historyButton, history);
            if (song && focus) Dispatcher.UIThread.Post(() => notes.Editor.Focus(), DispatcherPriority.Input);
        }

        T Read<T>(string key, T def)
        {
            try { return registry == null ? def : registry.Read(key, def, RegistrySection); }
            catch { return def; }
        }

        void Write<T>(string key, T value)
        {
            try { registry?.Write(key, value, RegistrySection); }
            catch { /* a setting that can't be saved is not worth a failed click */ }
        }

        // ------------------------------------------------------------------ the selection

        void OnSelectionChanged(object source) => Refresh();

        void OnLayoutChanged()
        {
            if (!open || disposed) return;
            clipCard?.Follow(ClipSlot(), force: true);
            Refresh();
        }

        /// <summary>The Session slot the selection is on: the machine's track, in the scene the selection has; null if none.</summary>
        internal (int Track, int Scene)? ClipSlot()
        {
            var layout = core.SessionLayout;
            var doc = layout?.Document;
            if (TrackOf(selection.Machine) is not { } track || doc == null || doc.Scenes.Count == 0) return null;
            int? scene = selection.Scene;
            if (selection.Clip is { } clip)
            {
                // A clip is a clip in a slot: the scene the selection has when the clip is there, else its first.
                if (scene is { } sc && sc < doc.Scenes.Count && doc.GetSlot(track, sc) == clip.Name) return (track, sc);
                for (int s = 0; s < doc.Scenes.Count; s++)
                    if (doc.GetSlot(track, s) == clip.Name) return (track, s);
                return null;
            }
            return scene is { } one ? (track, Math.Clamp(one, 0, doc.Scenes.Count - 1)) : null;
        }

        int? TrackOf(IMachine machine)
        {
            var layout = core.SessionLayout;
            if (machine == null || layout?.Document == null) return null;
            for (int t = 0; t < layout.TrackCount; t++)
                if (layout.SequenceOf(t)?.Machine == machine) return t;
            return null;
        }

        /// <summary>Brings the panel up to date with the selection and the song (the window's timer calls it).</summary>
        public void Refresh()
        {
            if (!open || disposed) return;
            var machine = selection.Machine;
            var clip = selection.Clip;
            int tpb = Math.Max(1, core.TPB);
            var rows = new List<(string, string)>();
            string title, sub;
            if (machine == null)
            {
                title = "Song";
                sub = core.SongCore.SongName == null ? "Untitled" : System.IO.Path.GetFileName(core.SongCore.SongName);
                rows.Add(("Tempo", $"{core.BPM} BPM"));
                rows.Add(("Ticks per beat", tpb.ToString()));
                rows.Add(("Machines", core.Song.Machines.Count(m => m.DLL?.Info?.Type != MachineType.Master).ToString()));
            }
            else
            {
                title = machine.Name;
                sub = TypeLabel(machine);
                rows.Add(("Type", machine.DLL?.Name ?? ""));
                rows.Add(("Clips", machine.Clips.Count.ToString()));
                rows.Add(("Wires", $"{machine.Inputs.Count} in, {machine.Outputs.Count} out"));
                if (machine.IsMuted) rows.Add(("State", machine.IsBypassed ? "Muted, bypassed" : "Muted"));
                else if (machine.IsBypassed) rows.Add(("State", "Bypassed"));
                if (clip != null)
                {
                    rows.Add(("Clip", clip.Name));
                    rows.Add(("Length", $"{clip.Length} ticks, {clip.Length / (double)tpb:0.##} beats"));
                    if (core.SessionLayout?.AudioOf(clip) is { } audio) AudioRows(rows, audio);
                }
            }

            string signature = title + "|" + sub + "|" + string.Join("|", rows.Select(r => r.Item1 + "=" + r.Item2)) + "|" + (machine == null);
            if (signature != lastFacts)
            {
                lastFacts = signature;
                heading.Text = title;
                subtitle.Text = sub;
                facts.Children.Clear();
                facts.RowDefinitions.Clear();
                for (int i = 0; i < rows.Count; i++)
                {
                    facts.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                    var label = new TextBlock { Text = rows[i].Item1, FontSize = 12, Foreground = StudioTokens.TextSecondaryBrush, Margin = new Thickness(0, 2, 12, 2) };
                    var value = new TextBlock { Text = rows[i].Item2, FontSize = 12, Foreground = StudioTokens.TextPrimaryBrush, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) };
                    Grid.SetRow(label, i);
                    Grid.SetRow(value, i);
                    Grid.SetColumn(value, 1);
                    facts.Children.Add(label);
                    facts.Children.Add(value);
                }
                hint.Text = machine == null ? "Select a machine or a clip in any view to see its settings here." : "";
                hint.IsVisible = machine == null;
                bool audioClip = clip != null && core.SessionLayout?.IsAudioClip(clip) == true;
                clipButton.IsVisible = clip != null && !audioClip;
                audioButton.IsVisible = audioClip;
                notesButton.IsVisible = machine == null;
            }

            device.Show(machine);
            ShowInput(machine);
            noteChain.Show(machine);
            wireOutputs.Show(machine);
            midiPage.Refresh();
            RefreshExplain(machine);

            if (clipCard != null)
            {
                bool hasTrack = TrackOf(machine) != null;
                // Only the cards the selection needs: a machine alone, in a view that isn't the Session's, has no clip to show.
                bool wanted = hasTrack && (clip != null || SessionShown?.Invoke() == true);
                // NA3: an audio clip that is not in a slot (an Arrangement clip) has no launch settings: its panel is the detail panel's Audio page.
                if (clip != null && core.SessionLayout?.IsAudioClip(clip) == true && ClipSlot() == null) wanted = false;
                clipCard.IsVisible = wanted;
                if (hasTrack) clipCard.Follow(ClipSlot());
                Arrange(clipCard.IsVisible && (clip != null || selection.Scene != null));
            }
            UpdateFade();
        }

        // The editor's strip changes with the pointer, not with the selection: the card follows it (4 times a second, while the panel is shown).
        DispatcherTimer explainTimer;

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            explainTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) =>
            {
                if (open && !disposed) RefreshExplain(selection.Machine);
            });
            explainTimer.Start();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            explainTimer?.Stop();
            base.OnDetachedFromVisualTree(e);
        }

        /// <summary>The Explain card: the control last focused in the machine's editor, as its strip shows it.</summary>
        void RefreshExplain(IMachine machine)
        {
            bool has = machine != null && ExplainBoard.IsRegistered(machine);
            var card = has ? ExplainBoard.Get(machine) : null;
            string signature = has ? (card == null ? "-" : $"{card.Name}|{card.Value}|{card.Source}|{card.How}|{card.Sound}") : null;
            if (signature == lastExplain) return;
            lastExplain = signature;
            explain.IsVisible = has;
            if (!has) return;
            explainTitle.Text = card == null ? "Explain" : $"{card.Name} · {card.Value}";
            explainBadge.Text = card == null ? "" : card.Source;
            explainBadge.IsVisible = card != null;
            explainHow.Text = card == null ? "Touch a control in the machine's window to see what it does." : "How  " + card.How;
            explainSound.Text = card == null ? "" : "Sound  " + card.Sound;
            explainSound.IsVisible = card != null;
        }

        /// <summary>
        /// What a machine is, in a word: the DLL's type, except that Neo Audio is typed as an effect (its Work has an input, for recording
        /// takes) though it is a generator, the audio tracks' source.
        /// </summary>
        internal static string TypeLabel(IMachine machine) =>
            machine.DLL?.Info?.Type switch
            {
                MachineType.Master => "Master",
                _ when ReBuzz.Core.Session.SessionLayout.IsClipPlayer(machine) => "Generator",
                MachineType.Generator => "Generator",
                MachineType.Effect => "Effect",
                _ => "Machine",
            };

        /// <summary>An audio clip's settings as facts: warp, tempo, pitch, gain, markers.</summary>
        static void AudioRows(List<(string, string)> rows, ReBuzz.Core.Session.SessionDocument.AudioSettings a)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            rows.Add(("Warp", a.Warp == "Beats" && a.Preserve != "Transients" ? $"Beats, {a.Preserve}" : a.Warp));
            rows.Add(("Tempo", a.Bpm.ToString("0.##", inv) + " BPM"));
            if (a.Transpose != 0 || a.Detune != 0) rows.Add(("Pitch", $"{a.Transpose:+0;-0;0} st, {a.Detune:+0;-0;0} ct"));
            if (a.GainDb != 0) rows.Add(("Gain", a.GainDb.ToString("+0.0#;-0.0#", inv) + " dB"));
            if ((a.Markers?.Count ?? 0) >= 2) rows.Add(("Warp markers", a.Markers.Count.ToString(inv)));
            if (a.Reverse) rows.Add(("Reverse", "on"));
        }

        /// <summary>The Explain card's lines (for tests): null when it is hidden.</summary>
        internal (string Title, string Badge, string How, string Sound)? ExplainCardText =>
            explain.IsVisible ? (explainTitle.Text, explainBadge.Text, explainHow.Text, explainSound.Text) : null;

        // ------------------------------------------------------------------ resizing

        double gripStart;

        void GripPressed(object sender, PointerPressedEventArgs e)
        {
            if (!e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;
            gripStart = width;
            e.Pointer.Capture(grip);
            e.Handled = true;
        }

        void GripMoved(object sender, PointerEventArgs e)
        {
            if (!ReferenceEquals(e.Pointer.Captured, grip) || Parent is not Visual parent) return;
            double x = e.GetPosition(parent).X;
            PanelWidth = (parent as Layoutable)?.Bounds.Width - x ?? width;
        }

        void GripReleased(object sender, PointerReleasedEventArgs e)
        {
            if (!ReferenceEquals(e.Pointer.Captured, grip)) return;
            e.Pointer.Capture(null);
            e.Handled = true;
        }

        // ------------------------------------------------------------------ parts

        Button TabButton(string name)
        {
            var b = StudioButtons.KeepFocus(new Button { Content = name, BorderThickness = new Thickness(1) });
            AutomationProperties.SetName(b, name);
            b.Click += (s, e) => ShowTab(name, focus: name == SongTab);
            return b;
        }

        static void Mark(Button b, bool on)
        {
            b.Background = on ? StudioTokens.SelectionFillBrush : Brushes.Transparent;
            b.BorderBrush = on ? StudioTokens.AccentBrush : Brushes.Transparent;
            b.Foreground = on ? StudioTokens.TextPrimaryBrush : StudioTokens.TextSecondaryBrush;
        }

        static Button IconButton(string glyph, string tip, string name, Action run)
        {
            var b = StudioButtons.KeepFocus(StudioButtons.Icon(new Button { Content = glyph }, name, tip));
            b.Click += (s, e) => run();
            return b;
        }

        static Button ActionButton(string text, string tip, Action run)
        {
            var b = StudioButtons.KeepFocus(new Button { Content = text, Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left });
            ToolTip.SetTip(b, tip);
            b.Click += (s, e) => run();
            return b;
        }

        /// <summary>The window closed: the selection and the layout no longer reach it.</summary>
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            selection.Changed -= OnSelectionChanged;
            historyPage.Dispose();
            midiPage.Detach();
            noteChain.Detach();
            if (core.SessionLayout != null) core.SessionLayout.Changed -= OnLayoutChanged;
        }
    }
    /// <summary>
    /// Fork (UX18): which of the inspector's sections the person folded, kept in the "Studio" settings (one entry per section) and, for a
    /// panel without settings (a test), in memory. A section nobody has folded or opened is in its default state.
    /// </summary>
    internal sealed class SectionState
    {
        const string KeyPrefix = "InspectorSection";
        readonly IRegistryEx registry;
        readonly Dictionary<string, bool> memory = new();

        public SectionState(IRegistryEx registry) => this.registry = registry;

        /// <summary>Open (true), folded (false), or null when it was never chosen.</summary>
        public bool? Get(string key)
        {
            if (memory.TryGetValue(key, out var value)) return value;
            try
            {
                if (registry == null) return null;
                int n = registry.Read(KeyPrefix + key, -1, InspectorPanel.RegistrySection);
                return n < 0 ? null : n != 0;
            }
            catch { return null; }
        }

        public void Set(string key, bool open)
        {
            memory[key] = open;
            try { registry?.Write(KeyPrefix + key, open ? 1 : 0, InspectorPanel.RegistrySection); }
            catch { /* a setting that can't be saved is not worth a failed click */ }
        }
    }

    /// <summary>
    /// Fork (UX18): a section of the inspector with a header that folds it (a chevron, the title in capitals, and a line of summary
    /// that stays when it is folded). The state is remembered (<see cref="SectionState"/>).
    /// </summary>
    internal sealed class InspectorSection : StackPanel
    {
        readonly string key;
        readonly string title;
        readonly SectionState state;
        readonly Avalonia.Controls.Control body;
        readonly Button header;
        readonly TextBlock chevron, titleBlock, summaryBlock;
        bool defaultOpen;

        public InspectorSection(string key, string title, Avalonia.Controls.Control body, SectionState state, bool defaultOpen = true)
        {
            this.key = key;
            this.title = title;
            this.body = body;
            this.state = state;
            this.defaultOpen = defaultOpen;
            chevron = new TextBlock { FontSize = StudioTokens.FontCaption, Foreground = StudioTokens.TextSecondaryBrush, Width = 14, VerticalAlignment = VerticalAlignment.Center };
            titleBlock = new TextBlock { Text = title, FontSize = StudioTokens.FontCaption, FontWeight = FontWeight.SemiBold, Foreground = StudioTokens.TextSecondaryBrush, VerticalAlignment = VerticalAlignment.Center };
            summaryBlock = new TextBlock { FontSize = StudioTokens.FontCaption, Foreground = StudioTokens.TextSecondaryBrush, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), IsVisible = false };
            var line = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(chevron, Dock.Left);
            DockPanel.SetDock(titleBlock, Dock.Left);
            line.Children.Add(chevron);
            line.Children.Add(titleBlock);
            line.Children.Add(summaryBlock);
            header = StudioButtons.KeepFocus(new Button
            {
                Content = line,
                Padding = new Thickness(0, 4),
                MinHeight = 24,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            });
            header.Classes.Add("ghost");
            header.Click += (s, e) => Expanded = !Expanded;
            Margin = new Thickness(0, 6, 0, 0);
            Children.Add(header);
            Children.Add(body);
            Apply();
        }

        /// <summary>Open now: the person's choice, else the section's default.</summary>
        public bool Expanded
        {
            get => state?.Get(key) ?? defaultOpen;
            set
            {
                state?.Set(key, value);
                Apply();
            }
        }

        /// <summary>The state a section nobody has folded or opened is in (it may follow the content: the MIDI page opens when a controller is open).</summary>
        public bool DefaultOpen
        {
            get => defaultOpen;
            set
            {
                if (defaultOpen == value) return;
                defaultOpen = value;
                Apply();
            }
        }

        /// <summary>A line after the title, for what the section holds (kept when it is folded).</summary>
        public string Summary
        {
            get => summaryBlock.Text;
            set
            {
                summaryBlock.Text = value;
                summaryBlock.IsVisible = !string.IsNullOrEmpty(value);
            }
        }

        internal Button Header => header;
        internal Avalonia.Controls.Control Body => body;

        void Apply()
        {
            bool open = Expanded;
            body.IsVisible = open;
            chevron.Text = open ? "▾" : "▸";
            AutomationProperties.SetName(header, (open ? "Fold " : "Unfold ") + title.ToLowerInvariant());
            ToolTip.SetTip(header, open ? "Fold this section" : "Unfold this section");
        }
    }
}
