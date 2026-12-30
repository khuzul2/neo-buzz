#nullable disable
// Neo Amp: the value texts that differ from Params.def's (an end of a range that means "Off", a wave as its slot). In Engine/, so the machine, its editor
// and the exported plug-in (docs/specs/plugin-export.md) all show the same text.

namespace NeoBuzz.Amp
{
    internal static class AmpText
    {
        /// <summary>Sets the table's texts (the engine's type initialiser calls it, before the first machine exists).</summary>
        public static void Install()
        {
            // The ends of the gate and the two cuts mean "off": the knob says so.
            var gate = Params.Table[P.GateThresh];
            gate.Describer = raw => raw <= gate.Min ? "Off" : gate.Value(raw).ToString("0") + " dB";
            var low = Params.Table[P.LowCut];
            low.Describer = raw => raw <= low.Min ? "Off" : NeoBuzz.Dsp.ValueFormat.Hz(low.Value(raw), 0);
            var high = Params.Table[P.HighCut];
            high.Describer = raw => raw >= high.Max ? "Off" : NeoBuzz.Dsp.ParamDef.Freq(high.Value(raw));
            // The waves read as slots (UX57): the first wave's raw 0 is slot 1; the second wave's 0 is none.
            var wave1 = Params.Table[P.CabWave];
            wave1.Describer = raw => "Slot " + (raw + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var wave2 = Params.Table[P.Wave2];
            wave2.Describer = raw => raw <= 0 ? "None" : "Slot " + raw.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}
