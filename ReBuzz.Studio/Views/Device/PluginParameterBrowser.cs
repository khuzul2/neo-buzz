// Fork (AUD3-05, User Decision #3): Neo Plug & Neo Plug FX UI in Detail ▸ Device:
//  1. PluginChooserPanel: interactive searchable "Choose Plug-in…" picker when empty (NothingLoaded), with 1-step Undo/Redo.
//  2. PluginParameterBrowser: searchable "Browse All Parameters (N)" panel listing all native VST3/CLAP parameters (even 500+
//     beyond Slot 64), live normalized value sliders with formatted readouts, and 1-click remapping of any parameter into Slot 1..64.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Buzz.MachineInterface;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Studio.Shell.Design;

namespace ReBuzz.Studio.Views.Device
{
    using Control = Avalonia.Controls.Control;

    internal static class PluginHostEdits
    {
        public static bool ChoosePlugin(ReBuzzCore core, IMachine machine, IPluginParameterHost host, string display)
        {
            if (host == null || string.IsNullOrWhiteSpace(display)) return false;
            var before = host.CapturePluginState();
            if (!host.ChoosePlugin(display)) return false;
            var after = host.CapturePluginState();
            if (core?.SongCore?.ActionStack is { } stack && machine != null)
                stack.Do(new PluginStateAction(core, machine.Name, "Load plug-in " + display, before, after, alreadyApplied: true));
            return true;
        }

        public static bool BindSlot(ReBuzzCore core, IMachine machine, IPluginParameterHost host, uint parameterId, int slotIndex)
        {
            if (host == null) return false;
            var before = host.CapturePluginState();
            if (!host.BindParameterToSlot(parameterId, slotIndex)) return false;
            var after = host.CapturePluginState();
            if (core?.SongCore?.ActionStack is { } stack && machine != null)
                stack.Do(new PluginStateAction(core, machine.Name, $"Bind plug-in parameter to Slot {slotIndex + 1}", before, after, alreadyApplied: true));
            return true;
        }

        public static bool UnbindSlot(ReBuzzCore core, IMachine machine, IPluginParameterHost host, int slotIndex)
        {
            if (host == null) return false;
            var before = host.CapturePluginState();
            if (!host.UnbindSlot(slotIndex)) return false;
            var after = host.CapturePluginState();
            if (core?.SongCore?.ActionStack is { } stack && machine != null)
                stack.Do(new PluginStateAction(core, machine.Name, $"Unbind Slot {slotIndex + 1}", before, after, alreadyApplied: true));
            return true;
        }

        public static void RecordParameterChange(ReBuzzCore core, IMachine machine, uint parameterId, string name, double from, double to)
        {
            if (core?.SongCore?.ActionStack is not { } stack || machine == null || Math.Abs(from - to) < 1e-7) return;
            stack.Do(new PluginParameterValueAction(core, machine.Name, parameterId, name, from, to));
        }

        static IPluginParameterHost FindHost(ReBuzzCore core, string machineName) =>
            (core?.SongCore?.MachinesList.FirstOrDefault(m => m.Name == machineName) as MachineCore)?.ManagedMachine as IPluginParameterHost;

        sealed class PluginStateAction : IAction, BuzzGUI.Common.IHistoryAction
        {
            readonly ReBuzzCore core;
            readonly string machineName;
            readonly string historyName;
            readonly object before;
            readonly object after;
            bool skipFirstDo;

            public PluginStateAction(ReBuzzCore core, string machineName, string historyName, object before, object after, bool alreadyApplied)
            {
                this.core = core;
                this.machineName = machineName;
                this.historyName = historyName;
                this.before = before;
                this.after = after;
                skipFirstDo = alreadyApplied;
            }

            string BuzzGUI.Common.IHistoryAction.HistoryName => historyName;
            long BuzzGUI.Common.IHistoryAction.HistoryBytes => 0;
            IEnumerable<KeyValuePair<object, long>> BuzzGUI.Common.IHistoryAction.HistoryBlobs => null;

