#nullable disable
// Neo Groove (docs/specs/neo-groove.md §3): the twelve built-in grooves, made by our own code (swing amounts, push and pull, accent patterns), so
// the presets work with no audio. Each is a function of a step's place in its beat and bar, so it fits every grid, feel and length. Tables are made
// once, in the constructor of the first engine, never on the audio thread.

using System;
using NeoBuzz.Dsp;

namespace NeoBuzz.Groove
{
    internal static class BuiltInGrooves
    {
        public const int Count = 12;
        public static readonly string[] Names =
        {
            "Straight", "Light swing", "Medium swing", "Heavy shuffle", "Laid back", "Pushed",
            "Triplet roll", "Backbeat accent", "Dragged offbeats", "Rushing sixteenths", "Human drift", "Ghost notes",
        };

        static readonly GrooveTemplate[] cache = new GrooveTemplate[Count * 18];

        /// <summary>The built-in groove on a grid (Grid, Feel and Bars choices). Cached after the first call of <see cref="Warm"/>.</summary>
        public static GrooveTemplate Get(int groove, int grid, int feel, int barsChoice)
        {
            groove = Math.Clamp(groove, 0, Count - 1);
            grid = Math.Clamp(grid, 0, 2); feel = Math.Clamp(feel, 0, 1); barsChoice = Math.Clamp(barsChoice, 0, 2);
            int i = groove * 18 + grid * 6 + feel * 3 + barsChoice;
            return cache[i] ?? (cache[i] = Make(groove, grid, feel, barsChoice));
        }

        /// <summary>Makes every table now (the engine's constructor): later calls allocate nothing.</summary>
        public static void Warm()
        {
            for (int g = 0; g < Count; g++)
                for (int a = 0; a < 3; a++)
                    for (int f = 0; f < 2; f++)
                        for (int b = 0; b < 3; b++) Get(g, a, f, b);
        }

        static GrooveTemplate Make(int groove, int grid, int feel, int barsChoice)
        {
            var t = new GrooveTemplate(grid, feel, barsChoice);
            int spb = t.StepsPerBeat;
            uint rng = 0x2545F491u;
            for (int s = 0; s < t.Steps; s++)
            {
                int k = s % spb;                    // step within its beat
                int beat = (s / spb) % 4;           // beat within its bar
                bool downbeat = k == 0;
                bool off = feel == 1 ? k % 3 == 2 : (k & 1) == 1;
                double o = 0, db = 0;
                rng ^= rng << 13; rng ^= rng >> 17; rng ^= rng << 5;
                switch (groove)
                {
                    case 1: if (off) { o = 0.16; db = -1.5; } else if (downbeat) db = 1; break;
                    case 2: if (off) { o = 0.24; db = -2; } else if (downbeat) db = 1.5; break;
                    case 3: if (off) { o = 0.40; db = -3; } else if (downbeat) db = 2; break;
                    case 4: o = (downbeat && (beat & 1) == 1) ? 0.28 : 0.20; if (downbeat) db = -2; break;
                    case 5: if (off) { o = -0.15; db = -1; } if (downbeat) db = beat == 0 ? 3 : 1.5; break;
                    case 6: db = s % 3 == 0 ? 4 : -2; break;
                    case 7: if ((beat & 1) == 1 && downbeat) db = 4; else if (downbeat) db = 2; else if (off) db = -3; break;
                    case 8: if (off) { o = 0.24; db = -4; } else if (downbeat) db = 1; break;
                    case 9: o = -0.32 * k / spb; if (downbeat) db = 2; break;
                    case 10: o = ((rng >> 8) % 2401) / 10000.0 - 0.12; db = ((rng >> 4) % 401) / 100.0 - 2; break;
                    case 11: if (off) { o = 0.06; db = -6; } else if (downbeat) db = 3; break;
                }
                t.Offset[s] = (short)Math.Round(o * 10000, MidpointRounding.AwayFromZero);
                t.Level[s] = (short)Math.Round(db * 100, MidpointRounding.AwayFromZero);
            }
            return t;
        }
    }
}
