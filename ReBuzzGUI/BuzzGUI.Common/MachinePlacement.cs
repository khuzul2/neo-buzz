using BuzzGUI.Interfaces;
using System;
using System.Collections.Generic;
using System.Linq;

namespace BuzzGUI.Common
{
    /// <summary>
    /// Fork: where a new machine goes so that it doesn't land on another (gallery mac-510: a new
    /// machine on top of the Master). Positions are the song's (-1..1 across the view); a machine's
    /// box is about 0.14 wide and 0.13 high there at the default zoom, so two machines closer than
    /// <see cref="MinDx"/> across and <see cref="MinDy"/> down overlap.
    /// </summary>
    public static class MachinePlacement
    {
        public const float MinDx = 0.18f, MinDy = 0.16f;
        const float Limit = 0.95f, FarLimit = 1.95f;

        /// <summary>No machine's box would overlap one at (x, y).</summary>
        public static bool IsFree(IEnumerable<IMachine> machines, float x, float y) =>
            machines.All(m => m.Position == null || Math.Abs(m.Position.Item1 - x) >= MinDx || Math.Abs(m.Position.Item2 - y) >= MinDy);

        /// <summary>
        /// (x, y) when it is free, else the nearest free spot of one song-wide grid of box-sized steps (the same grid for every request, so
        /// machines placed from different anchors share cells and don't block each other's). It looks within the area the views show
        /// first, then out across the whole canvas (MachineEditing.CanvasSize is 2); when even that is full, the spot that overlaps least.
        /// </summary>
        public static (float X, float Y) Free(IEnumerable<IMachine> machines, float x, float y)
        {
            var taken = machines.Where(m => m.Position != null).Select(m => m.Position).ToList();
            bool Free(float px, float py) => taken.All(p => Math.Abs(p.Item1 - px) >= MinDx || Math.Abs(p.Item2 - py) >= MinDy);
            x = Math.Clamp(x, -Limit, Limit);
            y = Math.Clamp(y, -Limit, Limit);
            if (Free(x, y)) return (x, y);
            const float sx = MinDx + 0.02f, sy = MinDy + 0.02f;
            foreach (var limit in new[] { Limit, FarLimit })
            {
                int nx = (int)(limit / sx), ny = (int)(limit / sy);
                (float X, float Y)? best = null;
                double bestDistance = double.MaxValue;
                for (int i = -nx; i <= nx; i++)
                    for (int j = -ny; j <= ny; j++)
                    {
                        float px = i * sx, py = j * sy;
                        if (!Free(px, py)) continue;
                        double d = Math.Pow(px - x, 2) + Math.Pow(py - y, 2);
                        if (d < bestDistance) { bestDistance = d; best = (px, py); }
                    }
                if (best is { } b) return b;
            }

            // Every cell of the canvas is taken: the one whose worst overlap is the smallest (never the requested spot's stack).
            {
                int nx = (int)(FarLimit / sx), ny = (int)(FarLimit / sy);
                (float X, float Y) least = (x, y);
                double leastOverlap = double.MaxValue, leastDistance = double.MaxValue;
                for (int i = -nx; i <= nx; i++)
                    for (int j = -ny; j <= ny; j++)
                    {
                        float px = i * sx, py = j * sy;
                        double overlap = 0;
                        foreach (var p in taken)
                            overlap = Math.Max(overlap, Math.Min(MinDx - Math.Abs(p.Item1 - px), MinDy - Math.Abs(p.Item2 - py)));
                        double d = Math.Pow(px - x, 2) + Math.Pow(py - y, 2);
                        if (overlap < leastOverlap || (overlap == leastOverlap && d < leastDistance)) { leastOverlap = overlap; leastDistance = d; least = (px, py); }
                    }
                return least;
            }
        }
    }
}
