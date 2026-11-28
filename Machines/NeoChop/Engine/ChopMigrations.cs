#nullable disable
// Neo Chop's versioned state (docs/specs/machines.md section 3.4), in the engine folder so the tests that load old songs can reach it.
// Version 1 (SYN1b, tempo sync): the Feel lists gained Quintuplet, Stop sync, Start sync, Gate rate and Pan sync gained note values at the end
// of their lists (every value a song saved means what it did), and a Feel for the stop, the start, the gate and the pan and the gate's Hz
// were appended: a song saved before them loads Straight, with the gate's own rate a note value, which sounds as before.

using NeoBuzz.Dsp;

namespace NeoBuzz.Chop
{
    internal static class ChopMigrations
    {
        /// <summary>The keys of version 0, in order (what a song saved before SYN1b contains).</summary>
        public static readonly string[] Version0 =
        {
            "StutterOn", "StutterTrig", "StutterEvery", "Slice", "SliceFeel", "Repeats", "StutterPitch", "StutterDecay",
            "StutterFilter", "RepeatOn", "RepeatTrig", "RepeatInterval", "RepeatChance", "RepeatLength", "RepeatGrid",
            "RepeatFeel", "Variation", "RetrigOn", "RetrigTrig", "RetrigEvery", "RetrigLength", "RetrigGrid", "RetrigFeel",
            "RetrigBack", "TapeOn", "TapeTrig", "TapeEvery", "StopSync", "StopTime", "TapeCurve", "StartSync", "StartTime",
            "GateOn", "GateLock", "GateRate", "GateAttack", "GateRelease", "GateDepth", "GateAccent", "Step1", "Step2",
            "Step3", "Step4", "Step5", "Step6", "Step7", "Step8", "Step9", "Step10", "Step11", "Step12", "Step13", "Step14",
            "Step15", "Step16", "PanOn", "PanSync", "PanRate", "PanDepth", "PanShape", "PanPhase", "Smoothness", "NotePick",
            "Mix", "Amount",
        };

        public static readonly StateMigrations Chain = new StateMigrations(Params.Table)
            .Step(Version0, s => s
                .Add("StopFeel", 0).Add("StartFeel", 0).Add("GateFeel", 0).Add("GateHz", Params.Table[P.GateHz].Default).Add("PanFeel", 0));
    }
}
