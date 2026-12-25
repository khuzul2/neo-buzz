// Fork (docs/specs/studio-mvp.md S3): the machine view's canvas, code-drawn: machines as boxes
// (the default theme's MachineControl), wires with their arrows (Connection), and the mouse and
// keys of BuzzGUI.MachineView: select, rubber band, move, Shift-drag to connect, drop an effect on a
// wire, the mute LED, the delete button, double click for the GUI, the context menus, the amp
// control on an arrow, zoom and scroll. Edits go through MachineEdits.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Core.Session;

namespace ReBuzz.Studio.Views.Machines
{
    using Control = Avalonia.Controls.Control;

    internal sealed partial class MachineCanvas : Control
    {
        /// <summary>WPF's Zoomer: 2^(level/8), level -8..8.</summary>
        public const int ZoomLevels = 8;

        readonly ReBuzzCore core;
        readonly HashSet<IMachine> selected = new HashSet<IMachine>();
        readonly List<IMachine> order = new List<IMachine>();        // bottom to top
        readonly Dictionary<IMachine, Point> dragPositions = new Dictionary<IMachine, Point>();
        readonly HashSet<IMachine> watched = new HashSet<IMachine>();
        SongCore song;

        CanvasMap map = new CanvasMap(2, 2);
        int zoomLevel;
        Vector offset;          // scroll offset, in zoomed pixels
        double wheelZoom;       // wheel notches (or pinch) not yet turned into a level

        enum Drag { None, Move, Connect, Select, Pan, Modulate, Group, NoteConnect }
        IModulator modSource;                   // P5b: the modulator whose handle is dragged
        (double X, double Y)? modDropAt;
        Drag drag;

        /// <summary>A drag of any kind is going on (a press that has not been released).</summary>
        internal bool IsDragging => drag != Drag.None;
        Point dragOrigin, dragLast;             // logical canvas pixels (Pan: view pixels)
        Vector panStart;
        MouseButton dragButton;                 // the button that started the drag ends it
        Vector moveDelta;
        IMachineConnection insertInto;
        IMachine connectFrom, connectTo;
        int connectOutput;      // fork (docs/specs/multi-output.md): the output (0-based) the wire being dragged leaves from
        Point connectPoint;
        Rect band;
        HashSet<IMachine> bandBase = new HashSet<IMachine>();
        IMachine hover;
        bool hoverDelete;
        IMachine hoverPort, connectRefused;     // P3d: the machine whose port dot the pointer is on; the invalid target of a connect drag
        int hoverPortOutput;                    // fork (docs/specs/multi-output.md): which of its output dots, when the pointer is on one
        string connectWhy;

        public MachineCanvas(ReBuzzCore core)
        {
            this.core = core;
            Focusable = true;
            ClipToBounds = true;
            PointerTouchPadGestureMagnify += OnPinch;
            DragDrop.SetAllowDrop(this, true);
            AddHandler(DragDrop.DragOverEvent, OnBrowserDragOver);
            AddHandler(DragDrop.DragLeaveEvent, (s, e) => { dropOver = null; InvalidateVisual(); });
            AddHandler(DragDrop.DropEvent, OnBrowserDrop);
        }

        // ---- BR1 (docs/specs/browser.md): the browser's items dropped on the canvas: on a machine's box they replace it (hot-swap), on empty canvas they are added.

        /// <summary>The browser's model (set by MachineView): what a drop does is its Swap and AddDropped.</summary>
        internal Views.Browser.MachineBrowserModel Browser { get; set; }

        IMachine dropOver;
        ReBuzz.Core.Drop.DropPlan dropPlan;
        Point dropLogical;

        /// <summary>DD1: what the drag over the canvas would do (the router's plan), or null.</summary>
        internal ReBuzz.Core.Drop.DropPlan DropFeedback => dropPlan;

        void OnBrowserDragOver(object sender, DragEventArgs e)
        {
            var items = Views.Drop.DropSupport.Read(e.DataTransfer);
            if (items.Count == 0) { e.DragEffects = DragDropEffects.None; EndDropFeedback(); return; }
            var plan = ShowDropAt(items, e.GetPosition(this));
            e.DragEffects = Views.Drop.DropSupport.Effects(plan);
            e.Handled = true;
        }

        void EndDropFeedback()
        {
            if (dropOver == null && dropPlan == null) return;
            dropOver = null;
            dropPlan = null;
            InvalidateVisual();
        }

        ReBuzz.Core.Drop.DropTarget TargetAtView(Point view)
        {
            var logical = ToLogical(view);
            var target = MachineAt(logical);
            var at = CanvasMap.Clamp(map.PositionAt(logical));
            return new ReBuzz.Core.Drop.DropTarget { View = ReBuzz.Core.Drop.DropView.Machine, Machine = target, X = (float)at.X, Y = (float)at.Y };
        }

        /// <summary>Shows the drag feedback at a view point, as a drag over it would; returns the router's plan.</summary>
        internal ReBuzz.Core.Drop.DropPlan ShowDropAt(IReadOnlyList<ReBuzz.Agent.Browser.BrowserDragData> items, Point view)
        {
            var target = TargetAtView(view);
            dropOver = target.Machine;
            dropLogical = ToLogical(view);
            dropPlan = new ReBuzz.Core.Drop.DropRouter(core).Plan(items, target);
            InvalidateVisual();
            return dropPlan;
        }

        internal void ClearDropFeedback() => EndDropFeedback();

        void OnBrowserDrop(object sender, DragEventArgs e)
        {
            var items = Views.Drop.DropSupport.Read(e.DataTransfer);
            EndDropFeedback();
            if (items.Count == 0) return;
            DropItems(items, e.GetPosition(this));
            e.Handled = true;
        }

        /// <summary>
        /// Browser items or files dropped at a view point (tests call it), through the DropRouter: on a machine's box they replace it (hot-swap:
        /// connections, clips kept where they fit; a preset of its own type loads instead), an effect is added where it falls, a generator on
        /// empty canvas is a new machine and track wired to the Master, audio is a new audio track (a sampler takes it as a sample), a MIDI file
        /// is notes in a new clip. One undo step. What can't be done says why, on the canvas, for two seconds.
        /// </summary>
        internal ReBuzz.Core.Drop.DropResult DropItems(IReadOnlyList<ReBuzz.Agent.Browser.BrowserDragData> items, Point view)
        {
            var target = TargetAtView(view);
            var logical = ToLogical(view);
            return Views.Drop.DropSupport.Run(core, items, target, this, view, r =>
            {
                if (r.Ok && r.Machine != null) Select(new[] { r.Machine });
                else if (!r.Ok && r.Message != null) Say(r.Message, target.Machine != null ? BoxOf(target.Machine).Center : logical);
                InvalidateVisual();
            });
        }

        /// <summary>
        /// A browser item dropped at a view point (the browser's first drop path). Returns the machine that results, or null.
        /// </summary>
        internal IMachine DropBrowserItem(ReBuzz.Agent.Browser.BrowserDragData data, Point view) =>
            DropItems(new[] { data }, view) is { Ok: true } r ? r.Machine : null;

        /// <summary>The lit box, the refusal's red box, and what the drop would do, in the canvas's own coordinates.</summary>
        void DrawDrop(DrawingContext ctx)
        {
            if (dropPlan == null) return;
            bool refused = !dropPlan.Allowed && dropPlan.Choices == null;
            var lit = dropPlan.Target ?? (refused ? dropOver : null);
            if (lit != null) Views.Drop.DropSupport.DrawLit(ctx, BoxOf(lit), refused);
            else if (dropPlan.Allowed)
                ctx.DrawEllipse(null, new Pen(Shell.Design.StudioTokens.AccentBrush, 2), dropLogical, 14, 14);
            Views.Drop.DropSupport.DrawLabel(ctx, dropLogical, dropPlan.Choices != null ? dropPlan.ChoiceTitle : dropPlan.Allowed ? dropPlan.Describe : dropPlan.Refusal, refused, new Rect(0, 0, map.Width, map.Height));
        }

        void Say(string why, Point at)
        {
            Refusal = why;
            refusalAt = at;
            DispatcherTimer.RunOnce(() => { if (Refusal == why) { Refusal = null; InvalidateVisual(); } }, TimeSpan.FromSeconds(2));
        }

        /// <summary>Raised when zoom or scroll change (the view's scroll bars and slider follow).</summary>
        public event Action ViewChanged;

        /// <summary>The menu a right click opened (tests use it).</summary>
        public ContextMenu OpenMenu { get; private set; }

        /// <summary>The amp control; MachineView places it.</summary>
        public AmpControl Amp { get; set; }

        /// <summary>Builds the context menus (MachineMenus); set by MachineView.</summary>
        public MachineMenus Menus { get; set; }

        public CanvasMap Map => map;
        public double Zoom => Math.Pow(2.0, zoomLevel / (double)ZoomLevels);
        public int ZoomLevel => zoomLevel;
        public Vector Offset => offset;
        public Size Extent => new Size(map.Width * Zoom, map.Height * Zoom);
        public IReadOnlyCollection<IMachine> Selection => selected;

        /// <summary>P3d: why the last connect drag was refused (shown by the canvas for two seconds), else null.</summary>
        public string Refusal { get; private set; }

        Point refusalAt;

        /// <summary>P3d: the machine whose port dot the pointer is on (tests).</summary>
        public IMachine PortHover => hoverPort;

        /// <summary>P3d: a dot is drawn on a machine that is hovered or selected, and on every input while a wire is being dragged. A machine with several outputs always shows them: they are what a wire is dragged from.</summary>
        bool PortShown(IMachine m, bool input) =>
            hover == m || selected.Contains(m) || (drag == Drag.Connect && input) || (!input && OutputsOf(m) > 1);

        /// <summary>Fork (docs/specs/multi-output.md): how many output ports a machine draws (0 when it has no audio output).</summary>
        static int OutputsOf(IMachine m) => HasOutput(m) ? Math.Max(1, m.OutputChannelCount) : 0;

        /// <summary>The name of one of a machine's outputs, as its tooltip gives it.</summary>
        static string OutputNameOf(IMachine m, int index)
        {
            string name = m.GetChannelName(false, index);
            return string.IsNullOrWhiteSpace(name) ? "Output " + (index + 1) : name;
        }

        static bool HasOutput(IMachine m) => !m.IsControlMachine && m.DLL.Info.Type is MachineType.Generator or MachineType.Effect;

        // Fork (docs/specs/instrument-input.md): a generator that declares an input has its in-port, as an effect has.
        static bool HasInput(IMachine m) => !m.IsControlMachine && (m.DLL.Info.Type is MachineType.Effect or MachineType.Master || (m.DLL.Info.Type == MachineType.Generator && SongCore.TakesAudio(m)));

        /// <summary>Whether the machine has an in-port: an effect, Master, or a generator that declares an input (tests).</summary>
        public bool HasInputPort(IMachine m) => HasInput(m);

        /// <summary>The canvas point of a machine's port dot (tests).</summary>
        public Point OutPortOf(IMachine m) => MachineGeometry.OutPort(BoxOf(m), 0, OutputsOf(m));

        /// <summary>The canvas point of one of a machine's output dots, 0-based (tests): a machine with one output has it in the middle of the edge.</summary>
        public Point OutPortOf(IMachine m, int output) => MachineGeometry.OutPort(BoxOf(m), output, OutputsOf(m));

        public Point InPortOf(IMachine m) => MachineGeometry.InPort(BoxOf(m));

        /// <summary>The machine whose output dot is at the point (a dot is found when the pointer arrives at it, and then drawn), or null.</summary>
        IMachine OutPortAt(Point p) => OutPortAt(p, out _);

        /// <summary>Fork (docs/specs/multi-output.md): as <see cref="OutPortAt(Point)"/>, with which of the machine's output dots it is (the nearest, 0-based).</summary>
        IMachine OutPortAt(Point p, out int output)
        {
            output = 0;
            var list = Ordered();
            for (int i = list.Count - 1; i >= 0; i--)
            {
                int count = OutputsOf(list[i]);
                if (count == 0) continue;
                var box = BoxOf(list[i]);
                double best = double.MaxValue;
                int hit = -1;
                for (int k = 0; k < count; k++)
                {
                    var port = MachineGeometry.OutPort(box, k, count);
                    double d = (p.X - port.X) * (p.X - port.X) + (p.Y - port.Y) * (p.Y - port.Y);
                    if (MachineGeometry.Near(port, p) && d < best) { best = d; hit = k; }
                }
                if (hit >= 0) { output = hit; return list[i]; }
            }
            return null;
        }

        /// <summary>The canvas point of a modulator's output handle (tests).</summary>
        public Point ModHandleOf(IMachine m) => MachineGeometry.OutPort(BoxOf(m));

        /// <summary>The modulator whose output handle (drag-to-modulate, ux-overhaul.md P5b) is at the point, or null.</summary>
        IModulator ModHandleAt(Point p)
        {
            var list = Ordered();
            for (int i = list.Count - 1; i >= 0; i--)
                if (ModulationBoard.Of(list[i]) is { } mod && MachineGeometry.Near(MachineGeometry.OutPort(BoxOf(list[i])), p)) return mod;
            return null;
        }

