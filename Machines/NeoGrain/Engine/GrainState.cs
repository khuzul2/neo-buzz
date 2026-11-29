#nullable disable
// Neo Grain's saved-state versions (docs/specs/machines.md §3.2). Pure, so the tests can load an old saved state through it.

using NeoBuzz.Dsp;

namespace NeoBuzz.Grain
{
    internal static class GrainState
    {
        /// <summary>The keys songs saved at version 0, in order (the table as it was before AI1b: Source to Volume, 20 parameters).</summary>
        public static readonly string[] Version0Keys =
        {
            "Source", "Wave", "Size", "Density", "Position", "Spray", "Scan", "Window", "Align", "Pitch", "PitchSpray", "Reverse", "PanSpread",
            "Attack", "Decay", "Sustain", "Release", "Drone", "Seed", "Volume",
        };

        /// <summary>
        /// Version 1 (AI1b, #229): Origin (Wave or Live), Freeze, Mix and Amount are appended (the live input). Nothing a song saved moves, and a song
        /// saved before has Origin = Wave, so it sounds bit for bit as it did.
        /// </summary>
        public static readonly StateMigrations Chain = new StateMigrations(Params.Table).Step(Version0Keys, s => { });
    }
}