            public void Do()
            {
                if (skipFirstDo)
                {
                    skipFirstDo = false;
                    core?.SetModifiedFlag();
                    return;
                }
                FindHost(core, machineName)?.RestorePluginState(after);
                core?.SetModifiedFlag();
            }

            public void Undo()
            {
                FindHost(core, machineName)?.RestorePluginState(before);
                core?.SetModifiedFlag();
            }
        }

        sealed class PluginParameterValueAction : IAction, BuzzGUI.Common.IHistoryAction
        {
            readonly ReBuzzCore core;
            readonly string machineName;
            readonly uint parameterId;
            readonly string paramName;
            readonly double from, to;

            public PluginParameterValueAction(ReBuzzCore core, string machineName, uint parameterId, string paramName, double from, double to)
            {
                this.core = core;
                this.machineName = machineName;
                this.parameterId = parameterId;
                this.paramName = paramName;
                this.from = from;
                this.to = to;
            }

            string BuzzGUI.Common.IHistoryAction.HistoryName => $"Set {machineName} {paramName}";
            long BuzzGUI.Common.IHistoryAction.HistoryBytes => 0;
            IEnumerable<KeyValuePair<object, long>> BuzzGUI.Common.IHistoryAction.HistoryBlobs => null;

            public void Do()
            {
                FindHost(core, machineName)?.SetParameterNormalized(parameterId, to);
                core?.SetModifiedFlag();
            }

            public void Undo()
            {
                FindHost(core, machineName)?.SetParameterNormalized(parameterId, from);
                core?.SetModifiedFlag();
            }
        }
    }

    /// <summary>Interactive searchable "Choose Plug-in…" picker shown when Neo Plug / Neo Plug FX has no plug-in loaded.</summary>
    internal sealed class PluginChooserPanel : Border
    {
        readonly IMachine machine;
        readonly IPluginParameterHost host;
        readonly TextBox searchBox;
        readonly ListBox listBox;
        readonly Button loadButton;
        readonly Button rescanButton;
        readonly TextBlock emptyHint;
        List<string> allPlugins = new();
        List<string> filteredPlugins = new();

        public event Action PluginChosen;

