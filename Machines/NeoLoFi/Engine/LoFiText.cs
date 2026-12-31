#nullable disable
// Neo LoFi: the value texts that differ from Params.def's (an end of a range that means "Off", a wave as its slot). In Engine/, so the machine, its editor
// and the exported plug-in (docs/specs/plugin-export.md) all show the same text.

namespace NeoBuzz.LoFi
{
    internal static class LoFiText
    {
        /// <summary>Sets the table's texts (the engine's type initialiser calls it, before the first machine exists).</summary>
        public static void Install()
        {
            // The top of Rate's range does not reduce the rate whatever the host's: the knob says so (Rate = Off, as Bits at 24 is off).
            var rate = Params.Table[P.Rate];
            rate.Describer = raw => raw >= rate.Max ? "Off" : NeoBuzz.Dsp.ParamDef.Freq(rate.Value(raw));
        }
    }
}
