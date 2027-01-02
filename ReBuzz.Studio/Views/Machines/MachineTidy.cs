// Fork (#373): Tidy Up — pure layered left-to-right layout for the Machines view.
// Sources sit in the left column, each machine sits right of everything that feeds it, Master last at the right,
// note tools left of their instrument, modulators/control machines under what they drive, feedback loops broken
// safely, rows ordered to keep tracks straight with few crossings, and no two boxes overlap.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using BuzzGUI.Common;
using BuzzGUI.Interfaces;
using ReBuzz.Core;

namespace ReBuzz.Studio.Views.Machines
{
    /// <summary>Pure graph input to <see cref="MachineTidy.Compute"/> so tests can exercise every topology directly (#373).</summary>
    internal sealed class TidyGraph
    {
        public sealed record Node(string Id, Point Position, bool IsMaster, bool IsControl, bool IsNoteTool);

        public List<Node> Nodes { get; } = new();
        public List<(string From, string To)> AudioEdges { get; } = new();
        public List<(string From, string To)> NoteEdges { get; } = new();
        public List<(string Modulator, string Target)> ModEdges { get; } = new();
    }

    internal static class MachineTidy
    {
        const double EdgeMargin = 1.92;
        const int MaxRowsPerColumn = 18;

        /// <summary>
        /// Runs Tidy Up on the song (or only the selection when more than one machine is selected) as one undo step named "Tidy Up" (#373).
        /// </summary>
        public static bool Run(ReBuzzCore core, IReadOnlyCollection<IMachine> selection, CanvasMap map)
        {
            var song = core?.SongCore;
            if (song == null || song.Machines.Count == 0) return false;

            bool subset = selection != null && selection.Count > 1;
            var targets = subset
                ? selection.Where(m => song.Machines.Contains(m)).ToList()
                : song.Machines.ToList();
            if (targets.Count <= 1) return false;

            var graph = BuildGraph(core, targets);
            Point? center = null;
            if (subset)
            {
                double cx = targets.Average(m => m.Position.Item1);
                double cy = targets.Average(m => m.Position.Item2);
                center = new Point(cx, cy);
            }

            var layout = Compute(graph, map, center);
            var moves = new List<(IMachine Machine, float X, float Y)>(targets.Count);
            bool anyMoved = false;
            foreach (var m in targets)
            {
                if (!layout.TryGetValue(m.Name, out var p)) continue;
                float nx = (float)Math.Clamp(p.X, -CanvasMap.CanvasSize, CanvasMap.CanvasSize);
                float ny = (float)Math.Clamp(p.Y, -CanvasMap.CanvasSize, CanvasMap.CanvasSize);
                if (Math.Abs(nx - m.Position.Item1) > 1e-4f || Math.Abs(ny - m.Position.Item2) > 1e-4f)
                    anyMoved = true;
                moves.Add((m, nx, ny));
            }
            if (!anyMoved || moves.Count == 0) return false;

            using (song.ActionStack.BeginSource(HistorySource.Manual, "Tidy Up"))
                MachineEdits.Move(core, moves);
            return true;
        }

