// Fork (docs/specs/studio-mvp.md S6): the Modern Pattern Editor's view on Avalonia, a port of
// ClipEditor.xaml: its toolbar (play the clip, new/clone/delete clip, beats, tracks, wave,
// base octave, the keyboard mapping's root note, mapping, steps down and right, MIDI edit and
// velocity, play notes, zoom, help), the clip grid (ClipGrid) and the status bar. The engine
// gets it from the machine (ClipEditorControl) and the studio's Clip tab shows it.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using BuzzGUI.Common;
using BuzzGUI.Interfaces;
using Avalonia.LogicalTree;
using System.ComponentModel;
using Control = Avalonia.Controls.Control;

namespace WDE.ModernPatternEditor.AvaloniaView
{
    // Avalonia's, not the portable editor's stand-in (PortableShims.cs).
    using Color = Avalonia.Media.Color;

    public sealed class ClipEditorView : UserControl, IDisposable
    {
        readonly ClipEditor editor;
        readonly ClipGridView grid;
        readonly StackPanel toolbar = new StackPanel { Spacing = 4 };
        readonly TextBlock status1 = StatusText(100), status2 = StatusText(150), status3 = StatusText(double.NaN);
        readonly Border help;
        readonly ScrollViewer helpScroller;
        bool hosted;

        // Fork: Space plays and stops the song (the studio's window has it); Shift+Space this clip, from the cursor.
        readonly ToggleButton playButton = SmallToggle("▶", "Play/Stop Clip", "Shift+Space", "from the cursor");
        readonly NumberBox beatsBox = new NumberBox(1, 8192, "Beats");
        readonly NumberBox tracksBox = new NumberBox(0, 128, "Tracks");
        readonly ComboBox waveBox = new ComboBox { Width = 140, VerticalAlignment = VerticalAlignment.Center };
        readonly ComboBox octaveBox = new ComboBox { Width = 64, VerticalAlignment = VerticalAlignment.Center, ItemsSource = Enumerable.Range(0, 10).ToArray() };
        readonly ToggleButton mappingToggle = SmallToggle("Keyboard", "Show Keyboard Mapping");
        readonly ComboBox rootBox = new ComboBox { Width = 64, VerticalAlignment = VerticalAlignment.Center };
        readonly ComboBox mappingBox = new ComboBox { Width = 130, VerticalAlignment = VerticalAlignment.Center };
        readonly NumberBox downBox = new NumberBox(0, 32, "Steps down when editing");
        readonly NumberBox rightBox = new NumberBox(0, 32, "Steps right when editing");
        readonly CheckBox midiEditBox = new CheckBox { Content = "MIDI Edit", VerticalAlignment = VerticalAlignment.Center };
        readonly CheckBox midiVelocityBox = new CheckBox { Content = "MIDI Velocity", VerticalAlignment = VerticalAlignment.Center };
        readonly ToggleButton playNotesToggle = SmallToggle("Play Notes", "Play Notes", "Alt+N");
        // Fork (UX20): the zoom is a combo like the others (the theme's slider is 32 points high, a toolbar row 24): 100 % to 300 % in steps of 10.
        readonly ComboBox zoom = new ComboBox { Width = 84, VerticalAlignment = VerticalAlignment.Center, ItemsSource = Enumerable.Range(0, 21).Select(i => (100 + i * 10) + "%").ToArray() };
        readonly ToggleButton helpToggle = SmallToggle("Help", "Show Help", "F1");
        readonly Control[] mappingControls;

