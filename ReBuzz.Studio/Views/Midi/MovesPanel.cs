// Fork (#374): "Ask the knob" — the single light-dismiss popup that shows everything moving a control
// (controllers, modulators, arrangement automation), lets you edit or remove each link, add new ones,
// or open the full DeviceMenus.ForParam menu from "⋯". Replaces MapPopover.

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
using ReBuzz.Midi.Mapping;
using ReBuzz.Studio.Shell.Design;
using ReBuzz.Studio.Views.Device;
using AvControl = Avalonia.Controls.Control;

namespace ReBuzz.Studio.Views.Midi
{
    internal sealed class MovesPanel
    {
        public const double PanelWidth = 340;

        /// <summary>One controller link row in "What Moves It" (exposed for tests).</summary>
        internal sealed record ControllerRowView(
            MoveLink Link,
            TextBlock Badge,
            TextBlock Scope,
            StudioNumberField Low,
            StudioNumberField High,
            TextBlock RangeSentence,
            ToggleButton OptionsButton,
            CheckBox InvertBox,
            ComboBox TakeoverBox,
            Button RemoveButton);

        /// <summary>One modulator link row in "What Moves It" (exposed for tests).</summary>
        internal sealed record ModulatorRowView(
            MoveLink Link,
            Button NameButton,
            StudioNumberField Depth,
            ToggleButton Polarity,
            Button RemoveButton);

        readonly MapMode mode;
        readonly ReBuzzCore core;
        readonly MapTarget target;
        readonly IMachine machine;
        readonly DeviceParam deviceParam;
        readonly Action typeValue;
        readonly Action onChanged;
        readonly AvControl returnFocus;
        readonly Popup popup;
        readonly DispatcherTimer liveTimer;

        readonly TextBlock titleText = new TextBlock { FontWeight = FontWeight.SemiBold, FontSize = StudioTokens.FontTitle, Foreground = StudioTokens.TextPrimaryBrush, TextTrimming = TextTrimming.CharacterEllipsis };
        readonly TextBlock valueText = new TextBlock { FontSize = StudioTokens.FontCaption, Foreground = StudioTokens.TextSecondaryBrush, TextWrapping = TextWrapping.Wrap };
        readonly Button resetButton = new Button { Content = "Reset to Default", FontSize = StudioTokens.FontCaption };
        readonly Button typeButton = new Button { Content = "Type a Value", FontSize = StudioTokens.FontCaption };
        readonly Button moreButton = new Button { Content = "⋯", FontSize = StudioTokens.FontBody };

        readonly StackPanel linksPanel = new StackPanel { Spacing = 6 };
        readonly TextBlock emptyText = new TextBlock { Text = "Nothing moves this control yet.", FontSize = StudioTokens.FontCaption, Foreground = StudioTokens.TextSecondaryBrush, TextWrapping = TextWrapping.Wrap };

