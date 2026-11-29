#nullable disable
// Dye Essence's versioned state (docs/specs/machines.md section 3.4), in the engine folder so the tests that load old songs can reach it.
// Version 1 (SYN1b, tempo sync): the four LFO sync lists gained 1/64 and 8 bars, the arpeggiator's and the sequencer's rate lists gained 1/64, 2, 4
// and 8 bars and Free, and their Feel gained Quintuplet, all at the end of the lists (every value a song saved means what it did); a Feel for
// each LFO and a free time for the arpeggiator and the sequencer were appended. A song saved before them loads Straight, with the rate it
// saved a note value, which sounds as before.

using System.Linq;
using NeoBuzz.Dsp;

namespace NeoBuzz.DyeEssence
{
    internal static class DyeMigrations
    {
        /// <summary>How many parameters version 0 has (what a song saved before SYN1b contains).</summary>
        public const int Version0Count = 484;

        /// <summary>
        /// The keys of version 0, in order. They are the table's first <see cref="Version0Count"/> keys: new parameters are only ever appended, and
        /// StateVersionTests' fingerprint of the first 484 parameters (state-layouts.txt) fails if one of them moves or changes.
        /// </summary>
        public static readonly string[] Version0 = Params.Table.Take(Version0Count).Select(p => p.Id).ToArray();

        public static readonly StateMigrations Chain = new StateMigrations(Params.Table)
            .Step(Version0, s => s
                .Add("L1Feel", 0).Add("L2Feel", 0).Add("L3Feel", 0).Add("L4Feel", 0)
                .Add("ArpFreeMs", Params.Table[P.ArpFreeMs].Default).Add("SeqFreeMs", Params.Table[P.SeqFreeMs].Default));
    }
}
