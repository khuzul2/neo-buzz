// Fork (docs/specs/ux-overhaul.md P3e, decisions 62-70; AUD3-05): one machine's device page, docked in Detail ▸ Device
// or floating in its own window. Always defaults to Parameters (DeviceView), with:
//  - Prominent 1-click Editor / Plug-in UI button whenever m?.DLL?.GUIFactory != null || PluginEditors.Has(m), calling
//    core.UiHost?.OpenGui(m) to open or raise the standalone NeoEditor or hosted VST3/CLAP native GUI (zero dual-instance IMachineGUI conflicts);
//  - Browse All Parameters (N) button for Neo Plug & Neo Plug FX;
//  - Commands menu button exposing machine.Commands;
//  - Tracks, Keys toggle, Presets, and Float / Dock.

using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Buzz.MachineInterface;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Studio.Platform;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Shell.Design;

namespace ReBuzz.Studio.Views.Device
{
    using Control = Avalonia.Controls.Control;

    internal sealed class DevicePage : UserControl
    {
        public const string EditorTab = "Editor";
        public const string ParametersTab = "Parameters";
        public const string RegistrySection = "Studio";
        public const string EditorKey = "DeviceEditor";

        readonly IMachine machine;
        readonly bool floating;
        readonly DeviceView view;
        readonly Border body = new Border();
        readonly Grid bar;
        readonly (TextBlock Title, StackPanel Tabs, StackPanel Right) barParts;
        bool narrow;

        /// <summary>Under this width the bar wraps onto two lines.</summary>
        public const double NarrowBar = 520;

        readonly Button chainButton, editorButton, parametersButton, browseParametersButton, commandsButton, floatButton, presetsButton, keysButton, tracksButton;
        readonly TextBlock title;
        readonly DeviceKeys keys;

        public DevicePage(IMachine machine, bool floating)
        {
            this.machine = machine;
            this.floating = floating;
            view = new DeviceView(machine, docked: !floating);
            keys = new DeviceKeys(machine, this, floating);
            Focusable = !floating;       // the docked page takes the keyboard focus on a click: the computer's keys play the machine only while it has it
            if (!floating)
                AddHandler(PointerPressedEvent, (s, e) => { if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not TextBox && !IsKeyboardFocusWithin) Focus(); }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
            Background = StudioTokens.SurfacePanelBrush;
            AutomationProperties.SetName(this, "Device page");

            // #369: first button in the bar returns to the track's device chain (hidden when floating).
            chainButton = Tab("Chain", "Show every device of this track");
            chainButton.IsVisible = !floating;
            chainButton.Click += (s, e) => ChainRequested?.Invoke();

            title = new TextBlock
            {
                Text = Title(machine),
                FontSize = StudioTokens.FontBody,
                FontWeight = FontWeight.SemiBold,
                Foreground = StudioTokens.TextPrimaryBrush,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 12, 0),
            };
            editorButton = Tab(IsNativePluginOnly(machine) ? "Plug-in UI" : EditorTab, "Open or raise the machine's own editor window");
            editorButton.Click += (s, e) => OpenStandaloneEditor();

            parametersButton = Tab(ParametersTab, "Every parameter, grouped and searchable");
            parametersButton.IsVisible = false;

            browseParametersButton = Tab("Browse All Parameters", "Search, audition, and bind all native plug-in parameters into Slot 1..64");
            browseParametersButton.Click += (s, e) => view.PluginBrowserOpen = !view.PluginBrowserOpen;

            commandsButton = Tab("Commands", "Machine commands");
            commandsButton.Click += (s, e) => DeviceMenus.Commands(machine, () => { view.Rebuild(); RefreshBar(); }).Open(commandsButton);

            floatButton = Tab(floating ? "Dock" : "Float", floating ? "Back to the Detail panel" : "Open this machine's device in its own window");
            floatButton.Click += (s, e) => FloatToggled?.Invoke();