        /// <summary>Builds a <see cref="TidyGraph"/> from the engine's machines, audio wires, note wires and modulations (#373).</summary>
        public static TidyGraph BuildGraph(ReBuzzCore core, IReadOnlyList<IMachine> machines)
        {
            var graph = new TidyGraph();
            var inSet = new HashSet<IMachine>(machines);
            var byName = new Dictionary<string, IMachine>(StringComparer.Ordinal);
            foreach (var m in machines)
            {
                byName[m.Name] = m;
                bool isMaster = m.DLL?.Info?.Type == MachineType.Master;
                bool isControl = m.IsControlMachine || ModulationBoard.Of(m) != null;
                bool isNoteTool = !isControl && core.NoteWires?.PortsOf(m.Name) is { Out: true, Control: false };
                graph.Nodes.Add(new TidyGraph.Node(m.Name, new Point(m.Position.Item1, m.Position.Item2), isMaster, isControl, isNoteTool));
            }

            foreach (var m in machines)
            {
                foreach (var c in m.Inputs)
                {
                    if (c.Source != null && inSet.Contains(c.Source) && c.Source != m)
                        graph.AudioEdges.Add((c.Source.Name, m.Name));
                }
            }

            if (core.NoteWires != null && !core.NoteWires.State.IsEmpty)
            {
                foreach (var e in core.NoteWires.State.AllEdges())
                {
                    if (byName.ContainsKey(e.From) && byName.ContainsKey(e.To) && e.From != e.To)
                        graph.NoteEdges.Add((e.From, e.To));
                }
            }

            foreach (var mod in ModulationBoard.All())
            {
                var src = mod.Machine;
                if (src == null || !inSet.Contains(src)) continue;
                IReadOnlyList<ModulationInfo> targets;
                try { targets = mod.Targets; } catch (Exception) { continue; }
                foreach (var t in targets.Where(x => x.State == ModulationState.Active))
                {
                    var dst = ModulationBoard.Resolve(mod, t);
                    if (dst != null && inSet.Contains(dst) && dst != src)
                        graph.ModEdges.Add((src.Name, dst.Name));
                }
            }

            return graph;
        }

        /// <summary>
        /// Pure layered left-to-right layout (#373). Returns clamped song coordinates in [-2, 2] with no overlapping boxes.
        /// </summary>
        public static Dictionary<string, Point> Compute(TidyGraph graph, CanvasMap map, Point? center = null)
        {
            var result = new Dictionary<string, Point>(StringComparer.Ordinal);
            if (graph.Nodes.Count == 0) return result;
            if (graph.Nodes.Count == 1)
            {
                var only = graph.Nodes[0];
                result[only.Id] = ClampSafe(center ?? only.Position);
                return result;
            }

            // Use the smaller of the current map and MinView so boxes never overlap at MinView either.
            var minMap = CanvasMap.ForView(new Size(CanvasMap.MinViewWidth, CanvasMap.MinViewHeight));
            double sx = Math.Min(map.Width, minMap.Width) / (2 * CanvasMap.CanvasSize);
            double sy = Math.Min(map.Height, minMap.Height) / (2 * CanvasMap.CanvasSize);
            double boxW = CanvasMap.BoxWidth / Math.Max(1, sx);
            double boxH = CanvasMap.BoxHeight / Math.Max(1, sy);
            double minDx = boxW + 0.025;
            double minDy = boxH + 0.025;

            var nodeById = graph.Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);

            // 1. Identify modulators/control machines that drive a non-control target (placed directly under their target).
            var attachedMods = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var modAttachedSet = new HashSet<string>(StringComparer.Ordinal);
            var unattachedControls = new List<string>();

            var audioNodes = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (u, v) in graph.AudioEdges) { audioNodes.Add(u); audioNodes.Add(v); }

            foreach (var n in graph.Nodes)
            {
                if (!n.IsControl || audioNodes.Contains(n.Id)) continue;
                var target = graph.ModEdges
                    .Where(e => e.Modulator == n.Id && nodeById.ContainsKey(e.Target) && !nodeById[e.Target].IsControl)
                    .Select(e => e.Target)
                    .FirstOrDefault();
                if (target != null)
                {
                    if (!attachedMods.TryGetValue(target, out var list)) attachedMods[target] = list = new List<string>();
                    list.Add(n.Id);
                    modAttachedSet.Add(n.Id);
                }
                else
                {
                    unattachedControls.Add(n.Id);
                }
            }

            var mainNodes = graph.Nodes
                .Where(n => !modAttachedSet.Contains(n.Id) && !unattachedControls.Contains(n.Id))
                .ToList();

            // If everything is control machines, lay them out in the main grid.
            if (mainNodes.Count == 0)
            {
                mainNodes = graph.Nodes.ToList();
                unattachedControls.Clear();
                attachedMods.Clear();
                modAttachedSet.Clear();
            }

