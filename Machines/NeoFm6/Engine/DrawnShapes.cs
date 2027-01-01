#nullable disable
// Neo FM6: the drawn envelopes to start from, on the editor's Shapes menu (issue #360).

namespace NeoBuzz.Fm6
{
    internal static class DrawnShapes
    {
        /// <summary>An operator's.</summary>
        public static readonly (string Name, string Text)[] Operator =
        {
            ("Pluck", "0,-96 0.002,0,-0.35 1.6,-96 1.7,-96 hold:2"),
            ("Bell", "0,-96 0.002,0,-0.2 0.3,-14,-0.1 5,-96 5.5,-96 hold:3"),
            ("Organ", "0,-96 0.006,0 0.1,0 0.14,-96 hold:2"),
            ("Pad", "0,-96 0.03,-30,-0.3 0.9,0 2,-4 4,-96 hold:3"),
            ("Swell", "0,-96 0.05,-40 2.5,0,0.2 3.2,-96 hold:2"),
            ("Echoes", "0,-96 0.003,0,-0.2 0.24,-40 0.25,-9,-0.2 0.49,-46 0.5,-18,-0.2 0.74,-60 0.75,-27,-0.2 1.1,-96 1.2,-96 hold:8"),
            ("Pulses (Loop)", "0,-96 0.005,0 0.12,-6 0.13,-48 0.245,-48 0.25,0 0.45,-96 hold:5 loop:1"),
        };

        /// <summary>The pitch's.</summary>
        public static readonly (string Name, string Text)[] Pitch =
        {
            ("Flat", "0,0 0.1,0 0.2,0 hold:1"),
            ("Drop In", "0,24,-0.5 0.12,0 0.3,0 hold:1"),
            ("Rise In", "0,-12,-0.4 0.18,0 0.4,0 hold:1"),
            ("Fall on Release", "0,0 0.1,0,0.4 0.9,-24 hold:1"),
            ("Vibrato (Loop)", "0,0 0.35,0 0.3925,0.3 0.4775,-0.3 0.52,0 0.7,0 hold:4 loop:1"),
            ("Steps (Loop)", "0,0 0.125,0 0.125,4 0.25,4 0.25,7 0.375,7 0.375,12 0.5,12 0.501,0 0.6,0 hold:8 loop:0"),
        };
    }
}
