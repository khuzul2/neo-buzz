#nullable disable
// Neo Audio to MIDI: the value texts that differ from Params.def's. In Engine/, so the machine, its editor and the exported plug-in
// (docs/specs/plugin-export.md) all show the same text.

namespace NeoBuzz.AudioToMidi
{
    internal static class AudioToMidiText
    {
        /// <summary>Sets the table's texts (the engine's type initialiser calls it, before the first machine exists).</summary>
        public static void Install()
        {
            for (int i = 0; i < 3; i++)
                Params.Table[P.KickVel + 4 * i].Describer = v => v == 0 ? "Dynamic" : v.ToString();
        }
    }
}