            keysButton = Tab("\u266A", "Keyboard sends MIDI notes: the computer's keys play the machine while this panel has the keyboard focus");
            AutomationProperties.SetName(keysButton, "Keyboard Sends MIDI Notes");
            keysButton.Click += (s, e) => DeviceKeys.Enabled = !DeviceKeys.Enabled;

            presetsButton = Tab("Presets", "Apply a preset, randomize or morph the unlocked parameters, edit the presets, copy and paste one");
            presetsButton.Click += (s, e) => DeviceMenus.Presets(machine, presetsButton, () => view.Refresh(), tracks: !tracksButton.IsVisible).Open(presetsButton);

            tracksButton = Tab("Tracks", "Add a voice track or delete the last one");
            tracksButton.Click += (s, e) => DeviceMenus.Tracks(machine, () => view.Refresh()).Open(tracksButton);

            sidechain = new Views.Machines.SidechainPicker(machine.Graph?.Buzz as ReBuzzCore, machine, poll: true) { Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { editorButton, browseParametersButton, sidechain } };
            var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { commandsButton, tracksButton, keysButton, presetsButton, floatButton } };
            bar = new Grid { Margin = new Thickness(8, 0, 8, 0), ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,*,Auto,Auto"), RowDefinitions = new RowDefinitions("32,Auto") };
            title.MaxWidth = 240;
            barParts = (title, tabs, right);
            chainButton.Margin = new Thickness(0, 0, 8, 0);
            bar.Children.Add(chainButton);
            bar.Children.Add(title);
            bar.Children.Add(tabs);
            view.Toolbar.Margin = new Thickness(12, 0, 8, 0);
            bar.Children.Add(view.Toolbar);
            bar.Children.Add(right);
            bar.SizeChanged += (s, e) => LayoutBar(e.NewSize.Width);

            body.Child = view;

            var root = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(bar, Dock.Top);
            root.Children.Add(bar);
            root.Children.Add(body);
            Content = root;

            view.HostChanged += RefreshBar;
            RefreshBar();
            RefreshKeys();
        }