        public PluginChooserPanel(IMachine machine, IPluginParameterHost host, string headingText)
        {
            this.machine = machine;
            this.host = host;
            MaxWidth = 540;
            Padding = new Thickness(16, 12);
            HorizontalAlignment = HorizontalAlignment.Center;
            VerticalAlignment = VerticalAlignment.Center;
            Background = StudioTokens.SurfaceControlBrush;
            BorderBrush = StudioTokens.SurfaceBorderBrush;
            BorderThickness = new Thickness(1);
            CornerRadius = new CornerRadius(6);

            var title = new TextBlock
            {
                Text = headingText,
                FontSize = StudioTokens.FontBody,
                FontWeight = FontWeight.SemiBold,
                Foreground = StudioTokens.TextPrimaryBrush,
            };

            rescanButton = new Button
            {
                Content = "Rescan",
                MinHeight = 0,
                Height = 24,
                Padding = new Thickness(10, 0),
                FontSize = StudioTokens.FontCaption,
                VerticalContentAlignment = VerticalAlignment.Center,
            };
            DockPanel.SetDock(rescanButton, Dock.Right);
            rescanButton.Click += (s, e) =>
            {
                host?.RescanPlugins();
                ReloadList();
            };

            var topRow = new DockPanel { LastChildFill = true, Children = { rescanButton, title } };

            searchBox = new TextBox
            {
                Watermark = "Choose Plug-in…",
                MinHeight = 0,
                Height = 26,
                Padding = new Thickness(8, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                FontSize = StudioTokens.FontBody,
            };
            AutomationProperties.SetName(searchBox, "Choose Plug-in…");
            searchBox.TextChanged += (s, e) => ApplyFilter();
            searchBox.KeyDown += (s, e) =>
            {
                if (e.Key is Key.Enter or Key.Return && ChooseSelected()) e.Handled = true;
            };

            listBox = new ListBox
            {
                MinHeight = 84,
                MaxHeight = 160,
                FontSize = StudioTokens.FontBody,
            };
            AutomationProperties.SetName(listBox, "Available plug-ins");
            listBox.SelectionChanged += (s, e) => UpdateButtons();
            listBox.DoubleTapped += (s, e) =>
            {
                if (ChooseSelected()) e.Handled = true;
            };
            listBox.KeyDown += (s, e) =>
            {
                if (e.Key is Key.Enter or Key.Return && ChooseSelected()) e.Handled = true;
            };

            emptyHint = new TextBlock
            {
                Text = "No scanned plug-ins match. Check Preferences ▸ Plug-ins or click Rescan.",
                FontSize = StudioTokens.FontCaption,
                Foreground = StudioTokens.TextSecondaryBrush,
                IsVisible = false,
            };

            loadButton = new Button
            {
                Content = "Choose Plug-in…",
                MinHeight = 0,
                Height = 26,
                Padding = new Thickness(12, 0),
                FontSize = StudioTokens.FontBody,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalContentAlignment = VerticalAlignment.Center,
                IsEnabled = false,
            };
            AutomationProperties.SetName(loadButton, "Load Plug-in");
            loadButton.Click += (s, e) => ChooseSelected();

            Child = new StackPanel
            {
                Spacing = 8,
                MinWidth = 340,
                Children = { topRow, searchBox, listBox, emptyHint, loadButton },
            };

            ReloadList();
        }

        public TextBox SearchBox => searchBox;
        public ListBox PluginList => listBox;
        public Button LoadButton => loadButton;
        public Button RescanButton => rescanButton;
        public IReadOnlyList<string> FilteredPlugins => filteredPlugins;

        public void ReloadList()
        {
            allPlugins = host?.GetAvailablePlugins()?.ToList() ?? new List<string>();
            ApplyFilter();
        }

        void ApplyFilter()
        {
            var words = (searchBox.Text ?? "").Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            filteredPlugins = allPlugins
                .Where(n => words.All(w => n.Contains(w, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            listBox.ItemsSource = filteredPlugins;
            listBox.IsVisible = filteredPlugins.Count > 0;
            emptyHint.IsVisible = filteredPlugins.Count == 0;
            if (filteredPlugins.Count > 0 && listBox.SelectedItem == null)
                listBox.SelectedIndex = 0;
            UpdateButtons();
        }

        void UpdateButtons()
        {
            loadButton.IsEnabled = listBox.SelectedItem is string s && s.Length > 0;
        }

        public bool Choose(string display)
        {
            var core = DeviceEdits.CoreOf(machine);
            if (!PluginHostEdits.ChoosePlugin(core, machine, host, display)) return false;
            PluginChosen?.Invoke();
            return true;
        }

        public bool ChooseSelected() =>
            listBox.SelectedItem is string display && Choose(display);
    }

    /// <summary>Searchable "Browse All Parameters (N)" panel for Neo Plug & Neo Plug FX (>64 native parameters + 1-click slot binding).</summary>
    internal sealed class PluginParameterBrowser : Border
    {
        readonly IMachine machine;
        readonly TextBox searchBox;
        readonly Button unboundButton;
        readonly ComboBox targetSlotBox;
        readonly TextBlock summaryText;
        readonly Button closeButton;
        readonly ListBox listBox;

        IPluginParameterHost host;
        List<PluginParameterEntry> allEntries = new();
        List<RowModel> shownRows = new();
        bool unboundOnly;
        bool refreshingSlots;

        public event Action MappingOrValueChanged;
        public event Action CloseRequested;

        internal sealed class RowModel
        {
            public PluginParameterEntry Entry { get; set; }
            public string IndexText => "#" + (Entry.Index + 1).ToString(CultureInfo.InvariantCulture);
            public string TitleText => Entry.Group.Length > 0 ? $"{Entry.Group} · {Entry.Name}" : Entry.Name;
            public string SlotBadge => Entry.BoundSlot >= 0 ? $"Slot {Entry.BoundSlot + 1}" : "Unbound";
        }

        public PluginParameterBrowser(IMachine machine)
        {
            this.machine = machine;
            host = (machine as MachineCore)?.ManagedMachine as IPluginParameterHost;
            Background = StudioTokens.SurfacePanelBrush;
            BorderBrush = StudioTokens.SurfaceBorderBrush;
            BorderThickness = new Thickness(0, 0, 0, 1);
            Padding = new Thickness(12, 8);

            searchBox = new TextBox
            {
                Watermark = "Search all plug-in parameters…",
                Width = 220,
                MinHeight = 0,
                Height = 24,
                Padding = new Thickness(8, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                FontSize = StudioTokens.FontCaption,
            };
            AutomationProperties.SetName(searchBox, "Search plug-in parameters");
            searchBox.TextChanged += (s, e) => ApplyFilter();

            unboundButton = new Button
            {
                Content = "Unbound Only",
                MinHeight = 0,
                Height = 24,
                Padding = new Thickness(8, 0),
                FontSize = StudioTokens.FontCaption,
                VerticalContentAlignment = VerticalAlignment.Center,
            };
            unboundButton.Click += (s, e) =>
            {
                unboundOnly = !unboundOnly;
                unboundButton.Background = unboundOnly ? StudioTokens.SelectionFillBrush : StudioTokens.SurfaceControlBrush;
                ApplyFilter();
            };

            targetSlotBox = new ComboBox
            {
                Width = 190,
                MinHeight = 0,
                Height = 24,
                FontSize = StudioTokens.FontCaption,
                VerticalContentAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetName(targetSlotBox, "Target slot");

            summaryText = new TextBlock
            {
                FontSize = StudioTokens.FontCaption,
                Foreground = StudioTokens.TextSecondaryBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0),
            };

            closeButton = new Button
            {
                Content = "Done",
                MinHeight = 0,
                Height = 24,
                Padding = new Thickness(10, 0),
                FontSize = StudioTokens.FontCaption,
                VerticalContentAlignment = VerticalAlignment.Center,
            };
            DockPanel.SetDock(closeButton, Dock.Right);
            closeButton.Click += (s, e) => CloseRequested?.Invoke();

            var controlsLeft = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    searchBox,
                    unboundButton,
                    new TextBlock { Text = "Bind to:", FontSize = StudioTokens.FontCaption, Foreground = StudioTokens.TextSecondaryBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) },
                    targetSlotBox,
                    summaryText,
                },
            };
            var header = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 6), Children = { closeButton, controlsLeft } };

            listBox = new ListBox
            {
                MinHeight = 120,
                ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<RowModel>((row, _) => BuildRowControl(row)),
            };
            AutomationProperties.SetName(listBox, "All plug-in parameters");

            var dock = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(header, Dock.Top);
            dock.Children.Add(header);
            dock.Children.Add(listBox);
            Child = dock;
        }

