#nullable disable
// The canvas modulators' editor template (docs/specs/neo-patch.md §3, phase NM), for Neo LFO, Neo Envelope, Neo Step and Neo Macro, on the
// Neo kit so the WPF app and the studio show the same. Top to bottom:
//  - the machine's own controls (each machine's BuildControls) beside the output: a live scope of the modulator's output, and, where it listens
//    to a machine (notes for a retrigger or an envelope, an output level for the follower), the picker for that machine;
//  - the targets: up to 8 rows of machine, parameter, depth, polarity, range, curve and a live position (the Core's ModTable); a click on a
//    machine or parameter opens the picker (the machine, then a searchable list of its parameters);
//  - the Explain strip.
// It draws through INeoCanvas, so the two backends show the same.

using System;
using System.Collections.Generic;
using System.Linq;
#if !AVALONIA   // the studio's flavour takes these names from its kit (NeoBuzz.Editor.Avalonia/WpfNames.cs)
using System.Windows;
#endif
using BuzzGUI.Interfaces;
using NeoBuzz.Dsp;
using NeoBuzz.Editor;

namespace NeoBuzz.Modulator
{
    internal abstract class ModulatorEditor : NeoEditor, IModTargetHost
    {
        IModulator mod;
        EditorContext context;
        InteractiveGraph tableView;
        ActionButton listenButton;
        IReadOnlyList<ModulationInfo> rows = Array.Empty<ModulationInfo>();
        long rowsAt = long.MinValue;
        readonly float[] scope = new float[128];

        /// <summary>The machine's own controls (knobs, drop-downs).</summary>
        protected abstract UIElement BuildControls(EditorContext ctx);

        /// <summary>Whether the machine listens to another machine (its notes, or its output level), and what the picker says.</summary>
        protected virtual string ListenLabel => null;

        /// <summary>The target table (for tests).</summary>
        internal InteractiveGraph TargetView => tableView;
        internal ModTable TableModel { get; private set; }
        internal ActionButton ListenButton => listenButton;
        internal IModulator Modulator => mod;

        internal override UIElement BuildBody(EditorContext ctx)
        {
            context = ctx;
            mod = ctx.Machine?.ManagedMachine as IModulator;
            var accent = Accent;

            var controls = BuildControls(ctx);
            var scopeView = new GraphView(210, 86, (g, r) =>
            {
                int n = mod != null ? mod.ReadScope(scope) : 0;
                ModScope.Draw(g, r, n > 0 ? scope : null, n, mod?.Output ?? 0f, accent);
            }, animate: true) { Stretch = true };   // UX38: the picture is as tall as its panel, which is as tall as the controls beside it
            var outputItems = new List<UIElement> { scopeView };
            if (ListenLabel != null)
            {
                listenButton = new ActionButton(ListenText(), accent, 210) { Width = double.NaN, MinWidth = 210 };
                listenButton.Click += () => PickListen(listenButton);
                outputItems.Add(Layout.Gap(1, 6));
                outputItems.Add(listenButton);
            }
#if AVALONIA   // drag-to-modulate is the studio's (ux-overhaul.md P5b)
            if (mod != null)
            {
                outputItems.Add(Layout.Gap(1, 6));
                outputItems.Add(new ModSourceHandle(mod, accent, 210) { Width = double.NaN, MinWidth = 210 });
            }
#endif
            var top = Layout.Row(controls, Layout.Gap(6), new Section("Output", accent, Layout.Column(outputItems.ToArray())));

            TableModel = new ModTable(this, accent);
            tableView = new InteractiveGraph(ModTable.Width, ModTable.Height, (g, r) => TableModel.Draw(g, r), TableModel, animate: true) { Stretch = true };
            var strip = new ExplainStrip(ctx, ModTable.Width) { Stretch = true };
            // One block: the Targets and Explain panels are as wide as the widest row (the controls and the Output, or the table's own width).
            return Layout.Rows(top, new Section("Targets", accent, tableView), new Section("Explain", accent, strip));
        }

        string ListenText()
        {
            string name = mod?.ListenMachine;
            return ListenLabel + ": " + (string.IsNullOrEmpty(name) ? "none" : name) + " ▾";
        }

        // ------------------------------------------------------------------ the song's machines

        List<IMachine> Machines()
        {
            var list = new List<IMachine>();
            try
            {
                foreach (var m in context.Machine.Graph.Machines)
                    if (!ReferenceEquals(m, context.Machine)) list.Add(m);
            }
            catch (Exception) { }
            return list;
        }

        void PickListen(UIElement owner)
        {
            var machines = Machines();
            var items = new List<string> { "(none)" };
            items.AddRange(machines.Select(m => m.Name));
            PickerPopup.Show(owner, 0, 0, items, i =>
            {
                BeginGesture();
                try
                {
                    mod.ListenMachine = i == 0 ? "" : machines[i - 1].Name;
                    RefreshListenUi();
                }
                finally { EndGesture(); }
            }, items.Count > 12);
        }

