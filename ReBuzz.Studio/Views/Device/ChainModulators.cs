// Fork (docs/specs/ux-overhaul.md SU3, #369): the modulators of a device chain. Each box has a strip with the modulators that move one of its
// controls; a click opens that modulator beside the chain: its live shape, its main controls, what it drives and how much, and the handle to
// drag onto any control. The targets are the same ones the matrix and the machine view edit (ModulationEdits), one undo step each.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using BuzzGUI.Interfaces;
using NeoBuzz.Editor;
using ReBuzz.Agent;
using ReBuzz.Core;
using ReBuzz.Studio.Shell.Design;

namespace ReBuzz.Studio.Views.Device
{
    using Control = Avalonia.Controls.Control;

    /// <summary>What the strips and the card read from the song (no controls).</summary>
    internal static class ChainModulation
    {
        /// <summary>The installed modulators, in the order the "+" lists them.</summary>
        static readonly string[] Modulators = { "Neo LFO", "Neo Envelope", "Neo Step", "Neo Macro", "Neo Random", "Neo Follow" };

        /// <summary>The song's modulators that drive a parameter of this machine, by name.</summary>
        public static IReadOnlyList<IModulator> Driving(IMachine target) =>
            target == null ? Array.Empty<IModulator>()
                : InSong(target.Graph?.Buzz as ReBuzzCore).Where(m => Targets(m).Any(i => i.State == ModulationState.Active && ReferenceEquals(ModulationBoard.Resolve(m, i), target))).ToList();

        /// <summary>Every modulator of the song, by name.</summary>
        public static IReadOnlyList<IModulator> InSong(ReBuzzCore core)
        {
            var machines = core?.SongCore?.Machines;
            if (machines == null) return Array.Empty<IModulator>();
            return ModulationBoard.All().Where(m => m.Machine != null && machines.Contains(m.Machine)).OrderBy(m => m.Machine.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static IReadOnlyList<ModulationInfo> Targets(IModulator m)
        {
            try { return m?.Targets ?? Array.Empty<ModulationInfo>(); }
            catch (Exception) { return Array.Empty<ModulationInfo>(); }     // a machine that is being deleted
        }

        public static IReadOnlyList<IInstrument> Installed(ReBuzzCore core) =>
            core == null ? Array.Empty<IInstrument>()
                : Modulators.Select(n => core.Instruments.FirstOrDefault(i => i.MachineDLL?.Name == n && !i.MachineDLL.IsMissing && !i.MachineDLL.IsCrashed)).Where(i => i != null).ToList();

        /// <summary>A new modulator beside a machine: one undo step. It drives nothing until its handle is dropped on a control.</summary>
        public static IModulator Add(ReBuzzCore core, IInstrument kind, IMachine near)
        {
            var at = near?.Position ?? Tuple.Create(0f, 0f);
            return ModulationBoard.Of(Machines.MachineEdits.Create(core, kind, at.Item1 - 0.15f, at.Item2 - 0.2f));
        }

        /// <summary>The modulator's color: the one its machine has everywhere.</summary>
        public static IBrush BrushOf(IModulator m) => StudioTokens.Themed(() => DeviceColour.Of(m.Machine));
    }

    /// <summary>The strip at a box's edge: one button per modulator that moves the machine, then "+".</summary>
    internal sealed class ModulatorStrip : StackPanel
    {
        public const double ButtonSize = 28;
        readonly IMachine machine;
        readonly Action<IModulator> open;
        readonly Button add;
        string signature;

        public ModulatorStrip(IMachine machine, Action<IModulator> open)
        {
            this.machine = machine;
            this.open = open;
            Spacing = 4;
            AutomationProperties.SetName(this, "Modulators of " + machine.Name);
            add = Face(new Button { Content = "+" }, "Add a modulator to " + machine.Name, "Add a modulator, or open one that is in the song · then drag its handle onto a control");
            add.Click += (s, e) => Menu().Open(add);
            Refresh();
        }

        public Button AddButton => add;
        public IReadOnlyList<Button> Buttons => Children.OfType<Button>().Where(b => b != add).ToList();

        static Button Face(Button b, string name, string tip)
        {
            b.Width = b.Height = ButtonSize;
            b.Padding = new Thickness(0);
            b.HorizontalContentAlignment = HorizontalAlignment.Center;
            b.VerticalContentAlignment = VerticalAlignment.Center;
            b.FontSize = StudioTokens.FontCaption;
            AutomationProperties.SetName(b, name);
            ToolTip.SetTip(b, tip);
            return b;
        }

        /// <summary>Rebuilds the buttons when the modulators that move the machine changed.</summary>
        public void Refresh()
        {
            var now = ChainModulation.Driving(machine);
            string key = string.Join("\n", now.Select(m => m.Machine.Name));
            if (key == signature) return;
            signature = key;
            Children.Clear();
            foreach (var m in now)
            {
                var modulator = m;
                var b = Face(new Button { Content = Short(m), BorderThickness = new Thickness(2), BorderBrush = ChainModulation.BrushOf(m) },
                    "Open " + m.Machine.Name, $"{m.Machine.Name} moves {What(m)} · click to open it");
                b.Click += (s, e) => open(modulator);
                Children.Add(b);
            }
            Children.Add(add);
        }

        string What(IModulator m)
        {
            var names = ChainModulation.Targets(m).Where(i => ReferenceEquals(ModulationBoard.Resolve(m, i), machine)).Select(i => i.Param).Distinct().ToList();
            return names.Count <= 3 ? string.Join(", ", names) : string.Join(", ", names.Take(3)) + $" and {names.Count - 3} more";
        }

        /// <summary>"LFO", "Env", "Step": the kind, short enough for the button.</summary>
        static string Short(IModulator m)
        {
            string k = m.Kind ?? "";
            return k.Length <= 4 ? k : k.Substring(0, 3);
        }

        internal ContextMenu Menu()
        {
            var core = DeviceEdits.CoreOf(machine);
            var items = new List<Control>();
            foreach (var i in ChainModulation.Installed(core))
            {
                var kind = i;
                var item = new MenuItem { Header = "Add " + kind.MachineDLL.Name };
                item.Click += (s, e) => { if (ChainModulation.Add(core, kind, machine) is { } m) open(m); };
                items.Add(item);
            }
            var song = ChainModulation.InSong(core).Where(m => !ReferenceEquals(m.Machine, machine)).ToList();
            if (song.Count > 0) items.Add(new Separator());
            foreach (var m in song)
            {
                var modulator = m;
                var item = new MenuItem { Header = "Open " + m.Machine.Name.Replace("_", "__") };
                item.Click += (s, e) => open(modulator);
                items.Add(item);
            }
            return new ContextMenu { FontSize = StudioTokens.FontBody, ItemsSource = items };
        }
    }

    /// <summary>The live shape of a modulator: its recent output, oldest on the left.</summary>
    internal sealed class ModulatorScope : Control
    {
        readonly IModulator source;
        readonly IBrush line;
        readonly float[] values = new float[128];
        int count;

        public ModulatorScope(IModulator source)
        {
            this.source = source;
            line = ChainModulation.BrushOf(source);
            Height = 52;
            AutomationProperties.SetName(this, "Shape of " + source.Machine.Name);
        }

        public int Count => count;

        public void Poll()
        {
            try { count = source.ReadScope(values); }
            catch (Exception) { count = 0; }
            InvalidateVisual();
        }

        public override void Render(DrawingContext dc)
        {
            var area = new Rect(Bounds.Size);
            dc.FillRectangle(StudioTokens.SurfaceBaseBrush, area, 4);
            if (count < 2 || area.Width < 8) return;
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                for (int i = 0; i < count; i++)
                {
                    var p = new Point(2 + (area.Width - 4) * i / (count - 1), 3 + (area.Height - 6) * (1 - Math.Clamp(values[i], 0f, 1f)));
                    if (i == 0) c.BeginFigure(p, false); else c.LineTo(p);
                }
                c.EndFigure(false);
            }
            dc.DrawGeometry(null, new Pen(line, 1.5), g);
        }
    }

