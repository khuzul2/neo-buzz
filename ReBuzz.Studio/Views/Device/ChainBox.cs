// #369: one device card in the horizontal track chain. Shows title bar (on/off, Name · Type, Presets, Editor,
// All Controls, Fold) and up to 8 DeviceCells (macros, pinned, then first layout parameters). Folded state is
// remembered per machine for the session.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Buzz.MachineInterface;
using BuzzGUI.Interfaces;
using ReBuzz.Agent;
using ReBuzz.Core;
using ReBuzz.Studio.Shell.Design;
using ReBuzz.Studio.Views.Machines;

namespace ReBuzz.Studio.Views.Device
{
    using Control = Avalonia.Controls.Control;

    internal sealed class ChainBox : Border
    {
        public const double ExpandedWidth = 330;
        public const double FoldedWidth = 40;
        public const int MaxControls = 8;

        // Session-scoped fold memory per machine; weak table avoids retaining deleted machines (#369).
        static readonly ConditionalWeakTable<IMachine, StrongBox<bool>> foldedMemory = new();

        readonly ReBuzzCore core;
        readonly IMachine machine;
        readonly Button powerButton;
        readonly Border titleHost;
        readonly TextBlock titleText;
        readonly Button presetsButton;
        readonly Button editorButton;
        readonly Button allControlsButton;
        readonly Button foldButton;
        readonly Button unfoldButton;
        readonly WrapPanel cellsPanel;
        readonly ScrollViewer cellsScroller;
        readonly DockPanel expandedRoot;
        readonly DockPanel foldedRoot;
        readonly List<DeviceCell> cells = new();
        readonly ModulatorStrip strip;
        readonly TextBlock foldedName;
        readonly SidechainPicker sidechain;

        bool selected;
        bool folded;
        bool isEffect;
        bool canPower;
        bool lastOn = true;

        public ChainBox(ReBuzzCore core, IMachine machine, bool selected, Action<IModulator> openModulator = null)
        {
            this.core = core;
            this.machine = machine;
            this.selected = selected;
            folded = foldedMemory.TryGetValue(machine, out var box) && box.Value;

            isEffect = machine.DLL?.Info?.Type == MachineType.Effect && !machine.IsControlMachine;
            canPower = machine.DLL?.Info?.Type != MachineType.Master && !machine.IsControlMachine;

            Background = StudioTokens.SurfaceBaseBrush;
            CornerRadius = new CornerRadius(6);
            VerticalAlignment = VerticalAlignment.Stretch;
            ClipToBounds = true;
            AutomationProperties.SetName(this, "Device: " + machine.Name);

            // Any click anywhere on the box selects its machine (#369).
            AddHandler(PointerPressedEvent, OnAnyPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);

            // Row 1: On/Off + Title + Fold
            powerButton = StudioButtons.Icon(StudioButtons.KeepFocus(new Button
            {
                Content = "●",
                VerticalAlignment = VerticalAlignment.Center,
                IsVisible = canPower,
            }), isEffect ? "Bypass " + machine.Name : "Mute " + machine.Name,
                isEffect ? "Bypass or enable this effect" : "Mute or unmute this instrument");
            powerButton.Click += (s, e) => TogglePower();

            titleText = new TextBlock
            {
                Text = FormatTitle(machine),
                FontSize = StudioTokens.FontBody,
                FontWeight = FontWeight.SemiBold,
                Foreground = StudioTokens.TextPrimaryBrush,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            titleHost = new Border
            {
                Background = Brushes.Transparent,
                Focusable = true,
                Cursor = new Cursor(StandardCursorType.Hand),
                Padding = new Thickness(4, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = titleText,
            };
            AutomationProperties.SetName(titleHost, titleText.Text);
            ToolTip.SetTip(titleHost, "Double-click or press Enter to show all controls");
            titleHost.PointerPressed += (s, e) =>
            {
                if (e.ClickCount == 2)
                {
                    OpenFullRequested?.Invoke(machine);
                    e.Handled = true;
                }
            };
            titleHost.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    OpenFullRequested?.Invoke(machine);
                    e.Handled = true;
                }
            };

            foldButton = StudioButtons.Icon(StudioButtons.KeepFocus(new Button
            {
                Content = "◂",
                VerticalAlignment = VerticalAlignment.Center,
            }), "Fold " + machine.Name, "Fold this device");
            foldButton.Click += (s, e) => SetFolded(true);

            var titleRow = new DockPanel { LastChildFill = true, Margin = new Thickness(4, 4, 4, 2) };
            DockPanel.SetDock(powerButton, Dock.Left);
            DockPanel.SetDock(foldButton, Dock.Right);
            titleRow.Children.Add(powerButton);
            titleRow.Children.Add(foldButton);
            titleRow.Children.Add(titleHost);

            // Row 2: Presets, Editor (when HasEditor), All Controls
            presetsButton = ActionButton("Presets", "Apply a preset, randomize or morph, edit presets, copy and paste");
            presetsButton.Click += (s, e) =>
            {
                LastPresetsMenu = DeviceMenus.Presets(machine, presetsButton, () => Refresh());
                LastPresetsMenu.Open(presetsButton);
            };

            bool hasEditor = DevicePage.HasEditor(machine);
            bool nativeOnly = machine?.DLL?.GUIFactory == null
                && ((machine as MachineCore)?.ManagedMachine is IBuzzMachineNativeEditor or IPluginParameterHost);
            string edLabel = nativeOnly ? "Plug-in UI" : DevicePage.EditorTab;
            editorButton = ActionButton(edLabel, nativeOnly ? "Open or raise the plug-in's own window" : "Open or raise the machine's own editor window");
            editorButton.IsVisible = hasEditor;
            editorButton.Click += (s, e) => (machine?.Graph?.Buzz as ReBuzzCore)?.UiHost?.OpenGui(machine, null);

            allControlsButton = ActionButton("All Controls", "Show all parameters for this device");
            allControlsButton.Click += (s, e) =>
            {
                SelectRequested?.Invoke(machine);
                OpenFullRequested?.Invoke(machine);
            };

            var actionRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                Margin = new Thickness(6, 0, 6, 4),
                Children = { presetsButton, editorButton, allControlsButton },
            };

