#nullable disable
// Neo Amp's versioned state (docs/specs/machines.md section 3.4), in the engine folder so the tests that load old songs can reach it.
// Version 1 (AMP2a): the Engine switch and the Circuit cabinet's microphones and second wave were appended. A song saved before them
// loads with Engine on Classic, which renders the same bits as before (NeoAmpUnchangedTests); a new instance starts on Circuit.

using NeoBuzz.Dsp;

namespace NeoBuzz.Amp
{
    internal static class AmpMigrations
    {
        /// <summary>The keys of version 0, in order (what a song saved before AMP2a contains).</summary>
        public static readonly string[] Version0 =
        {
            "InputCh", "Trim", "GateThresh", "GateRelease", "Voicing", "Gain", "Bass", "Mid", "Treble", "Sag", "Presence", "Resonance", "Master",
            "Quality", "Cabinet", "CabWave", "MicPos", "LowCut", "HighCut", "Tuner", "Reference", "Output", "Mix", "Amount",
        };

        public static readonly StateMigrations Chain = new StateMigrations(Params.Table)
            .Step(Version0, s => s.Add("EngineKind", 0));
    }
}