        public TextBox SearchBox => searchBox;
        public Button UnboundOnlyButton => unboundButton;
        public ComboBox TargetSlotBox => targetSlotBox;
        public ListBox ParameterList => listBox;
        public string Summary => summaryText.Text;
        public IReadOnlyList<PluginParameterEntry> AllParameters => allEntries;
        public IReadOnlyList<PluginParameterEntry> FilteredParameters => shownRows.Select(r => r.Entry).ToList();

        public bool UnboundOnly
        {
            get => unboundOnly;
            set
            {
                if (unboundOnly == value) return;
                unboundOnly = value;
                unboundButton.Background = unboundOnly ? StudioTokens.SelectionFillBrush : StudioTokens.SurfaceControlBrush;
                ApplyFilter();
            }
        }

        public void Reload()
        {
            host = (machine as MachineCore)?.ManagedMachine as IPluginParameterHost;
            allEntries = host?.HasLoadedPlugin == true ? host.GetParameters().ToList() : new List<PluginParameterEntry>();
            PopulateSlotChoices();
            ApplyFilter();
        }

        void PopulateSlotChoices()
        {
            refreshingSlots = true;
            try
            {
                int prev = targetSlotBox.SelectedIndex;
                int slots = host?.SlotCount ?? 64;
                var bySlot = allEntries.Where(e => e.BoundSlot >= 0).ToDictionary(e => e.BoundSlot, e => e.Name);
                var items = new List<string>(slots + 1) { "Auto (Next Free / Slot 64)" };
                for (int s = 0; s < slots; s++)
                    items.Add(bySlot.TryGetValue(s, out var name) ? $"Slot {s + 1} — {name}" : $"Slot {s + 1} (Free)");
                targetSlotBox.ItemsSource = items;
                targetSlotBox.SelectedIndex = prev >= 0 && prev < items.Count ? prev : 0;
            }
            finally
            {
                refreshingSlots = false;
            }
        }