            // #376: what the device's second input listens to.
            sidechain = new SidechainPicker(core, machine) { Margin = new Thickness(6, 0, 6, 4) };

            var header = new Border
            {
                Background = StudioTokens.SurfacePanelBrush,
                BorderBrush = StudioTokens.SurfaceBorderBrush,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = new StackPanel { Children = { titleRow, actionRow, sidechain } },
            };

            cellsPanel = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(6, 4),
            };
            cellsScroller = new ScrollViewer
            {
                Content = cellsPanel,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Focusable = false,
            };

            expandedRoot = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(header, Dock.Top);
            expandedRoot.Children.Add(header);
            if (openModulator != null && !machine.IsControlMachine)
            {
                // What moves this device's controls, docked at its edge (#369).
                strip = new ModulatorStrip(machine, openModulator) { Margin = new Thickness(6, 6, 0, 6) };
                DockPanel.SetDock(strip, Dock.Left);
                expandedRoot.Children.Add(strip);
            }
            expandedRoot.Children.Add(cellsScroller);

            // Folded view: 40 pt bar with unfold button and machine name written upward (#369).
            unfoldButton = StudioButtons.Icon(StudioButtons.KeepFocus(new Button
            {
                Content = "▸",
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 4, 0, 4),
            }), "Unfold " + machine.Name, "Unfold this device");
            unfoldButton.Click += (s, e) => SetFolded(false);

            var verticalName = new LayoutTransformControl
            {
                LayoutTransform = new RotateTransform(-90),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = foldedName = new TextBlock
                {
                    Text = machine.Name,
                    FontSize = StudioTokens.FontBody,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = StudioTokens.TextPrimaryBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 140,
                },
            };

            foldedRoot = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(unfoldButton, Dock.Top);
            foldedRoot.Children.Add(unfoldButton);
            foldedRoot.Children.Add(verticalName);

            Child = new Grid { Children = { expandedRoot, foldedRoot } };

            RebuildCells();
            ApplySelection();
            ApplyFolded();
            SyncPower();
        }

        public IMachine Machine => machine;
        public bool IsSelected => selected;
        public bool IsFolded => folded;
        public Button PowerButton => powerButton;
        public Border TitleHost => titleHost;
        public string TitleText => titleText.Text ?? "";
        public Button PresetsButton => presetsButton;
        public Button EditorButton => editorButton;
        public Button AllControlsButton => allControlsButton;
        public Button FoldButton => foldButton;
        public Button UnfoldButton => unfoldButton;
        public IReadOnlyList<DeviceCell> Cells => cells;
        public ModulatorStrip Strip => strip;
        public SidechainPicker Sidechain => sidechain;
        public ContextMenu LastPresetsMenu { get; private set; }

        public event Action<IMachine> SelectRequested;
        public event Action<IMachine> OpenFullRequested;
        public event Action FoldChanged;

        static string FormatTitle(IMachine m) =>
            m.DLL?.Info?.Name is { Length: > 0 } t && t != m.Name ? $"{m.Name} · {t}" : m.Name;

        Button ActionButton(string text, string tip)
        {
            var b = StudioButtons.KeepFocus(new Button { Content = text, BorderThickness = new Thickness(1) });
            DeviceView.Face(b, false);
            AutomationProperties.SetName(b, text + " of " + machine.Name);
            ToolTip.SetTip(b, tip);
            return b;
        }

        void OnAnyPointerPressed(object sender, PointerPressedEventArgs e)
        {
            SelectRequested?.Invoke(machine);
        }

        void TogglePower()
        {
            if (!canPower) return;
            if (isEffect)
                MachineEdits.Bypass(core, new[] { machine }, !machine.IsBypassed);
            else
                MachineEdits.Mute(core, new[] { machine }, !machine.IsMuted);
            SyncPower();
        }

        public void SetSelected(bool value)
        {
            if (selected == value) return;
            selected = value;
            ApplySelection();
        }

        void ApplySelection()
        {
            BorderBrush = selected ? StudioTokens.AccentBrush : StudioTokens.SurfaceBorderBrush;
            BorderThickness = selected ? new Thickness(2) : new Thickness(1);
        }

        public void SetFolded(bool value)
        {
            if (folded == value) return;
            folded = value;
            foldedMemory.GetOrCreateValue(machine).Value = value;
            ApplyFolded();
            FoldChanged?.Invoke();
        }

        void ApplyFolded()
        {
            Width = folded ? FoldedWidth : ExpandedWidth;
            expandedRoot.IsVisible = !folded;
            foldedRoot.IsVisible = folded;
        }

        public void RebuildCells()
        {
            cells.Clear();
            cellsPanel.Children.Clear();
            var layout = DeviceLayout.Build(machine);
            var picked = ChainModel.PickControls(machine, layout, core, MaxControls);
            var accent = DeviceColour.Of(machine);
            foreach (var p in picked)
            {
                var param = p;
                var cell = new DeviceCell(
                    machine, param, core, accent,
                    c => DeviceMenus.OpenMoves(machine, param, c.BeginType, () => RebuildCells(), c),
                    _ => { },
                    labelOverride: param.MacroLabel);
                cells.Add(cell);
                cellsPanel.Children.Add(cell);
            }
        }

        /// <summary>The machine was renamed: the title and every button's name follow.</summary>
        void SyncName()
        {
            string title = FormatTitle(machine);
            if (titleText.Text == title) return;
            titleText.Text = title;
            foldedName.Text = machine.Name;
            AutomationProperties.SetName(this, "Device: " + machine.Name);
            AutomationProperties.SetName(titleHost, title);
            AutomationProperties.SetName(powerButton, (isEffect ? "Bypass " : "Mute ") + machine.Name);
            AutomationProperties.SetName(foldButton, "Fold " + machine.Name);
            AutomationProperties.SetName(unfoldButton, "Unfold " + machine.Name);
            foreach (var b in new[] { presetsButton, editorButton, allControlsButton }) AutomationProperties.SetName(b, b.Content + " of " + machine.Name);
        }

        /// <summary>The modulators at the edge, as they are now.</summary>
        public void RefreshModulators() { if (!folded) strip?.Refresh(); }

        public void Refresh()
        {
            SyncPower();
            SyncName();
            if (folded) return;
            sidechain.Refresh();
            foreach (var c in cells)
                if (!c.Busy) c.Sync();
        }

        void SyncPower()
        {
            if (!canPower) return;
            bool on = isEffect ? !machine.IsBypassed : !machine.IsMuted;
            lastOn = on;
            powerButton.Content = on ? "●" : "○";
            powerButton.Foreground = on ? StudioTokens.AccentBrush : StudioTokens.TextSecondaryBrush;
            cellsScroller.Opacity = on ? 1.0 : 0.45;
        }

        internal bool IsOn => lastOn;
    }
}