        void RefreshListenUi()
        {
            if (listenButton == null) return;
            listenButton.Text = ListenText();
            listenButton.InvalidateVisual();
        }

        // ------------------------------------------------------------------ IModTargetHost

        /// <summary>True when the targets list is to be read again: never read yet (long.MinValue, where now - rowsAt would overflow), the clock went back, or more than 25 ms old.</summary>
        internal static bool RowsDue(long now, long rowsAt) => rowsAt == long.MinValue || now < rowsAt || now - rowsAt > 25;

        public IReadOnlyList<ModulationInfo> Rows
        {
            get
            {
                long now = Environment.TickCount64;
                if (RowsDue(now, rowsAt))
                {
                    rowsAt = now;
                    try { rows = mod?.Targets ?? rows; } catch (Exception) { }
                }
                return rows;
            }
        }

        public void PickMachine(int slot, double x, double y)
        {
            if (mod == null) return;
            var machines = Machines();
            var items = machines.Select(m => m.Name).ToList();
            PickerPopup.Show(tableView, x, y, items, i => PickParam(slot, machines[i], x, y), items.Count > 12);
        }

        public void PickParam(int slot, double x, double y)
        {
            var row = Rows.FirstOrDefault(r => r.Slot == slot);
            var machine = row == null ? null : Machines().FirstOrDefault(m => m.Name == row.Machine);
            if (machine != null) PickParam(slot, machine, x, y);
        }

        void PickParam(int slot, IMachine machine, double x, double y)
        {
            var choices = new List<(IParameter Parameter, int Track, string Label)>();
            foreach (var group in machine.ParameterGroups)
            {
                bool global = group.Type == ParameterGroupType.Global, tracks = group.Type == ParameterGroupType.Track;
                if (!global && !tracks) continue;
                foreach (var p in group.Parameters)
                {
                    if (p.Type == ParameterType.Note) continue;
                    if (global) choices.Add((p, 0, p.Name));
                    else for (int t = 0; t < Math.Min(16, Math.Max(1, group.TrackCount)); t++)
                            choices.Add((p, t, group.TrackCount > 1 ? $"{p.Name} (track {t + 1})" : p.Name));
                }
            }
            PickerPopup.Show(tableView, x, y, choices.Select(c => c.Label).ToList(), i =>
            {
                BeginGesture();
                try
                {
                    var (parameter, track, _) = choices[i];
                    var old = slot >= 0 ? Rows.FirstOrDefault(r => r.Slot == slot) : null;
                    var info = old ?? new ModulationInfo { Bipolar = mod.Kind == "LFO" };
                    string refusal = mod.SetTarget(slot, machine, parameter, track, info, out _);
                    if (refusal != null) System.Diagnostics.Debug.WriteLine("Neo modulator: " + refusal);
                    rowsAt = long.MinValue;
                    tableView?.InvalidateVisual();
                }
                finally { EndGesture(); }
            }, true);
        }

        public void Edit(int slot, Action<ModulationInfo> change)
        {
            rowsAt = long.MinValue;
            var row = Rows.FirstOrDefault(r => r.Slot == slot);
            if (row == null || mod == null) return;
            bool single = gestureDepth == 0;
            if (single) BeginGesture();
            try
            {
                var copy = CloneRow(row);
                change(copy);
                mod.EditTarget(slot, copy);
                rowsAt = long.MinValue;
                tableView?.InvalidateVisual();
            }
            finally
            {
                if (single) EndGesture();
            }
        }

        public void Remove(int slot)
        {
            if (mod == null) return;
            BeginGesture();
            try
            {
                mod.RemoveTarget(slot);
                rowsAt = long.MinValue;
                tableView?.InvalidateVisual();
            }
            finally { EndGesture(); }
        }

        int gestureDepth;
        ModSnapshot gestureBefore;

        public void BeginGesture()
        {
            if (gestureDepth++ == 0) gestureBefore = CaptureSnapshot();
        }

        public void EndGesture()
        {
            if (gestureDepth == 0) return;
            if (--gestureDepth > 0) return;
            var before = gestureBefore;
            gestureBefore = null;
            var after = CaptureSnapshot();
            if (before == null || after == null || before.SameAs(after)) return;
            context?.Machine?.Graph?.Do(new ModTargetsAction(context.Machine, this, before, after));
        }

        static ModulationInfo CloneRow(ModulationInfo row) => new ModulationInfo
        {
            Slot = row.Slot, Machine = row.Machine, Param = row.Param, ParamIndex = row.ParamIndex,
            Track = row.Track, IsTrack = row.IsTrack, Depth = row.Depth, Bipolar = row.Bipolar,
            Curve = row.Curve, RangeMin = row.RangeMin, RangeMax = row.RangeMax,
            Min = row.Min, Max = row.Max, SafeMin = row.SafeMin, SafeMax = row.SafeMax,
        };