        readonly Button controllerButton = new Button { Content = "Controller" };
        readonly RadioButton trackScope = new RadioButton { GroupName = "MovesScope", VerticalAlignment = VerticalAlignment.Center };
        readonly RadioButton globalScope = new RadioButton { Content = "Global", GroupName = "MovesScope", VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock listenText = new TextBlock { FontSize = StudioTokens.FontCaption, Foreground = StudioTokens.TextSecondaryBrush, TextWrapping = TextWrapping.Wrap, IsVisible = false };

        readonly Button lfoButton = new Button { Content = "LFO" };
        readonly Button envelopeButton = new Button { Content = "Envelope" };
        readonly Button macroButton = new Button { Content = "Macro" };
        readonly Button automationButton = new Button { Content = "Automation" };

        readonly List<ControllerRowView> controllerRows = new();
        readonly List<ModulatorRowView> modulatorRows = new();
        Button automationRowButton;
        readonly HashSet<string> expandedOptions = new(StringComparer.Ordinal);
        string linkSignature = "\0";
        string lastError;
        bool updating;
        bool detached;

        public MovesPanel(
            MapMode mode,
            MapTarget target,
            AvControl anchor,
            Rect? around = null,
            IMachine machine = null,
            DeviceParam deviceParam = null,
            Action typeValue = null,
            Action onChanged = null,
            AvControl returnFocus = null)
        {
            this.mode = mode;
            core = mode.Core;
            this.target = target ?? (deviceParam?.Parameter != null ? MidiMapping.TargetOf(deviceParam.Parameter, deviceParam.Track) : null);
            this.machine = machine ?? deviceParam?.Machine;
            this.deviceParam = deviceParam;
            this.typeValue = typeValue;
            this.onChanged = onChanged;
            this.returnFocus = returnFocus ?? anchor;

            if (this.machine == null && this.target != null && !this.target.IsCommand && !this.target.IsMixer)
                MoveLinks.ResolveParam(core, this.target, out this.machine, out _, out _);

            ConfigureButton(resetButton, "Reset to Default", "Reset this control to its default value");
            ConfigureButton(typeButton, "Type a Value", "Type an exact value for this control");
            StudioButtons.Icon(moreButton, "More Commands", "Open the full menu of commands for this control");
            ConfigureButton(controllerButton, "Add Controller", "Listen for a knob or key on your controller");
            AutomationProperties.SetName(trackScope, "Scope: This Track");
            AutomationProperties.SetName(globalScope, "Scope: Global");
            ToolTip.SetTip(trackScope, "Map on this track's controller page");
            ToolTip.SetTip(globalScope, "Map globally across all tracks");
            ConfigureButton(lfoButton, "Add LFO", "Connect an LFO to this control, or create a new one");
            ConfigureButton(envelopeButton, "Add Envelope", "Connect an Envelope to this control, or create a new one");
            ConfigureButton(macroButton, "Add Macro", "Connect a Macro to this control, or create a new one");
            ConfigureButton(automationButton, "Add Automation", "Add or show an automation lane in the Arrangement");

            resetButton.Click += (s, e) =>
            {
                if (this.deviceParam == null) return;
                DeviceEdits.Reset(core, this.deviceParam);
                this.onChanged?.Invoke();
                Refresh();
            };
            typeButton.Click += (s, e) =>
            {
                var action = this.typeValue;
                Hide();
                action?.Invoke();
            };
            moreButton.Click += (s, e) => OpenMoreMenu();
            controllerButton.Click += (s, e) => ToggleListen();
            trackScope.IsCheckedChanged += (s, e) => { if (!updating && trackScope.IsChecked == true) { mode.Scope = MapScope.Track; Relisten(); } };
            globalScope.IsCheckedChanged += (s, e) => { if (!updating && globalScope.IsChecked == true) { mode.Scope = MapScope.Global; Relisten(); } };
            lfoButton.Click += (s, e) => OpenModulatorMenu("LFO", "Neo LFO", lfoButton);
            envelopeButton.Click += (s, e) => OpenModulatorMenu("Envelope", "Neo Envelope", envelopeButton);
            macroButton.Click += (s, e) => OpenModulatorMenu("Macro", "Neo Macro", macroButton);
            automationButton.Click += (s, e) =>
            {
                if (this.machine != null && this.deviceParam != null)
                {
                    DeviceMenus.Automate(this.machine, this.deviceParam);
                    linkSignature = "\0";
                    Refresh();
                }
            };

            var body = new StackPanel { Spacing = 8, Width = PanelWidth - 24 };

            // Head: control name, live value / modulation range, and quick action buttons.
            var head = new StackPanel { Spacing = 4 };
            head.Children.Add(titleText);
            if (this.deviceParam != null)
            {
                head.Children.Add(valueText);
                var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 2, 0, 0) };
                actions.Children.Add(resetButton);
                actions.Children.Add(typeButton);
                actions.Children.Add(moreButton);
                head.Children.Add(actions);
            }
            body.Children.Add(head);
            body.Children.Add(SeparatorLine());

            // "What Moves It" section
            body.Children.Add(SectionHeading("What Moves It"));
            body.Children.Add(emptyText);
            body.Children.Add(linksPanel);
            body.Children.Add(SeparatorLine());

            // "Add" section
            body.Children.Add(SectionHeading("Add"));
            var ctrlRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            ctrlRow.Children.Add(controllerButton);
            if (this.target == null || !this.target.IsCommand)
            {
                ctrlRow.Children.Add(trackScope);
                ctrlRow.Children.Add(globalScope);
            }
            body.Children.Add(ctrlRow);
            body.Children.Add(listenText);

