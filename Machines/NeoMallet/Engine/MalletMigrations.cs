#nullable disable
// Neo Mallet's versioned state (docs/specs/machines.md section 3.4), in the engine folder so the tests that load old songs can reach it.
// Version 1 (SYN1c, tempo sync): the two parameters of the new tempo-time control were appended (TremSync and TremFeel). A song saved before them
// loads with the values that sound as before (TremSync Free, TremFeel Straight), exactly the table's defaults.

using NeoBuzz.Dsp;

namespace NeoBuzz.Mallet
{
    internal static class MalletMigrations
    {
        /// <summary>The keys of version 0, in order (what a song saved before SYN1c contains).</summary>
        public static readonly string[] Version0 =
        {
            "Model", "Hardness", "Position", "VelHard", "Noise", "Decay", "Tilt", "Bright", "Release", "Modes", "Stretch", "Inharm",
            "TremRate", "TremDepth", "Spread", "Volume",
        };

        public static readonly StateMigrations Chain = new StateMigrations(Params.Table)
            .Step(Version0, s => s.Add("TremSync", 0).Add("TremFeel", 0));
    }
}
