#nullable disable
// Neo Chop: the value texts that differ from Params.def's (an end of a range that means "Off", a wave as its slot). In Engine/, so the machine, its editor
// and the exported plug-in (docs/specs/plugin-export.md) all show the same text.

namespace NeoBuzz.Chop
{
    internal static class ChopText
    {
        /// <summary>Sets the table's texts (the engine's type initialiser calls it, before the first machine exists).</summary>
        public static void Install()
        {
            // UX49: the Lock reads "Song | Off" in the editor; its text (the Device panel, the agent) says the same where Params.def's value is "Free".
            Params.Table[P.GateLock].Describer = raw => raw == 0 ? "Song" : "Off";
        }
    }
}
