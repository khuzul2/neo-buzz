#nullable disable
// Neo FM6's versioned state (docs/specs/machines.md section 3.4), in the engine folder so the tests that load old songs can reach it.
// Version 1 (SYN1c, tempo sync): the two parameters of the new tempo-time control were appended (LfoTime and LfoFeel). A song saved before them
// loads with the values that sound as before (LfoTime Free, LfoFeel Straight), exactly the table's defaults.
// Version 2: the operators' Wave grew from four choices to sixteen, the new ones at the end; nothing a song saved moves.
// Version 3 (#360, drawn envelopes): three parameters for each envelope appended (Classic or Drawn, Time, Depth); an older song loads them at their
// defaults, Classic, which sound as before.

using System.Linq;
using NeoBuzz.Dsp;

namespace NeoBuzz.Fm6
{
    internal static class Fm6Migrations
    {
        /// <summary>The keys of version 0, in order (what a song saved before SYN1c contains).</summary>
        public static readonly string[] Version0 =
        {
            "Algorithm", "Feedback", "OscSync", "Transpose", "PegR1", "PegR2", "PegR3", "PegR4", "PegL1", "PegL2", "PegL3", "PegL4",
            "LfoWave", "LfoSpeed", "LfoDelay", "LfoPmd", "LfoAmd", "LfoSync", "PitchSens", "VoiceMode", "Polyphony", "Unison", "UniDetune",
            "UniSpread", "GlideMode", "Glide", "BendRange", "WheelPitch", "WheelAmp", "AtPitch", "AtAmp", "Tone", "EngineMode", "Volume",
            "O1On", "O1Level", "O1Mode", "O1Coarse", "O1Fine", "O1Detune", "O1Wave", "O1R1", "O1R2", "O1R3", "O1R4", "O1L1", "O1L2", "O1L3",
            "O1L4", "O1Break", "O1LDepth", "O1RDepth", "O1LCurve", "O1RCurve", "O1RateSc", "O1AmpSens", "O1VelSens", "O2On", "O2Level",
            "O2Mode", "O2Coarse", "O2Fine", "O2Detune", "O2Wave", "O2R1", "O2R2", "O2R3", "O2R4", "O2L1", "O2L2", "O2L3", "O2L4", "O2Break",
            "O2LDepth", "O2RDepth", "O2LCurve", "O2RCurve", "O2RateSc", "O2AmpSens", "O2VelSens", "O3On", "O3Level", "O3Mode", "O3Coarse",
            "O3Fine", "O3Detune", "O3Wave", "O3R1", "O3R2", "O3R3", "O3R4", "O3L1", "O3L2", "O3L3", "O3L4", "O3Break", "O3LDepth",
            "O3RDepth", "O3LCurve", "O3RCurve", "O3RateSc", "O3AmpSens", "O3VelSens", "O4On", "O4Level", "O4Mode", "O4Coarse", "O4Fine",
            "O4Detune", "O4Wave", "O4R1", "O4R2", "O4R3", "O4R4", "O4L1", "O4L2", "O4L3", "O4L4", "O4Break", "O4LDepth", "O4RDepth",
            "O4LCurve", "O4RCurve", "O4RateSc", "O4AmpSens", "O4VelSens", "O5On", "O5Level", "O5Mode", "O5Coarse", "O5Fine", "O5Detune",
            "O5Wave", "O5R1", "O5R2", "O5R3", "O5R4", "O5L1", "O5L2", "O5L3", "O5L4", "O5Break", "O5LDepth", "O5RDepth", "O5LCurve",
            "O5RCurve", "O5RateSc", "O5AmpSens", "O5VelSens", "O6On", "O6Level", "O6Mode", "O6Coarse", "O6Fine", "O6Detune", "O6Wave",
            "O6R1", "O6R2", "O6R3", "O6R4", "O6L1", "O6L2", "O6L3", "O6L4", "O6Break", "O6LDepth", "O6RDepth", "O6LCurve", "O6RCurve",
            "O6RateSc", "O6AmpSens", "O6VelSens",
        };

        /// <summary>The keys of version 1 (what a song saved before the longer wave list contains).</summary>
        public static readonly string[] Version1 = Version0.Concat(new[] { "LfoTime", "LfoFeel" }).ToArray();

        public static readonly StateMigrations Chain = new StateMigrations(Params.Table)
            .Step(Version0, s => s.Add("LfoTime", 0).Add("LfoFeel", 0))
            .Step(Version1, null)
            .Step(Version1, s =>
            {
                foreach (string e in new[] { "Peg", "O1", "O2", "O3", "O4", "O5", "O6" }) s.Add(e + "Env", 0).Add(e + "Time", 500).Add(e + "Depth", 1000);
            });
    }
}
