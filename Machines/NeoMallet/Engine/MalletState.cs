#nullable disable
// Neo Mallet's saved-state versions (docs/specs/machines.md §3.2). Pure, so the tests can load an old saved state through it.

using NeoBuzz.Dsp;

namespace NeoBuzz.Mallet
{
    internal static class MalletState
    {
        /// <summary>The keys songs saved at version 0, in order (the table as it was before AI1b: Model to Volume, 16 parameters).</summary>
        public static readonly string[] Version0Keys =
        {
            "Model", "Hardness", "Position", "VelHard", "Noise", "Decay", "Tilt", "Bright", "Release", "Modes", "Stretch", "Inharm",
            "TremRate", "TremDepth", "Spread", "Volume",
        };

        /// <summary>
        /// Version 1 (AI1b, #229): Source, Mix and Amount are appended (the resonator). Nothing a song saved moves, and a song saved before has
        /// Source = Mallet, so it sounds bit for bit as it did.
        /// </summary>
        public static readonly StateMigrations Chain = new StateMigrations(Params.Table).Step(Version0Keys, s => { });
    }
}