        public DeviceKeys Keys => keys;

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            keys.Attach();
            DeviceKeys.EnabledChanged += RefreshKeys;
            RefreshKeys();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            keys.Detach();
            DeviceKeys.EnabledChanged -= RefreshKeys;
        }

        public void Release()
        {
            keys.Detach();
            DeviceKeys.EnabledChanged -= RefreshKeys;
        }

        void RefreshKeys()
        {
            bool on = DeviceKeys.Enabled;
            Mark(keysButton, on);
            ToolTip.SetTip(keysButton, "Keyboard sends MIDI notes (" + (on ? "on" : "off") + "): the computer's keys play the machine while this panel has the keyboard focus");
        }

        /// <summary>Whether the bar is on two lines (when narrower than <see cref="NarrowBar"/> or when left+search+right controls exceed the width).</summary>
        public bool BarWrapped => narrow;

        public Control Bar => bar;

        bool layingOutBar;

        void LayoutBar(double width)
        {
            if (layingOutBar) return;
            layingOutBar = true;
            try
            {
                bool hasTracks = DeviceMenus.HasTrackRange(machine);
                bool hasCommands = DeviceMenus.HasCommands(machine);
                tracksButton.IsVisible = hasTracks;
                commandsButton.IsVisible = hasCommands;

                bool canMeasure = !double.IsInfinity(width) && width > 0 && TopLevel.GetTopLevel(bar) != null;
                double chainW = 0, titleW = 0, tabsW = 0, rightW = 0;
                double minSearchW = (view.Search.MinWidth > 0 ? view.Search.MinWidth : 140) + 20 + (ModulationBoard.Of(machine) != null ? 222 : 0);

                barParts.Title.MaxWidth = 240;
                sidechain.Compact = width < NarrowBar;
                if (canMeasure)
                {
                    if (chainButton.IsVisible)
                    {
                        chainButton.Measure(new Size(double.PositiveInfinity, 32));
                        chainW = chainButton.DesiredSize.Width;
                    }
                    barParts.Title.Measure(new Size(240, 32));
                    barParts.Tabs.Measure(new Size(double.PositiveInfinity, 32));
                    barParts.Right.Measure(new Size(double.PositiveInfinity, 32));
                    titleW = barParts.Title.DesiredSize.Width;
                    tabsW = barParts.Tabs.DesiredSize.Width;
                    rightW = barParts.Right.DesiredSize.Width;
                }

                bool wrap = width < NarrowBar || (canMeasure && chainW + titleW + tabsW + minSearchW + rightW + 4 > width);
                narrow = wrap;

                if (wrap)
                {
                    if (!sidechain.Compact)
                    {
                        sidechain.Compact = true;
                        if (canMeasure)
                        {
                            barParts.Tabs.Measure(new Size(double.PositiveInfinity, 32));
                            tabsW = barParts.Tabs.DesiredSize.Width;
                        }
                    }
                    bool compactRow0 = width < NarrowBar || (canMeasure && chainW + 64 + tabsW + rightW + 12 > width);
                    if (compactRow0 && hasTracks)
                    {
                        tracksButton.IsVisible = false;
                        if (canMeasure)
                        {
                            barParts.Right.Measure(new Size(double.PositiveInfinity, 32));
                            rightW = barParts.Right.DesiredSize.Width;
                        }
                    }
                    bool stillTight = width < NarrowBar || (canMeasure && chainW + 64 + tabsW + rightW + 12 > width);
                    if (stillTight && hasCommands)
                    {
                        commandsButton.IsVisible = false;
                        if (canMeasure)
                        {
                            barParts.Right.Measure(new Size(double.PositiveInfinity, 32));
                            rightW = barParts.Right.DesiredSize.Width;
                        }
                    }
                    barParts.Title.MaxWidth = canMeasure ? Math.Clamp(width - chainW - tabsW - rightW - 12, 48, 240) : 64;
                }

                void At(Control c, int row, int col, int span = 1)
                {
                    Grid.SetRow(c, row);
                    Grid.SetColumn(c, col);
                    Grid.SetColumnSpan(c, span);
                }
                At(chainButton, 0, 0);
                At(barParts.Title, 0, 1);
                At(barParts.Tabs, 0, 2);
                At(barParts.Right, 0, 5);
                if (wrap) At(view.Toolbar, 1, 0, 6);
                else At(view.Toolbar, 0, 3);
                view.Toolbar.HorizontalAlignment = wrap ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
                view.Toolbar.Margin = wrap ? new Thickness(0, 0, 0, 4) : new Thickness(12, 0, 8, 0);
                double room = !canMeasure ? double.PositiveInfinity : Math.Max(0, width - chainW - titleW - tabsW - rightW);
                view.SetCountShown(wrap || room >= 270);
                view.Toolbar.MaxWidth = wrap
                    ? (canMeasure ? Math.Max(120, width) : double.PositiveInfinity)
                    : (double.IsInfinity(room) ? double.PositiveInfinity : Math.Max(140, room));
            }
            finally
            {
                layingOutBar = false;
            }
        }

        public IMachine Machine => machine;
        public bool IsFloating => floating;
        public DeviceView Parameters => view;
        public bool EditorShown => false;
        public Control EditorContent => null;
        /// <summary>#376: what the machine's second input listens to (hidden when it has one input).</summary>
        public Views.Machines.SidechainPicker Sidechain => sidechain;
        readonly Views.Machines.SidechainPicker sidechain;
        public Button ChainButton => chainButton;
        public Button EditorButton => editorButton;
        public Button ParametersButton => parametersButton;
        public Button BrowseParametersButton => browseParametersButton;
        public Button CommandsButton => commandsButton;
        public Button FloatButton => floatButton;
        public Button PresetsButton => presetsButton;
        public Button TracksButton => tracksButton;
        public Button KeysButton => keysButton;

        /// <summary>The Float button (Dock in a window) was pressed.</summary>
        public event Action FloatToggled;

        /// <summary>#369: the Chain button was pressed to return to the track's device chain.</summary>
        public event Action ChainRequested;

        static string Title(IMachine m) => m.DLL?.Info?.Name is { Length: > 0 } t && t != m.Name ? $"{m.Name} · {t}" : m.Name;

        /// <summary>Whether the machine has a standalone custom NeoEditor or a hosted VST3/CLAP native plug-in GUI.</summary>
        public static bool HasEditor(IMachine m)
        {
            try { return m?.DLL?.GUIFactory != null || StudioMachineUiHost.PluginEditors?.Has(m) == true; }
            catch (Exception) { return false; }
        }

        static bool IsNativePluginOnly(IMachine m) =>
            m?.DLL?.GUIFactory == null
            && ((m as MachineCore)?.ManagedMachine is IBuzzMachineNativeEditor or IPluginParameterHost);

        /// <summary>Opens or raises the machine's standalone NeoEditor or hosted VST3/CLAP native GUI window.</summary>
        public void OpenStandaloneEditor()
        {
            (machine?.Graph?.Buzz as ReBuzzCore)?.UiHost?.OpenGui(machine, null);
        }

        public void RefreshBar()
        {
            bool hasEd = HasEditor(machine);
            bool nativeOnly = IsNativePluginOnly(machine);
            string edText = nativeOnly ? "Plug-in UI" : EditorTab;
            editorButton.Content = edText;
            AutomationProperties.SetName(editorButton, edText);
            ToolTip.SetTip(editorButton, nativeOnly ? "Open or raise the plug-in's own window" : "Open or raise the machine's own editor window");
            editorButton.IsVisible = hasEd;
            Mark(editorButton, false);

            if ((machine as MachineCore)?.ManagedMachine is IPluginParameterHost ph && ph.HasLoadedPlugin && ph.ParameterCount > 0)
            {
                string browseText = $"Browse All Parameters ({ph.ParameterCount})";
                browseParametersButton.Content = browseText;
                AutomationProperties.SetName(browseParametersButton, browseText);
                browseParametersButton.IsVisible = true;
                Mark(browseParametersButton, view.PluginBrowserOpen);
            }
            else
            {
                browseParametersButton.IsVisible = false;
            }

            Mark(commandsButton, false);
            Mark(tracksButton, false);
            Mark(floatButton, false);
            Mark(presetsButton, false);
            LayoutBar(bar.Bounds.Width > 0 ? bar.Bounds.Width : double.PositiveInfinity);
        }

        static Button Tab(string text, string tip)
        {
            var b = StudioButtons.KeepFocus(new Button { Content = text, BorderThickness = new Thickness(1) });
            DeviceView.Face(b, false);
            ToolTip.SetTip(b, tip);
            AutomationProperties.SetName(b, text);
            return b;
        }

        /// <summary>Retained as a safe no-op for caller compatibility: Detail ▸ Device always defaults to Parameters.</summary>
        public void SetEditor(bool editor, bool remember)
        {
            body.Child = view;
            view.Toolbar.IsVisible = true;
            view.Options.IsVisible = true;
            RefreshBar();
            RefreshKeys();
        }

        static void Mark(Button b, bool on) => DeviceView.Face(b, on);

        internal static T Read<T>(string key, T def)
        {
            try { return StudioHost.Current?.Registry == null ? def : StudioHost.Current.Registry.Read(key, def, RegistrySection); }
            catch { return def; }
        }

        internal static void Write<T>(string key, T value)
        {
            try { StudioHost.Current?.Registry?.Write(key, value, RegistrySection); }
            catch { /* a setting that can't be saved is not worth a failed click */ }
        }
    }
}