        /// <summary>The machine whose input dot is at the point, or null.</summary>
        IMachine InPortAt(Point p)
        {
            var list = Ordered();
            for (int i = list.Count - 1; i >= 0; i--)
                if (HasInput(list[i]) && MachineGeometry.Near(MachineGeometry.InPort(BoxOf(list[i])), p)) return list[i];
            return null;
        }

        internal IEnumerable<IMachine> Machines => song?.Machines ?? (IEnumerable<IMachine>)Array.Empty<IMachine>();

        static KeyModifiers CommandKey => OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

        static readonly Cursor HandCursor = new Cursor(StandardCursorType.Hand);
        static readonly Cursor UpArrowCursor = new Cursor(StandardCursorType.UpArrow);
        static readonly Cursor NoCursor = new Cursor(StandardCursorType.No);
        static readonly Cursor PanCursor = new Cursor(StandardCursorType.SizeAll);

        #region Engine events

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            ModulationBoard.Changed += OnModulationChanged;
            NoteWiresPreference.Changed += OnNoteWiresPref;
            core.NoteWires.Changed += OnNoteWiresChanged;
            noteWiresShown = NoteWiresPreference.On;
            modsDirty = true;
            StartMeters();
            armTimer.Tick -= OnArmTick;
            armTimer.Tick += OnArmTick;
            armTimer.Start();
            Watch(core.SongCore);
            if (!userView) FitToView();
            core.PropertyChanged += OnCoreChanged;
            StudioSelection.For(core).Changed += FollowSelection;
            FollowSelection(null);                  // shown again: on the selection the other views made meanwhile
            HoldLive(true);
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            ModulationBoard.Changed -= OnModulationChanged;
            NoteWiresPreference.Changed -= OnNoteWiresPref;
            core.NoteWires.Changed -= OnNoteWiresChanged;
            armTimer.Stop();
            armTimer.Tick -= OnArmTick;
            StopMeters();
            core.PropertyChanged -= OnCoreChanged;
            StudioSelection.For(core).Changed -= FollowSelection;
            HoldLive(false);
            Watch(null);
            base.OnDetachedFromVisualTree(e);
        }

