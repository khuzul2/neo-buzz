#nullable disable
// Neo Prism's versioned state (docs/specs/machines.md section 3.4), in the engine folder so the tests that load old songs can reach it.
// Version 1 (SYN1b, tempo sync): Scramble sync and Delay sync gained longer and shorter note values at the end of their lists (every value a
// song saved means what it did), and a Feel for each was appended: a song saved before them loads Straight, which sounds as before.

using NeoBuzz.Dsp;

namespace NeoBuzz.Prism
{
    internal static class PrismMigrations
    {
        /// <summary>The keys of version 0, in order (what a song saved before SYN1b contains).</summary>
        public static readonly string[] Version0 =
        {
            "PitchOn", "Semi", "Cents", "FormantKeep", "ScrOn", "ScrAmount", "ScrWidth", "ScrSync", "ScrRate", "ScrSeed",
            "FreezeOn", "FreezeTrig", "FreezeEvery", "FreezeLen", "Hold", "BlurOn", "BlurTime", "Smear", "DelayOn", "DelLow",
            "DelHigh", "DelSync", "DelFeedback", "DelDamping", "FftSize", "Mix", "Amount",
        };

        public static readonly StateMigrations Chain = new StateMigrations(Params.Table)
            .Step(Version0, s => s.Add("ScrFeel", 0).Add("DelFeel", 0));
    }
}