            var mainSet = new HashSet<string>(mainNodes.Select(n => n.Id), StringComparer.Ordinal);

            // 2. Build directed graph from audio + note edges among mainNodes and break feedback cycles via DFS.
            var rawOut = mainNodes.ToDictionary(n => n.Id, _ => new List<string>(), StringComparer.Ordinal);
            var rawIn = mainNodes.ToDictionary(n => n.Id, _ => new List<string>(), StringComparer.Ordinal);
            void AddRaw(string u, string v)
            {
                if (u == v || !mainSet.Contains(u) || !mainSet.Contains(v)) return;
                if (!rawOut[u].Contains(v)) { rawOut[u].Add(v); rawIn[v].Add(u); }
            }
            foreach (var (u, v) in graph.NoteEdges) AddRaw(u, v);
            foreach (var (u, v) in graph.AudioEdges) AddRaw(u, v);

            var dagOut = mainNodes.ToDictionary(n => n.Id, _ => new List<string>(), StringComparer.Ordinal);
            var dagIn = mainNodes.ToDictionary(n => n.Id, _ => new List<string>(), StringComparer.Ordinal);
            var color = new Dictionary<string, int>(StringComparer.Ordinal); // 0=unvisited, 1=visiting, 2=done

            // Start DFS from natural sources (in-degree 0, non-master) so feedback back-edges are cut at the return arc.
            var dfsOrder = mainNodes
                .OrderBy(n => n.IsMaster ? 2 : rawIn[n.Id].Count == 0 ? 0 : 1)
                .ThenBy(n => n.Position.Y)
                .ThenBy(n => n.Position.X)
                .ThenBy(n => n.Id, StringComparer.OrdinalIgnoreCase)
                .Select(n => n.Id)
                .ToList();

            void Dfs(string u)
            {
                color[u] = 1;
                foreach (var v in rawOut[u])
                {
                    color.TryGetValue(v, out int c);
                    if (c == 1) continue; // back-edge (feedback loop): skip for layering
                    dagOut[u].Add(v);
                    dagIn[v].Add(u);
                    if (c == 0) Dfs(v);
                }
                color[u] = 2;
            }
            foreach (var id in dfsOrder)
                if (!color.ContainsKey(id)) Dfs(id);

            // 3. Longest-path layering on the DAG: every node is strictly right of everything that feeds it.
            var layer = mainNodes.ToDictionary(n => n.Id, _ => 0, StringComparer.Ordinal);
            var indeg = mainNodes.ToDictionary(n => n.Id, n => dagIn[n.Id].Count, StringComparer.Ordinal);
            var queue = new Queue<string>(mainNodes.Where(n => indeg[n.Id] == 0).Select(n => n.Id));
            var topo = new List<string>(mainNodes.Count);
            while (queue.Count > 0)
            {
                var u = queue.Dequeue();
                topo.Add(u);
                foreach (var v in dagOut[u])
                {
                    if (layer[u] + 1 > layer[v]) layer[v] = layer[u] + 1;
                    if (--indeg[v] == 0) queue.Enqueue(v);
                }
            }

            // Pull note tools right up next to their instrument (layer[instrument] - 1) so they sit immediately left of it.
            for (int i = topo.Count - 1; i >= 0; i--)
            {
                var id = topo[i];
                if (nodeById[id].IsNoteTool && dagOut[id].Count > 0)
                {
                    int minChild = dagOut[id].Min(v => layer[v]);
                    if (minChild - 1 > layer[id]) layer[id] = minChild - 1;
                }
            }

            // Master is always strictly last at the right.
            var masterNode = mainNodes.FirstOrDefault(n => n.IsMaster);
            if (masterNode != null && mainNodes.Count > 1)
            {
                int maxOther = mainNodes.Where(n => !n.IsMaster).Max(n => layer[n.Id]);
                layer[masterNode.Id] = Math.Max(layer[masterNode.Id], maxOther + 1);
            }

