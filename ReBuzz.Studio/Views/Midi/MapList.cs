// Fork (#374): "Everything Mapped" — the unified list docked at the right of MainWindow while Map mode is on
// (320 px wide; overlays the workspace when the window is under 1100 px wide). Replaces MidiBindingsWindow and
// ModulationMatrixWindow, combining MIDI controller links (track pages, global, legacy bindings), modulation links,
// one-click modulator mapping, Add by Name, and controller tools. Does zero work while hidden and detaches cleanly.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using BuzzGUI.Interfaces;
using ReBuzz.Agent;
using ReBuzz.Core;
using ReBuzz.FileOps;
using ReBuzz.Midi.Mapping;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Shell.Design;
using ReBuzz.Studio.Shell.Preferences;
using ReBuzz.Studio.Views.Device;
using AvControl = Avalonia.Controls.Control;

namespace ReBuzz.Studio.Views.Midi
{
    internal sealed class MapList : Border
    {
        public const double ListWidth = 320;
        public const double OverlayThreshold = 1100;

        /// <summary>One rendered link row in "Everything Mapped" (exposed for tests).</summary>
        internal sealed record RowView(
            MoveLink Link,
            Border Container,
            StudioNumberField LowOrDepth,
            StudioNumberField High,
            ToggleButton Polarity,
            Button RemoveButton);

        readonly ReBuzzCore core;
        readonly MapLayer layer;
        readonly MapMode mode;

        readonly ToggleButton midiChip = new ToggleButton { Content = "MIDI", IsChecked = true, FontSize = StudioTokens.FontCaption, Padding = new Thickness(8, 3) };
        readonly ToggleButton modChip = new ToggleButton { Content = "Modulation", IsChecked = true, FontSize = StudioTokens.FontCaption, Padding = new Thickness(8, 3) };
        readonly TextBox searchBox = new TextBox { PlaceholderText = "Search machine, parameter, source…", FontSize = StudioTokens.FontBody };
        readonly TextBlock countText = new TextBlock { FontSize = StudioTokens.FontCaption, Foreground = StudioTokens.TextSecondaryBrush, VerticalAlignment = VerticalAlignment.Center };

        readonly StackPanel rowsPanel = new StackPanel { Spacing = 4 };
        readonly TextBlock emptyText = new TextBlock
        {
            Text = "Nothing mapped yet. Click an outlined control, then move a knob on your controller or click a modulator below.",
            FontSize = StudioTokens.FontCaption,
            Foreground = StudioTokens.TextSecondaryBrush,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4),
        };

        readonly WrapPanel modulatorsPanel = new WrapPanel { Orientation = Orientation.Horizontal };
        readonly WrapPanel newModulatorsPanel = new WrapPanel { Orientation = Orientation.Horizontal };

        readonly ToggleButton addByNameToggle = new ToggleButton { Content = "Add by Name", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, FontSize = StudioTokens.FontCaption };
        readonly StackPanel addByNameBody = new StackPanel { Spacing = 6, IsVisible = false, Margin = new Thickness(0, 4, 0, 0) };
        readonly ComboBox sourceBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        readonly ComboBox machineBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        readonly ComboBox parameterBox = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        readonly Button addButton = new Button { Content = "+ Add", HorizontalAlignment = HorizontalAlignment.Right };
        readonly TextBlock messageText = new TextBlock { FontSize = StudioTokens.FontCaption, Foreground = StudioTokens.TextSecondaryBrush, TextWrapping = TextWrapping.Wrap };

        readonly Button controllerPageButton = new Button { Content = "Controller Page", FontSize = StudioTokens.FontCaption };
        readonly Button teachButton = new Button { Content = "Teach a Controller", FontSize = StudioTokens.FontCaption };
        readonly Button setupButton = new Button { Content = "Controller Setup…", FontSize = StudioTokens.FontCaption };
        readonly Button moreButton = new Button { Content = "⋯", FontSize = StudioTokens.FontBody };

        readonly List<RowView> rowViews = new();
        readonly List<Button> modulatorButtons = new();
        List<IModulator> sources = new();
        List<IMachine> machines = new();
        List<(IParameter Parameter, int Track, string Label)> paramChoices = new();

        string linkSignature = "\0";
        string modSignature = "\0";
        bool filling;
        bool detached;

        readonly Action onModChanged;
        readonly Action onReset;
        readonly Action<string> onOpenFile;
        readonly Action<FileEventType, string, object> onFileEvent;
        readonly Action<IMachine> onMachineChanged;
        ISong subscribedSong;
        ReBuzz.Core.Session.SessionLayout subscribedLayout;