        // Fork (ux-overhaul.md P3c): the empty automation columns' control, the value base, centred scrolling.
        readonly Button automationButton = KeepFocus(new Button { Content = "+ Automation", VerticalAlignment = VerticalAlignment.Center });
        readonly ToggleButton hexToggle = SmallToggle("Hex", "Show and type values in hex, as Buzz does (Preferences > General > Pattern values)");
        readonly ToggleButton centreToggle = SmallToggle("Center", "Keep the cursor row in the middle of the view (the play row while it plays)");
        // Fork (daw-modes.md AR3): the MIDI column's notes as lanes of their own.
        readonly ToggleButton notesToggle = SmallToggle("Notes", "Show the Notes lanes: the notes of the clip's MIDI column, which the engine plays, as rows (shown by themselves when it has notes)");
        readonly TextBox automationFilter = new TextBox { Watermark = "Filter parameters", Width = 240 };
        readonly ListBox automationList = new ListBox { Width = 240, MaxHeight = 320 };
        readonly Button automationAll = new Button { Content = "Show all", Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
        readonly TextBlock emptyHint = new TextBlock
        {
            Text = "No columns to show yet.\nUse + Automation above to pick the parameters this clip should show.",
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = ClipTheme.StatusText,
            FontSize = 13,
            IsHitTestVisible = false,
            IsVisible = false,
        };

        MachineVM machine;
        ClipVM clip;
        bool updating;

        /// <summary>The grid (for tests and for the studio's focus).</summary>
        public ClipGridView TrackerGrid => grid;

        public ClipEditor Editor => editor;

        /// <summary>The editor's undo stack and clipboard commands, for the studio's Edit menu.</summary>
        public IEditContext EditContext => editor.EditContext;

        public ClipEditorView(ClipEditor editor)
        {
            this.editor = editor;
            grid = new ClipGridView(editor);
            Background = ClipTheme.Background;
            Focusable = false;

            var create = SmallButton("New", "Create Clip", "Ctrl+Return", editor.CreateClipCommand);
            var clone = SmallButton("Clone", "Clone Clip", "Ctrl+Shift+Return", editor.CloneClipCommand);
            var delete = SmallButton("Delete", "Delete Clip", "Ctrl+Del", editor.DeleteClipCommand);
            mappingControls = new Control[] { rootBox, mappingBox, Label("Down:"), downBox, Label("Right:"), rightBox, midiEditBox, midiVelocityBox };
            // Fork (UX20, PA-4): two rows at most. The first is the clip (play, new, clone, delete, its beats and tracks, the wave and
            // the keyboard's octave); the second is how it is shown and played, then the keyboard mapping when it is on (about 1200 points wide with the mapping,
            // 900 without; a narrower window wraps the row).
            var firstRow = Row(playButton, create, clone, delete,
                Label("Beats:"), beatsBox, Label("Tracks:"), tracksBox, Label("Wave:"), waveBox,
                Label("Base Octave:"), octaveBox);
            var secondRow = Row(automationButton, hexToggle, centreToggle, notesToggle, playNotesToggle, Label("Zoom:"), zoom, mappingToggle);
            foreach (var c in mappingControls) secondRow.Children.Add(c);
            ToolTip.SetTip(automationButton, "Show columns for parameters this clip has no data for");
            automationButton.Flyout = MakeAutomationFlyout();

            var firstLine = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(helpToggle, Dock.Right);
            helpToggle.Margin = new Thickness(8, 0, 0, 0);
            firstLine.Children.Add(helpToggle);
            firstLine.Children.Add(firstRow);
            toolbar.Children.Add(firstLine);
            toolbar.Children.Add(secondRow);
            Avalonia.Input.KeyboardNavigation.SetTabIndex(firstRow, 0);
            Avalonia.Input.KeyboardNavigation.SetTabIndex(secondRow, 1);
            Avalonia.Input.KeyboardNavigation.SetTabIndex(helpToggle, 2);
            var bar = new Border
            {
                Background = ClipTheme.ToolbarBackground,
                BorderBrush = ClipTheme.ElementBorder,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(8, 3),
                Child = toolbar,
            };

            var statusBar = new DockPanel { Height = 16, Background = ClipTheme.ToolbarBackground, LastChildFill = true };
            var s1 = new Border { Child = status1, BorderBrush = ClipTheme.ElementBorder, BorderThickness = new Thickness(0, 0, 1, 0) };
            var s2 = new Border { Child = status2, BorderBrush = ClipTheme.ElementBorder, BorderThickness = new Thickness(0, 0, 1, 0) };
            DockPanel.SetDock(s1, Dock.Left);
            DockPanel.SetDock(s2, Dock.Left);
            statusBar.Children.Add(s1);
            statusBar.Children.Add(s2);
            statusBar.Children.Add(status3);

            help = new Border
            {
                Width = 360,
                Margin = new Thickness(0, 4, 4, 4),
                Background = ClipTheme.ElementBackground,
                BorderBrush = ClipTheme.ElementBorder,
                BorderThickness = new Thickness(1),
                IsVisible = false,
            };
            helpScroller = new ScrollViewer();
            help.Child = helpScroller;
            ApplyHost();
            AttachedToVisualTree += (s, e) => ApplyHost();      // the studio's host may have come after this view was made

            var main = new DockPanel();
            DockPanel.SetDock(bar, Dock.Top);
            DockPanel.SetDock(statusBar, Dock.Bottom);
            DockPanel.SetDock(help, Dock.Right);
            main.Children.Add(bar);
            main.Children.Add(statusBar);
            main.Children.Add(help);
            main.Children.Add(new Panel { Children = { grid, emptyHint } });
            Content = main;

            Wire();
            editor.PropertyChanged += Editor_PropertyChanged;
            editor.Activated += () => Dispatcher.UIThread.Post(() => grid.FocusGrid());
            editor.Control.PropertiesRequested += () => _ = ClipPropertiesDialog.Show(this, editor);
            editor.Control.ViewRequest += request =>
            {
                switch (request)
                {
                    case "BaseOctave": octaveBox.IsDropDownOpen = true; break;
                    case "RootNote": rootBox.IsDropDownOpen = true; break;
                    case "KeyboardMapping": mappingBox.IsDropDownOpen = true; break;
                }
            };
            // Fork (ux-overhaul.md §3.5): the base octave as Preferences name notes (Buzz's 4 is 2 when C3 is 60).
            octaveBox.ItemTemplate = new FuncDataTemplate<int>((o, _) => new TextBlock { Text = NoteNames.Octave(o).ToString(System.Globalization.CultureInfo.InvariantCulture) });
            NoteNames.Changed += OnNoteNames;
            ValueDisplay.Changed += OnValueDisplay;
            hexToggle.IsCheckedChanged += (s, e) =>
            {
                if (updating) return;
                var to = hexToggle.IsChecked == true ? ValueBase.Hex : ValueBase.Decimal;
                // Through the settings, so that Preferences shows it and it is saved; the value itself where there are none.
                if (Global.GeneralSettings != null) Global.GeneralSettings.Set(nameof(Global.GeneralSettings.ClipValues), to.ToString());
                else ValueDisplay.Base = to;
            };
            centreToggle.IsCheckedChanged += (s, e) =>
            {
                if (updating) return;
                ClipEditor.Settings.Set("CenteredScrolling", centreToggle.IsChecked == true);
            };
            notesToggle.IsCheckedChanged += (s, e) =>
            {
                if (updating || clip == null) return;
                clip.ShowNoteLanes = notesToggle.IsChecked == true;
            };
            Follow(editor.SelectedMachine);
            UpdateAll();
        }

        /// <summary>Preferences name notes another way: the base octaves again (the grid draws its notes again itself).</summary>
        void OnNoteNames() => Dispatcher.UIThread.Post(() =>
        {
            updating = true;
            try { octaveBox.ItemsSource = Enumerable.Range(0, 10).ToArray(); }
            finally { updating = false; }
            UpdateAll();
        });

        /// <summary>The base octaves as the list shows them, for tests.</summary>
        public IEnumerable<string> OctaveTexts => octaveBox.Items.OfType<int>().Select(o => NoteNames.Octave(o).ToString(System.Globalization.CultureInfo.InvariantCulture));

        /// <summary>Preferences (or the Hex toggle) changed the value base: the toggle follows (the grid lays out again itself).</summary>
        void OnValueDisplay() => Dispatcher.UIThread.Post(UpdateAll);

        /// <summary>The + Automation menu: the parameters whose columns are hidden, filtered by what is typed; a click shows its columns.</summary>
        Flyout MakeAutomationFlyout()
        {
            automationList.ItemTemplate = new FuncDataTemplate<HiddenColumn>((h, _) => new TextBlock { Text = h.Name + "   " + h.Group, FontSize = 12 });
            automationFilter.TextChanged += (s, e) => FillAutomation();
            automationList.SelectionChanged += (s, e) =>
            {
                if (automationList.SelectedItem is HiddenColumn h && clip != null)
                {
                    clip.RevealColumns(new[] { h.Parameter });
                    FillAutomation();
                    Dispatcher.UIThread.Post(() => grid.FocusGrid());
                }
            };
            automationAll.Click += (s, e) =>
            {
                if (clip == null) return;
                clip.RevealColumns(FilteredAutomation().Select(h => h.Parameter).ToArray());
                FillAutomation();
                Dispatcher.UIThread.Post(() => grid.FocusGrid());
            };
            var panel = new StackPanel { Spacing = 4, Children = { automationFilter, automationList, automationAll } };
            var flyout = new Flyout { Content = panel, Placement = PlacementMode.BottomEdgeAlignedLeft };
            flyout.Opening += (s, e) => { automationFilter.Text = ""; FillAutomation(); };
            return flyout;
        }

        IEnumerable<HiddenColumn> FilteredAutomation()
        {
            var all = clip?.HiddenColumns ?? (IReadOnlyList<HiddenColumn>)Array.Empty<HiddenColumn>();
            var f = automationFilter.Text?.Trim();
            return string.IsNullOrEmpty(f) ? all : all.Where(h => h.Name.Contains(f, StringComparison.OrdinalIgnoreCase));
        }

        void FillAutomation()
        {
            automationList.ItemsSource = FilteredAutomation().ToList();
            automationList.SelectedItem = null;
            automationAll.IsEnabled = automationList.ItemCount > 0;
            automationAll.Content = automationList.ItemCount > 0 ? "Show all " + automationList.ItemCount : "Show all";
        }

        /// <summary>The hidden columns' parameter names, as + Automation lists them (for tests).</summary>
        public IReadOnlyList<string> AutomationChoices => (clip?.HiddenColumns ?? (IReadOnlyList<HiddenColumn>)Array.Empty<HiddenColumn>()).Select(h => h.Name).ToList();

        /// <summary>Shows a hidden column by its parameter's name, as picking it in + Automation does (for tests).</summary>
        public bool ShowAutomation(string parameter)
        {
            var found = clip?.HiddenColumns.Where(h => h.Name == parameter).Select(h => h.Parameter).ToArray();
            if (found == null || found.Length == 0) return false;
            clip.RevealColumns(found);
            return true;
        }

        /// <summary>Shows every hidden column at once ("Show all" in + Automation).</summary>
        public void ShowAllAutomation()
        {
            if (clip?.HiddenColumns is { Count: > 0 } hidden) clip.RevealColumns(hidden.Select(h => h.Parameter).ToArray());
        }

        /// <summary>The + Automation control and the other toggles, for tests.</summary>
        public Button AutomationButton => automationButton;
        public ToggleButton HexToggle => hexToggle;
        public ToggleButton CentreToggle => centreToggle;
        public ToggleButton NotesToggle => notesToggle;
        public bool EmptyHintShown => emptyHint.IsVisible;

        public void Dispose()
        {
            ValueDisplay.Changed -= OnValueDisplay;
            NoteNames.Changed -= OnNoteNames;
            editor.PropertyChanged -= Editor_PropertyChanged;
            Follow(null);
            grid.Release();
        }

        void Wire()
        {
            playButton.IsCheckedChanged += (s, e) =>
            {
                if (updating || clip?.Clip == null) return;
                clip.Clip.IsPlayingSolo = playButton.IsChecked == true;
            };
            beatsBox.Edited += v =>
            {
                if (updating || clip == null) return;
                clip.UndoableBeatCount = v;
            };
            tracksBox.Edited += v =>
            {
                if (updating || machine == null) return;
                machine.UndoableTrackCount = v;
            };
            waveBox.SelectionChanged += (s, e) =>
            {
                if (updating) return;
                editor.SelectedWave = waveBox.SelectedItem as WaveVM;
            };
            octaveBox.SelectionChanged += (s, e) =>
            {
                if (updating || machine?.Machine == null || octaveBox.SelectedItem is not int o) return;
                machine.Machine.BaseOctave = o;
            };
            mappingToggle.IsCheckedChanged += (s, e) => { if (!updating) editor.IsKeyboardMappingVisible = mappingToggle.IsChecked == true; };
            rootBox.ItemsSource = editor.RootNotes.ToArray();
            rootBox.SelectionChanged += (s, e) => { if (!updating && rootBox.SelectedIndex >= 0) editor.SelectedRootNote = rootBox.SelectedIndex; };
            mappingBox.ItemsSource = editor.KeyboardMappings?.Select(m => m.DisplayName).ToArray() ?? Array.Empty<string>();
            mappingBox.SelectionChanged += (s, e) =>
            {
                if (updating || editor.KeyboardMappings == null || mappingBox.SelectedIndex < 0) return;
                editor.SelectedKeyboardMapping = editor.KeyboardMappings.ElementAt(mappingBox.SelectedIndex);
            };
            downBox.Edited += v => { if (!updating) editor.SelectedStepsDown = v; };
            rightBox.Edited += v => { if (!updating) editor.SelectedStepsRight = v; };
            midiEditBox.IsCheckedChanged += (s, e) => { if (!updating) editor.MidiEdit = midiEditBox.IsChecked == true; };
            midiVelocityBox.IsCheckedChanged += (s, e) => { if (!updating) editor.MidiVelocity = midiVelocityBox.IsChecked == true; };
            playNotesToggle.IsCheckedChanged += (s, e) => { if (!updating) editor.PlayNotes = playNotesToggle.IsChecked == true; };
            zoom.SelectionChanged += (s, e) =>
            {
                if (updating || zoom.SelectedIndex < 0) return;
                editor.ScaleFactor = zoom.SelectedIndex;
                grid.Relayout();
            };
            helpToggle.IsCheckedChanged += (s, e) => { if (!updating) editor.IsHelpVisible = helpToggle.IsChecked == true; };
            ToolTip.SetTip(zoom, "Zoom");
            Avalonia.Automation.AutomationProperties.SetName(zoom, "Zoom");
        }

        void Editor_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "SelectedMachine")
                Follow(editor.SelectedMachine);
            Dispatcher.UIThread.Post(UpdateAll);
        }