            // 4. Group into columns and split overly tall columns so 40+ machines fit inside [-2, 2] without overlap.
            int numLayers = layer.Values.Max() + 1;
            var rawColumns = new List<List<string>>(numLayers);
            for (int c = 0; c < numLayers; c++) rawColumns.Add(new List<string>());
            foreach (var n in mainNodes) rawColumns[layer[n.Id]].Add(n.Id);

            // Order rows within each column: group sources by their first shared downstream target, then barycenter passes.
            var rowOrder = new Dictionary<string, double>(StringComparer.Ordinal);
            if (rawColumns.Count > 0)
            {
                // Initial sort of column 0: group by downstream bus/target, then original Y, then name.
                rawColumns[0].Sort((a, b) =>
                {
                    string sa = PrimaryTarget(a, dagOut, nodeById);
                    string sb = PrimaryTarget(b, dagOut, nodeById);
                    int cmp = string.Compare(sa, sb, StringComparison.OrdinalIgnoreCase);
                    if (cmp != 0) return cmp;
                    cmp = nodeById[a].Position.Y.CompareTo(nodeById[b].Position.Y);
                    if (cmp != 0) return cmp;
                    return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
                });
                for (int r = 0; r < rawColumns[0].Count; r++) rowOrder[rawColumns[0][r]] = r;
            }

            for (int c = 1; c < rawColumns.Count; c++)
            {
                rawColumns[c].Sort((a, b) =>
                {
                    double ba = Barycenter(dagIn[a], rowOrder, nodeById[a].Position.Y);
                    double bb = Barycenter(dagIn[b], rowOrder, nodeById[b].Position.Y);
                    int cmp = ba.CompareTo(bb);
                    if (cmp != 0) return cmp;
                    return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
                });
                for (int r = 0; r < rawColumns[c].Count; r++) rowOrder[rawColumns[c][r]] = r;
            }

            // Two backward+forward barycenter refinement passes to reduce crossings.
            for (int pass = 0; pass < 2; pass++)
            {
                for (int c = rawColumns.Count - 2; c >= 0; c--)
                {
                    rawColumns[c].Sort((a, b) =>
                    {
                        double ba = Barycenter(dagOut[a], rowOrder, rowOrder.GetValueOrDefault(a));
                        double bb = Barycenter(dagOut[b], rowOrder, rowOrder.GetValueOrDefault(b));
                        int cmp = ba.CompareTo(bb);
                        return cmp != 0 ? cmp : rowOrder.GetValueOrDefault(a).CompareTo(rowOrder.GetValueOrDefault(b));
                    });
                    for (int r = 0; r < rawColumns[c].Count; r++) rowOrder[rawColumns[c][r]] = r;
                }
                for (int c = 1; c < rawColumns.Count; c++)
                {
                    rawColumns[c].Sort((a, b) =>
                    {
                        double ba = Barycenter(dagIn[a], rowOrder, rowOrder.GetValueOrDefault(a));
                        double bb = Barycenter(dagIn[b], rowOrder, rowOrder.GetValueOrDefault(b));
                        int cmp = ba.CompareTo(bb);
                        return cmp != 0 ? cmp : rowOrder.GetValueOrDefault(a).CompareTo(rowOrder.GetValueOrDefault(b));
                    });
                    for (int r = 0; r < rawColumns[c].Count; r++) rowOrder[rawColumns[c][r]] = r;
                }
            }

            // Split any column taller than MaxRowsPerColumn into sub-columns (preserving left-to-right order between layers).
            var columns = new List<List<string>>();
            foreach (var col in rawColumns)
            {
                if (col.Count == 0) continue;
                if (col.Count <= MaxRowsPerColumn)
                {
                    columns.Add(col);
                    continue;
                }
                int splits = (int)Math.Ceiling(col.Count / (double)MaxRowsPerColumn);
                int per = (int)Math.Ceiling(col.Count / (double)splits);
                for (int s = 0; s < splits; s++)
                {
                    var slice = col.Skip(s * per).Take(per).ToList();
                    if (slice.Count > 0) columns.Add(slice);
                }
            }