        public MapList(ReBuzzCore core, MapLayer layer)
        {
            this.core = core;
            this.layer = layer;
            mode = layer.Mode;

            Width = ListWidth;
            IsVisible = false;
            Background = StudioTokens.SurfacePanelBrush;
            BorderBrush = StudioTokens.SurfaceBorderBrush;
            BorderThickness = new Thickness(1, 0, 0, 0);
            AutomationProperties.SetName(this, "Everything Mapped");

            // Filter bar
            AutomationProperties.SetName(midiChip, "Filter MIDI Links");
            ToolTip.SetTip(midiChip, "Show MIDI controller links");
            AutomationProperties.SetName(modChip, "Filter Modulation Links");
            ToolTip.SetTip(modChip, "Show modulation links");
            AutomationProperties.SetName(searchBox, "Search Mapped Links");
            ToolTip.SetTip(searchBox, "Filter by machine, parameter, controller, or modulator");

            midiChip.IsCheckedChanged += (s, e) => { if (!filling) { linkSignature = "\0"; Refresh(); } };
            modChip.IsCheckedChanged += (s, e) => { if (!filling) { linkSignature = "\0"; Refresh(); } };
            searchBox.PropertyChanged += (s, e) => { if (e.Property == TextBox.TextProperty && !filling) { linkSignature = "\0"; Refresh(); } };

            // Add by Name controls
            AutomationProperties.SetName(addByNameToggle, "Add by Name");
            ToolTip.SetTip(addByNameToggle, "Add a modulation link by choosing source, machine, and parameter");
            AutomationProperties.SetName(sourceBox, "Source");
            ToolTip.SetTip(sourceBox, "Choose the modulator source");
            AutomationProperties.SetName(machineBox, "Target Machine");
            ToolTip.SetTip(machineBox, "Choose the target machine");
            AutomationProperties.SetName(parameterBox, "Target Parameter");
            ToolTip.SetTip(parameterBox, "Choose the target parameter");
            AutomationProperties.SetName(addButton, "Add Modulation");
            ToolTip.SetTip(addButton, "Add the modulation link at 50% depth (one undo step)");

            addByNameToggle.IsCheckedChanged += (s, e) =>
            {
                bool open = addByNameToggle.IsChecked == true;
                addByNameBody.IsVisible = open;
                if (open) FillAddByName();
            };
            sourceBox.SelectionChanged += (s, e) => { if (!filling) UpdateAddEnabled(); };
            machineBox.SelectionChanged += (s, e) => { if (!filling) FillParameters(); };
            parameterBox.SelectionChanged += (s, e) => { if (!filling) UpdateAddEnabled(); };
            addButton.Click += (s, e) => AddNow();

            addByNameBody.Children.Add(LabeledField("Source", sourceBox));
            addByNameBody.Children.Add(LabeledField("Machine", machineBox));
            addByNameBody.Children.Add(LabeledField("Parameter", parameterBox));
            addByNameBody.Children.Add(addButton);

            // Bottom bar controls
            AutomationProperties.SetName(controllerPageButton, "Controller Page");
            ToolTip.SetTip(controllerPageButton, "Open the selected track's controller knob page");
            AutomationProperties.SetName(teachButton, "Teach a Controller");
            ToolTip.SetTip(teachButton, "Turn your controller's knobs in order to teach its knob group");
            AutomationProperties.SetName(setupButton, "Controller Setup");
            ToolTip.SetTip(setupButton, "Open Preferences on the Controllers page");
            StudioButtons.Icon(moreButton, "More Actions", "Clear all controller or modulation links");

            controllerPageButton.Click += (s, e) =>
                Inspector.MidiControllerPageWindow.Open(StudioHost.Current, TopLevel.GetTopLevel(this) as Window);
            teachButton.Click += (s, e) =>
            {
                var mm = core.MidiMapping;
                if (mm == null) return;
                if (mm.Listening is { Teach: true }) mm.FinishTeach();
                else mm.BeginTeach(null, mm.KnobCount);
                Refresh();
            };
            setupButton.Click += (s, e) =>
            {
                if (StudioHost.Current is { } host)
                    PreferencesWindow.Open(host, PreferencesWindow.ControllersPageName);
            };
            moreButton.Click += (s, e) => OpenMoreMenu();

            // Build layout
            var title = new TextBlock
            {
                Text = "Everything Mapped",
                FontSize = StudioTokens.FontTitle,
                FontWeight = FontWeight.SemiBold,
                Foreground = StudioTokens.TextPrimaryBrush,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var headRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            DockPanel.SetDock(countText, Dock.Right);
            headRow.Children.Add(countText);
            headRow.Children.Add(title);

            var chipRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 0, 0, 6) };
            chipRow.Children.Add(midiChip);
            chipRow.Children.Add(modChip);

            var header = new StackPanel { Margin = new Thickness(10, 10, 10, 6) };
            header.Children.Add(headRow);
            header.Children.Add(chipRow);
            header.Children.Add(searchBox);

