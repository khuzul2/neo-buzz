#nullable disable
// Neo Mallet's versioned state (docs/specs/machines.md section 3.4), in the engine folder so the tests that load old songs can reach it.
// Version 3: SelfNoise (Built-in noise) was appended; a song saved before has it Off, so a Resonator with nothing coming in stays silent there.
// Version 2 (AI1b): the resonator's Source, Mix and Amount were appended. Version 1 (SYN1c, tempo sync): the two parameters of the new tempo-time control were appended (TremSync and TremFeel). A song saved before them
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

        /// <summary>The keys of version 1 (SYN1c): version 0's and the two of the tempo-time control.</summary>
        public static readonly string[] Version1 =
        {
            "Model", "Hardness", "Position", "VelHard", "Noise", "Decay", "Tilt", "Bright", "Release", "Modes", "Stretch", "Inharm",
            "TremRate", "TremDepth", "Spread", "Volume", "TremSync", "TremFeel",
        };

        /// <summary>The keys of version 2 (AI1b): version 1's and the resonator's three.</summary>
        public static readonly string[] Version2 =
        {
            "Model", "Hardness", "Position", "VelHard", "Noise", "Decay", "Tilt", "Bright", "Release", "Modes", "Stretch", "Inharm",
            "TremRate", "TremDepth", "Spread", "Volume", "TremSync", "TremFeel", "Source", "Mix", "Amount",
        };

        /// <summary>
        /// Version 2 (AI1b, #229): Source, Mix and Amount are appended (the resonator). Nothing a song saved moves, and a song saved before has
        /// Source = Mallet, so it sounds bit for bit as it did. Version 3 appends Built-in noise, Off in a song saved before.
        /// </summary>
        public static readonly StateMigrations Chain = new StateMigrations(Params.Table)
            .Step(Version0, s => s.Add("TremSync", 0).Add("TremFeel", 0))
            .Step(Version1, s => s.Add("Source", 0).Add("Mix", 1000).Add("Amount", 500))
            .Step(Version2, s => s.Add("SelfNoise", 0));
    }
}