            bool canModulate = CanModulate;
            bool canAutomate = CanAutomate;
            if (canModulate || canAutomate)
            {
                var addRow = new WrapPanel { Orientation = Orientation.Horizontal };
                void AddGapButton(Button b) { b.Margin = new Thickness(0, 0, 6, 4); addRow.Children.Add(b); }
                if (canModulate)
                {
                    if (HasInstrument("Neo LFO")) AddGapButton(lfoButton);
                    if (HasInstrument("Neo Envelope")) AddGapButton(envelopeButton);
                    if (HasInstrument("Neo Macro")) AddGapButton(macroButton);
                }
                if (canAutomate) AddGapButton(automationButton);
                if (addRow.Children.Count > 0) body.Children.Add(addRow);
            }

            var scroll = new ScrollViewer
            {
                Content = body,
                MaxHeight = 460,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            };

            var frame = new Border
            {
                Child = scroll,
                Padding = new Thickness(12),
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                BorderBrush = StudioTokens.SurfaceBorderBrush,
                Background = StudioTokens.SurfacePanelBrush,
                Width = PanelWidth,
            };
            AutomationProperties.SetName(frame, "What Moves It");
            frame.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    Hide();
                    RestoreFocus();
                    e.Handled = true;
                }
            };

            popup = new Popup
            {
                Child = frame,
                PlacementTarget = anchor,
                Placement = PlacementMode.Bottom,
                PlacementRect = around,
                IsLightDismissEnabled = true,
            };
            Host = popup;
            popup.Closed += OnPopupClosed;

            // Live refresh timer: only active while the popup is open (200 ms, never faster than DeviceView/ToolWindow).
            liveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            liveTimer.Tick += (s, e) => RefreshLive();

            mode.Changed += OnExternalChanged;
            ModulationBoard.Changed += OnModulationChanged;
            Refresh();
        }

        public Popup Host { get; }

        public MapTarget Target => target;

        public event Action Closed;

        public bool IsOpen => popup.IsOpen;

        public void Show()
        {
            popup.IsOpen = true;
            liveTimer.Start();
            Refresh();
        }

        public void Hide()
        {
            StopListening();
            popup.IsOpen = false;
        }

        void StopListening()
        {
            if (Listening)
            {
                mode.Mapping?.CancelListening();
                if (target != null && target.Equals(mode.Armed)) mode.Disarm();
            }
        }

        void RestoreFocus()
        {
            if (returnFocus != null && returnFocus.IsEffectivelyVisible && returnFocus.Focusable)
                returnFocus.Focus();
        }

        void OnPopupClosed(object sender, EventArgs e)
        {
            liveTimer.Stop();
            StopListening();
            if (!detached)
            {
                detached = true;
                mode.Changed -= OnExternalChanged;
                ModulationBoard.Changed -= OnModulationChanged;
            }
            RestoreFocus();
            Closed?.Invoke();
        }

        void OnExternalChanged()
        {
            linkSignature = "\0";
            Refresh();
        }

        void OnModulationChanged()
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!detached) { linkSignature = "\0"; Refresh(); }
            });
        }

        // ------------------------------------------------------------------ capabilities

        bool CanModulate
        {
            get
            {
                if (target != null && (target.IsCommand || target.IsMixer)) return false;
                if (machine == null || ModulationBoard.Of(machine) != null) return false;
                var p = deviceParam?.Parameter ?? (target != null && MoveLinks.ResolveParam(core, target, out _, out var rp, out _) ? rp : null);
                return p != null && p.Group?.Type != ParameterGroupType.Input && p.Type != ParameterType.Note;
            }
        }

        bool CanAutomate
        {
            get
            {
                if (target != null && (target.IsCommand || target.IsMixer)) return false;
                if (machine == null || deviceParam == null || core?.Arrangement == null) return false;
                return !deviceParam.IsInput && deviceParam.Parameter?.Type != ParameterType.Note;
            }
        }

        bool HasInstrument(string dllName) =>
            core?.Instruments.Any(i => i.MachineDLL?.Name == dllName && !i.MachineDLL.IsMissing && !i.MachineDLL.IsCrashed) == true;

        bool Listening => target != null && mode.Mapping?.Listening is { Teach: false } l && target.Equals(l.Target);

        // ------------------------------------------------------------------ actions

        void ToggleListen()
        {
            lastError = null;
            if (target == null) return;
            if (Listening)
            {
                mode.Disarm();
                Refresh();
                return;
            }
            mode.Arm(target, out lastError);
            Refresh();
        }

        void Relisten()
        {
            if (!Listening || target == null) return;
            mode.Arm(target, out lastError);
            Refresh();
        }

        void OpenMoreMenu()
        {
            if (machine == null || deviceParam == null) return;
            var menu = DeviceMenus.ForParam(machine, deviceParam, typeValue, () =>
            {
                onChanged?.Invoke();
                linkSignature = "\0";
                Refresh();
            });
            LastMoreMenu = menu;
            menu.Open(moreButton);
        }

        internal ContextMenu BuildModulatorMenu(string kind, string dllName)
        {
            var items = new List<AvControl>();
            var resolvedParam = deviceParam?.Parameter;
            int resolvedTrack = deviceParam?.Track ?? 0;
            if (resolvedParam == null && target != null)
                MoveLinks.ResolveParam(core, target, out _, out resolvedParam, out resolvedTrack);

            bool isTrack = resolvedParam?.Group?.Type == ParameterGroupType.Track;
            var existing = ChainModulation.InSong(core)
                .Where(m => string.Equals(m.Kind, kind, StringComparison.OrdinalIgnoreCase) && !ReferenceEquals(m.Machine, machine))
                .ToList();

            foreach (var mod in existing)
            {
                var m = mod;
                bool already = resolvedParam != null && ChainModulation.Targets(m).Any(i =>
                    i.State != ModulationState.Refused
                    && ReferenceEquals(ModulationBoard.Resolve(m, i), machine)
                    && i.Param == resolvedParam.Name
                    && i.IsTrack == isTrack
                    && (!isTrack || i.Track == resolvedTrack));
                var item = new MenuItem
                {
                    Header = m.Machine.Name.Replace("_", "__"),
                    ToggleType = MenuItemToggleType.CheckBox,
                    IsChecked = already,
                    IsEnabled = !already && resolvedParam != null,
                    StaysOpenOnClick = false,
                };
                item.Click += (s, e) =>
                {
                    if (machine == null || resolvedParam == null) return;
                    lastError = ModulationEdits.Add(core, m, machine, resolvedParam, resolvedTrack);
                    linkSignature = "\0";
                    Refresh();
                };
                items.Add(item);
            }

            if (items.Count > 0) items.Add(new Separator());
            var create = new MenuItem { Header = "New " + kind, IsEnabled = machine != null && resolvedParam != null };
            create.Click += (s, e) =>
            {
                if (machine == null || resolvedParam == null) return;
                MoveLinks.AddNewModulator(core, dllName, machine, resolvedParam, resolvedTrack, out lastError);
                linkSignature = "\0";
                Refresh();
            };
            items.Add(create);
            return new ContextMenu { FontSize = StudioTokens.FontBody, ItemsSource = items };
        }

        void OpenModulatorMenu(string kind, string dllName, Button anchor)
        {
            var menu = BuildModulatorMenu(kind, dllName);
            LastAddMenu = menu;
            menu.Open(anchor);
        }

        // ------------------------------------------------------------------ refresh

        public void Refresh()
        {
            updating = true;
            try
            {
                var mm = mode.Mapping;
                titleText.Text = deviceParam != null && machine != null
                    ? $"{machine.Name} · {deviceParam.Label}"
                    : target?.Text ?? "";

                if (deviceParam != null)
                {
                    valueText.Text = MoveLinks.LiveValueText(machine, deviceParam);
                    resetButton.IsEnabled = deviceParam.Value != deviceParam.Default;
                    typeButton.IsEnabled = typeValue != null && deviceParam.Kind == DeviceKind.Slider;
                }

                string trackName = mm?.SelectedTrack?.Name;
                trackScope.Content = trackName != null ? "This Track: " + trackName : "This Track";
                trackScope.IsEnabled = trackName != null;
                var info = target != null ? mm?.InfoOf(target) : null;
                bool trackNow = info != null && !Listening
                    ? info.Scope == "track"
                    : mode.Scope == MapScope.Track && trackName != null;
                trackScope.IsChecked = trackNow;
                globalScope.IsChecked = !trackNow;

                bool listening = Listening;
                controllerButton.Content = listening ? "Stop" : "Controller";
                if (listening)
                {
                    listenText.Text = "Move a knob or press a key on your controller";
                    listenText.IsVisible = true;
                }
                else if (!string.IsNullOrEmpty(lastError))
                {
                    listenText.Text = lastError;
                    listenText.IsVisible = true;
                }
                else
                {
                    listenText.Text = "";
                    listenText.IsVisible = false;
                }

                if (CanAutomate)
                    automationButton.Content = DeviceMenus.HasLane(machine, deviceParam) ? "Show Automation" : "Automation";

                var links = MoveLinks.ForTarget(core, target, machine, deviceParam);
                string sig = SignatureOf(links);
                if (sig != linkSignature)
                {
                    linkSignature = sig;
                    RebuildLinks(links);
                }
                else
                {
                    UpdateLinkValues(links);
                }
            }
            finally
            {
                updating = false;
            }
        }

        void RefreshLive()
        {
            if (detached || !popup.IsOpen) return;
            if (deviceParam != null)
                valueText.Text = MoveLinks.LiveValueText(machine, deviceParam);
            var links = MoveLinks.ForTarget(core, target, machine, deviceParam);
            string sig = SignatureOf(links);
            if (sig != linkSignature) Refresh();
            else UpdateLinkValues(links);
        }

        static string SignatureOf(IReadOnlyList<MoveLink> links) =>
            string.Join("|", links.Select(l => $"{l.Kind}:{l.Badge}:{l.Source}:{l.Scope}:{l.ModInfo?.Slot}"));

        void RebuildLinks(IReadOnlyList<MoveLink> links)
        {
            linksPanel.Children.Clear();
            controllerRows.Clear();
            modulatorRows.Clear();
            automationRowButton = null;
            emptyText.IsVisible = links.Count == 0;

            foreach (var link in links)
            {
                switch (link.Kind)
                {
                    case MoveLinkKind.Controller:
                        linksPanel.Children.Add(BuildControllerRow(link));
                        break;
                    case MoveLinkKind.Modulator:
                        linksPanel.Children.Add(BuildModulatorRow(link));
                        break;
                    case MoveLinkKind.Automation:
                        linksPanel.Children.Add(BuildAutomationRow(link));
                        break;
                }
            }
        }

        void UpdateLinkValues(IReadOnlyList<MoveLink> links)
        {
            updating = true;
            try
            {
                foreach (var row in controllerRows)
                {
                    var fresh = links.FirstOrDefault(l => l.Kind == MoveLinkKind.Controller && l.Source == row.Link.Source && l.Scope == row.Link.Scope);
                    if (fresh?.MapInfo is not { } info || fresh.IsCommand) continue;
                    var (lo, hi) = MapMode.Range(info.Range);
                    if (!row.Low.IsKeyboardFocusWithin) row.Low.Value = (decimal)Math.Round(lo * 100);
                    if (!row.High.IsKeyboardFocusWithin) row.High.Value = (decimal)Math.Round(hi * 100);
                    row.InvertBox.IsChecked = info.Invert;
                    row.TakeoverBox.SelectedIndex = info.Takeover == Takeover.Jump ? 1 : info.Takeover == Takeover.Scale ? 2 : 0;
                    row.RangeSentence.Text = FormatRangeSentence(row.Low.Value, row.High.Value, info.Invert);
                }
                foreach (var row in modulatorRows)
                {
                    var fresh = links.FirstOrDefault(l => l.Kind == MoveLinkKind.Modulator && ReferenceEquals(l.Modulator, row.Link.Modulator) && l.ModInfo?.Slot == row.Link.ModInfo?.Slot);
                    if (fresh?.ModInfo is not { } info) continue;
                    if (!row.Depth.IsKeyboardFocusWithin && row.Depth.Value != info.Depth) row.Depth.Value = info.Depth;
                    row.Polarity.IsChecked = info.Bipolar;
                    row.Polarity.Content = info.Bipolar ? "Both Ways" : "One Way";
                }
            }
            finally
            {
                updating = false;
            }
        }

        AvControl BuildControllerRow(MoveLink link)
        {
            var info = link.MapInfo;
            string key = link.Source + "|" + link.Scope;
            var card = new Border
            {
                Padding = new Thickness(8, 6),
                CornerRadius = new CornerRadius(5),
                Background = StudioTokens.SurfaceControlBrush,
                BorderBrush = StudioTokens.SurfaceBorderBrush,
                BorderThickness = new Thickness(1),
            };
            var stack = new StackPanel { Spacing = 4 };

            var badgeText = new TextBlock { Text = link.Source, FontWeight = FontWeight.SemiBold, FontSize = StudioTokens.FontBody, Foreground = StudioTokens.TextPrimaryBrush, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            var scopeText = new TextBlock { Text = link.Scope, FontSize = StudioTokens.FontCaption, Foreground = StudioTokens.TextSecondaryBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) };
            var remove = StudioButtons.Icon(new Button { Content = "✕" }, "Remove " + link.Source, "Remove this controller link");
            remove.Click += (s, e) =>
            {
                MoveLinks.Remove(core, link);
                linkSignature = "\0";
                Refresh();
            };

            var top = new DockPanel();
            DockPanel.SetDock(remove, Dock.Right);
            DockPanel.SetDock(scopeText, Dock.Right);
            top.Children.Add(remove);
            top.Children.Add(scopeText);
            top.Children.Add(badgeText);
            stack.Children.Add(top);

            var (lo0, hi0) = info != null ? MapMode.Range(info.Range) : (0.0, 1.0);
            var low = RangeField((decimal)Math.Round(lo0 * 100), "Range low for " + link.Source, "Minimum percent of the parameter's range");
            var high = RangeField((decimal)Math.Round(hi0 * 100), "Range high for " + link.Source, "Maximum percent of the parameter's range");
            var optionsButton = new ToggleButton { Content = "Options", FontSize = StudioTokens.FontCaption, IsChecked = expandedOptions.Contains(key), Padding = new Thickness(6, 2) };
            AutomationProperties.SetName(optionsButton, "Options for " + link.Source);
            ToolTip.SetTip(optionsButton, "Show Invert and Takeover options");

            var rangeSentence = new TextBlock { Text = FormatRangeSentence(low.Value, high.Value, info?.Invert == true), FontSize = StudioTokens.FontCaption, Foreground = StudioTokens.TextSecondaryBrush };
            var invert = new CheckBox { Content = "Invert", IsChecked = info?.Invert == true };
            AutomationProperties.SetName(invert, "Invert " + link.Source);
            ToolTip.SetTip(invert, "Reverse the direction of this controller");

            var takeover = new ComboBox { ItemsSource = new[] { "Pickup", "Jump", "Scale" }, SelectedIndex = info?.Takeover == Takeover.Jump ? 1 : info?.Takeover == Takeover.Scale ? 2 : 0, MinWidth = 88 };
            AutomationProperties.SetName(takeover, "Takeover for " + link.Source);
            ToolTip.SetTip(takeover, "Pickup: waits until the control meets the value. Jump: goes straight to the control. Scale: both reach the ends together.");

            var takeoverHelp = new TextBlock { FontSize = StudioTokens.FontCaption, Foreground = StudioTokens.TextSecondaryBrush, TextWrapping = TextWrapping.Wrap, Text = TakeoverHelp(takeover.SelectedIndex) };

            if (!link.IsCommand)
            {
                var rangeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
                rangeRow.Children.Add(new TextBlock { Text = "Range", FontSize = StudioTokens.FontCaption, Foreground = StudioTokens.TextSecondaryBrush, VerticalAlignment = VerticalAlignment.Center });
                rangeRow.Children.Add(low);
                rangeRow.Children.Add(new TextBlock { Text = "to", FontSize = StudioTokens.FontCaption, Foreground = StudioTokens.TextSecondaryBrush, VerticalAlignment = VerticalAlignment.Center });
                rangeRow.Children.Add(high);
                rangeRow.Children.Add(new TextBlock { Text = "%", FontSize = StudioTokens.FontCaption, Foreground = StudioTokens.TextSecondaryBrush, VerticalAlignment = VerticalAlignment.Center });
                rangeRow.Children.Add(optionsButton);
                stack.Children.Add(rangeRow);
                stack.Children.Add(rangeSentence);

                var optionsPanel = new StackPanel { Spacing = 4, IsVisible = optionsButton.IsChecked == true, Margin = new Thickness(0, 2, 0, 0) };
                var optRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                optRow.Children.Add(invert);
                optRow.Children.Add(new TextBlock { Text = "Takeover", FontSize = StudioTokens.FontCaption, Foreground = StudioTokens.TextSecondaryBrush, VerticalAlignment = VerticalAlignment.Center });
                optRow.Children.Add(takeover);
                optionsPanel.Children.Add(optRow);
                optionsPanel.Children.Add(takeoverHelp);
                stack.Children.Add(optionsPanel);

                optionsButton.IsCheckedChanged += (s, e) =>
                {
                    bool open = optionsButton.IsChecked == true;
                    optionsPanel.IsVisible = open;
                    if (open) expandedOptions.Add(key); else expandedOptions.Remove(key);
                };

                void ApplyDrive()
                {
                    if (updating) return;
                    double lo = (double)(low.Value ?? 0) / 100.0;
                    double hi = (double)(high.Value ?? 100) / 100.0;
                    if (lo > hi) { hi = lo; updating = true; high.Value = (decimal)Math.Round(hi * 100); updating = false; }
                    var to = takeover.SelectedIndex == 1 ? Takeover.Jump : takeover.SelectedIndex == 2 ? Takeover.Scale : Takeover.Pickup;
                    MoveLinks.EditControllerDrive(core, link, lo, hi, invert.IsChecked == true, to);
                    rangeSentence.Text = FormatRangeSentence(low.Value, high.Value, invert.IsChecked == true);
                    takeoverHelp.Text = TakeoverHelp(takeover.SelectedIndex);
                }

                low.ValueChanged += (s, e) => ApplyDrive();
                high.ValueChanged += (s, e) => ApplyDrive();
                invert.IsCheckedChanged += (s, e) => ApplyDrive();
                takeover.SelectionChanged += (s, e) => ApplyDrive();
            }

            controllerRows.Add(new ControllerRowView(link, badgeText, scopeText, low, high, rangeSentence, optionsButton, invert, takeover, remove));
            card.Child = stack;
            return card;
        }

        AvControl BuildModulatorRow(MoveLink link)
        {
            var info = link.ModInfo;
            var mod = link.Modulator;
            var card = new Border
            {
                Padding = new Thickness(8, 5),
                CornerRadius = new CornerRadius(5),
                Background = StudioTokens.SurfaceControlBrush,
                BorderBrush = mod != null ? ChainModulation.BrushOf(mod) : StudioTokens.SurfaceBorderBrush,
                BorderThickness = new Thickness(2, 1, 1, 1),
            };

            var kindChip = new TextBlock
            {
                Text = link.Badge,
                FontSize = StudioTokens.FontCaption,
                FontWeight = FontWeight.SemiBold,
                Foreground = StudioTokens.TextSecondaryBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0),
            };

            var nameButton = new Button { Content = link.Source, Padding = new Thickness(4, 2), HorizontalContentAlignment = HorizontalAlignment.Left };
            nameButton.Classes.Add("ghost");
            AutomationProperties.SetName(nameButton, "Select " + link.Source);
            ToolTip.SetTip(nameButton, "Select " + link.Source);
            nameButton.Click += (s, e) =>
            {
                if (mod?.Machine != null) StudioSelection.For(core).SelectMachine(mod.Machine, this);
                Hide();
            };

            var depth = new StudioNumberField { Minimum = -100, Maximum = 100, Increment = 5, Value = info?.Depth ?? 50, Width = 68, ShowSteppers = true };
            AutomationProperties.SetName(depth, "Depth of " + link.Source);
            ToolTip.SetTip(depth, "Modulation depth from −100% to 100%");
            depth.ValueChanged += (s, e) =>
            {
                if (updating || e.NewValue is not decimal v) return;
                lastError = MoveLinks.EditModulator(core, link, i => i.Depth = (int)v);
                if (lastError != null) Refresh();
            };

            var polarity = new ToggleButton { Content = info?.Bipolar == true ? "Both Ways" : "One Way", IsChecked = info?.Bipolar == true, MinWidth = 76, HorizontalContentAlignment = HorizontalAlignment.Center, Padding = new Thickness(4, 2) };
            AutomationProperties.SetName(polarity, "Polarity of " + link.Source);
            ToolTip.SetTip(polarity, "One Way: pushes from the value in one direction. Both Ways: pushes up and down around the value.");
            polarity.IsCheckedChanged += (s, e) =>
            {
                if (updating) return;
                bool bi = polarity.IsChecked == true;
                polarity.Content = bi ? "Both Ways" : "One Way";
                lastError = MoveLinks.EditModulator(core, link, i => i.Bipolar = bi);
                if (lastError != null) Refresh();
            };

            var remove = StudioButtons.Icon(new Button { Content = "✕" }, "Remove " + link.Source, "Remove this modulator link");
            remove.Click += (s, e) =>
            {
                MoveLinks.Remove(core, link);
                linkSignature = "\0";
                Refresh();
            };

            var row = new DockPanel();
            DockPanel.SetDock(kindChip, Dock.Left);
            DockPanel.SetDock(remove, Dock.Right);
            DockPanel.SetDock(polarity, Dock.Right);
            DockPanel.SetDock(depth, Dock.Right);
            polarity.Margin = new Thickness(4, 0, 4, 0);
            row.Children.Add(kindChip);
            row.Children.Add(remove);
            row.Children.Add(polarity);
            row.Children.Add(depth);
            row.Children.Add(nameButton);

            modulatorRows.Add(new ModulatorRowView(link, nameButton, depth, polarity, remove));
            card.Child = row;
            return card;
        }

        AvControl BuildAutomationRow(MoveLink link)
        {
            var btn = new Button
            {
                Content = "Automation in the Arrangement",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(8, 5),
            };
            AutomationProperties.SetName(btn, "Show Automation in the Arrangement");
            ToolTip.SetTip(btn, "Show this control's automation lane in the Arrangement");
            btn.Click += (s, e) =>
            {
                if (machine != null && deviceParam != null) DeviceMenus.Automate(machine, deviceParam);
                else DeviceMenus.ShowArrangement?.Invoke();
                Hide();
            };
            automationRowButton = btn;
            return btn;
        }

        // ------------------------------------------------------------------ helpers

        static void ConfigureButton(Button b, string name, string tip)
        {
            AutomationProperties.SetName(b, name);
            ToolTip.SetTip(b, tip);
            b.Focusable = true;
        }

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

        static StudioNumberField RangeField(decimal value, string name, string tip)
        {
            var f = new StudioNumberField
            {
                Minimum = 0,
                Maximum = 100,
                Increment = 1,
                Value = value,
                Width = 54,
                TextAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetName(f, name);
            ToolTip.SetTip(f, tip);
            return f;
        }

        static string FormatRangeSentence(decimal? low, decimal? high, bool invert) =>
            $"{(int)(low ?? 0)}% to {(int)(high ?? 100)}% of the parameter's range" + (invert ? ", inverted" : "");

        static string TakeoverHelp(int index) => index switch
        {
            1 => "Jump: the value goes where the control is.",
            2 => "Scale: the control and the value reach the ends together.",
            _ => "Pickup: nothing changes until the control meets the value.",
        };

        // ------------------------------------------------------------------ test accessors

        internal string TitleText => titleText.Text;
        internal string ValueText => valueText.Text;
        internal string ListenText => listenText.Text;
        internal string EmptyText => emptyText.IsVisible ? emptyText.Text : null;
        internal Button ResetButton => resetButton;
        internal Button TypeButton => typeButton;
        internal Button MoreButton => moreButton;
        internal Button ControllerButton => controllerButton;
        internal RadioButton TrackScope => trackScope;
        internal RadioButton GlobalScope => globalScope;
        internal Button LfoButton => lfoButton;
        internal Button EnvelopeButton => envelopeButton;
        internal Button MacroButton => macroButton;
        internal Button AutomationButton => automationButton;
        internal IReadOnlyList<ControllerRowView> ControllerRows => controllerRows;
        internal IReadOnlyList<ModulatorRowView> ModulatorRows => modulatorRows;
        internal Button AutomationRowButton => automationRowButton;
        internal ContextMenu LastMoreMenu { get; private set; }
        internal ContextMenu LastAddMenu { get; private set; }
    }
}