            var scrollBody = new StackPanel { Spacing = 8, Margin = new Thickness(10, 4, 10, 10) };
            scrollBody.Children.Add(emptyText);
            scrollBody.Children.Add(rowsPanel);
            scrollBody.Children.Add(SeparatorLine());
            scrollBody.Children.Add(SectionHeading("Modulators"));
            scrollBody.Children.Add(modulatorsPanel);
            scrollBody.Children.Add(newModulatorsPanel);
            scrollBody.Children.Add(SeparatorLine());
            scrollBody.Children.Add(addByNameToggle);
            scrollBody.Children.Add(addByNameBody);
            scrollBody.Children.Add(messageText);

            var scroll = new ScrollViewer
            {
                Content = scrollBody,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            };

            var bottomButtons = new WrapPanel { Orientation = Orientation.Horizontal };
            foreach (var b in new[] { controllerPageButton, teachButton, setupButton })
            {
                b.Margin = new Thickness(0, 0, 4, 4);
                bottomButtons.Children.Add(b);
            }
            var bottomBar = new DockPanel { Margin = new Thickness(10, 6, 10, 8) };
            DockPanel.SetDock(moreButton, Dock.Right);
            bottomBar.Children.Add(moreButton);
            bottomBar.Children.Add(bottomButtons);
            var bottomFrame = new Border
            {
                Child = bottomBar,
                BorderBrush = StudioTokens.SurfaceBorderBrush,
                BorderThickness = new Thickness(0, 1, 0, 0),
            };

            var dock = new DockPanel();
            DockPanel.SetDock(header, Dock.Top);
            DockPanel.SetDock(bottomFrame, Dock.Bottom);
            dock.Children.Add(header);
            dock.Children.Add(bottomFrame);
            dock.Children.Add(scroll);
            Child = dock;

            // Events: only do UI work while visible; detach everything on Detach().
            onModChanged = () => Dispatcher.UIThread.Post(() => { if (!detached && IsVisible) { linkSignature = "\0"; modSignature = "\0"; Refresh(); } });
            onReset = () => Dispatcher.UIThread.Post(OnSongChanged, DispatcherPriority.Background);
            onOpenFile = _ => Dispatcher.UIThread.Post(OnSongChanged, DispatcherPriority.Background);
            onFileEvent = (type, _, _) =>
            {
                if (type is FileEventType.Open or FileEventType.Close)
                    Dispatcher.UIThread.Post(OnSongChanged, DispatcherPriority.Background);
            };
            onMachineChanged = _ => Dispatcher.UIThread.Post(() =>
            {
                if (detached || !IsVisible) return;
                linkSignature = "\0";
                modSignature = "\0";
                Refresh();
            });