        int ChooseTargetSlotIndex(PluginParameterEntry entry)
        {
            int slots = host?.SlotCount ?? 64;
            if (!refreshingSlots && targetSlotBox.SelectedIndex > 0 && targetSlotBox.SelectedIndex <= slots)
                return targetSlotBox.SelectedIndex - 1;
            if (entry.BoundSlot >= 0 && entry.BoundSlot < slots)
                return entry.BoundSlot;
            var used = new HashSet<int>(allEntries.Where(e => e.BoundSlot >= 0).Select(e => e.BoundSlot));
            for (int s = 0; s < slots; s++)
                if (!used.Contains(s)) return s;
            return slots - 1;
        }

        void ApplyFilter()
        {
            var words = (searchBox.Text ?? "").Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            shownRows = allEntries
                .Where(e => !unboundOnly || e.BoundSlot < 0)
                .Where(e => words.Length == 0 || words.All(w =>
                    e.Name.Contains(w, StringComparison.OrdinalIgnoreCase)
                    || e.Group.Contains(w, StringComparison.OrdinalIgnoreCase)
                    || (e.Index + 1).ToString(CultureInfo.InvariantCulture) == w.TrimStart('#')
                    || (e.BoundSlot >= 0 && $"slot {e.BoundSlot + 1}".Contains(w, StringComparison.OrdinalIgnoreCase))))
                .Select(e => new RowModel { Entry = e })
                .ToList();
            listBox.ItemsSource = shownRows;
            int boundCount = allEntries.Count(e => e.BoundSlot >= 0);
            summaryText.Text = words.Length == 0 && !unboundOnly
                ? $"{allEntries.Count} parameters · {boundCount} in slots"
                : $"{shownRows.Count} of {allEntries.Count} · {boundCount} in slots";
        }

        /// <summary>Edits any native plug-in parameter (bound or ≥ 65 unbound) live, optionally recording 1 undo step.</summary>
        public void SetParameterValue(uint parameterId, double normalizedValue, bool recordUndo = true)
        {
            if (host == null) return;
            normalizedValue = Math.Clamp(normalizedValue, 0.0, 1.0);
            double before = host.GetParameterNormalized(parameterId);
            host.SetParameterNormalized(parameterId, normalizedValue);
            var existing = allEntries.FirstOrDefault(e => e.Id == parameterId);
            if (recordUndo)
                PluginHostEdits.RecordParameterChange(DeviceEdits.CoreOf(machine), machine, parameterId, existing.Name ?? ("#" + parameterId), before, normalizedValue);
            Reload();
            MappingOrValueChanged?.Invoke();
        }

        /// <summary>Binds native parameter <paramref name="parameterId"/> into <paramref name="slotIndex"/> (0 .. SlotCount - 1) as 1 undo step.</summary>
        public bool BindToSlot(uint parameterId, int slotIndex)
        {
            if (host == null) return false;
            bool ok = PluginHostEdits.BindSlot(DeviceEdits.CoreOf(machine), machine, host, parameterId, slotIndex);
            if (!ok) return false;
            Reload();
            MappingOrValueChanged?.Invoke();
            return true;
        }