            // 5. Assign integer row slots per column, reserving vertical slots directly under any node that has attached modulators.
            var colSlotY = new Dictionary<string, double>(StringComparer.Ordinal);
            var colIndex = new Dictionary<string, int>(StringComparer.Ordinal);

            int maxVerticalSlots = 1;
            for (int c = 0; c < columns.Count; c++)
            {
                var col = columns[c];
                // Compute desired row from predecessors to keep single tracks on one horizontal line.
                var desired = new List<(string Id, double Row, int ModCount)>(col.Count);
                for (int i = 0; i < col.Count; i++)
                {
                    string id = col[i];
                    int mods = attachedMods.TryGetValue(id, out var ml) ? ml.Count : 0;
                    double want = dagIn[id].Count > 0 && dagIn[id].Any(colSlotY.ContainsKey)
                        ? dagIn[id].Where(colSlotY.ContainsKey).Average(p => colSlotY[p])
                        : i;
                    desired.Add((id, want, mods));
                }

                // Pack vertically without overlap while staying as close as possible to desired rows.
                double nextFree = double.NegativeInfinity;
                var placed = new List<(string Id, double Y, int ModCount)>(col.Count);
                foreach (var (id, want, mods) in desired)
                {
                    double y = Math.Max(want, nextFree);
                    placed.Add((id, y, mods));
                    nextFree = y + 1 + mods;
                }

                // Center this column's span vertically if it has no predecessors (first column or disconnected).
                if (placed.Count > 0)
                {
                    double minY = placed[0].Y;
                    double maxY = placed[^1].Y + placed[^1].ModCount;
                    maxVerticalSlots = Math.Max(maxVerticalSlots, (int)Math.Ceiling(maxY - minY + 1));
                    foreach (var (id, y, _) in placed)
                    {
                        colIndex[id] = c;
                        colSlotY[id] = y;
                    }
                }
            }

            // Place attached modulators directly under their target.
            foreach (var (target, mods) in attachedMods)
            {
                if (!colIndex.TryGetValue(target, out int tc)) continue;
                double ty = colSlotY[target];
                for (int i = 0; i < mods.Count; i++)
                {
                    colIndex[mods[i]] = tc;
                    colSlotY[mods[i]] = ty + i + 1;
                }
            }

            // Place unattached control machines along a bottom row.
            if (unattachedControls.Count > 0)
            {
                double bottomY = (colSlotY.Count > 0 ? colSlotY.Values.Max() : -1) + 1.2;
                for (int i = 0; i < unattachedControls.Count; i++)
                {
                    colIndex[unattachedControls[i]] = i % Math.Max(1, columns.Count);
                    colSlotY[unattachedControls[i]] = bottomY + (i / Math.Max(1, columns.Count));
                }
            }

            // 6. Convert grid coordinates to song coordinates, expanding up to [-EdgeMargin, EdgeMargin] if needed.
            int colCount = Math.Max(1, colIndex.Values.Max() + 1);
            double minRow = colSlotY.Values.Min();
            double maxRow = colSlotY.Values.Max();
            double rowSpan = Math.Max(0, maxRow - minRow);

            double prefDx = Math.Max(minDx + 0.055, 0.26);
            double prefDy = Math.Max(minDy + 0.045, 0.22);

            double maxSpanX = 2 * EdgeMargin;
            double maxSpanY = 2 * EdgeMargin;

            double dx = colCount > 1 ? Math.Min(prefDx, maxSpanX / (colCount - 1)) : prefDx;
            double dy = rowSpan > 0 ? Math.Min(prefDy, maxSpanY / rowSpan) : prefDy;
            dx = Math.Max(dx, minDx);
            dy = Math.Max(dy, minDy);

            double totalW = (colCount - 1) * dx;
            double totalH = rowSpan * dy;

