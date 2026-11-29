#nullable disable
// Neo Space's versioned state (docs/specs/machines.md section 3.4), in the engine folder so the tests that load old songs can reach it.
// Version 1 (SYN1c, tempo sync): the two parameters of the new tempo-time control were appended (PreSync and PreFeel). A song saved before them
// loads with the values that sound as before (PreSync Free, PreFeel Straight), exactly the table's defaults.

using NeoBuzz.Dsp;

namespace NeoBuzz.Space
{
    internal static class SpaceMigrations
    {
        /// <summary>The keys of version 0, in order (what a song saved before SYN1c contains).</summary>
        public static readonly string[] Version0 =
        {
            "Room", "Wave", "PreDelay", "Length", "LowCut", "HighCut", "Width", "Reverse", "Mix", "Amount", "Output",
        };

        public static readonly StateMigrations Chain = new StateMigrations(Params.Table)
            .Step(Version0, s => s.Add("PreSync", 0).Add("PreFeel", 0));
    }
}