    /// <summary>A modulator opened beside the chain.</summary>
    internal sealed class ModulatorCard : Border
    {
        public const double CardWidth = 244;
        /// <summary>How many of its controls the card shows; its own box ("All Controls") has the rest.</summary>
        public const int ControlCount = 6;

        readonly IModulator source;
        readonly ReBuzzCore core;
        readonly ModulatorScope scope;
        readonly List<DeviceCell> cells = new();
        readonly StackPanel rows = new() { Spacing = 2 };
        readonly TextBlock none;
        string signature;
        bool filling;

        /// <summary>The close button was pressed.</summary>
        public event Action CloseRequested;
        /// <summary>"All Controls": the modulator's own device page.</summary>
        public event Action<IMachine> ShowAll;

        public ModulatorCard(IModulator source)
        {
            this.source = source;
            core = DeviceEdits.CoreOf(source.Machine);
            Width = CardWidth;
            Padding = new Thickness(10, 8);
            CornerRadius = new CornerRadius(6);
            Background = StudioTokens.SurfacePanelBrush;
            BorderBrush = ChainModulation.BrushOf(source);
            BorderThickness = new Thickness(0, 3, 0, 0);
            AutomationProperties.SetName(this, "Modulator " + source.Machine.Name);

            CloseButton = StudioButtons.Icon(new Button { Content = "✕" }, "Close " + source.Machine.Name, "Close this modulator's card (it goes on working)");
            CloseButton.Click += (s, e) => CloseRequested?.Invoke();
            AllButton = new Button { Content = "All Controls", FontSize = StudioTokens.FontCaption };
            AutomationProperties.SetName(AllButton, "All controls of " + source.Machine.Name);
            ToolTip.SetTip(AllButton, "Show every control of this modulator");
            AllButton.Click += (s, e) => ShowAll?.Invoke(source.Machine);
            var title = new TextBlock { Text = source.Machine.Name, FontWeight = FontWeight.SemiBold, FontSize = StudioTokens.FontBody, Foreground = StudioTokens.TextPrimaryBrush, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            var head = new DockPanel();
            DockPanel.SetDock(CloseButton, Dock.Right);
            DockPanel.SetDock(AllButton, Dock.Right);
            head.Children.Add(CloseButton);
            head.Children.Add(AllButton);
            head.Children.Add(title);

            scope = new ModulatorScope(source);
            var controls = new WrapPanel();
            var accent = DeviceColour.Of(source.Machine);
            foreach (var p in DeviceLayout.Build(source.Machine).Macros.Take(ControlCount))
            {
                var param = p;
                var cell = new DeviceCell(source.Machine, param, core, accent, c => DeviceMenus.ForParam(source.Machine, param, c.BeginType, Poll).Open(c), null, param.MacroLabel);
                cells.Add(cell);
                controls.Children.Add(cell);
            }
            Handle = new ModSourceHandle(source, accent, CardWidth - 20, "Drag onto a control");
            none = new TextBlock { Text = "It drives nothing yet.", FontSize = StudioTokens.FontCaption, Foreground = StudioTokens.TextSecondaryBrush, TextWrapping = TextWrapping.Wrap };
            var stack = new StackPanel { Spacing = 6, Children = { scope, Handle, none, rows, controls } };
            var dock = new DockPanel();
            head.Margin = new Thickness(0, 0, 0, 6);
            DockPanel.SetDock(head, Dock.Top);
            dock.Children.Add(head);
            dock.Children.Add(new ScrollViewer { Content = stack, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
            Child = dock;
            Poll();
        }

        public IModulator Source => source;
        public Button CloseButton { get; }
        public Button AllButton { get; }
        public ModSourceHandle Handle { get; }
        public IReadOnlyList<DeviceCell> Cells => cells;
        /// <summary>The rows of what it drives: the depth field and the remove button of each.</summary>
        internal IReadOnlyList<(ModulationInfo Info, StudioNumberField Depth, Button Remove)> Rows { get; private set; } = Array.Empty<(ModulationInfo, StudioNumberField, Button)>();

        /// <summary>The chain's one timer calls this: the shape, the controls and the rows as they are now.</summary>
        public void Poll()
        {
            scope.Poll();
            foreach (var c in cells) if (!c.Busy) c.Sync();
            var now = ChainModulation.Targets(source).Where(i => i.State != ModulationState.Refused).ToList();
            string key = string.Join("\n", now.Select(i => $"{i.Slot}|{i.Machine}|{i.Param}|{i.Track}|{i.State}"));
            if (key != signature) { signature = key; Fill(now); return; }
            filling = true;
            for (int i = 0; i < now.Count; i++)
                if (Rows[i].Depth.Value != now[i].Depth && !Rows[i].Depth.IsKeyboardFocusWithin) Rows[i].Depth.Value = now[i].Depth;
            filling = false;
        }

        void Fill(List<ModulationInfo> targets)
        {
            rows.Children.Clear();
            var list = new List<(ModulationInfo, StudioNumberField, Button)>();
            foreach (var info in targets)
            {
                int slot = info.Slot;
                string what = info.Machine + " " + info.Param + (info.IsTrack ? " " + (info.Track + 1) : "");
                var name = new TextBlock { Text = info.Param, FontSize = StudioTokens.FontCaption, Foreground = StudioTokens.TextPrimaryBrush, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                ToolTip.SetTip(name, "Drives " + what);
                var depth = new StudioNumberField { Minimum = -100, Maximum = 100, Increment = 5, Value = info.Depth, Width = 64 };
                AutomationProperties.SetName(depth, "Depth on " + what);
                ToolTip.SetTip(depth, "How far it moves " + what + ", in % of its range; negative turns it around");
                depth.ValueChanged += (s, e) =>
                {
                    if (!filling && e.NewValue is decimal v) ModulationEdits.Edit(core, source, slot, i => i.Depth = (int)v);
                };
                var remove = StudioButtons.Icon(new Button { Content = "✕" }, "Stop driving " + what, "Stop driving " + what + " (it goes back to the value you set)");
                remove.Click += (s, e) => { ModulationEdits.Remove(core, source, slot); Poll(); };
                var row = new DockPanel();
                DockPanel.SetDock(remove, Dock.Right);
                DockPanel.SetDock(depth, Dock.Right);
                row.Children.Add(remove);
                row.Children.Add(depth);
                row.Children.Add(name);
                rows.Children.Add(row);
                list.Add((info, depth, remove));
            }
            Rows = list;
            none.IsVisible = list.Count == 0;
        }
    }
}