        Control BuildRowControl(RowModel row)
        {
            if (row == null) return new Border();
            var entry = row.Entry;
            var grid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("44,*,150,86,74,94"),
                ColumnSpacing = 8,
                Height = 26,
                VerticalAlignment = VerticalAlignment.Center,
            };

            var idxText = new TextBlock
            {
                Text = row.IndexText,
                FontSize = StudioTokens.FontCaption,
                Foreground = StudioTokens.TextSecondaryBrush,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(idxText, 0);

            var titleText = new TextBlock
            {
                Text = row.TitleText,
                FontSize = StudioTokens.FontBody,
                Foreground = StudioTokens.TextPrimaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTip.SetTip(titleText, $"{row.IndexText} {row.TitleText} (ID {entry.Id})");
            Grid.SetColumn(titleText, 1);

            var valReadout = new TextBlock
            {
                Text = entry.ValueText,
                FontSize = StudioTokens.FontCaption,
                Foreground = StudioTokens.TextPrimaryBrush,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(valReadout, 3);

            var slider = new Slider
            {
                Minimum = 0.0,
                Maximum = 1.0,
                Value = entry.NormalizedValue,
                IsEnabled = !entry.IsReadOnly,
                TickFrequency = entry.Steps > 0 ? 1.0 / entry.Steps : 0.01,
                IsSnapToTickEnabled = entry.Steps > 0,
                VerticalAlignment = VerticalAlignment.Center,
            };
            double dragStart = entry.NormalizedValue;
            bool dragging = false;
            slider.AddHandler(InputElement.PointerPressedEvent, (s, e) =>
            {
                dragging = true;
                dragStart = host?.GetParameterNormalized(entry.Id) ?? slider.Value;
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            slider.PropertyChanged += (s, e) =>
            {
                if (e.Property != Avalonia.Controls.Primitives.RangeBase.ValueProperty || host == null) return;
                double v = slider.Value;
                host.SetParameterNormalized(entry.Id, v);
                valReadout.Text = host.DescribeParameter(entry.Id, v);
                if (!dragging)
                {
                    PluginHostEdits.RecordParameterChange(DeviceEdits.CoreOf(machine), machine, entry.Id, entry.Name, dragStart, v);
                    dragStart = v;
                    MappingOrValueChanged?.Invoke();
                }
            };
            slider.AddHandler(InputElement.PointerReleasedEvent, (s, e) =>
            {
                if (!dragging) return;
                dragging = false;
                PluginHostEdits.RecordParameterChange(DeviceEdits.CoreOf(machine), machine, entry.Id, entry.Name, dragStart, slider.Value);
                dragStart = slider.Value;
                MappingOrValueChanged?.Invoke();
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            Grid.SetColumn(slider, 2);

            var slotBadge = new TextBlock
            {
                Text = row.SlotBadge,
                FontSize = StudioTokens.FontCaption,
                Foreground = entry.BoundSlot >= 0 ? StudioTokens.AccentBrush : StudioTokens.TextSecondaryBrush,
                FontWeight = entry.BoundSlot >= 0 ? FontWeight.SemiBold : FontWeight.Normal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(slotBadge, 4);

            var bindBtn = new Button
            {
                Content = entry.BoundSlot >= 0 ? "Remap Slot" : "Bind to Slot",
                MinHeight = 0,
                Height = 22,
                Padding = new Thickness(8, 0),
                FontSize = StudioTokens.FontCaption,
                IsEnabled = !entry.IsReadOnly,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
            };
            bindBtn.Click += (s, e) =>
            {
                int slot = ChooseTargetSlotIndex(entry);
                BindToSlot(entry.Id, slot);
            };
            Grid.SetColumn(bindBtn, 5);

            grid.Children.Add(idxText);
            grid.Children.Add(titleText);
            grid.Children.Add(slider);
            grid.Children.Add(valReadout);
            grid.Children.Add(slotBadge);
            grid.Children.Add(bindBtn);
            return grid;
        }
    }
}