        /// <summary>Follows the machine and the clip shown (WPF binds to SelectedMachine.SelectedClip).</summary>
        void Follow(MachineVM m)
        {
            if (machine != null)
            {
                machine.PropertyChanged -= Machine_PropertyChanged;
                if (machine.Machine != null) machine.Machine.PropertyChanged -= TargetMachine_PropertyChanged;
            }
            machine = m;
            if (machine != null)
            {
                machine.PropertyChanged += Machine_PropertyChanged;
                if (machine.Machine != null) machine.Machine.PropertyChanged += TargetMachine_PropertyChanged;
            }
            FollowClip(machine?.SelectedClip);
        }

        void FollowClip(ClipVM p)
        {
            if (clip != null)
            {
                clip.PropertyChanged -= Clip_PropertyChanged;
                if (clip.Clip != null) clip.Clip.PropertyChanged -= IClip_PropertyChanged;
            }
            clip = p;
            if (clip != null)
            {
                clip.PropertyChanged += Clip_PropertyChanged;
                if (clip.Clip != null) clip.Clip.PropertyChanged += IClip_PropertyChanged;
            }
        }

        void Machine_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "SelectedClip" || e.PropertyName == "Machine")
            {
                if (e.PropertyName == "Machine") Follow(machine);
                else FollowClip(machine.SelectedClip);
            }
            Dispatcher.UIThread.Post(UpdateAll);
        }

        void TargetMachine_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "BaseOctave" || e.PropertyName == "TrackCount")
                Dispatcher.UIThread.Post(UpdateAll);
        }

        void Clip_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "Clip") FollowClip(clip);
            if (e.PropertyName != "CursorPosition" && e.PropertyName != "Selection")
                Dispatcher.UIThread.Post(UpdateAll);
        }

        void IClip_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "IsPlayingSolo" || e.PropertyName == "Length")
                Dispatcher.UIThread.Post(UpdateAll);
        }

        /// <summary>The toolbar and status bar from the editor's state (WPF: their bindings).</summary>
        void UpdateAll()
        {
            updating = true;
            try
            {
                bool hasClip = clip?.Clip != null;
                playButton.IsEnabled = hasClip;
                playButton.IsChecked = hasClip && clip.Clip.IsPlayingSolo;
                beatsBox.IsEnabled = hasClip;
                if (hasClip) beatsBox.Value = clip.BeatCount;
                var m = machine?.Machine;
                tracksBox.IsEnabled = machine != null && m?.DLL != null && machine.CanChangeTrackCount;
                if (m?.DLL != null)
                {
                    tracksBox.SetRange(machine.MinTracks, Math.Max(machine.MinTracks, machine.MaxTracks));
                    tracksBox.Value = m.TrackCount;
                    octaveBox.SelectedItem = m.BaseOctave;
                }
                var waves = editor.Waves.ToList();
                if (!waveBox.Items.Cast<object>().SequenceEqual(waves))
                    waveBox.ItemsSource = waves;
                waveBox.DisplayMemberBinding = new Avalonia.Data.Binding("Name");
                waveBox.SelectedItem = editor.SelectedWave;
                mappingToggle.IsChecked = editor.IsKeyboardMappingVisible;
                foreach (var c in mappingControls) c.IsVisible = editor.IsKeyboardMappingVisible;
                rootBox.SelectedIndex = editor.SelectedRootNote;
                if (editor.KeyboardMappings != null && editor.SelectedKeyboardMapping != null)
                    mappingBox.SelectedIndex = editor.KeyboardMappings.ToList().IndexOf(editor.SelectedKeyboardMapping);
                downBox.Value = editor.SelectedStepsDown;
                rightBox.Value = editor.SelectedStepsRight;
                downBox.IsEnabled = rightBox.IsEnabled = midiEditBox.IsEnabled = midiVelocityBox.IsEnabled = hasClip;
                midiEditBox.IsChecked = editor.MidiEdit;
                midiVelocityBox.IsChecked = editor.MidiVelocity;
                playNotesToggle.IsChecked = editor.PlayNotes;
                zoom.SelectedIndex = Math.Clamp((int)Math.Round(editor.ScaleFactor), 0, 20);
                helpToggle.IsChecked = editor.IsHelpVisible;
                help.IsVisible = editor.IsHelpVisible;
                int hidden = clip?.HiddenColumns?.Count ?? 0;
                automationButton.IsEnabled = hasClip && hidden > 0;
                ToolTip.SetTip(automationButton, hidden > 0 ? "Show columns for the " + hidden + " parameters this clip has no data for" : "Every parameter's column is shown");
                hexToggle.IsChecked = ValueDisplay.IsHex;
                centreToggle.IsChecked = ClipEditor.Settings.CenteredScrolling;
                notesToggle.IsEnabled = hasClip;
                notesToggle.IsChecked = clip?.HasNoteLanes == true;
                emptyHint.IsVisible = hasClip && (clip.ColumnSets == null || clip.ColumnSets.Count == 0);
                status1.Text = editor.StatusBarItem1;
                status2.Text = editor.StatusBarItem2;
                status3.Text = editor.StatusBarItem3;
            }
            finally
            {
                updating = false;
            }
        }

        static TextBlock StatusText(double width) => new TextBlock
        {
            Width = width,
            Margin = new Thickness(4, 0),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = ClipTheme.StatusText,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        static TextBlock Label(string text) => new TextBlock
        {
            Text = text,
            Margin = new Thickness(4, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = ClipTheme.ColumnLabel,
            FontSize = 12,
        };

        /// <summary>One row of the toolbar: its controls side by side, 6 points apart (they wrap only in a window too narrow for them).</summary>
        static WrapPanel Row(params Control[] controls)
        {
            var row = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 4 };
            row.Children.AddRange(controls);
            return row;
        }

        /// <summary>
        /// A click with the pointer leaves the keyboard where it was (the grid's), as these buttons did when they took no focus at all;
        /// Tab reaches them now, and Enter or Space presses one and keeps the focus (the studio's StudioButtons.KeepFocus; this library
        /// can't reference the studio).
        /// </summary>
        static T KeepFocus<T>(T button) where T : Button
        {
            Avalonia.Input.IInputElement before = null;
            button.AddHandler(PointerPressedEvent, (s, e) => before = TopLevel.GetTopLevel(button)?.FocusManager?.GetFocusedElement(), Avalonia.Interactivity.RoutingStrategies.Tunnel);
            button.Click += (s, e) =>
            {
                var back = before;
                before = null;
                if (back is Control c && c != button && c.IsEffectivelyVisible && c.Focusable) c.Focus();
            };
            return button;
        }

        /// <summary>A toolbar button's name and its key, for its tip and its name for a screen reader: the key is written as the host writes keys.</summary>
        sealed record Named(string Name, string Keys, string Note = null);

        static string TipOf(Named n)
        {
            if (string.IsNullOrEmpty(n.Keys)) return n.Name;
            var host = BuzzGUI.Common.ClipEditorHost.Provider;
            string keys = n.Keys;
            if (host != null)
            {
                try { keys = host.KeyText(HostKeys(n.Keys)); }
                catch (ArgumentException) { }        // keys the host doesn't know are written as they are
            }
            return n.Name + " (" + keys + (n.Note != null ? ": " + n.Note : "") + ")";
        }

        /// <summary>"Ctrl+Return" as the keys of this editor, where the Command key acts as Ctrl on a Mac, written for the host ("Cmd+Return").</summary>
        static string HostKeys(string keys) => keys.Replace("Ctrl+", "Cmd+");

        static void Describe(Control c, string name, string keys, string note = null)
        {
            var named = new Named(name, keys, note);
            c.Tag = named;
            ToolTip.SetTip(c, TipOf(named));
            Avalonia.Automation.AutomationProperties.SetName(c, name);
        }

        static ToggleButton SmallToggle(string text, string name, string keys = null, string note = null)
        {
            var b = KeepFocus(new ToggleButton { Content = text, VerticalAlignment = VerticalAlignment.Center });
            Describe(b, name, keys, note);
            return b;
        }

        static Button SmallButton(string text, string name, string keys, System.Windows.Input.ICommand command)
        {
            var b = KeepFocus(new Button { Content = text, VerticalAlignment = VerticalAlignment.Center });
            Describe(b, name, keys);
            b.Click += (s, e) =>
            {
                if (command.CanExecute(null)) command.Execute(null);
            };
            return b;
        }

        /// <summary>
        /// The studio's host is there (it can come after this view was made: the view is made with the machine, the studio's window
        /// later): the colours, the studio's number fields, the tips' keys and the help panel are taken from it.
        /// </summary>
        void ApplyHost()
        {
            var host = BuzzGUI.Common.ClipEditorHost.Provider;
            if (hosted == (host != null) && helpScroller.Content != null) return;
            hosted = host != null;
            ClipTheme.Refresh();
            foreach (var box in new[] { beatsBox, tracksBox, downBox, rightBox }) box.Upgrade();
            foreach (var c in toolbar.GetLogicalDescendants().OfType<Control>().Where(c => c.Tag is Named))
                ToolTip.SetTip(c, TipOf((Named)c.Tag));
            helpScroller.Content = HelpText();
        }

        /// <summary>
        /// The keyboard commands (Help.xaml), as a table. Fork (ux-overhaul.md §4): the studio's Keyboard Shortcuts window
        /// lists them too (it finds this field by name: the studio doesn't reference the editor).
        /// </summary>
        internal static readonly string[][] KeyRows =
            {
                new[] { "F1", "Show/hide help" },
                new[] { "Ctrl+Z/Y, Shift+Ctrl+Z", "Undo/Redo", "Cmd+Z|Cmd+Y", "Cmd+Z|Shift+Cmd+Z|Cmd+Y" },
                new[] { "Ctrl+X/C/V", "Cut/Copy/Paste", "Cmd+X|Cmd+C|Cmd+V" },
                new[] { "+/- (numpad)", "Select clip" },
                new[] { "/ and * (numpad), Alt+B", "Select keyboard base octave", "Alt+B" },
                new[] { "Alt+R", "Select keyboard root note" },
                new[] { "Alt+Y", "Select keyboard mapping" },
                new[] { "Alt+N", "Toggle Play Notes" },
                new[] { "Return", "Switch to Arrangement" },
                new[] { "Space", "Play/stop the song" },
                new[] { "Shift+Space", "Play clip from cursor position / stop it" },
                new[] { "Ctrl+Return", "Create clip", "Cmd+Return" },
                new[] { "Ctrl+Shift+Return", "Clone clip", "Cmd+Shift+Return" },
                new[] { "Ctrl+Del", "Delete clip", "Cmd+Del" },
                new[] { "Ctrl+Backspace", "Clip properties", "Cmd+Backspace" },
                new[] { "Arrows/PageUp/PageDown/Home/End/(Shift+)Tab", "Move cursor (+shift selects)" },
                new[] { ". (period)", "Clear field under cursor" },
                new[] { "Z,S,X,D,C,… (note column)", "Enter notes at base octave" },
                new[] { "Q,2,W,3,E,… (note column)", "Enter notes at base octave + 1" },
                new[] { "1 (note column)", "Enter note off" },
                new[] { "4 (note column)", "Play cursor row (current track)" },
                new[] { "8 (note column)", "Play cursor row (all tracks)" },
                new[] { "Insert/Delete", "Insert/Delete row" },
                new[] { "Ctrl+Shift+Insert/Delete", "Insert/Delete column", "Cmd+Shift+Insert|Cmd+Shift+Del" },
                new[] { "Alt++ / Alt+-", "Add / remove a note column (chords): a note+velocity pair of the Notes lanes", "Alt+Plus|Alt+Minus" },
                new[] { "Ctrl+R", "Randomize", "Cmd+R" },
                new[] { "Alt+I", "Interpolate", "Alt+I" },
                new[] { "Ctrl+Shift+I", "Interpolate logarithmic", "Cmd+Shift+I" },
                new[] { "Alt+W", "Rotate forward", "Alt+W" },
                new[] { "Ctrl+Shift+W", "Rotate backwards", "Cmd+Shift+W" },
                new[] { "Ctrl+T", "Write machine state", "Cmd+T" },
                new[] { "Shift+Add/Subtract", "Shift values (transpose)", "Shift+Plus|Shift+Minus" },
                new[] { "Ctrl+Shift+Add/Subtract", "Shift values by +12/−12", "Cmd+Shift+Plus|Cmd+Shift+Minus" },
                new[] { "Alt+1,2,3,…", "Beat subdivision" },
                new[] { "Alt+Shift+1,2,3,…", "Beat subdivision + 10" },
                new[] { "Ctrl+1,2,3,… (numpad)", "Step down" },
                new[] { "Ctrl+Alt+1,2,3,… (numpad)", "Step right" },
            };

        /// <summary>
        /// The help panel's rows (UX20, A-012): the keys as the host writes them (a Mac's ⌘Z, not Ctrl+Z/Y), and on a Mac no row that only a
        /// numeric keypad can type (a Mac keyboard has none); a row that has another way keeps that way.
        /// </summary>
        internal static IEnumerable<string[]> HelpRows(bool mac, BuzzGUI.Common.IClipEditorHost host)
        {
            foreach (var row in KeyRows)
            {
                string keys = row[0];
                bool numpadOnly = keys.Contains("(numpad)");
                string hostSpec = mac && row.Length > 3 ? row[3] : row.Length > 2 ? row[2] : null;
                if (mac && numpadOnly)
                {
                    if (hostSpec == null) continue;
                    keys = host != null ? host.KeyText(hostSpec) : hostSpec;
                }
                else if (host != null && hostSpec != null && !numpadOnly)
                    keys = host.KeyText(hostSpec);
                else if (mac)
                    keys = keys.Replace("Ctrl+", "⌘").Replace("Shift+", "⇧").Replace("Alt+", "⌥");
                yield return new[] { keys, row[1] };
            }
        }

        /// <summary>The rows the help panel shows now, for tests.</summary>
        public IReadOnlyList<string[]> HelpTable => HelpRows(OperatingSystem.IsMacOS(), BuzzGUI.Common.ClipEditorHost.Provider).ToList();

        static Control HelpText()
        {
            var rows = HelpRows(OperatingSystem.IsMacOS(), BuzzGUI.Common.ClipEditorHost.Provider).ToList();
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,2*"), Margin = new Thickness(4) };
            var title = new TextBlock
            {
                Text = "Keyboard Commands",
                FontWeight = FontWeight.Bold,
                FontSize = 12,
                Foreground = ClipTheme.Text,
                Background = ClipTheme.HelpTitleBackground,
                Padding = new Thickness(6, 4),
            };
            Grid.SetColumnSpan(title, 2);
            g.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            g.Children.Add(title);
            int r = 1;
            foreach (var row in rows)
            {
                g.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                for (int c = 0; c < 2; c++)
                {
                    var t = new TextBlock { Text = row[c], FontSize = 12, Foreground = c == 0 ? ClipTheme.Text : ClipTheme.ColumnLabel, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6, 2) };
                    Grid.SetRow(t, r);
                    Grid.SetColumn(t, c);
                    g.Children.Add(t);
                }
                r++;
            }
            return g;
        }
    }

    /// <summary>
    /// A menu item's header (UX46, A-049): the label on the left and, in its own column at the right, its keys written as the host writes
    /// them (⇧⌘I on a Mac, Ctrl+Shift+I elsewhere), as the studio's other menus do. Without a host the keys are written as given.
    /// </summary>
    internal static class MenuRow
    {
        /// <summary>Keys as the host writes them ("Cmd+Shift+I"); a key the host has no name for ("Numpad +") as it is.</summary>
        public static string Keys(string keys)
        {
            var host = BuzzGUI.Common.ClipEditorHost.Provider;
            if (host == null) return keys.Replace("Cmd+", OperatingSystem.IsMacOS() ? "Cmd+" : "Ctrl+");
            try { return host.KeyText(keys); }
            catch (ArgumentException) { return keys; }
        }

        /// <summary>The header: a row with the label and the keys right-aligned. The item's Tag is the label (what tests look it up by).</summary>
        public static MenuItem Item(string label, string keys)
        {
            var item = new MenuItem { Tag = label };
            if (string.IsNullOrEmpty(keys))
            {
                item.Header = label;
                return item;
            }
            var hint = new TextBlock { Text = Keys(keys), Foreground = ClipTheme.ColumnLabel, Margin = new Thickness(24, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(hint, Dock.Right);
            item.Header = new DockPanel { LastChildFill = true, Children = { hint, new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center } } };
            return item;
        }
    }

    /// <summary>The grid's context menu (ClipControl.xaml): edits, undo, clipboard, selection, properties.</summary>
    internal static class ClipMenus
    {
        public static ContextMenu Create(ClipControl c)
        {
            var items = new List<(MenuItem, System.Windows.Input.ICommand)>();
            MenuItem Item(string header, System.Windows.Input.ICommand command, string keys)
            {
                var m = MenuRow.Item(header, keys);
                m.Click += (s, e) =>
                {
                    if (command.CanExecute(null)) command.Execute(null);
                };
                items.Add((m, command));
                return m;
            }

            var edit = new MenuItem { Header = "Edit" };
            edit.Items.Add(Item("Decrease", c.DecreaseCommand, "Numpad −"));
            edit.Items.Add(Item("Increase", c.IncreaseCommand, "Numpad +"));
            edit.Items.Add(Item("Interpolate (Linear)", c.InterpolateLinearCommand, "Alt+I"));
            edit.Items.Add(Item("Interpolate (Exponential)", c.InterpolateExpCommand, "Shift+Cmd+I"));
            edit.Items.Add(Item("Randomize", c.RandomizeCommand, "Cmd+R"));
            edit.Items.Add(Item("Rotate Forward", c.RotateCommandUp, "Alt+W"));
            edit.Items.Add(Item("Rotate Backward", c.RotateCommandDown, "Shift+Cmd+W"));
            edit.Items.Add(Item("Write State", c.WriteStateCommand, "Cmd+T"));
            edit.Items.Add(new Separator());
            edit.Items.Add(Item("Undo", c.UndoCommand, "Cmd+Z"));
            edit.Items.Add(Item("Redo", c.RedoCommand, OperatingSystem.IsMacOS() ? "Shift+Cmd+Z|Cmd+Y" : "Cmd+Y"));
            edit.Items.Add(new Separator());
            edit.Items.Add(Item("Cut", c.CutCommand, "Cmd+X"));
            edit.Items.Add(Item("Copy", c.CopyCommand, "Cmd+C"));
            edit.Items.Add(Item("Paste", c.PasteCommand, "Cmd+V"));

            var menu = new ContextMenu();
            menu.Items.Add(edit);
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Add Note Column", c.AddNoteColumnCommand, "Alt+Plus"));
            menu.Items.Add(Item("Remove Note Column", c.RemoveNoteColumnCommand, "Alt+Minus"));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Select All", c.SelectAllCommand, "Cmd+A"));
            menu.Items.Add(Item("Deselect All", c.UnselectCommand, "Cmd+U"));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Clip Properties…", c.PropertiesCommand, "Cmd+Backspace"));
            // The commands don't say when they can run (SimpleCommand off Windows); ask when the menu opens.
            menu.Opening += (s, e) =>
            {
                foreach (var (m, command) in items) m.IsEnabled = command.CanExecute(null);
            };
            return menu;
        }
    }

    /// <summary>
    /// A whole-number field of the toolbar (UX20, PA-2): the studio's number field when the host gives one (drag, wheel, type, small
    /// steppers), else a plain box of this library. It takes the studio's field when the host arrives after it was made.
    /// </summary>
    internal sealed class NumberBox : ContentControl
    {
        readonly string tip;
        int minimum, maximum, value;
        BuzzGUI.Common.IClipNumberField inner;
        bool fromHost;

        public NumberBox(int minimum, int maximum, string tip)
        {
            this.minimum = minimum;
            this.maximum = maximum;
            this.value = minimum;
            this.tip = tip;
            VerticalAlignment = VerticalAlignment.Center;
            Build();
        }

        /// <summary>The person chose a value.</summary>
        public event Action<int> Edited;

        public int Value
        {
            get => value;
            set
            {
                this.value = Math.Clamp(value, minimum, maximum);
                inner.Value = this.value;
            }
        }

        public void SetRange(int min, int max)
        {
            minimum = min;
            maximum = Math.Max(min, max);
            inner.SetRange(minimum, maximum);
            Value = value;
        }

        /// <summary>The tip the box shows.</summary>
        public string Tip => tip;

        /// <summary>Whether this is the studio's field.</summary>
        public bool IsStudioField => fromHost;

        public void Upgrade()
        {
            if (!fromHost && BuzzGUI.Common.ClipEditorHost.Provider != null) Build();
        }

        void Build()
        {
            var host = BuzzGUI.Common.ClipEditorHost.Provider;
            inner = host?.CreateNumberField(minimum, maximum, tip) ?? new PlainNumber(minimum, maximum, tip);
            fromHost = host != null;
            inner.Value = value;
            inner.ValueChanged += v =>
            {
                value = v;
                Edited?.Invoke(v);
            };
            Content = (Control)inner.Control;
            ToolTip.SetTip(this, tip);
        }
    }

    /// <summary>The number box of the library without the studio: a text box (type, Up and Down, the wheel).</summary>
    internal sealed class PlainNumber : BuzzGUI.Common.IClipNumberField
    {
        readonly TextBox box = new TextBox { Width = 64, MinHeight = 24, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        int minimum, maximum, value;

        public PlainNumber(int minimum, int maximum, string tip)
        {
            this.minimum = minimum;
            this.maximum = maximum;
            ToolTip.SetTip(box, tip);
            Avalonia.Automation.AutomationProperties.SetName(box, tip);
            box.LostFocus += (s, e) => Commit();
            box.KeyDown += (s, e) =>
            {
                if (e.Key == Avalonia.Input.Key.Enter) { Commit(); e.Handled = true; }
                else if (e.Key == Avalonia.Input.Key.Up) { Step(1); e.Handled = true; }
                else if (e.Key == Avalonia.Input.Key.Down) { Step(-1); e.Handled = true; }
            };
            box.PointerWheelChanged += (s, e) => { if (box.IsFocused) { Step(e.Delta.Y > 0 ? 1 : -1); e.Handled = true; } };
            Show();
        }

        public object Control => box;

        public int Value
        {
            get => value;
            set { this.value = Math.Clamp(value, minimum, maximum); Show(); }
        }

        public bool IsEnabled
        {
            get => box.IsEnabled;
            set => box.IsEnabled = value;
        }

        public void SetRange(int min, int max)
        {
            minimum = min;
            maximum = Math.Max(min, max);
            Value = value;
        }

        public event Action<int> ValueChanged;

        void Show() => box.Text = value.ToString(System.Globalization.CultureInfo.InvariantCulture);

        void Step(int by) => Choose(value + by);

        void Commit()
        {
            if (int.TryParse(box.Text?.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int v)) Choose(v);
            else Show();
        }

        void Choose(int v)
        {
            v = Math.Clamp(v, minimum, maximum);
            bool changed = v != value;
            value = v;
            Show();
            if (changed) ValueChanged?.Invoke(v);
        }
    }
}
