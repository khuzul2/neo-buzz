#nullable disable
// Neo Step's versioned state (docs/specs/machines.md section 3.4), in the engine folder so the tests that load old songs can reach it.
// Version 1 (SYN1b, tempo sync): Rate gained 1/64, 1 to 8 bars and Free at the end of its list (every value a song saved means what it did),
// and Feel and Free time were appended. A song saved before them loads Straight, with the Free time at its default (Free was not there).

using System.Linq;
using NeoBuzz.Dsp;

namespace NeoBuzz.StepMachine
{
    internal static class StepMigrations
    {
        /// <summary>The keys of version 0, in order (what a song saved before SYN1b contains).</summary>
        public static readonly string[] Version0 =
            new[] { "steps", "rate", "glide", "random", "swing", "write_glide" }
                .Concat(Enumerable.Range(1, 32).Select(i => "step_" + i)).ToArray();

        public static readonly StateMigrations Chain = new StateMigrations(Params.Table)
            .Step(Version0, s => s.Add("feel", 0).Add("free_ms", Params.Table[P.FreeMs].Default));
    }
}