        ModSnapshot CaptureSnapshot()
        {
            if (mod == null) return null;
            try
            {
                return new ModSnapshot(mod.ListenMachine ?? "", mod.Targets.Select(CloneRow).OrderBy(r => r.Slot).ToArray());
            }
            catch (Exception) { return null; }
        }

        sealed class ModSnapshot
        {
            public readonly string ListenMachine;
            public readonly ModulationInfo[] Rows;

            public ModSnapshot(string listenMachine, ModulationInfo[] rows)
            {
                ListenMachine = listenMachine ?? "";
                Rows = rows ?? Array.Empty<ModulationInfo>();
            }

            public bool SameAs(ModSnapshot other)
            {
                if (other == null || ListenMachine != other.ListenMachine || Rows.Length != other.Rows.Length) return false;
                for (int i = 0; i < Rows.Length; i++)
                {
                    var a = Rows[i]; var b = other.Rows[i];
                    if (a.Slot != b.Slot || a.Machine != b.Machine || a.Param != b.Param || a.ParamIndex != b.ParamIndex
                        || a.IsTrack != b.IsTrack || a.Track != b.Track || a.Depth != b.Depth || a.Bipolar != b.Bipolar
                        || a.Curve != b.Curve || a.RangeMin != b.RangeMin || a.RangeMax != b.RangeMax) return false;
                }
                return true;
            }
        }

        [BuzzGUI.Common.HistoryName("Edit modulation")]
        sealed class ModTargetsAction : IAction
        {
            readonly IMachine hostMachine;
            readonly IMachineGraph graph;
            readonly string hostName;
            readonly WeakReference<ModulatorEditor> editorRef;
            readonly ModSnapshot before, after;
            bool skipFirstDo = true;

            public ModTargetsAction(IMachine hostMachine, ModulatorEditor editor, ModSnapshot before, ModSnapshot after)
            {
                this.hostMachine = hostMachine;
                graph = hostMachine.Graph;
                hostName = hostMachine.Name;
                editorRef = new WeakReference<ModulatorEditor>(editor);
                this.before = before;
                this.after = after;
            }

            public void Do()
            {
                if (skipFirstDo) { skipFirstDo = false; return; }
                Apply(after);
            }

            public void Undo() => Apply(before);

            void Apply(ModSnapshot snap)
            {
                var machines = graph?.Machines;
                var owner = machines == null || machines.Contains(hostMachine)
                    ? hostMachine
                    : machines.FirstOrDefault(m => m.Name == hostName);
                if (owner?.ManagedMachine is not IModulator targetMod) return;
                if ((targetMod.ListenMachine ?? "") != snap.ListenMachine)
                    targetMod.ListenMachine = snap.ListenMachine;
                var current = targetMod.Targets.ToDictionary(r => r.Slot);
                var wanted = snap.Rows.ToDictionary(r => r.Slot);
                for (int slot = 0; slot < 8; slot++)
                {
                    if (!wanted.TryGetValue(slot, out var row))
                    {
                        if (current.ContainsKey(slot)) targetMod.RemoveTarget(slot);
                        continue;
                    }
                    if (current.TryGetValue(slot, out var cur) && cur.Machine == row.Machine && cur.Param == row.Param && cur.ParamIndex == row.ParamIndex && cur.IsTrack == row.IsTrack && cur.Track == row.Track)
                    {
                        targetMod.EditTarget(slot, row);
                        continue;
                    }
                    if (current.ContainsKey(slot)) targetMod.RemoveTarget(slot);
                    var targetMachine = machines?.FirstOrDefault(m => m.Name == row.Machine && !ReferenceEquals(m, owner));
                    if (targetMachine == null) continue;
                    var groupType = row.IsTrack ? ParameterGroupType.Track : ParameterGroupType.Global;
                    var group = targetMachine.ParameterGroups.FirstOrDefault(g => g.Type == groupType);
                    IParameter param = null;
                    if (group != null)
                    {
                        if (row.ParamIndex >= 0 && row.ParamIndex < group.Parameters.Count && group.Parameters[row.ParamIndex].Name == row.Param)
                            param = group.Parameters[row.ParamIndex];
                        else
                            param = group.Parameters.FirstOrDefault(p => p.Name == row.Param);
                    }
                    if (param != null) targetMod.SetTarget(slot, targetMachine, param, row.Track, row, out _);
                }
                if (editorRef.TryGetTarget(out var ed))
                {
                    ed.rowsAt = long.MinValue;
                    ed.RefreshListenUi();
                    ed.tableView?.InvalidateVisual();
                }
            }
        }
    }
}
