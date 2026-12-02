#nullable disable
// Neo Amp's versioned state (docs/specs/machines.md section 3.4), in the engine folder so the tests that load old songs can reach it.
// Version 1 (AMP2a): the Engine switch and the Circuit cabinet's microphones and second wave were appended. A song saved before them
// loads with Engine on Classic, which renders the same bits as before (NeoAmpUnchangedTests).
// Version 2 (AMP2d): one engine with a switch per section. Preamp, Power amp and Cabinet model, the speaker's parameters and the Tube preamp's
// parameters were appended, Mic 2 became Mics (one or two: the same 0 and 1) and the microphone types gained the omnidirectional condenser (at the end). Engine
// stays in the state for loading only: Classic loads as Shaped + Simple + Designed, which render the bits of origin/main; Circuit loads as Tube + Push-pull +
// Physical, with the speaker parameters at the saved cabinet's own values and the Tube preamp's at the saved voicing's own values, which render the bits of
// AMP2c's Circuit engine. A new instance starts on Shaped + Simple + Designed.

using System.Collections.Generic;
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

        /// <summary>The keys of version 1 (AMP2a to AMP2c: what a song saved on the Engine switch contains).</summary>
        public static readonly string[] Version1 =
        {
            "InputCh", "Trim", "GateThresh", "GateRelease", "Voicing", "Gain", "Bass", "Mid", "Treble", "Sag", "Presence", "Resonance", "Master",
            "Quality", "Cabinet", "CabWave", "MicPos", "LowCut", "HighCut", "Tuner", "Reference", "Output", "Mix", "Amount",
            "EngineKind", "MicDist", "MicAngle", "MicType", "Mic2", "Mic2Pos", "Mic2Dist", "Mic2Angle", "Mic2Type", "MicBlend", "Mic2Align", "Wave2", "WaveBlend",
        };

        /// <summary>The sections, the speaker's and the Tube preamp's parameters of a state saved with the Engine switch (the saved values by key).</summary>
        public static void FromEngine(Dictionary<string, int> b)
        {
            int engine = b.TryGetValue("EngineKind", out int e) ? e : 0;
            int voicing = b.TryGetValue("Voicing", out int vc) ? vc : 3;
            int cab = b.TryGetValue("Cabinet", out int cb) ? cb : 3;
            int one = engine == 1 ? 1 : 0;
            b["Preamp"] = one; b["PowerAmp"] = one; b["CabModel"] = one; b["EngineKind"] = 0;   // read once: the sections above are the state now
            SpeakerOwn.Apply(cab, (p, v) => b[Params.Table[p].Id] = v);
            TubeOwn.Apply(voicing, (p, v) => b[Params.Table[p].Id] = v);
        }

        public static readonly StateMigrations Chain = new StateMigrations(Params.Table)
            .Step(Version0, s => s.Add("EngineKind", 0))
            .Step(Version1, s => s.Ops.Add((FromEngine, k => k)));
    }
}