            double cx = center?.X ?? 0;
            double cy = center?.Y ?? 0;

            // Clamp the bounding box center so the entire layout stays within [-EdgeMargin, EdgeMargin] when it fits.
            double halfW = totalW / 2;
            double halfH = totalH / 2;
            if (halfW <= EdgeMargin) cx = Math.Clamp(cx, -EdgeMargin + halfW, EdgeMargin - halfW);
            else cx = 0;
            if (halfH <= EdgeMargin) cy = Math.Clamp(cy, -EdgeMargin + halfH, EdgeMargin - halfH);
            else cy = 0;

            double startX = cx - halfW;
            double startY = cy - halfH;

            foreach (var n in graph.Nodes)
            {
                double x = startX + colIndex[n.Id] * dx;
                double y = startY + (colSlotY[n.Id] - minRow) * dy;
                result[n.Id] = ClampSafe(new Point(x, y));
            }

            // 7. Final overlap guarantee: resolve any collision caused by clamping at the canvas edge.
            ResolveOverlaps(result, graph.Nodes, minMap, minDx, minDy);
            return result;
        }

        static string PrimaryTarget(string id, Dictionary<string, List<string>> dagOut, Dictionary<string, TidyGraph.Node> nodes)
        {
            var outs = dagOut[id];
            if (outs.Count == 0) return "~";
            // Prefer non-Master downstream target (group/bus) so members of a group sort together.
            var nonMaster = outs.FirstOrDefault(v => !nodes[v].IsMaster);
            return nonMaster ?? outs[0];
        }

        static double Barycenter(List<string> neighbours, Dictionary<string, double> order, double fallback)
        {
            double sum = 0;
            int count = 0;
            for (int i = 0; i < neighbours.Count; i++)
            {
                if (order.TryGetValue(neighbours[i], out double v)) { sum += v; count++; }
            }
            return count > 0 ? sum / count : fallback;
        }

        static Point ClampSafe(Point p) =>
            new Point(Math.Clamp(p.X, -EdgeMargin, EdgeMargin), Math.Clamp(p.Y, -EdgeMargin, EdgeMargin));

        static void ResolveOverlaps(Dictionary<string, Point> positions, List<TidyGraph.Node> nodes, CanvasMap minMap, double minDx, double minDy)
        {
            var placed = new List<(string Id, Rect Box)>(nodes.Count);
            foreach (var n in nodes)
            {
                var p = positions[n.Id];
                var box = minMap.BoxAt(p.X, p.Y);
                if (!OverlapsAny(box, placed))
                {
                    placed.Add((n.Id, box));
                    continue;
                }
                // Spiral search for nearest non-overlapping spot within [-EdgeMargin, EdgeMargin].
                Point best = p;
                Rect bestBox = box;
                bool found = false;
                for (int ring = 1; ring <= 24 && !found; ring++)
                {
                    for (int dyStep = -ring; dyStep <= ring && !found; dyStep++)
                    {
                        for (int dxStep = -ring; dxStep <= ring && !found; dxStep++)
                        {
                            if (Math.Max(Math.Abs(dxStep), Math.Abs(dyStep)) != ring) continue;
                            var cand = new Point(p.X + dxStep * minDx, p.Y + dyStep * minDy);
                            if (cand.X < -EdgeMargin || cand.X > EdgeMargin || cand.Y < -EdgeMargin || cand.Y > EdgeMargin) continue;
                            var candBox = minMap.BoxAt(cand.X, cand.Y);
                            if (!OverlapsAny(candBox, placed))
                            {
                                best = cand;
                                bestBox = candBox;
                                found = true;
                            }
                        }
                    }
                }
                positions[n.Id] = best;
                placed.Add((n.Id, bestBox));
            }
        }

        static bool OverlapsAny(Rect box, List<(string Id, Rect Box)> placed)
        {
            for (int i = 0; i < placed.Count; i++)
                if (box.Intersects(placed[i].Box)) return true;
            return false;
        }
    }
}