        /// <summary>Fork (machine-safety.md §3.3): the Master shows the clip indicator too; playback wakes idle meters.</summary>
        void OnCoreChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "MasterOverText") Redraw();
            else if (e.PropertyName is "Playing" or "PlayRequested") WakeMeters();
        }

        void Watch(SongCore s)
        {
            if (song != null)
            {
                song.MachineAdded -= OnMachineAdded;
                song.MachineRemoved -= OnMachineRemoved;
                song.ConnectionAdded -= OnConnectionChanged;
                song.ConnectionRemoved -= OnConnectionChanged;
                song.MachineGroupAdded -= OnGroupChanged;
                song.MachineGroupRemoved -= OnGroupChanged;
                foreach (var m in watched) m.PropertyChanged -= OnMachineChanged;
                watched.Clear();
            }
            song = s;
            if (song != null)
            {
                song.MachineAdded += OnMachineAdded;
                song.MachineRemoved += OnMachineRemoved;
                song.ConnectionAdded += OnConnectionChanged;
                song.ConnectionRemoved += OnConnectionChanged;
                song.MachineGroupAdded += OnGroupChanged;
                song.MachineGroupRemoved += OnGroupChanged;
                foreach (var m in song.Machines) WatchMachine(m);
            }
            Redraw();
            MachinesChanged?.Invoke();
        }

        void WatchMachine(IMachine m)
        {
            if (watched.Add(m)) m.PropertyChanged += OnMachineChanged;
        }

        /// <summary>P3d: the song's machines changed (the empty state follows).</summary>
        public event Action MachinesChanged;

        void OnGroupChanged(IMachineGroup g) => Redraw();

        void OnMachineAdded(IMachine m)
        {
            WatchMachine(m);
            WakeMeters();
            RefitAfterChange();
            Redraw();
            MachinesChanged?.Invoke();
        }

        void OnMachineRemoved(IMachine m)
        {
            if (watched.Remove(m)) m.PropertyChanged -= OnMachineChanged;
            selected.Remove(m);
            order.Remove(m);
            dragPositions.Remove(m);
            moveStart.Remove(m);        // else the next pointer move puts it back and the release moves a machine that is gone
            if (hover == m) hover = null;
            if (connectFrom == m || connectTo == m) EndDrag(commit: false);
            else if ((drag == Drag.Move || drag == Drag.Group) && moveStart.Count == 0) EndDrag(commit: false);     // nothing left to move
            RefitAfterChange();
            Redraw();
            MachinesChanged?.Invoke();
        }

        void OnConnectionChanged(IMachineConnection c)
        {
            // A wire going away takes its amp control with it, without an undo step of its own.
            if (Amp != null && Amp.Connection == c) Amp.Hide(commit: false);
            WakeMeters();
            Redraw();
        }

        void OnMachineChanged(object sender, PropertyChangedEventArgs e)
        {
            switch (e.PropertyName)
            {
                case "IsActive":
                    WakeMeters();
                    goto case "Position";
                case "Position":
                case "Name":
                case "IsMuted":
                case "IsSoloed":
                case "IsBypassed":
                case "MIDIInputChannel":
                case "OversampleFactor":
                case "IsDiverged":          // fork (machine-safety.md §3.2)
                    Redraw();
                    if (sender == hover) UpdateTip();
                    break;
            }
        }

        internal void Redraw()
        {
            if (Dispatcher.UIThread.CheckAccess()) InvalidateVisual();
            else Dispatcher.UIThread.Post(InvalidateVisual);
        }

        #endregion

        #region Meters (P3g, decision 82)

        // The boxes and the wires brighten with the level that goes through them, from the engine's own post-fader peak of each connection
        // (SessionMixer.PeakOf: the audio thread measures it only while a view asks, one pass over each block it already has; nothing
        // else on it), taken here thirty times a second on the UI thread. A box shows the loudest of the wires it sends out (the Master:
        // of those that come in); a silent song looks as it always did.

        Func<IMachineConnection, (float Left, float Right)> peakSource = SessionMixer.PeakOf;

        /// <summary>Where a connection's peak comes from (sample units, 32768 is 0 dBFS); the engine's, unless a test or a measurement gives its own.</summary>
        internal Func<IMachineConnection, (float Left, float Right)> PeakSource
        {
            get => peakSource;
            set { peakSource = value ?? SessionMixer.PeakOf; WakeMeters(); }
        }

        /// <summary>Meters on the boxes and wires (on unless a measurement turns them off).</summary>
        internal bool MetersShown { get; set; } = true;

        /// <summary>How many times a second the levels are taken.</summary>
        public const int MeterRate = 30;

        /// <summary>A level falls this much of its -60 to 0 dB scale in a second.</summary>
        const double MeterFall = 1.0;

        readonly DispatcherTimer meterTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(1000.0 / MeterRate) };
        readonly Dictionary<IMachineConnection, double> wireLevels = new Dictionary<IMachineConnection, double>();
        readonly Dictionary<IMachine, double> boxLevels = new Dictionary<IMachine, double>();
        bool metersRunning;
        int idleMeterTicks;

        /// <summary>Whether the 30 Hz meter timer is currently ticking (sleeps when silent and stopped).</summary>
        internal bool IsMeterTimerActive => meterTimer.IsEnabled;

        // Fork (docs/specs/neo-audio.md "Inputs and arm"): the arm dots follow the state the other views change.
        readonly Avalonia.Threading.DispatcherTimer armTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
        string armKey = "";

        void OnArmTick(object sender, EventArgs e)
        {
            var layout = core.SessionLayout;
            string key = layout == null ? "" : string.Join(",", core.SongCore.Machines.Where(SessionLayout.CanArm).Where(layout.IsMachineArmed).Select(m => m.Name));
            if (key == armKey) return;
            armKey = key;
            Redraw();
        }

        /// <summary>Whether the machine's box wears an arm dot.</summary>
        static bool Armable(IMachine m) => SessionLayout.CanArm(m);

        void WakeMeters()
        {
            idleMeterTicks = 0;
            if (metersRunning && MetersShown && !meterTimer.IsEnabled)
                meterTimer.Start();
        }

        void StartMeters()
        {
            if (metersRunning) return;
            metersRunning = true;
            idleMeterTicks = 0;
            SessionMixer.UseMeters(true);
            meterTimer.Tick -= OnMeterTick;
            meterTimer.Tick += OnMeterTick;
            meterTimer.Start();
        }

        void StopMeters()
        {
            if (!metersRunning) return;
            metersRunning = false;
            idleMeterTicks = 0;
            meterTimer.Stop();
            meterTimer.Tick -= OnMeterTick;
            SessionMixer.UseMeters(false);
            wireLevels.Clear();
            boxLevels.Clear();
        }

        void OnMeterTick(object sender, EventArgs e) => TickMeters(1.0 / MeterRate);

        /// <summary>The level of a peak on the meter's scale, 0 (-60 dB and below) to 1 (0 dB).</summary>
        public static double LevelOf(float peak) => peak <= 0 ? 0 : Math.Clamp((20 * Math.Log10(peak / 32768.0) + 60) / 60, 0, 1);

        readonly List<IMachineConnection> tickWires = new List<IMachineConnection>();
        readonly HashSet<IMachineConnection> liveWires = new HashSet<IMachineConnection>();
        readonly List<IMachineConnection> deadWires = new List<IMachineConnection>();

        void CollectWires(List<IMachineConnection> into)
        {
            into.Clear();
            if (song == null) return;
            foreach (var m in song.Machines)
            {
                foreach (var c in m.Inputs)
                    if (!InOneFoldedGroup(c)) into.Add(c);
            }
        }

        /// <summary>Takes the peaks and lets the levels fall by <paramref name="seconds"/>; draws again when a level moved visibly (tests drive it).</summary>
        internal void TickMeters(double seconds)
        {
            if (!MetersShown) return;
            bool changed = false;
            bool anySound = false;
            boxLevels.Clear();
            CollectWires(tickWires);
            for (int i = 0; i < tickWires.Count; i++)
            {
                var c = tickWires[i];
                var (l, r) = PeakSource(c);
                double now = LevelOf(Math.Max(l, r));
                wireLevels.TryGetValue(c, out double before);
                double level = Math.Max(now, before - MeterFall * seconds);
                if (level < 0.003) level = 0;
                if (level > 0) anySound = true;
                if (Math.Abs(level - before) > 0.004 || (level == 0) != (before == 0)) changed = true;
                wireLevels[c] = level;
                Raise(c.Source, level);
                if (c.Destination?.DLL?.Info?.Type == MachineType.Master) Raise(c.Destination, level);
            }
            if (wireLevels.Count > tickWires.Count)
            {
                liveWires.Clear();
                for (int i = 0; i < tickWires.Count; i++) liveWires.Add(tickWires[i]);
                deadWires.Clear();
                foreach (var k in wireLevels.Keys) if (!liveWires.Contains(k)) deadWires.Add(k);
                for (int i = 0; i < deadWires.Count; i++) wireLevels.Remove(deadWires[i]);
            }
            if (changed) InvalidateVisual();
            LevelsTicked?.Invoke();

            if (anySound || core.Playing || core.PlayRequested || Machines.Any(m => m.IsActive))
                idleMeterTicks = 0;
            else if (++idleMeterTicks >= 8 && meterTimer.IsEnabled)
                meterTimer.Stop();

            void Raise(IMachine m, double level)
            {
                if (m == null) return;
                boxLevels.TryGetValue(m, out double v);
                if (level > v) boxLevels[m] = level;
            }
        }

        /// <summary>A wire's level now, 0 to 1 (tests).</summary>
        internal double WireLevel(IMachineConnection c) => wireLevels.TryGetValue(c, out double v) ? v : 0;

        /// <summary>A box's level now, 0 to 1 (tests).</summary>
        internal double BoxLevel(IMachine m) => boxLevels.TryGetValue(m, out double v) ? v : 0;

        // Fork (ux-overhaul.md P4b): the meter's colours are the set in use's, read when drawn.
        static Color MeterGreen => Shell.Design.StudioTokens.MeterNormal;
        static Color MeterYellow => Shell.Design.StudioTokens.MeterHot;

        /// <summary>The meter's colour at a level: green, yellow from -6 dB.</summary>
        static Color MeterColour(double level) => level > 0.9 ? MeterYellow : MeterGreen;

        static readonly Dictionary<(int, uint, uint), (IPen Pen, IBrush Fill, IPen Edge)> litWires = new Dictionary<(int, uint, uint), (IPen, IBrush, IPen)>();
        static readonly DashStyle SendDash = new DashStyle(new double[] { 4, 3 }, 0);

        /// <summary>
        /// How lit a level looks (0 to 1): the level is already on a dB scale (-60 to 0 dB is 0 to 1); the look is the square of it, so a path
        /// at -30 dB glows a quarter as much as one at 0 dB, and the paths of a song with a few loud and many quiet wires differ at a glance.
        /// </summary>
        internal static double Glow(double level) => level * level;

        /// <summary>How far towards white the lit colour of a wire goes at a full level.</summary>
        internal const double LitLift = 0.30;

        /// <summary>The pen of a wire carrying a level, and the fill of its arrow: the line's colour and the arrow's, each towards the meter's colour.</summary>
        static (IPen Pen, IBrush Fill, IPen Edge) LitWire(double level, Color track, Color arrow, bool tinted = false, bool dashed = false)
        {
            int step = Math.Clamp((int)Math.Round(Glow(level) * 16), 1, 16);
            var key = (step + (NeoBuzz.Editor.Tokens.IsLight ? 100 : 0) + (tinted ? 200 : 0) + (dashed ? 400 : 0), track.ToUInt32(), arrow.ToUInt32());
            if (!litWires.TryGetValue(key, out var lit))
            {
                double g = step / 16.0;
                if (tinted)
                {
                    // MT1: a wire in its track's colour keeps its hue: the level thickens it and lifts it (towards white, towards black on the light canvas).
                    var towards = NeoBuzz.Editor.Tokens.IsLight ? Colors.Black : Colors.White;
                    var tb = new SolidColorBrush(Mix(track, towards, 0.45 * g)).ToImmutable();
                    var tf = new SolidColorBrush(Mix(arrow, towards, 0.45 * g)).ToImmutable();
                    lit = (new Pen(tb, 2 + 2 * g, dashed ? SendDash : null), tf, new Pen(tb, 1));
                    if (litWires.Count > 512) litWires.Clear();
                    litWires[key] = lit;
                    return lit;
                }
                // P3j: the lit colour is the meter's colour lifted towards white as the level rises, so a loud wire is about 1.8 times as
                // bright (relative luminance) as a silent one, not only another hue (UxP3jTests). P4b: on the light canvas the lift goes
                // towards black, so a loud wire is the darker, stronger one (decision 103).
                var meter = Mix(MeterColour(Math.Sqrt(g)), NeoBuzz.Editor.Tokens.IsLight ? Colors.Black : Colors.White, LitLift * g);
                double t = 0.12 + 0.88 * g;
                var brush = new SolidColorBrush(Mix(track, meter, t)).ToImmutable();
                var fill = new SolidColorBrush(Mix(arrow, meter, t)).ToImmutable();
                lit = (new Pen(brush, 1 + 2 * g), fill, new Pen(brush, 1));
                if (litWires.Count > 512) litWires.Clear();
                litWires[key] = lit;
            }
            return lit;
        }

        static readonly Dictionary<Color, IBrush> bands = new Dictionary<Color, IBrush>();
        static readonly Dictionary<(uint, int), IPen> cachedPens = new Dictionary<(uint, int), IPen>();

        static IBrush IdentityBand(Color c) => CachedBrush(c);

        static IBrush CachedBrush(Color c)
        {
            if (!bands.TryGetValue(c, out var brush))
            {
                if (bands.Count > 256) bands.Clear();
                bands[c] = brush = new SolidColorBrush(c).ToImmutable();
            }
            return brush;
        }

        static IPen CachedPen(Color c, double thickness = 1)
        {
            var key = (c.ToUInt32(), (int)Math.Round(thickness * 10));
            if (!cachedPens.TryGetValue(key, out var pen))
            {
                if (cachedPens.Count > 256) cachedPens.Clear();
                cachedPens[key] = pen = new Pen(CachedBrush(c), thickness).ToImmutable();
            }
            return pen;
        }

        /// <summary>The white veil over a box at a full level, as an alpha out of 255 (the machine's name stays 4.5:1 on it: UxP3jTests).</summary>
        internal const int VeilAlpha = 34;

        static readonly IBrush[] DarkVeils = Enumerable.Range(0, 17).Select(i => (IBrush)new SolidColorBrush(Color.FromArgb((byte)(VeilAlpha * i / 16), 255, 255, 255)).ToImmutable()).ToArray();
        /// <summary>On the light canvas the veil is black (a lit box is the darker one), as strong.</summary>
        static readonly IBrush[] LightVeils = Enumerable.Range(0, 17).Select(i => (IBrush)new SolidColorBrush(Color.FromArgb((byte)(VeilAlpha * i / 16), 0, 0, 0)).ToImmutable()).ToArray();
        static IBrush[] Veils => NeoBuzz.Editor.Tokens.IsLight ? LightVeils : DarkVeils;
        static IBrush StripGreen => Shell.Design.StudioTokens.MeterNormalBrush;
        static IBrush StripYellow => Shell.Design.StudioTokens.MeterHotBrush;

        static Color Mix(Color a, Color b, double t)
        {
            t = Math.Clamp(t, 0, 1);
            byte M(byte x, byte y) => (byte)Math.Round(x + (y - x) * t);
            return Color.FromRgb(M(a.R, b.R), M(a.G, b.G), M(a.B, b.B));
        }

        #endregion

        #region Layout: canvas, zoom and scroll

        /// <summary>
        /// The view's size changed: the canvas is twice the view (at least <see cref="CanvasMap.MinViewWidth"/> by <see cref="CanvasMap.MinViewHeight"/>),
        /// and the view shows the whole song again (<see cref="FitToView"/>) unless the person zoomed or scrolled, then it keeps what was in the middle.
        /// </summary>
        protected override void OnSizeChanged(SizeChangedEventArgs e)
        {
            base.OnSizeChanged(e);
            var size = e.NewSize;
            if (size.Width <= 0 || size.Height <= 0) return;
            var middle = map.PositionAt(ToLogical(new Point(e.PreviousSize.Width / 2, e.PreviousSize.Height / 2)));
            map = CanvasMap.ForView(size);
            if (!userView && drag == Drag.None) FitToView();
            else
            {
                var at = map.PointAt(middle.X, middle.Y);
                var before = offset;
                ScrollToKeepingView(new Vector(at.X * Zoom - size.Width / 2, at.Y * Zoom - size.Height / 2));
                // The held pointer stays at its view point, so its canvas point moved with the offset: move the drag's start the same way
                // (else the dragged boxes jump by the scroll; a pan works in view pixels and is not affected).
                if (drag != Drag.None && drag != Drag.Pan) dragOrigin += (offset - before) / Zoom;
            }
        }

        // ---- fit to view (UX22, A-016) -----------------------------------------------------------------------------------------------

        /// <summary>The space kept clear round the machines when the view fits them, in view pixels.</summary>
        public const double FitMargin = 24;

        bool userView;          // the person zoomed or scrolled: a resize keeps their view
        bool fitting;           // FitToView is moving the view itself

        /// <summary>Every box on the canvas (machines, folded groups, open groups' hulls), in canvas pixels (unzoomed), or null for none.</summary>
        public Rect? ContentBounds()
        {
            Rect? all = null;
            void Add(Rect r) => all = all == null ? r : all.Value.Union(r);
            foreach (var m in Machines)
                if (!IsFolded(m)) Add(BoxOf(m));
            var groups = song?.MachineGroups;
            if (groups != null)
                foreach (var g in groups.ToList())
                {
                    if (g.IsGrouped) Add(FoldedBoxOf(g));
                    else if (FrameOf(g) is Rect frame) Add(frame);
                }
            return all;
        }

        /// <summary>
        /// Shows the whole song: the zoom (never more than 1) at which the content and a <see cref="FitMargin"/> all round fit the view, and the
        /// scroll that puts it there. Where the content fits with the canvas as it is centred (position 0 in the middle), that stays the scroll.
        /// Done on open and on resize; a zoom or scroll by the person ends it until they ask again (a middle double click).
        /// </summary>
        public void FitToView()
        {
            userView = false;
            var view = Bounds.Size;
            if (view.Width <= 0 || view.Height <= 0) return;
            fitting = true;
            try
            {
                var content = ContentBounds() ?? new Rect(map.Width / 2 - CanvasMap.BoxWidth / 2, map.Height / 2 - CanvasMap.BoxHeight / 2, CanvasMap.BoxWidth, CanvasMap.BoxHeight);
                double room = view.Width - 2 * FitMargin, roomY = view.Height - 2 * FitMargin;
                int level = 0;
                while (level > -ZoomLevels && (content.Width * Math.Pow(2.0, level / (double)ZoomLevels) > room || content.Height * Math.Pow(2.0, level / (double)ZoomLevels) > roomY))
                    level--;
                zoomLevel = level;
                double z = Zoom;
                var centred = new Vector(Extent.Width / 2 - view.Width / 2, Extent.Height / 2 - view.Height / 2);
                var shown = new Rect(content.X * z - centred.X, content.Y * z - centred.Y, content.Width * z, content.Height * z);
                bool inside = shown.X >= FitMargin - 1 && shown.Y >= FitMargin - 1 && shown.Right <= view.Width - FitMargin + 1 && shown.Bottom <= view.Height - FitMargin + 1;
                ScrollToKeepingView(inside ? centred : new Vector(content.Center.X * z - view.Width / 2, content.Center.Y * z - view.Height / 2));
            }
            finally
            {
                fitting = false;
            }
        }

        /// <summary>Whether the content is all in the view now, a margin clear of its edges.</summary>
        bool ContentFits()
        {
            if (ContentBounds() is not Rect c) return true;
            var v = Bounds.Size;
            var shown = new Rect(ToView(c.TopLeft), ToView(c.BottomRight));
            return shown.X >= FitMargin - 1 && shown.Y >= FitMargin - 1 && shown.Right <= v.Width - FitMargin + 1 && shown.Bottom <= v.Height - FitMargin + 1;
        }

        /// <summary>A machine came or went: until the person zooms or scrolls, the view follows (a song opening, a new song, a machine put far out).</summary>
        void RefitAfterChange()
        {
            if (!userView && drag == Drag.None && Bounds.Width > 0 && (zoomLevel < 0 || !ContentFits())) FitToView();
        }

        /// <summary>The scroll offset, without that counting as the person's own (FitToView and a resize use it).</summary>
        void ScrollToKeepingView(Vector to)
        {
            bool was = fitting;
            fitting = true;
            try { ScrollTo(to); }
            finally { fitting = was; }
        }

        public void ScrollTo(Vector to)
        {
            if (!fitting) userView = true;
            double maxX = Math.Max(0, Extent.Width - Bounds.Width), maxY = Math.Max(0, Extent.Height - Bounds.Height);
            offset = new Vector(Math.Clamp(Math.Round(to.X), 0, maxX), Math.Clamp(Math.Round(to.Y), 0, maxY));
            InvalidateVisual();
            ViewChanged?.Invoke();
        }

        /// <summary>A zoom level, keeping the canvas point under a view point where it is (Zoomer).</summary>
        public void SetZoom(int level, Point? around = null)
        {
            level = Math.Clamp(level, -ZoomLevels, ZoomLevels);
            var at = around ?? new Point(Bounds.Width / 2, Bounds.Height / 2);
            var logical = ToLogical(at);
            zoomLevel = level;
            if (around == null)
                ScrollTo(new Vector(Extent.Width / 2 - Bounds.Width / 2, Extent.Height / 2 - Bounds.Height / 2));
            else
                ScrollTo(new Vector(logical.X * Zoom - at.X, logical.Y * Zoom - at.Y));
        }

        /// <summary>A view point (this control's pixels) as a canvas point (unzoomed).</summary>
        public Point ToLogical(Point view) => new Point((view.X + offset.X) / Zoom, (view.Y + offset.Y) / Zoom);

        public Point ToView(Point logical) => new Point(logical.X * Zoom - offset.X, logical.Y * Zoom - offset.Y);

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            base.OnPointerWheelChanged(e);
            var p = e.GetPosition(this);
            if (e.KeyModifiers.HasFlag(CommandKey) || e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                // Ctrl (Command) + wheel zooms around the pointer (Zoomer, CtrlMouseWheel).
                wheelZoom += e.Delta.Y;
                int level = zoomLevel;
                while (wheelZoom >= 1) { wheelZoom -= 1; level++; }
                while (wheelZoom <= -1) { wheelZoom += 1; level--; }
                if (level != zoomLevel) SetZoom(level, p);
            }
            else
            {
                // The wheel and a trackpad scroll (ScrollViewer); Shift turns a wheel sideways.
                var d = e.Delta;
                if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && d.X == 0) d = new Vector(d.Y, 0);
                ScrollTo(offset - d * 50);
            }
            e.Handled = true;
        }

        /// <summary>A trackpad pinch zooms around the pointer too (a Mac's; there is no WPF counterpart).</summary>
        void OnPinch(object sender, PointerDeltaEventArgs e)
        {
            wheelZoom += Math.Log2(Math.Max(0.1, 1 + e.Delta.X)) * ZoomLevels;
            int level = zoomLevel;
            while (wheelZoom >= 1) { wheelZoom -= 1; level++; }
            while (wheelZoom <= -1) { wheelZoom += 1; level--; }
            if (level != zoomLevel) SetZoom(level, e.GetPosition(this));
            e.Handled = true;
        }

        #endregion

        #region Machines and wires

        Point PositionOf(IMachine m)
        {
            if (dragPositions.TryGetValue(m, out var p)) return p;
            if (tracksOn && TracksInsertSpot(m) is { } spot) return spot;
            var pos = m.Position;
            return CanvasMap.Clamp(new Point(pos.Item1, pos.Item2));
        }

        /// <summary>A machine's box, in canvas pixels (unzoomed).</summary>
        public Rect BoxOf(IMachine m)
        {
            var p = PositionOf(m);
            return map.BoxAt(p.X, p.Y);
        }

        /// <summary>The machines in drawing order, bottom to top (the last one clicked is on top).</summary>
        List<IMachine> Ordered()
        {
            var all = Machines.Where(m => !IsFolded(m)).ToList();
            order.RemoveAll(m => !all.Contains(m));
            foreach (var m in all)
                if (!order.Contains(m)) order.Add(m);
            return order.ToList();
        }

        void BringToTop(IMachine m)
        {
            order.Remove(m);
            order.Add(m);
        }

        public IMachine MachineAt(Point logical)
        {
            var list = Ordered();
            for (int i = list.Count - 1; i >= 0; i--)
                if (BoxOf(list[i]).Contains(logical)) return list[i];
            return null;
        }

        public IEnumerable<IMachineConnection> Wires
        {
            get
            {
                var shown = Machines.ToHashSet();
                return shown.SelectMany(m => m.Inputs).Where(c => shown.Contains(c.Source) && !InOneFoldedGroup(c)).ToList();
            }
        }

        public WireShape WireOf(IMachineConnection c)
        {
            // Fork (docs/specs/multi-output.md): a wire from one of several outputs starts at that output's port.
            int count = OutputsOf(c.Source);
            Point? from = count > 1 ? MachineGeometry.OutPort(BoxOf(c.Source), Math.Min(c.SourceChannel, count - 1), count) : null;
            return MachineGeometry.Wire(BoxOf(c.Source), BoxOf(c.Destination), from);
        }

        public IMachineConnection WireAt(Point logical) => Wires.LastOrDefault(c => MachineGeometry.HitsArrow(WireOf(c), logical));

        #endregion

        #region Drawing

        sealed class Palette
        {
            readonly ReBuzzCore core;
            readonly Dictionary<string, IBrush> brushes = new Dictionary<string, IBrush>();

            public Palette(ReBuzzCore core) => this.core = core;

            public Color Colour(string name)
            {
                // Fork (ux-overhaul.md §3.3): the dark theme's table first; Classic Buzz (and a name the table lacks) asks the
                // Buzz theme file, which a user's own theme sets.
                if (Shell.Design.StudioTheme.Machines.Colour(name) is { } own) return own;
                var c = core.GetThemeColour(name);
                return Color.FromArgb(c.A, c.R, c.G, c.B);
            }

            public IBrush this[string name]
            {
                get
                {
                    if (!brushes.TryGetValue(name, out var b)) brushes[name] = b = new SolidColorBrush(Colour(name));
                    return b;
                }
            }
        }

        /// <summary>The selection's glass (MachineControl.xaml, GlassBrush).</summary>
        static readonly IBrush Glass = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            Opacity = 0.5,
            GradientStops =
            {
                new GradientStop(Shell.Design.StudioTokens.Glass, 0.2),
                new GradientStop(Colors.Transparent, 0.4),
                new GradientStop(Shell.Design.StudioTokens.Glass, 0.5),
                new GradientStop(Colors.Transparent, 0.75),
                new GradientStop(Shell.Design.StudioTokens.Glass, 0.9),
                new GradientStop(Colors.Transparent, 1),
            },
        };

        /// <summary>The rubber band (MVResources.xaml, SelectionRectangleStyle).</summary>
        static readonly IBrush BandFill = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.FromArgb(0x10, 0, 0, 0), 0), new GradientStop(Color.FromArgb(0x20, 0, 0, 0), 1) },
        };

        static readonly IPen BandPen = new Pen(new SolidColorBrush(Colors.Black, 0.5), 1);

        /// <summary>The theme's machine shadow (gfx/shadow.png: the box, grey, 10 px larger down and right).</summary>
        static readonly BoxShadows Shadow = new BoxShadows(new BoxShadow { OffsetX = 4, OffsetY = 4, Blur = 6, Color = Color.FromArgb(0x60, 0, 0, 0) });

        static readonly Typeface NameFace = new Typeface(new FontFamily("Arial"), FontStyle.Normal, FontWeight.Bold);
        static readonly Typeface PlainFace = new Typeface(new FontFamily("Arial"));

        #region Modulation wires (neo-patch.md §3, phase NM)

        /// <summary>One dashed wire: a modulator machine to a machine it moves (all the parameters it moves there).</summary>
        internal sealed record ModLink(IMachine Source, IMachine Target, string Label);

        List<ModLink> modLinks = new List<ModLink>();
        bool modsDirty = true;
        long modsAt;
        ModLink hoverMod;

        void OnModulationChanged()
        {
            modsDirty = true;
            Redraw();
        }

        /// <summary>The modulation wires now: each modulator's active targets, one wire per (modulator, machine) pair.</summary>
        internal IReadOnlyList<ModLink> ModLinks
        {
            get
            {
                long now = System.Diagnostics.Stopwatch.GetTimestamp();
                // The targets change on their own (a machine renamed or deleted, a base moved): look again a few times a second.
                if (modsDirty || now - modsAt > System.Diagnostics.Stopwatch.Frequency / 4)
                {
                    modsDirty = false;
                    modsAt = now;
                    var shown = new HashSet<IMachine>(Ordered());
                    var found = new List<ModLink>();
                    foreach (var mod in ModulationBoard.All())
                    {
                        var src = mod.Machine;
                        if (src == null || !shown.Contains(src)) continue;
                        IReadOnlyList<ModulationInfo> targets;
                        try { targets = mod.Targets; } catch (Exception) { continue; }
                        foreach (var group in targets.Where(t => t.State == ModulationState.Active)
                                     .GroupBy(t => ModulationBoard.Resolve(mod, t)).Where(g => g.Key != null && shown.Contains(g.Key)))
                            found.Add(new ModLink(src, group.Key, string.Join(", ", group.Select(t => $"{t.Param} {t.Depth:+0;-0;0}%"))));
                    }
                    if (hoverMod != null) hoverMod = found.FirstOrDefault(l => l.Source == hoverMod.Source && l.Target == hoverMod.Target);
                    modLinks = found;
                }
                return modLinks;
            }
        }

        static readonly DashStyle ModDash = new DashStyle(new double[] { 4, 3 }, 0);

        void DrawModulation(DrawingContext ctx)
        {
            foreach (var link in ModLinks)
            {
                var w = MachineGeometry.Wire(BoxOf(link.Source), BoxOf(link.Target));
                if (!w.Visible) continue;
                var colour = MachineIdentity.ColourOf(link.Source) ?? Shell.Design.StudioTokens.Identity(NeoBuzz.Editor.MachineCategory.Control);
                bool hot = link == hoverMod;
                var pen = new Pen(new SolidColorBrush(colour), hot ? 2.5 : 1.5, ModDash) { LineCap = PenLineCap.Round };
                ctx.DrawLine(pen, w.Start, w.End);
                // The end on the target: a dot, not an arrow (an arrow is a signal wire).
                ctx.DrawEllipse(new SolidColorBrush(colour), null, w.End, hot ? 4 : 3, hot ? 4 : 3);
                if (hot)
                {
                    var ft = new FormattedText(link.Source.Name + " → " + link.Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, PlainFace, 12, Shell.Design.StudioTokens.TextPrimaryBrush);
                    var at = new Point(w.Mid.X + 6, w.Mid.Y - ft.Height - 4);
                    ctx.DrawRectangle(Shell.Design.StudioTokens.SurfaceBaseBrush, new Pen(new SolidColorBrush(colour), 1), new Rect(at.X - 4, at.Y - 2, ft.Width + 8, ft.Height + 4), 3, 3);
                    ctx.DrawText(ft, at);
                }
            }
        }

        /// <summary>The middle of a modulation wire (tests).</summary>
        internal Point ModMidOf(ModLink link) => MachineGeometry.Wire(BoxOf(link.Source), BoxOf(link.Target)).Mid;

        /// <summary>The modulation wire under a logical point (within a few pixels of its line), or null.</summary>
        internal ModLink ModAt(Point p)
        {
            foreach (var link in ModLinks.Reverse())
            {
                var w = MachineGeometry.Wire(BoxOf(link.Source), BoxOf(link.Target));
                if (!w.Visible) continue;
                var d = w.End - w.Start;
                double len2 = d.X * d.X + d.Y * d.Y;
                double t = len2 <= 0 ? 0 : Math.Clamp(((p.X - w.Start.X) * d.X + (p.Y - w.Start.Y) * d.Y) / len2, 0, 1);
                double dx = p.X - (w.Start.X + t * d.X), dy = p.Y - (w.Start.Y + t * d.Y);
                if (dx * dx + dy * dy <= 36) return link;
            }
            return null;
        }

        #endregion

        /// <summary>Number of machines and wires drawn in the last Render call (for viewport culling tests).</summary>
        internal int LastRenderedMachines { get; private set; }
        internal int LastRenderedWires { get; private set; }

        static Rect WireBounds(WireShape w) => new Rect(
            Math.Min(w.Start.X, w.End.X),
            Math.Min(w.Start.Y, w.End.Y),
            Math.Abs(w.End.X - w.Start.X),
            Math.Abs(w.End.Y - w.Start.Y)).Inflate(16);

        public override void Render(DrawingContext ctx)
        {
            var colours = new Palette(core);
            ctx.FillRectangle(colours["MV Background"], new Rect(Bounds.Size));
            var machines = Ordered();
            bool solo = machines.Any(m => m.IsSoloed);
            bool tracks = tracksOn;
            if (tracks) Prepare();
            bool cull = Bounds.Width > 0 && Bounds.Height > 0;
            Rect viewRect = cull
                ? new Rect(ToLogical(default), ToLogical(new Point(Bounds.Width, Bounds.Height))).Inflate(24)
                : default;
            int renderedWires = 0, renderedMachines = 0;
            using (ctx.PushTransform(Matrix.CreateScale(Zoom, Zoom) * Matrix.CreateTranslation(-offset.X, -offset.Y)))
            {
                var lineColour = colours.Colour("MV Line");
                var line = CachedPen(lineColour, 1);
                DrawGroups(ctx);
                CollectWires(tickWires);
                for (int i = 0; i < tickWires.Count; i++)
                {
                    var c = tickWires[i];
                    var wireShape = WireOf(c);
                    if (cull && !WireBounds(wireShape).Intersects(viewRect)) continue;
                    renderedWires++;
                    if (tracks && WireLook(c) is { } look)
                    {
                        // MT1: the wire in its track's colour (dashed when it is a send), dimmed when another track is lit.
                        var pen = WirePen(look.Colour, look.Send);
                        var brush = CachedBrush(look.Colour);
                        if (WireDimmed(c))
                            using (ctx.PushOpacity(DimOpacity))
                                DrawWire(ctx, wireShape, colours, pen, level: MetersShown ? WireLevel(c) : 0, track: look.Colour, tinted: true, dashed: look.Send, arrowFill: brush);
                        else
                            DrawWire(ctx, wireShape, colours, pen, level: MetersShown ? WireLevel(c) : 0, track: look.Colour, tinted: true, dashed: look.Send, arrowFill: brush);
                    }
                    else if (tracks && litSet != null)
                    {
                        using (ctx.PushOpacity(DimOpacity))
                            DrawWire(ctx, wireShape, colours, line, level: MetersShown ? WireLevel(c) : 0, track: lineColour);
                    }
                    else
                        DrawWire(ctx, wireShape, colours, line, level: MetersShown ? WireLevel(c) : 0, track: lineColour);
                }

                DrawModulation(ctx);
                DrawNoteWires(ctx);

                if (drag == Drag.Connect && connectFrom != null)
                {
                    // The wire being made (Connection with no destination yet): half opacity, to the pointer or the target.
                    var src = BoxOf(connectFrom);
                    var dst = connectTo != null ? BoxOf(connectTo) : new Rect(connectPoint.X, connectPoint.Y, 1, 1);
                    int count = OutputsOf(connectFrom);
                    Point? port = count > 1 ? MachineGeometry.OutPort(src, Math.Min(connectOutput, count - 1), count) : null;
                    using (ctx.PushOpacity(0.5))
                        DrawWire(ctx, MachineGeometry.Wire(src, dst, port), colours, line, arrow: false);
                }

                var visibleMachines = cull ? new List<IMachine>(machines.Count) : machines;
                foreach (var m in machines)
                {
                    if (cull && !BoxOf(m).Inflate(16).Intersects(viewRect)) continue;
                    if (cull) visibleMachines.Add(m);
                    renderedMachines++;
                    if (tracks && litSet != null && !litSet.Contains(m))
                        using (ctx.PushOpacity(DimOpacity))
                            DrawMachine(ctx, m, colours, solo, paints != null && paints.TryGetValue(m, out var tp) ? tp : null);
                    else
                        DrawMachine(ctx, m, colours, solo, tracks && paints != null && paints.TryGetValue(m, out var tp2) ? tp2 : null);
                }

                DrawFoldedGroups(ctx, colours);
                DrawPorts(ctx, visibleMachines);
                DrawNotePorts(ctx, visibleMachines);

                if (drag == Drag.Select)
                    ctx.DrawRectangle(BandFill, BandPen, band, 2, 2);
            }
            LastRenderedWires = renderedWires;
            LastRenderedMachines = renderedMachines;
        }

        // ---- machine groups (P6b: the frame; P6c: fold to one box, move, rename) --------------------------------------------------------

        /// <summary>Whether the machine is a member of a group that is folded: it is not drawn, nor can it be pointed at.</summary>
        public bool IsFolded(IMachine m) => song != null && song.MachineToGroupDict.TryGetValue(m, out var g) && g.IsGrouped;

        bool InOneFoldedGroup(IMachineConnection c) =>
            song != null && song.MachineToGroupDict.TryGetValue(c.Source, out var a) && a.IsGrouped
            && song.MachineToGroupDict.TryGetValue(c.Destination, out var b) && a == b;

        /// <summary>Gap kept round a folded group's box when it is placed (UX43, A-076), in canvas pixels.</summary>
        public const double FoldGap = 12;

        /// <summary>
        /// Folds an open group or opens a folded one (one undo step). A group that folds onto a place where its box would touch or cover a machine
        /// or another folded group goes to the nearest free place instead; the places its machines return to are kept.
        /// </summary>
        public void ToggleFold(IMachineGroup group)
        {
            using (MachineEdits.Group(core))
            {
                MachineEdits.ToggleFold(core, group, this);
                if (group.IsGrouped) PlaceFolded(group);
            }
            Redraw();
        }

        void PlaceFolded(IMachineGroup g)
        {
            if (song == null) return;
            var obstacles = Machines.Where(m => !IsFolded(m)).Select(BoxOf).ToList();
            obstacles.AddRange(song.MachineGroups.Where(o => o != g && o.IsGrouped).Select(FoldedBoxOf));
            var box = FoldedBoxOf(g);
            bool Free(Rect r) => !obstacles.Any(o => o.Inflate(FoldGap).Intersects(r));
            if (Free(box)) return;
            var start = new Point(g.Position.Item1, g.Position.Item2);
            double sx = (box.Width + FoldGap) / 2, sy = (box.Height + FoldGap) / 2;
            for (int ring = 1; ring <= 12; ring++)
            {
                var candidates = new List<Vector>();
                for (int dx = -ring; dx <= ring; dx++)
                    for (int dy = -ring; dy <= ring; dy++)
                        if (Math.Max(Math.Abs(dx), Math.Abs(dy)) == ring) candidates.Add(new Vector(dx * sx, dy * sy));
                foreach (var v in candidates.OrderBy(v => v.X * v.X + v.Y * v.Y).ThenBy(v => v.Y).ThenBy(v => v.X))
                {
                    var to = start + map.PositionDelta(v);
                    if (CanvasMap.Clamp(to) != to || !Free(box.Translate(v))) continue;
                    var members = g.Machines.ToList();
                    song.MoveMachineGroups(new[] { Tuple.Create(g, Tuple.Create((float)to.X, (float)to.Y)) });
                    MachineEdits.Move(core, members.Select(m => (m, (float)to.X, (float)to.Y)));
                    return;
                }
            }
        }

        /// <summary>A folded group's position now (the box follows a drag).</summary>
        Point GroupPositionOf(IMachineGroup g) =>
            groupDragging == g ? groupDragPosition : CanvasMap.Clamp(new Point(g.Position.Item1, g.Position.Item2));

        /// <summary>A folded group's box: the size of a machine's, at the group's position.</summary>
        public Rect FoldedBoxOf(IMachineGroup g)
        {
            var p = GroupPositionOf(g);
            return map.BoxAt(p.X, p.Y);
        }

        /// <summary>The bounding box of an open group's hull (the members' boxes and a margin), or null for a group with none.</summary>
        public Rect? FrameOf(IMachineGroup g) => HullOf(g) is { Count: > 0 } hull ? HullBounds(hull) : null;

        const double GroupPad = 14, GroupRound = 10, GroupTabHeight = 16;

        /// <summary>
        /// Fork (UX22, A-015): the outline of an open group, in canvas pixels: the convex hull of its members' boxes (a margin of 14 round them,
        /// the corners rounded), so a machine that is not in the group is not inside it as it was in the bounding box of the members. Empty for
        /// a group with no machines.
        /// </summary>
        public IReadOnlyList<Point> HullOf(IMachineGroup g)
        {
            var points = new List<Point>();
            foreach (var m in g.Machines.ToList())
            {
                var box = BoxOf(m).Inflate(GroupPad - GroupRound);
                // Each corner as a quarter circle (five points) facing out: its centre is the corner of the box a little inside the margin.
                for (int corner = 0; corner < 4; corner++)
                {
                    var centre = corner switch { 0 => box.TopLeft, 1 => box.TopRight, 2 => box.BottomRight, _ => box.BottomLeft };
                    double start = Math.PI * (1 + corner * 0.5);            // top left faces up-left, then clockwise
                    for (int i = 0; i <= 4; i++)
                    {
                        double a = start + Math.PI / 2 * i / 4;
                        points.Add(new Point(centre.X + GroupRound * Math.Cos(a), centre.Y + GroupRound * Math.Sin(a)));
                    }
                }
            }
            return ConvexHull(points);
        }

        /// <summary>The corners of a convex polygon, clockwise on the screen (Andrew's monotone chain).</summary>
        static List<Point> ConvexHull(List<Point> points)
        {
            if (points.Count < 3) return points;
            var p = points.OrderBy(q => q.X).ThenBy(q => q.Y).ToList();
            double Cross(Point o, Point a, Point b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
            var hull = new List<Point>();
            foreach (var q in p)
            {
                while (hull.Count >= 2 && Cross(hull[^2], hull[^1], q) <= 1e-9) hull.RemoveAt(hull.Count - 1);
                hull.Add(q);
            }
            int lower = hull.Count + 1;
            for (int i = p.Count - 2; i >= 0; i--)
            {
                while (hull.Count >= lower && Cross(hull[^2], hull[^1], p[i]) <= 1e-9) hull.RemoveAt(hull.Count - 1);
                hull.Add(p[i]);
            }
            hull.RemoveAt(hull.Count - 1);
            return hull;
        }

        static Rect HullBounds(IReadOnlyList<Point> hull)
        {
            double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
            foreach (var q in hull)
            {
                x0 = Math.Min(x0, q.X); y0 = Math.Min(y0, q.Y);
                x1 = Math.Max(x1, q.X); y1 = Math.Max(y1, q.Y);
            }
            return new Rect(x0, y0, x1 - x0, y1 - y0);
        }

        /// <summary>Whether a canvas point is inside the open group's hull.</summary>
        public bool HullContains(IMachineGroup g, Point p)
        {
            var hull = HullOf(g);
            if (hull.Count < 3) return false;
            bool inside = false;
            for (int i = 0, j = hull.Count - 1; i < hull.Count; j = i++)
                if ((hull[i].Y > p.Y) != (hull[j].Y > p.Y) && p.X < (hull[j].X - hull[i].X) * (p.Y - hull[i].Y) / (hull[j].Y - hull[i].Y) + hull[i].X)
                    inside = !inside;
            return inside;
        }

        static FormattedText GroupText(string text, IBrush brush, double size = 11) =>
            new FormattedText(text ?? "", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, PlainFace, size, brush);

        /// <summary>The part of an open group that takes the pointer: a tab with its name on the top edge of the hull, at its left (the rest lets machines and the band through).</summary>
        public Rect? TabOf(IMachineGroup g)
        {
            if (g.IsGrouped || HullOf(g) is not { Count: > 0 } hull) return null;
            double top = hull.Min(q => q.Y);
            var flat = hull.Where(q => q.Y < top + 0.01).ToList();           // the top edge: its two ends
            double left = flat.Min(q => q.X), right = flat.Max(q => q.X);
            double w = Math.Max(48, GroupText(g.Name, Shell.Design.StudioTokens.TextSecondaryBrush).Width + 14);
            double x = left + 2;
            return new Rect(x, top, Math.Max(24, Math.Min(w, right - left + GroupRound)), GroupTabHeight);
        }

        /// <summary>The group under a canvas point: a folded group's box, or an open group's tab.</summary>
        public IMachineGroup GroupAt(Point logical)
        {
            var groups = song?.MachineGroups;
            if (groups == null) return null;
            for (int i = groups.Count - 1; i >= 0; i--)
            {
                var g = groups[i];
                if (g.IsGrouped ? FoldedBoxOf(g).Contains(logical) : TabOf(g)?.Contains(logical) == true) return g;
            }
            return null;
        }

        /// <summary>The fill of an open group: the accent at 11 % over the canvas, in both themes (A-104).</summary>
        static readonly IBrush GroupFill = Shell.Design.StudioTokens.Themed(() =>
        {
            var c = Shell.Design.StudioTokens.Accent;
            return Color.FromArgb(0x1C, c.R, c.G, c.B);
        });

        internal static IBrush GroupFillBrush => GroupFill;

        /// <summary>P6b: a hull round each open group's members, with its name on a tab (BuzzGUI.MachineView's GroupControl, open).</summary>
        void DrawGroups(DrawingContext ctx)
        {
            var groups = core.SongCore?.MachineGroups;
            if (groups == null || groups.Count == 0) return;
            var edge = new Pen(Shell.Design.StudioTokens.AccentBrush, 1, new DashStyle(new double[] { 4, 3 }, 0));
            foreach (var g in groups)
            {
                if (g.IsGrouped) continue;
                var hull = HullOf(g);
                if (hull.Count < 3) continue;
                var shape = new StreamGeometry();
                using (var gc = shape.Open())
                {
                    gc.BeginFigure(hull[0], true);
                    for (int i = 1; i < hull.Count; i++) gc.LineTo(hull[i]);
                    gc.EndFigure(true);
                }
                ctx.DrawGeometry(GroupFill, edge, shape);
                if (TabOf(g) is Rect tab)
                {
                    ctx.DrawRectangle(GroupFill, null, tab, 6, 6);
                    ctx.DrawText(GroupText(g.Name, Shell.Design.StudioTokens.TextSecondaryBrush), new Point(tab.X + 6, tab.Y + 2));
                }
            }
        }

        /// <summary>P6c: a folded group, one box in the place of its members (GroupControl, "Group"): the name, how many machines, a dashed edge.</summary>
        void DrawFoldedGroups(DrawingContext ctx, Palette colours)
        {
            var groups = core.SongCore?.MachineGroups;
            if (groups == null) return;
            foreach (var g in groups)
            {
                if (!g.IsGrouped) continue;
                var box = FoldedBoxOf(g);
                ctx.DrawRectangle(Shell.Design.StudioTokens.SurfaceBaseBrush, null, box);
                ctx.DrawRectangle(Shell.Design.StudioTokens.BlockSelectionFill, new Pen(Shell.Design.StudioTokens.AccentBrush, 1.5, new DashStyle(new double[] { 4, 3 }, 0)), box.Deflate(1), 4, 4);
                if (tracksOn && FoldedStripe(g) is { Length: > 0 } stripe) DrawStripe(ctx, box, stripe, 4);
                int n = g.Machines.Count();
                var name = GroupText(g.Name, colours["MV Machine Text"], 12);
                name.MaxTextWidth = Math.Max(10, box.Width - 8);
                name.MaxLineCount = 1;
                name.Trimming = TextTrimming.CharacterEllipsis;
                ctx.DrawText(name, new Point(box.X + 5, box.Y + 5));
                var count = GroupText(n == 1 ? "1 machine" : n + " machines", Shell.Design.StudioTokens.TextSecondaryBrush, 10);
                ctx.DrawText(count, new Point(box.X + 5, box.Bottom - 16));
            }
        }

        static readonly IBrush PortFill = Shell.Design.StudioTokens.SurfaceBaseBrush;

        /// <summary>P3d: the port dots (a filled output dot, a hollow input dot), the refused target and the refusal's words.</summary>
        void DrawPorts(DrawingContext ctx, List<IMachine> machines)
        {
            var accent = Shell.Design.StudioTokens.AccentBrush;
            var ring = Shell.Design.StudioTokens.TextPrimaryBrush;
            var bad = Shell.Design.StudioTokens.ErrorTextBrush;
            double r = MachineGeometry.PortRadius;
            foreach (var m in machines)
            {
                var box = BoxOf(m);
                bool refused = m == connectRefused;
                if (HasOutput(m) && PortShown(m, false))
                {
                    int outputs = OutputsOf(m);
                    for (int k = 0; k < outputs; k++)
                    {
                        // Fork (docs/specs/multi-output.md): one dot per output; the one being pointed at or dragged from is the lit one.
                        var at = MachineGeometry.OutPort(box, k, outputs);
                        bool hot = hoverPort == m && hoverPortOutput == k && MachineGeometry.Near(at, lastLogical) || (drag == Drag.Connect && connectFrom == m && connectOutput == k);
                        ctx.DrawEllipse(accent, new Pen(ring, 1.5), at, hot ? r + 2 : r, hot ? r + 2 : r);
                    }
                }
                if (ModulationBoard.Of(m) != null)
                {
                    // A modulator's output handle: drag it onto a knob (P5b); it lights while a modulator is dragged.
                    var control = new SolidColorBrush(Shell.Design.StudioTokens.Identity(NeoBuzz.Editor.MachineCategory.Control));
                    bool hot = (drag == Drag.Modulate && modSource?.Machine == m) || MachineGeometry.Near(MachineGeometry.OutPort(box), lastLogical);
                    ctx.DrawEllipse(control, new Pen(ring, 1.5), MachineGeometry.OutPort(box), hot ? r + 2 : r, hot ? r + 2 : r);
                }
                if (HasInput(m) && PortShown(m, true))
                {
                    bool valid = drag == Drag.Connect && m != connectFrom && core.SongCore.CanConnectMachines(connectFrom, m);
                    bool hot = (hoverPort == m && !OverOutputDot(m)) || m == connectTo;
                    var pen = new Pen(refused ? bad : valid || !(drag == Drag.Connect) ? accent : ring, hot || refused ? 3 : 2);
                    ctx.DrawEllipse(PortFill, pen, MachineGeometry.InPort(box), hot ? r + 2 : r, hot ? r + 2 : r);
                }
                if (refused)
                    ctx.DrawRectangle(null, new Pen(bad, 2), box.Deflate(1));
            }
            DrawDrop(ctx);
            string words = connectWhy ?? Refusal;
            if (words != null)
            {
                var at = connectWhy != null ? connectPoint + new Vector(12, 14) : refusalAt + new Vector(-40, 30);
                var ft = new FormattedText(words, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, PlainFace, 12, bad);
                var plate = new Rect(at.X - 4, at.Y - 2, ft.Width + 8, ft.Height + 4);
                ctx.DrawRectangle(new SolidColorBrush(Shell.Design.StudioTokens.SevereBack), new Pen(bad, 1), plate, 3, 3);
                ctx.DrawText(ft, at);
            }
        }

        static void DrawWire(DrawingContext ctx, WireShape w, Palette colours, IPen line, bool arrow = true, double level = 0, Color track = default, bool tinted = false, bool dashed = false, IBrush arrowFill = null)
        {
            if (!w.Visible) return;
            if (level > 0.01)
            {
                // The level lights the wire: its line colour towards the meter's colour, and a little thicker (sixteen steps, drawn with cached pens).
                var (pen, fill, edge) = LitWire(level, track, tinted ? track : colours.Colour("MV Arrow"), tinted, dashed);
                ctx.DrawLine(pen, w.Start, w.End);
                if (!arrow) return;
                var tri = new StreamGeometry();
                using (var gc = tri.Open())
                {
                    gc.BeginFigure(w.Apex, true);
                    gc.LineTo(w.Left);
                    gc.LineTo(w.Right);
                    gc.EndFigure(true);
                }
                ctx.DrawGeometry(fill, edge, tri);
                return;
            }
            ctx.DrawLine(line, w.Start, w.End);
            if (!arrow) return;
            var g = new StreamGeometry();
            using (var gc = g.Open())
            {
                gc.BeginFigure(w.Apex, true);
                gc.LineTo(w.Left);
                gc.LineTo(w.Right);
                gc.EndFigure(true);
            }
            ctx.DrawGeometry(arrowFill ?? colours["MV Arrow"], line, g);
        }

        void DrawMachine(DrawingContext ctx, IMachine m, Palette colours, bool solo, TrackPaint track = null)
        {
            var box = BoxOf(m);
            var type = m.DLL.Info.Type;
            var text = colours["MV Machine Text"];
            var look = Shell.Design.StudioTheme.Machines;

            // Shadow and body (MachineBackgroundColor = IMachine.GetThemeColor), border (MV Machine Border).
            ctx.DrawRectangle(CachedBrush(BackgroundOf(m, colours, track)), null, box, 0, 0, Shadow);
            ctx.DrawRectangle(null, CachedPen(colours.Colour("MV Machine Border"), 1), box.Deflate(0.5));
            // MT1: in the Tracks mode the border is the track's colour (dashed for a return and for what is unrouted).
            if (track != null) ctx.DrawRectangle(null, track.Border, box.Deflate(1));

            // P3h (decision 85): in the dark theme the box wears its category's identity colour: a tint for the body (above) and the colour whole
            // along the top edge. The Master, a machine the guard muted and Classic Buzz keep theirs.
            if (track != null && track.Routed && !IsDiverged(m))
            {
                // MT1: the band is the track's colour; a shared machine shows its members' colours side by side.
                if (track.Stripe.Length > 0) DrawStripe(ctx, box, track.Stripe, 5);
                else ctx.FillRectangle(IdentityBand(MachineIdentity.BandOf(track.Colour, m.IsMuted)), new Rect(box.X + 1, box.Y + 1, box.Width - 2, 3));
            }
            else if (!look.IsClassic && !IsDiverged(m) && MachineIdentity.ColourOf(m) is { } identity)
                ctx.FillRectangle(IdentityBand(MachineIdentity.BandOf(identity, m.IsMuted)), new Rect(box.X + 1, box.Y + 1, box.Width - 2, 3));

            // P3g: the level through it brightens the box and fills a strip along its foot, green, yellow from -6 dB.
            double level = MetersShown ? BoxLevel(m) : 0;
            if (level > 0.01)
            {
                ctx.FillRectangle(Veils[(int)Math.Round(Glow(level) * 16)], box);
                var strip = new Rect(box.X + 2, box.Bottom - 6, (box.Width - 4) * level, 4);
                ctx.FillRectangle(level > 0.9 ? StripYellow : StripGreen, strip);
            }

            // Fork (docs/specs/neo-audio.md "Inputs and arm"): the arm dot: grey, red when armed (click: arm; right-click: Input).
            if (Armable(m) && core.SessionLayout is { } armLayout)
            {
                bool armed = armLayout.IsMachineArmed(m);
                var dot = MachineGeometry.ArmDot(box);
                ctx.DrawEllipse(armed ? Shell.Design.StudioTokens.RecordBrush : colours["MV Machine Text"], null, dot.Deflate(armed ? 1 : 3));
                if (!armed) ctx.DrawEllipse(null, CachedPen(colours.Colour("MV Machine Text"), 1), dot.Deflate(1.5));
            }

            // Mode: the MIDI channel, oversampling (ModeText), Arial 11 at 13,2.
            string mode = ModeText(m);
            if (mode != null)
                ctx.DrawText(new FormattedText(mode, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, PlainFace, 11, text), new Point(box.X + 13, box.Y + 2));

            // Missing or crashed (ErrorText): dark red at the bottom. Fork (machine-safety.md §3.2): diverged, in white on red.
            bool diverged = IsDiverged(m);
            // Fork (ux-overhaul.md P1): plain words: a machine that is not installed says so, one
            // the guard muted "muted: blew up" ("missing" and "diverged" were the engine's words, gallery mac-500, mac-520).
            string error = m.DLL.IsMissing ? Shell.PlainWords.Missing : m.DLL.IsCrashed ? "stopped working" : diverged ? MutedCaption : null;
            if (error != null)
            {
                var ft = new FormattedText(error, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, NameFace, diverged ? 10 : 15, diverged ? look.DivergedText : look.Error);
                // UX11 (A-018): a muted machine's caption sits inside the box, above the level strip along its foot (6 pt), and right of the arm dot.
                if (diverged)
                {
                    double left = box.X + (Armable(m) ? 18 : 4);
                    double room = box.Right - 4 - left;
                    double fit = Math.Min(1, room / Math.Max(1, ft.Width));
                    var at = new Point(left + Math.Max(0, (room - ft.Width * fit) / 2), box.Bottom - 6 - ft.Height * fit);
                    using (ctx.PushTransform(Matrix.CreateTranslation(-at.X, -at.Y) * Matrix.CreateScale(fit, fit) * Matrix.CreateTranslation(at.X, at.Y)))
                        ctx.DrawText(ft, at);
                }
                else ctx.DrawText(ft, new Point(box.X + (box.Width - ft.Width) / 2, box.Bottom - ft.Height));
            }

            // Fork (machine-safety.md §3.3): the Master's clip indicator, as the transport's: red with the latched over.
            if (type == MachineType.Master && core.MasterOver)
            {
                ctx.DrawRectangle(null, new Pen(Shell.MasterMeter.ClipBrush, 3), box.Deflate(1.5));
                var ft = new FormattedText(core.MasterOverText, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, NameFace, 11, Shell.MasterMeter.ClipBrush);
                ctx.DrawText(ft, new Point(box.X + (box.Width - ft.Width) / 2, box.Bottom - ft.Height - 2));
            }

            // The name: bold 11 pt on up to two lines, an ellipsis after (UX22, A-077; it was shrunk to fit one line, to about 6 pt for a long name).
            // UX11 (A-018): on the muted red the name is white (the light theme's ink was 2.3:1 there), and clear of the caption.
            var label = LayoutName(NameText(m, solo), box, Armable(m), mode != null, error != null, NameBrush(diverged, text));
            ctx.DrawText(label.Text, label.Origin);

            // The mute LED, lit while the machine makes sound (not on control machines).
            if (!m.IsControlMachine)
            {
                var led = MachineGeometry.Led(box);
                ctx.DrawRectangle(CachedBrush(LedOf(m, colours, m.IsActive)), CachedPen(Colors.Black, 1), led.Deflate(0.5));
            }

            // The delete button while the pointer is over the machine (HideDeleteButton), not on Master.
            if (hover == m && type != MachineType.Master)
            {
                var r = MachineGeometry.DeleteButton(box).Deflate(1);
                var pen = new Pen(hoverDelete ? look.DeleteXHot : look.DeleteX, 2) { LineCap = PenLineCap.Round };
                ctx.DrawLine(pen, r.TopLeft, r.BottomRight);
                ctx.DrawLine(pen, r.BottomLeft, r.TopRight);
            }

            if (selected.Contains(m))
            {
                if (look.Glass) ctx.FillRectangle(Glass, box);
                else
                {
                    // The dark theme: the accent over the box and its outline, a selection the same in every view (§3.1).
                    ctx.FillRectangle(look.Selection, box);
                    ctx.DrawRectangle(null, new Pen(look.SelectionBorder, 2), box.Deflate(1));
                }
            }
        }

        /// <summary>The size of a machine's name, in points: 11 at every zoom of the box (the view zooms the box, not the text alone).</summary>
        internal const double NameSize = 11;

        /// <summary>A machine's name laid out in its box: the text (wrapped to the room, at most two lines, then an ellipsis) and where it is drawn.</summary>
        internal readonly record struct NameLayoutResult(FormattedText Text, Point Origin, Rect Room, int Lines);

        /// <summary>
        /// The name's room in a box of 100 × 50: clear of the mute LED, the mode text under it, the arm dot (left) and the level strip along
        /// the foot (and a caption at the foot: a muted, missing or stopped machine's, which sits above the strip). The name is centred in it.
        /// </summary>
        internal static Rect NameRoom(Rect box, bool armable, bool hasMode, bool hasCaption)
        {
            double left = box.X + (armable ? 18 : 4), right = box.Right - 4;
            double top = box.Y + (hasMode ? 14 : 6);
            double bottom = box.Bottom - (hasCaption ? 19 : 7);
            return new Rect(left, top, Math.Max(1, right - left), Math.Max(1, bottom - top));
        }

        internal static NameLayoutResult LayoutName(string name, Rect box, bool armable, bool hasMode, bool hasCaption, IBrush brush)
        {
            var room = NameRoom(box, armable, hasMode, hasCaption);
            FormattedText Make(int lines) => new FormattedText(name ?? "", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, NameFace, NameSize, brush)
            {
                MaxTextWidth = room.Width,
                MaxLineCount = lines,
                Trimming = TextTrimming.CharacterEllipsis,
                TextAlignment = TextAlignment.Center,
            };
            var one = Make(1);
            int lines = Math.Max(1, Math.Min(2, (int)Math.Floor(room.Height / Math.Max(1, one.Height))));
            var text = lines == 1 ? one : Make(lines);
            double height = Math.Min(text.Height, room.Height);
            return new NameLayoutResult(text, new Point(room.X, room.Y + (room.Height - height) / 2), room, lines);
        }

        /// <summary>The caption on a machine the guard muted (the problem bar's words).</summary>
        internal const string MutedCaption = "Muted: too loud";

        /// <summary>The machine's name brush: white on the muted machine's alarm fill, the theme's text elsewhere.</summary>
        internal static IBrush NameBrush(bool diverged, IBrush normal) => diverged ? Shell.Design.StudioTheme.Machines.DivergedText : normal;

        /// <summary>Fork (machine-safety.md §3.2): the machine's guard tripped.</summary>
        static bool IsDiverged(IMachine m) => (m as MachineCore)?.IsDiverged == true;

        /// <summary>A diverged machine's red.</summary>
        public static Color DivergedColour => Shell.Design.StudioTokens.Diverged;

        /// <summary>IMachine.GetThemeColor (BuzzGUI.Common): by type, darker when muted; red when diverged (fork).</summary>
        static Color BackgroundOf(IMachine m, Palette colours, TrackPaint track = null)
        {
            if (IsDiverged(m)) return DivergedColour;
            if (track != null && track.Routed) return MachineIdentity.BodyOf(track.Colour, m.IsMuted);
            if (!Shell.Design.StudioTheme.Machines.IsClassic && MachineIdentity.ColourOf(m) is { } identity)
                return MachineIdentity.BodyOf(identity, m.IsMuted);
            if (m.IsControlMachine) return colours.Colour("MV Control");
            return m.DLL.Info.Type switch
            {
                MachineType.Master => colours.Colour("MV Master"),
                MachineType.Generator => colours.Colour(m.IsMuted ? "MV Generator Mute" : "MV Generator"), // wording-ok: the theme's keys
                MachineType.Effect => colours.Colour(m.IsMuted ? "MV Effect Mute" : "MV Effect"),
                _ => Shell.Design.StudioTokens.TextSecondary,
            };
        }

        static Color LedOf(IMachine m, Palette colours, bool on)
        {
            string kind = m.DLL.Info.Type switch
            {
                MachineType.Master => "Master",
                MachineType.Generator => "Instrument",
                MachineType.Effect => "Effect",
                _ => null,
            };
            return kind == null ? Shell.Design.StudioTokens.TextSecondary : colours.Colour($"MV {kind} LED {(on ? "On" : "Off")}");
        }

        /// <summary>MachineControl.NameText: (muted), &lt;bypassed&gt;, [not soloed] while another generator is.</summary>
        public static string NameText(IMachine m, bool soloMode)
        {
            string s = m.Name;
            if (m.IsMuted) s = '(' + s + ')';
            if (m.IsBypassed) s = '<' + s + '>';
            if (soloMode && m.DLL.Info.Type == MachineType.Generator && !m.IsControlMachine && !m.IsSoloed) s = '[' + s + ']';
            return s;
        }

        /// <summary>MachineControl.ModeText.</summary>
        internal static string ModeText(IMachine m)
        {
            string s = "";
            // Fork (ux-overhaul.md P1, CB1): no ".NET" or "32" legacy host badges on machine boxes.
            int midi = m.MIDIInputChannel;
            if (midi >= 0) s += midi == 0 ? "MIDI A" : "MIDI " + midi;
            if (m.OversampleFactor > 1) s += (s.Length > 0 ? ", " : "") + "2x";
            return s.Length > 0 ? s : null;
        }

        #endregion

        #region Selection

        public void Select(IEnumerable<IMachine> machines, bool add = false)
        {
            if (!add) selected.Clear();
            IMachine last = null;
            foreach (var m in machines) selected.Add(last = m);
            if (tracksOn && pinnedLit != null && !following) Unpin(last);
            InvalidateVisual();
            PublishSelection(last);
        }

        /// <summary>Fork (ux-overhaul.md P2c): what the user selected here is the studio's selection (a band's: its first machine).</summary>
        void PublishSelection(IMachine primary = null)
        {
            if (following) return;
            var machine = primary != null && selected.Contains(primary) ? primary : selected.FirstOrDefault(Machines.Contains);
            StudioSelection.For(core).SelectMachine(machine, this);
        }

        bool following;

        /// <summary>The other views selected a machine (or nothing): it is the one selected here.</summary>
        void FollowSelection(object source)
        {
            if (source == this) return;
            var machine = StudioSelection.For(core).Machine;
            if (tracksOn && pinnedLit != null) Unpin(machine);
            if (machine == null ? selected.Count == 0 : selected.Count == 1 && selected.Contains(machine)) return;
            following = true;
            try
            {
                selected.Clear();
                if (machine != null) selected.Add(machine);
                InvalidateVisual();
            }
            finally
            {
                following = false;
            }
        }

        public void SelectAll() => Select(Machines);

        public void ClearSelection() => Select(Array.Empty<IMachine>());

        /// <summary>The selection, or the machine if it isn't selected (as a right click or a key on a machine works).</summary>
        IReadOnlyList<IMachine> SelectionOr(IMachine m) => m != null && !selected.Contains(m) ? new[] { m } : selected.Where(Machines.Contains).ToList();

        /// <summary>A click on a machine: it gets MIDI focus (generators and control machines), as MachineControl's focus does.</summary>
        void FocusMachine(IMachine m)
        {
            BringToTop(m);
            if (m.DLL.Info.Type == MachineType.Generator || m.IsControlMachine)
                core.MIDIFocusMachine = m;
        }

        #endregion

        #region Mouse

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            Focus();
            var pt = e.GetCurrentPoint(this);
            var view = pt.Position;
            var p = ToLogical(view);
            var kind = pt.Properties.PointerUpdateKind;
            var mods = e.KeyModifiers;
            if (drag == Drag.None && NotePointerPressed(p, kind, mods, e)) { e.Handled = true; Refusal = null; return; }
            int outIndex = 0;
            var outPort = pt.Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed && mods == KeyModifiers.None ? OutPortAt(p, out outIndex) : null;
            var machine = MachineAt(p) ?? outPort ?? InPortAt(p);
            var wire = machine == null ? WireAt(p) : null;
            e.Handled = true;
            if (drag != Drag.None) return;
            Refusal = null;
            dragButton = kind switch
            {
                PointerUpdateKind.MiddleButtonPressed => MouseButton.Middle,
                PointerUpdateKind.RightButtonPressed => MouseButton.Right,
                _ => MouseButton.Left,
            };

            // On a Mac, Control-click is a right click.
            if (OperatingSystem.IsMacOS() && kind == PointerUpdateKind.LeftButtonPressed && mods.HasFlag(KeyModifiers.Control))
                kind = PointerUpdateKind.RightButtonPressed;

            if (kind == PointerUpdateKind.MiddleButtonPressed)
            {
                if (machine != null) BeginConnect(machine, p, e);
                else if (wire != null) MachineEdits.Disconnect(core, wire);       // middle click on an arrow
                else if (e.ClickCount == 2) FitToView();                           // Zoomer: middle double click resets (fork: to the whole song, UX22)
                else BeginPan(view, e);
                return;
            }

            if (kind == PointerUpdateKind.RightButtonPressed)
            {
                if (machine != null)
                {
                    if (!selected.Contains(machine)) Select(new[] { machine });
                    FocusMachine(machine);
                }
                else if (wire != null)
                    Amp?.Show(wire, TranslateToAmp(view), null);
                return;
            }

            if (kind != PointerUpdateKind.LeftButtonPressed) return;

            if (mods == KeyModifiers.None && ModHandleAt(p) is { } handle)
            {
                modSource = handle;
                drag = Drag.Modulate;
                Cursor = new Cursor(StandardCursorType.Cross);
                ModulationBoard.BeginDrag(handle);
                e.Pointer.Capture(this);
                return;
            }

            if (outPort != null)
            {
                // P3d: a drag from the output dot connects, as Shift-drag does from anywhere on the box (from output 1).
                BeginConnect(outPort, p, e, outIndex);
                return;
            }

            if (machine != null)
            {
                var box = BoxOf(machine);
                if (e.ClickCount == 2 && mods == KeyModifiers.None)
                {
                    MachineEdits.OpenGui(core, machine);
                    return;
                }
                if (mods.HasFlag(KeyModifiers.Shift))
                {
                    BeginConnect(machine, p, e);
                    return;
                }
                if (mods.HasFlag(CommandKey))
                {
                    BeginSelect(p, add: true, e);
                    return;
                }
                if (Armable(machine) && core.SessionLayout is { } armLayout && MachineGeometry.ArmDot(box).Inflate(2).Contains(p))
                {
                    // The arm dot: arms the machine (no sequence yet: it gets one), as the other views' do.
                    armLayout.SetMachineArmed(machine, !armLayout.IsMachineArmed(machine));
                    Redraw();
                    return;
                }
                if (!machine.IsControlMachine && MachineGeometry.Led(box).Contains(p))
                {
                    // The LED is the mute button (MuteCommand).
                    if (!selected.Contains(machine)) Select(new[] { machine });
                    MachineEdits.Mute(core, SelectionOr(machine), !machine.IsMuted);
                    return;
                }
                if (hover == machine && machine.DLL.Info.Type != MachineType.Master && MachineGeometry.DeleteButton(box).Contains(p))
                {
                    MachineEdits.Delete(core, new[] { machine });
                    return;
                }
                BeginMove(machine, p, e);
                return;
            }

            if (GroupAt(p) is { } group)
            {
                // P6c: a double click folds an open group to one box and opens a folded one; a drag moves the group with its machines.
                if (e.ClickCount == 2 && mods == KeyModifiers.None)
                {
                    ToggleFold(group);
                    return;
                }
                BeginGroupMove(group, p, e);
                return;
            }

            if (wire != null)
            {
                // The amp control opens on the arrow, its amp knob already turning (Connection.HandleMouseDown).
                Amp?.Show(wire, TranslateToAmp(view), e);
                return;
            }

            if (e.ClickCount == 2 && mods == KeyModifiers.None)
            {
                // P3d: a double click on empty canvas opens the machine browser there.
                BrowseRequested?.Invoke(p, view, "");
                return;
            }
            if (mods.HasFlag(KeyModifiers.Shift)) BeginPan(view, e);
            else BeginSelect(p, add: mods.HasFlag(CommandKey), e);
        }

        /// <summary>P3d: the machine browser is wanted at a canvas point (logical pixels), and a view point.</summary>
        public event Action<Point, Point, string> BrowseRequested;

        Point lastLogical;
        bool pointerInside;

        Point TranslateToAmp(Point view) => Amp?.Parent is Visual parent ? this.TranslatePoint(view, parent) ?? view : view;

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            var view = e.GetPosition(this);
            var p = ToLogical(view);
            lastLogical = p;
            pointerInside = true;
            switch (drag)
            {
                case Drag.Move:
                    DragMove(p);
                    break;
                case Drag.Connect:
                    DragConnect(p);
                    break;
                case Drag.NoteConnect:
                    DragNote(p);
                    break;
                case Drag.Group:
                    DragGroup(p);
                    break;
                case Drag.Select:
                    DragSelect(p);
                    break;
                case Drag.Pan:
                    ScrollTo(panStart - (view - dragLast));
                    break;
                default:
                    var port = OutPortAt(p, out int portOutput) ?? InPortAt(p);
                    var m = port ?? MachineAt(p);
                    bool overDelete = port == null && m != null && MachineGeometry.DeleteButton(BoxOf(m)).Contains(p);
                    var mod = m == null ? ModAt(p) : null;
                    bool noteChanged = NoteHover(p);
                    if (m != hover || overDelete != hoverDelete || port != hoverPort || portOutput != hoverPortOutput || mod != hoverMod || noteChanged)
                    {
                        hoverMod = mod;
                        hover = m;
                        hoverDelete = overDelete;
                        hoverPort = port;
                        hoverPortOutput = portOutput;
                        UpdateTip();
                        InvalidateVisual();
                    }
                    break;
            }
        }

        /// <summary>The tip over the machine under the pointer: why a diverged machine is muted (machine-safety.md §3.2).</summary>
        void UpdateTip()
        {
            ToolTip.SetTip(this, HoverTip);
        }

        /// <summary>The tip the canvas shows now (tests).</summary>
        public string HoverTip => NoteTip() ?? (hoverPort != null
            ? (HasOutput(hoverPort) && OverOutputDot(hoverPort)
                ? OutputsOf(hoverPort) > 1
                    ? $"{hoverPort.Name} · {OutputNameOf(hoverPort, hoverPortOutput)} (output {hoverPortOutput + 1} of {OutputsOf(hoverPort)}): drag to another machine's input to connect (Shift-drag from the box uses output 1)"
                    : "Output of " + hoverPort.Name + ": drag to another machine's input to connect (Shift-drag from the box does the same)"
                : "Input of " + hoverPort.Name + ": drop a wire from another machine's output here")
            : hoverMod != null
            ? $"{hoverMod.Source.Name} moves {hoverMod.Target.Name}: {hoverMod.Label} (dashed wire: a modulation, not a signal)"
            : hover is MachineCore mc && mc.IsDiverged
            ? $"Muted to protect your ears: it {Shell.PlainWords.Diverged(mc)} at beat {mc.DivergedPosition / (double)Math.Max(1, core.TPB):0.##}, " +
              "so the guard silenced and stopped it. Reset and Unmute is on its menu and in the bar above."
            : null);

        protected override void OnPointerExited(PointerEventArgs e)
        {
            base.OnPointerExited(e);
            pointerInside = false;
            if (drag == Drag.None && hover != null)
            {
                hover = null;
                InvalidateVisual();
            }
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            var view = e.GetPosition(this);
            var p = ToLogical(view);
            var kind = e.InitialPressMouseButton;
            if (drag != Drag.None)
            {
                if (kind != dragButton) return;
                if (drag == Drag.NoteConnect) DragNote(p);
                if (drag == Drag.Move || drag == Drag.Connect || drag == Drag.Group) DragMoveOrConnect(p);
                if (drag == Drag.Modulate)
                {
                    var screen = this.PointToScreen(view);
                    modDropAt = (screen.X, screen.Y);
                }
                EndDrag(commit: true);
                e.Pointer.Capture(null);
                e.Handled = true;
                return;
            }
            bool macRight = OperatingSystem.IsMacOS() && kind == MouseButton.Left && e.KeyModifiers.HasFlag(KeyModifiers.Control);
            if (kind == MouseButton.Right || macRight)
            {
                // The context menus open on release, as WPF's do.
                var machine = MachineAt(p);
                var group = machine == null ? GroupAt(p) : null;
                if (machine == null && group == null && NoteWireAt(p) is { } nw)
                {
                    OpenMenu = Menus?.ForNoteWire(nw);
                    OpenMenu?.Open(this);
                    e.Handled = true;
                    return;
                }
                if (machine == null && group == null && WireAt(p) != null) return;
                if (machine != null && Armable(machine) && MachineGeometry.ArmDot(BoxOf(machine)).Inflate(2).Contains(p))
                {
                    OpenMenu = Views.Session.TrackInputMenu.Build(core, machine);
                    OpenMenu.Open(this);
                    e.Handled = true;
                    return;
                }
                OpenMenu = machine != null ? Menus?.ForMachine(machine, SelectionOr(machine))
                    : group != null ? Menus?.ForGroup(group)
                    : Menus?.ForCanvas(p);
                OpenMenu?.Open(this);
                e.Handled = true;
            }
        }

        void DragMoveOrConnect(Point p)
        {
            if (drag == Drag.Move) DragMove(p);
            else if (drag == Drag.Group) DragGroup(p);
            else DragConnect(p);
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            // A lost capture ends a move where it is (Dragger.CancelDrag → EndMoveSelectedMachines).
            if (drag != Drag.None) EndDrag(commit: drag == Drag.Move || drag == Drag.Group);
        }

        void BeginMove(IMachine machine, Point p, PointerPressedEventArgs e)
        {
            if (!selected.Contains(machine)) Select(new[] { machine });
            FocusMachine(machine);
            drag = Drag.Move;
            dragOrigin = p;
            moveDelta = default;
            insertInto = null;
            dragPositions.Clear();
            moveStart.Clear();
            var shown = Machines.ToHashSet();
            foreach (var m in selected.Where(shown.Contains)) moveStart[m] = PositionOf(m);
            foreach (var kv in moveStart) dragPositions[kv.Key] = kv.Value;
            e.Pointer.Capture(this);
            InvalidateVisual();
        }

        readonly Dictionary<IMachine, Point> moveStart = new Dictionary<IMachine, Point>();

        IMachineGroup groupDragging;
        Point groupDragPosition;

        /// <summary>P6c: a drag on a group's tab or folded box (GroupControl's Dragger: "grouped machines move with groups").</summary>
        void BeginGroupMove(IMachineGroup group, Point p, PointerPressedEventArgs e)
        {
            drag = Drag.Group;
            dragOrigin = p;
            moveDelta = default;
            insertInto = null;
            groupDragging = group;
            groupDragStart = CanvasMap.Clamp(new Point(group.Position.Item1, group.Position.Item2));
            groupDragPosition = groupDragStart;
            dragPositions.Clear();
            moveStart.Clear();
            foreach (var m in group.Machines) moveStart[m] = PositionOf(m);
            foreach (var kv in moveStart) dragPositions[kv.Key] = kv.Value;
            e.Pointer.Capture(this);
            InvalidateVisual();
        }

        Point groupDragStart;

        void DragGroup(Point p)
        {
            moveDelta = p - dragOrigin;
            var d = map.PositionDelta(moveDelta);
            foreach (var kv in moveStart)
                dragPositions[kv.Key] = CanvasMap.Clamp(kv.Value + d);
            groupDragPosition = CanvasMap.Clamp(groupDragStart + d);
            Cursor = HandCursor;
            InvalidateVisual();
        }

        void DragMove(Point p)
        {
            moveDelta = p - dragOrigin;
            var d = map.PositionDelta(moveDelta);
            foreach (var kv in moveStart)
                dragPositions[kv.Key] = CanvasMap.Clamp(kv.Value + d);

            // One effect with no wires over a wire's middle goes into it on release (MachineControl).
            insertInto = null;
            Cursor = HandCursor;
            if (dragPositions.Count == 1)
            {
                var m = dragPositions.Keys.First();
                if (m.DLL.Info.Type == MachineType.Effect && !m.IsControlMachine && m.Inputs.Count == 0 && m.Outputs.Count == 0)
                {
                    var at = dragPositions[m];
                    foreach (var c in Wires)
                    {
                        var centre = new Point(0.5 * (c.Source.Position.Item1 + c.Destination.Position.Item1), 0.5 * (c.Source.Position.Item2 + c.Destination.Position.Item2));
                        var px = map.ScaleToPixels(centre - at);
                        if (Math.Sqrt(px.X * px.X + px.Y * px.Y) <= 15)
                        {
                            insertInto = c;
                            Cursor = UpArrowCursor;
                            break;
                        }
                    }
                }
            }
            InvalidateVisual();
        }

        /// <summary>Whether the pointer is on one of the machine's output dots (not its input dot or its box).</summary>
        bool OverOutputDot(IMachine m)
        {
            int count = OutputsOf(m);
            for (int k = 0; k < count; k++)
                if (MachineGeometry.Near(MachineGeometry.OutPort(BoxOf(m), k, count), lastLogical)) return true;
            return false;
        }

        void BeginConnect(IMachine machine, Point p, PointerPressedEventArgs e, int output = 0)
        {
            FocusMachine(machine);
            drag = Drag.Connect;
            connectFrom = machine;
            connectOutput = Math.Clamp(output, 0, Math.Max(0, OutputsOf(machine) - 1));
            connectTo = null;
            connectPoint = p;
            e.Pointer.Capture(this);
            InvalidateVisual();
        }

        void DragConnect(Point p)
        {
            connectPoint = p;
            var target = MachineAt(p) ?? InPortAt(p);
            connectRefused = null;
            connectWhy = null;
            if (target == null || target == connectFrom)
            {
                connectTo = null;
                Cursor = Cursor.Default;
            }
            else if (core.SongCore.CanConnectMachines(connectFrom, target))
            {
                connectTo = target;
                Cursor = UpArrowCursor;
            }
            else
            {
                connectTo = null;
                connectRefused = target;
                connectWhy = MachineEdits.WhyNotConnect(core, connectFrom, target);
                Cursor = NoCursor;
            }
            InvalidateVisual();
        }

        void BeginSelect(Point p, bool add, PointerPressedEventArgs e)
        {
            drag = Drag.Select;
            dragOrigin = p;
            bandBase = add ? new HashSet<IMachine>(selected) : new HashSet<IMachine>();
            band = new Rect(p, p);
            selected.Clear();
            foreach (var m in Machines)
                if (bandBase.Contains(m) || BoxOf(m).Contains(p)) selected.Add(m);
            e.Pointer.Capture(this);
            InvalidateVisual();
            PublishSelection();
        }

        void DragSelect(Point p)
        {
            band = new Rect(Math.Min(p.X, dragOrigin.X), Math.Min(p.Y, dragOrigin.Y), Math.Abs(p.X - dragOrigin.X), Math.Abs(p.Y - dragOrigin.Y));
            selected.Clear();
            foreach (var m in Machines)
                if (bandBase.Contains(m) || BoxOf(m).Intersects(band)) selected.Add(m);
            InvalidateVisual();
            PublishSelection();
        }

        void BeginPan(Point view, PointerPressedEventArgs e)
        {
            drag = Drag.Pan;
            dragLast = view;
            panStart = offset;
            Cursor = PanCursor;
            e.Pointer.Capture(this);
        }

        void EndDrag(bool commit)
        {
            var was = drag;
            drag = Drag.None;
            Cursor = Cursor.Default;
            if (was == Drag.Move)
            {
                var moved = dragPositions.Select(kv => (kv.Key, (float)kv.Value.X, (float)kv.Value.Y)).ToList();
                var into = insertInto;
                insertInto = null;
                moveStart.Clear();
                if (commit && into != null && moved.Count == 1)
                    MachineEdits.MoveIntoWire(core, moved[0].Key, moved[0].Item2, moved[0].Item3, into);
                else if (moveDelta.X != 0 || moveDelta.Y != 0)
                    MachineEdits.Move(core, moved);
                dragPositions.Clear();
            }
            else if (was == Drag.Group)
            {
                var g = groupDragging;
                var to = groupDragPosition;
                var moved = dragPositions.Select(kv => (kv.Key, (float)kv.Value.X, (float)kv.Value.Y)).ToList();
                groupDragging = null;
                moveStart.Clear();
                dragPositions.Clear();
                if (g != null && commit && (moveDelta.X != 0 || moveDelta.Y != 0)) MachineEdits.MoveGroup(core, g, (float)to.X, (float)to.Y, moved);
            }
            else if (was == Drag.Modulate)
            {
                var at = commit ? modDropAt : null;
                modSource = null;
                modDropAt = null;
                ModulationBoard.EndDrag(at);
            }
            else if (was == Drag.NoteConnect) EndNoteDrag(commit);
            else if (was == Drag.Connect)
            {
                var from = connectFrom;
                var to = connectTo;
                int output = connectOutput;
                connectOutput = 0;
                var refused = connectRefused;
                string why = connectWhy;
                connectFrom = connectTo = connectRefused = null;
                connectWhy = null;
                if (commit && to != null) MachineEdits.Connect(core, from, to, output);
                else if (commit && refused != null && why != null)
                {
                    // P3d: a refused drop says why, on the canvas, for two seconds; the song is untouched.
                    Refusal = why;
                    refusalAt = BoxOf(refused).Center;
                    string shown = why;
                    DispatcherTimer.RunOnce(() => { if (Refusal == shown) { Refusal = null; InvalidateVisual(); } }, TimeSpan.FromSeconds(2));
                }
            }
            InvalidateVisual();
        }

        #endregion

        #region Commands

        // The view's shortcuts call these (MachineView's key bindings); the shell's Edit menu can too.

        IReadOnlyList<IMachine> SelectedNow()
        {
            var shown = Machines.ToHashSet();
            return selected.Where(shown.Contains).ToList();
        }

        /// <summary>Delete (Backspace on a Mac): the selected machines (MachineView.DeleteSelectedCommand).</summary>
        public void DeleteSelection()
        {
            if (DeleteSelectedNoteWire()) return;
            var sel = SelectedNow();
            if (sel.Count > 0) MachineEdits.Delete(core, sel);
        }

        /// <summary>Ctrl+M (M on a Mac): mutes the selection, or unmutes it if the first is muted (MachineControl.MuteCommand).</summary>
        public void ToggleMuteSelection()
        {
            var sel = SelectedNow();
            if (sel.Count > 0) MachineEdits.Mute(core, sel, !sel[0].IsMuted);
        }

        /// <summary>Ctrl+U.</summary>
        public void UnmuteAll() => MachineEdits.UnmuteAll(core);

        /// <summary>S (ux-overhaul.md §4): solos the selected generators, or unsolos them if the first is soloed.</summary>
        public void ToggleSoloSelection()
        {
            var sel = SelectedNow().Where(m => m.DLL.Info.Type == MachineType.Generator && !m.IsControlMachine).ToList();
            if (sel.Count > 0) MachineEdits.Solo(core, sel, !sel[0].IsSoloed);
        }

        /// <summary>B: bypasses the selected effects, or brings them back if the first is bypassed.</summary>
        public void ToggleBypassSelection()
        {
            var sel = SelectedNow().Where(m => m.DLL.Info.Type == MachineType.Effect && !m.IsControlMachine).ToList();
            if (sel.Count > 0) MachineEdits.Bypass(core, sel, !sel[0].IsBypassed);
        }

        /// <summary>
        /// ⌘D (ux-overhaul.md §4): the selected machines again, with their settings, a little below and to the right, one
        /// undo step; the copies are selected. Not the Master.
        /// </summary>
        public bool DuplicateSelection()
        {
            var sel = SelectedNow().Where(m => m.DLL.Info.Type != MachineType.Master).ToList();
            if (sel.Count == 0) return false;
            var copies = MachineEdits.Duplicate(core, sel);
            if (copies.Count > 0) Select(copies);
            return true;
        }

        /// <summary>⌘C (ux-overhaul.md §4): remembers the selected machines for Paste (not the Master).</summary>
        public bool CopySelection() => MachineClipboard.Copy(core, SelectedNow());

        /// <summary>⌘X: remembers them as cut; the paste moves them (nothing is deleted before it).</summary>
        public bool CutSelection() => MachineClipboard.Cut(core, SelectedNow());

        /// <summary>
        /// ⌘V: pastes the machines held, with their middle at the pointer when it is on the canvas (else a little below and to the right of
        /// the originals), one undo step; the copies are selected. <paramref name="at"/> overrides the pointer (a menu's click point).
        /// </summary>
        public bool PasteSelection(Point? at = null)
        {
            if (!MachineClipboard.CanPaste(core)) return false;
            Point? where = at != null ? CanvasMap.Clamp(map.PositionAt(at.Value)) : pointerInside ? CanvasMap.Clamp(map.PositionAt(lastLogical)) : null;
            var copies = MachineClipboard.Paste(core, where);
            if (copies.Count > 0) Select(copies);
            return copies.Count > 0;
        }

        /// <summary>⌘R: renames the selected machine (one).</summary>
        public bool RenameSelection()
        {
            var sel = SelectedNow();
            if (sel.Count != 1) return false;
            MachineEdits.Rename(sel[0]);
            return true;
        }

        #endregion
    }
}