            mode.Changed += OnModeChanged;
            ModulationBoard.Changed += onModChanged;
            BindEngine();
        }

        /// <summary>True when overlaid on top of the workspace (window width under 1100 px) rather than docked beside it.</summary>
        public bool IsOverlay { get; internal set; }

        void BindEngine()
        {
            UnbindEngine();
            if (core == null) return;
            core.OpenFile += onOpenFile;
            core.FileEvent += onFileEvent;
            subscribedLayout = core.SessionLayout;
            if (subscribedLayout != null) subscribedLayout.Resetting += onReset;
            subscribedSong = core.Song;
            if (subscribedSong != null)
            {
                subscribedSong.MachineAdded += onMachineChanged;
                subscribedSong.MachineRemoved += onMachineChanged;
            }
        }

        void UnbindEngine()
        {
            if (subscribedSong != null)
            {
                subscribedSong.MachineAdded -= onMachineChanged;
                subscribedSong.MachineRemoved -= onMachineChanged;
                subscribedSong = null;
            }
            if (subscribedLayout != null)
            {
                subscribedLayout.Resetting -= onReset;
                subscribedLayout = null;
            }
            if (core != null)
            {
                core.OpenFile -= onOpenFile;
                core.FileEvent -= onFileEvent;
            }
        }

        /// <summary>Window closed: release every subscription so nothing holds the window or list alive (#374).</summary>
        public void Detach()
        {
            if (detached) return;
            detached = true;
            mode.Changed -= OnModeChanged;
            ModulationBoard.Changed -= onModChanged;
            UnbindEngine();
        }

        void OnSongChanged()
        {
            if (detached) return;
            if (subscribedSong != core?.Song) BindEngine();
            if (!IsVisible) return;
            Say("");
            linkSignature = "\0";
            modSignature = "\0";
            Refresh();
        }

        void OnModeChanged()
        {
            if (detached) return;
            bool active = mode.Active;
            bool becameVisible = active && !IsVisible;
            IsVisible = active;
            VisibilityChanged?.Invoke();
            if (active)
            {
                if (becameVisible) { linkSignature = "\0"; modSignature = "\0"; }
                Refresh();
            }
        }

        /// <summary>Raised when the list shows or hides so MainWindow can update its docked/overlay layout.</summary>
        public event Action VisibilityChanged;

        /// <summary>Sets the MIDI / Modulation filter chips (for view.midibindings, view.modulation, and tests).</summary>
        public void SetFilter(bool showMidi, bool showModulation)
        {
            filling = true;
            midiChip.IsChecked = showMidi;
            modChip.IsChecked = showModulation;
            filling = false;
            linkSignature = "\0";
            if (IsVisible) Refresh();
        }

        /// <summary>Opens the "Add by Name" fold and preselects a modulator source (ModulationBoard.MatrixHook) (#374).</summary>
        public void OpenAddByName(IModulator preselect = null)
        {
            addByNameToggle.IsChecked = true;
            addByNameBody.IsVisible = true;
            FillAddByName();
            if (preselect != null)
            {
                int idx = sources.FindIndex(s => ReferenceEquals(s.Machine, preselect.Machine));
                if (idx >= 0) sourceBox.SelectedIndex = idx;
            }
            sourceBox.Focus();
        }

        /// <summary>Refreshes the list, modulators, and Add by Name. Does nothing when hidden (#374).</summary>
        public void Refresh()
        {
            if (detached || !IsVisible || core == null) return;

            var mm = core.MidiMapping;
            teachButton.Content = mm?.Listening is { Teach: true } ? "Done Teaching" : "Teach a Controller";

            var all = MoveLinks.ForSong(core);
            bool wantMidi = midiChip.IsChecked == true;
            bool wantMod = modChip.IsChecked == true;
            string query = searchBox.Text?.Trim() ?? "";

            var filtered = all.Where(l =>
            {
                if (l.Kind == MoveLinkKind.Controller && !wantMidi) return false;
                if (l.Kind == MoveLinkKind.Modulator && !wantMod) return false;
                if (query.Length > 0 && !l.SearchText.Contains(query, StringComparison.OrdinalIgnoreCase)) return false;
                return true;
            }).ToList();

            countText.Text = all.Count == 0
                ? ""
                : filtered.Count == all.Count
                    ? $"{all.Count} link{(all.Count == 1 ? "" : "s")}"
                    : $"{filtered.Count} of {all.Count}";

            string sig = string.Join("|", filtered.Select(l => $"{l.Kind}:{l.Badge}:{l.Source}:{l.TargetText}:{l.Scope}:{l.ModInfo?.Slot}"));
            if (sig != linkSignature)
            {
                linkSignature = sig;
                RebuildRows(filtered, all.Count);
            }
            else
            {
                UpdateRowValues(filtered);
            }

            var songMods = ChainModulation.InSong(core);
            string msig = string.Join("|", songMods.Select(m => m.Machine?.Name)) + "|" + (mode.Armed?.Text ?? "");
            if (msig != modSignature)
            {
                modSignature = msig;
                RebuildModulators(songMods);
            }

            if (addByNameBody.IsVisible) FillAddByName();
        }

        void RebuildRows(List<MoveLink> links, int totalCount)
        {
            rowsPanel.Children.Clear();
            rowViews.Clear();
            emptyText.IsVisible = links.Count == 0;
            emptyText.Text = totalCount == 0
                ? "Nothing mapped yet. Click an outlined control, then move a knob on your controller or click a modulator below."
                : "No links match the current filter.";

            foreach (var link in links)
            {
                var row = BuildRow(link);
                rowViews.Add(row);
                rowsPanel.Children.Add(row.Container);
            }
        }

        void UpdateRowValues(List<MoveLink> links)
        {
            filling = true;
            try
            {
                for (int i = 0; i < rowViews.Count && i < links.Count; i++)
                {
                    var rv = rowViews[i];
                    var link = links[i];
                    if (link.Kind == MoveLinkKind.Controller && link.MapInfo is { } info && !link.IsCommand && rv.LowOrDepth != null && rv.High != null)
                    {
                        var (lo, hi) = MapMode.Range(info.Range);
                        if (!rv.LowOrDepth.IsKeyboardFocusWithin) rv.LowOrDepth.Value = (decimal)Math.Round(lo * 100);
                        if (!rv.High.IsKeyboardFocusWithin) rv.High.Value = (decimal)Math.Round(hi * 100);
                    }
                    else if (link.Kind == MoveLinkKind.Modulator && link.ModInfo is { } mi && rv.LowOrDepth != null && rv.Polarity != null)
                    {
                        if (!rv.LowOrDepth.IsKeyboardFocusWithin && rv.LowOrDepth.Value != mi.Depth) rv.LowOrDepth.Value = mi.Depth;
                        rv.Polarity.IsChecked = mi.Bipolar;
                        rv.Polarity.Content = mi.Bipolar ? "Both Ways" : "One Way";
                    }
                }
            }
            finally
            {
                filling = false;
            }
        }

        RowView BuildRow(MoveLink link)
        {
            var card = new Border
            {
                Padding = new Thickness(7, 5),
                CornerRadius = new CornerRadius(5),
                Background = StudioTokens.SurfaceControlBrush,
                BorderBrush = link.Kind == MoveLinkKind.Modulator && link.Modulator != null
                    ? ChainModulation.BrushOf(link.Modulator)
                    : StudioTokens.SurfaceBorderBrush,
                BorderThickness = link.Kind == MoveLinkKind.Modulator ? new Thickness(2, 1, 1, 1) : new Thickness(1),
                Cursor = new Cursor(StandardCursorType.Hand),
            };
            AutomationProperties.SetName(card, $"{link.Source} to {link.TargetText}");
            ToolTip.SetTip(card, $"Click to arm {link.TargetText}");

            var badge = new Border
            {
                Padding = new Thickness(5, 1),
                CornerRadius = new CornerRadius(4),
                Background = StudioTokens.SurfaceBaseBrush,
                BorderBrush = StudioTokens.SurfaceBorderBrush,
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0),
                Child = new TextBlock { Text = link.Badge, FontSize = StudioTokens.FontCaption, FontWeight = FontWeight.SemiBold, Foreground = StudioTokens.TextPrimaryBrush },
            };

            var sourceText = new TextBlock
            {
                Text = link.Source,
                FontSize = StudioTokens.FontCaption,
                FontWeight = FontWeight.SemiBold,
                Foreground = StudioTokens.TextPrimaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };

            var targetText = new TextBlock
            {
                Text = link.TargetText,
                FontSize = StudioTokens.FontCaption,
                Foreground = StudioTokens.TextSecondaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };

            var remove = StudioButtons.Icon(new Button { Content = "✕" }, $"Remove {link.Source} to {link.TargetText}", "Remove this link (one undo step)");
            remove.Click += (s, e) =>
            {
                MoveLinks.Remove(core, link);
                Say("Removed. Undo puts it back.");
                linkSignature = "\0";
                Refresh();
            };

            var top = new DockPanel();
            DockPanel.SetDock(badge, Dock.Left);
            DockPanel.SetDock(remove, Dock.Right);
            top.Children.Add(badge);
            top.Children.Add(remove);
            top.Children.Add(sourceText);

            var stack = new StackPanel { Spacing = 3 };
            stack.Children.Add(top);
            stack.Children.Add(targetText);

            StudioNumberField lowOrDepth = null;
            StudioNumberField highField = null;
            ToggleButton polarity = null;

            if (link.Kind == MoveLinkKind.Controller && !link.IsCommand)
            {
                var (lo0, hi0) = link.MapInfo != null ? MapMode.Range(link.MapInfo.Range) : (0.0, 1.0);
                var low = new StudioNumberField { Minimum = 0, Maximum = 100, Increment = 1, Value = (decimal)Math.Round(lo0 * 100), Width = 50, TextAlignment = HorizontalAlignment.Center };
                var high = new StudioNumberField { Minimum = 0, Maximum = 100, Increment = 1, Value = (decimal)Math.Round(hi0 * 100), Width = 50, TextAlignment = HorizontalAlignment.Center };
                AutomationProperties.SetName(low, $"Range low for {link.TargetText}");
                ToolTip.SetTip(low, "Minimum percent of the parameter's range");
                AutomationProperties.SetName(high, $"Range high for {link.TargetText}");
                ToolTip.SetTip(high, "Maximum percent of the parameter's range");
                void Apply()
                {
                    if (filling) return;
                    double lo = (double)(low.Value ?? 0) / 100.0;
                    double hi = (double)(high.Value ?? 100) / 100.0;
                    if (lo > hi) { hi = lo; filling = true; high.Value = (decimal)Math.Round(hi * 100); filling = false; }
                    MoveLinks.EditControllerDrive(core, link, lo, hi, link.MapInfo?.Invert == true, link.MapInfo?.Takeover ?? Takeover.Pickup);
                }
                low.ValueChanged += (s, e) => Apply();
                high.ValueChanged += (s, e) => Apply();

                var editRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
                editRow.Children.Add(new TextBlock { Text = "Range", FontSize = StudioTokens.FontCaption, Foreground = StudioTokens.TextSecondaryBrush, VerticalAlignment = VerticalAlignment.Center });
                editRow.Children.Add(low);
                editRow.Children.Add(new TextBlock { Text = "–", FontSize = StudioTokens.FontCaption, Foreground = StudioTokens.TextSecondaryBrush, VerticalAlignment = VerticalAlignment.Center });
                editRow.Children.Add(high);
                editRow.Children.Add(new TextBlock { Text = "%", FontSize = StudioTokens.FontCaption, Foreground = StudioTokens.TextSecondaryBrush, VerticalAlignment = VerticalAlignment.Center });
                if (!string.IsNullOrEmpty(link.Scope))
                    editRow.Children.Add(new TextBlock { Text = "· " + link.Scope, FontSize = StudioTokens.FontCaption, Foreground = StudioTokens.TextSecondaryBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) });
                stack.Children.Add(editRow);
                lowOrDepth = low;
                highField = high;
            }
            else if (link.Kind == MoveLinkKind.Modulator && link.ModInfo is { } mi)
            {
                var depth = new StudioNumberField { Minimum = -100, Maximum = 100, Increment = 5, Value = mi.Depth, Width = 64, ShowSteppers = true };
                AutomationProperties.SetName(depth, $"Depth of {link.Source} on {link.TargetText}");
                ToolTip.SetTip(depth, "Modulation depth from −100% to 100%");
                var pol = new ToggleButton { Content = mi.Bipolar ? "Both Ways" : "One Way", IsChecked = mi.Bipolar, MinWidth = 76, HorizontalContentAlignment = HorizontalAlignment.Center, Padding = new Thickness(4, 1), FontSize = StudioTokens.FontCaption };
                AutomationProperties.SetName(pol, $"Polarity of {link.Source} on {link.TargetText}");
                ToolTip.SetTip(pol, "One Way: pushes from the value in one direction. Both Ways: pushes up and down around the value.");
                depth.ValueChanged += (s, e) =>
                {
                    if (filling || e.NewValue is not decimal v) return;
                    string err = MoveLinks.EditModulator(core, link, info => info.Depth = (int)v);
                    if (err != null) Say(err);
                };
                pol.IsCheckedChanged += (s, e) =>
                {
                    if (filling) return;
                    bool bi = pol.IsChecked == true;
                    pol.Content = bi ? "Both Ways" : "One Way";
                    string err = MoveLinks.EditModulator(core, link, info => info.Bipolar = bi);
                    if (err != null) Say(err);
                };
                var editRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                editRow.Children.Add(new TextBlock { Text = "Depth", FontSize = StudioTokens.FontCaption, Foreground = StudioTokens.TextSecondaryBrush, VerticalAlignment = VerticalAlignment.Center });
                editRow.Children.Add(depth);
                editRow.Children.Add(pol);
                stack.Children.Add(editRow);
                lowOrDepth = depth;
                polarity = pol;
            }

            // Clicking the row body arms and shows its control when visible.
            card.PointerPressed += (s, e) =>
            {
                if (!e.GetCurrentPoint(card).Properties.IsLeftButtonPressed) return;
                if (e.Source is Visual v && IsInteractiveChild(v, card)) return;
                ArmLink(link);
                e.Handled = true;
            };

            card.Child = stack;
            return new RowView(link, card, lowOrDepth, highField, polarity, remove);
        }

        static bool IsInteractiveChild(Visual v, Visual stop)
        {
            for (var cur = v; cur != null && !ReferenceEquals(cur, stop); cur = Avalonia.VisualTree.VisualExtensions.GetVisualParent(cur))
                if (cur is Button or ToggleButton or TextBox or StudioNumberField or ComboBox) return true;
            return false;
        }

        internal void ArmLink(MoveLink link)
        {
            if (link?.Target == null) return;
            if (link.Machine != null)
                StudioSelection.For(core).SelectMachine(link.Machine, this);
            layer.Rescan();
            layer.ArmTarget(link.Target);
        }

        // ------------------------------------------------------------------ Modulators section

        void RebuildModulators(IReadOnlyList<IModulator> songMods)
        {
            modulatorsPanel.Children.Clear();
            modulatorButtons.Clear();
            bool armed = mode.Armed != null && !mode.Armed.IsCommand && !mode.Armed.IsMixer;
            foreach (var mod in songMods)
            {
                var m = mod;
                var b = new Button
                {
                    Content = m.Machine.Name,
                    FontSize = StudioTokens.FontCaption,
                    BorderBrush = ChainModulation.BrushOf(m),
                    BorderThickness = new Thickness(2, 1, 1, 1),
                    Margin = new Thickness(0, 0, 5, 4),
                    Padding = new Thickness(7, 3),
                };
                AutomationProperties.SetName(b, armed ? $"Connect {m.Machine.Name} to {mode.Armed.Text}" : $"Select {m.Machine.Name}");
                ToolTip.SetTip(b, armed ? $"Click to connect {m.Machine.Name} to {mode.Armed.Text}" : $"Click to select {m.Machine.Name}");
                b.Click += (s, e) => OnModulatorClicked(m);
                modulatorsPanel.Children.Add(b);
                modulatorButtons.Add(b);
            }

            newModulatorsPanel.Children.Clear();
            foreach (var (label, kind, dllName) in MoveLinks.AddKinds)
            {
                if (!core.Instruments.Any(i => i.MachineDLL?.Name == dllName && !i.MachineDLL.IsMissing && !i.MachineDLL.IsCrashed)) continue;
                string dll = dllName;
                string k = label;
                var nb = new Button
                {
                    Content = "New " + k,
                    FontSize = StudioTokens.FontCaption,
                    Margin = new Thickness(0, 0, 5, 4),
                    Padding = new Thickness(7, 3),
                };
                AutomationProperties.SetName(nb, "New " + k);
                ToolTip.SetTip(nb, armed
                    ? $"Create a new {k} and link it to {mode.Armed.Text} (one undo step)"
                    : $"Create a new {k} in the song");
                nb.Click += (s, e) => OnNewModulatorClicked(dll);
                newModulatorsPanel.Children.Add(nb);
            }
        }

        void OnModulatorClicked(IModulator mod)
        {
            if (mode.Armed is { } armed && !armed.IsCommand && !armed.IsMixer)
            {
                if (MoveLinks.ResolveParam(core, armed, out var m, out var p, out int track))
                {
                    string refusal = ModulationEdits.Add(core, mod, m, p, track);
                    if (refusal != null) Say(refusal);
                    else
                    {
                        Say($"{mod.Machine.Name} now modulates {m.Name} {p.Name}. Undo takes it back.");
                        mode.Disarm();
                    }
                    linkSignature = "\0";
                    Refresh();
                    return;
                }
            }
            if (mod?.Machine != null) StudioSelection.For(core).SelectMachine(mod.Machine, this);
        }

        void OnNewModulatorClicked(string dllName)
        {
            if (mode.Armed is { } armed && !armed.IsCommand && !armed.IsMixer && MoveLinks.ResolveParam(core, armed, out var m, out var p, out int track))
            {
                var created = MoveLinks.AddNewModulator(core, dllName, m, p, track, out string err);
                if (err != null) Say(err);
                else if (created != null)
                {
                    Say($"{created.Machine.Name} now modulates {m.Name} {p.Name}. Undo takes it back.");
                    mode.Disarm();
                }
                linkSignature = "\0";
                modSignature = "\0";
                Refresh();
                return;
            }
            var kind = core.Instruments.FirstOrDefault(i => i.MachineDLL?.Name == dllName && !i.MachineDLL.IsMissing && !i.MachineDLL.IsCrashed);
            if (kind == null) return;
            var added = ChainModulation.Add(core, kind, StudioSelection.For(core).Machine);
            if (added?.Machine != null) StudioSelection.For(core).SelectMachine(added.Machine, this);
            modSignature = "\0";
            Refresh();
        }

        // ------------------------------------------------------------------ Add by Name

        void FillAddByName()
        {
            filling = true;
            var keepSource = SelectedSource;
            sources = ChainModulation.InSong(core).ToList();
            sourceBox.ItemsSource = sources.Select(m => $"{m.Machine.Name} ({m.Kind})").ToList();
            int si = keepSource == null ? -1 : sources.IndexOf(keepSource);
            sourceBox.SelectedIndex = si >= 0 ? si : sources.Count > 0 ? 0 : -1;

            var chosen = SelectedSource;
            string keepMachine = SelectedMachine?.Name;
            machines = (core.SongCore?.MachinesList ?? Enumerable.Empty<MachineCore>())
                .Cast<IMachine>()
                .Where(m => m != null && !ReferenceEquals(m, chosen?.Machine) && ModulationBoard.Of(m) == null)
                .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            machineBox.ItemsSource = machines.Select(m => m.Name).ToList();
            int mi = keepMachine == null ? -1 : machines.FindIndex(m => m.Name == keepMachine);
            machineBox.SelectedIndex = mi >= 0 ? mi : machines.Count > 0 ? 0 : -1;
            filling = false;
            FillParameters();
        }

        void FillParameters()
        {
            filling = true;
            string keep = parameterBox.SelectedIndex >= 0 && parameterBox.SelectedIndex < paramChoices.Count
                ? paramChoices[parameterBox.SelectedIndex].Label : null;
            paramChoices = new List<(IParameter, int, string)>();
            if (SelectedMachine is { } m)
            {
                foreach (var group in m.ParameterGroups)
                {
                    bool global = group.Type == ParameterGroupType.Global;
                    bool tracks = group.Type == ParameterGroupType.Track;
                    if (!global && !tracks) continue;
                    foreach (var p in group.Parameters)
                    {
                        if (p.Type == ParameterType.Note) continue;
                        if (global) paramChoices.Add((p, 0, p.Name));
                        else for (int t = 0; t < Math.Min(16, Math.Max(1, group.TrackCount)); t++)
                                paramChoices.Add((p, t, group.TrackCount > 1 ? $"{p.Name} (Track {t + 1})" : p.Name));
                    }
                }
            }
            parameterBox.ItemsSource = paramChoices.Select(c => c.Label).ToList();
            int pi = keep == null ? -1 : paramChoices.FindIndex(c => c.Label == keep);
            parameterBox.SelectedIndex = pi >= 0 ? pi : paramChoices.Count > 0 ? 0 : -1;
            filling = false;
            UpdateAddEnabled();
        }

        IModulator SelectedSource => sourceBox.SelectedIndex >= 0 && sourceBox.SelectedIndex < sources.Count ? sources[sourceBox.SelectedIndex] : null;
        IMachine SelectedMachine => machineBox.SelectedIndex >= 0 && machineBox.SelectedIndex < machines.Count ? machines[machineBox.SelectedIndex] : null;

        void UpdateAddEnabled()
        {
            addButton.IsEnabled = SelectedSource != null && SelectedMachine != null && parameterBox.SelectedIndex >= 0 && parameterBox.SelectedIndex < paramChoices.Count;
        }

        /// <summary>Picks source, machine, and parameter in Add by Name (for tests).</summary>
        internal void Choose(string sourceName, string machineName, string parameterName)
        {
            addByNameToggle.IsChecked = true;
            addByNameBody.IsVisible = true;
            FillAddByName();
            int s = sources.FindIndex(m => m.Machine.Name == sourceName);
            if (s >= 0) sourceBox.SelectedIndex = s;
            int mi = machines.FindIndex(m => m.Name == machineName);
            if (mi >= 0) machineBox.SelectedIndex = mi;
            FillParameters();
            int p = paramChoices.FindIndex(c => c.Label == parameterName || c.Parameter.Name == parameterName);
            if (p >= 0) parameterBox.SelectedIndex = p;
            UpdateAddEnabled();
        }

        /// <summary>Adds the chosen modulation link (returns refusal or null).</summary>
        internal string AddNow()
        {
            if (SelectedSource is not { } mod || SelectedMachine is not { } target || parameterBox.SelectedIndex < 0 || parameterBox.SelectedIndex >= paramChoices.Count)
                return Say("Choose a source, a machine, and a parameter.");
            var (p, track, _) = paramChoices[parameterBox.SelectedIndex];
            string refusal = ModulationEdits.Add(core, mod, target, p, track);
            Say(refusal ?? $"{mod.Machine.Name} now modulates {target.Name} {p.Name}. Undo takes it back.");
            linkSignature = "\0";
            Refresh();
            return refusal;
        }

        // ------------------------------------------------------------------ More menu (Clear All)

        internal ContextMenu BuildMoreMenu()
        {
            var clearCtrl = new MenuItem { Header = "Clear All Controller Links" };
            clearCtrl.Click += (s, e) =>
            {
                int n = MoveLinks.ClearAllControllers(core);
                Say(n > 0 ? $"Cleared {n} controller link{(n == 1 ? "" : "s")}. Undo puts them back." : "No controller links to clear.");
                linkSignature = "\0";
                Refresh();
            };
            var clearMod = new MenuItem { Header = "Clear All Modulation" };
            clearMod.Click += (s, e) =>
            {
                int n = MoveLinks.ClearAllModulation(core);
                Say(n > 0 ? $"Cleared {n} modulation link{(n == 1 ? "" : "s")}. Undo puts them back." : "No modulation links to clear.");
                linkSignature = "\0";
                Refresh();
            };
            return new ContextMenu { FontSize = StudioTokens.FontBody, ItemsSource = new AvControl[] { clearCtrl, clearMod } };
        }

        void OpenMoreMenu()
        {
            var menu = BuildMoreMenu();
            LastMoreMenu = menu;
            menu.Open(moreButton);
        }

        // ------------------------------------------------------------------ helpers

        string Say(string text)
        {
            messageText.Text = text;
            return text;
        }

        static StackPanel LabeledField(string label, AvControl control) => new StackPanel
        {
            Spacing = 2,
            Children =
            {
                new TextBlock { Text = label, FontSize = StudioTokens.FontCaption, Foreground = StudioTokens.TextSecondaryBrush },
                control,
            },
        };

        static TextBlock SectionHeading(string text) => new TextBlock
        {
            Text = text,
            FontSize = StudioTokens.FontCaption,
            FontWeight = FontWeight.SemiBold,
            Foreground = StudioTokens.TextSecondaryBrush,
        };

        static Border SeparatorLine() => new Border
        {
            Height = 1,
            Background = StudioTokens.SurfaceBorderBrush,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        // ------------------------------------------------------------------ test accessors

        internal ToggleButton MidiChip => midiChip;
        internal ToggleButton ModulationChip => modChip;
        internal TextBox SearchBox => searchBox;
        internal IReadOnlyList<RowView> Rows => rowViews;
        internal IReadOnlyList<Button> ModulatorButtons => modulatorButtons;
        internal WrapPanel NewModulatorsPanel => newModulatorsPanel;
        internal ToggleButton AddByNameToggle => addByNameToggle;
        internal ComboBox SourceBox => sourceBox;
        internal ComboBox MachineBox => machineBox;
        internal ComboBox ParameterBox => parameterBox;
        internal Button AddButton => addButton;
        internal Button ControllerPageButton => controllerPageButton;
        internal Button TeachButton => teachButton;
        internal Button SetupButton => setupButton;
        internal Button MoreButton => moreButton;
        internal string Message => messageText.Text;
        internal ContextMenu LastMoreMenu { get; private set; }
    }
}
