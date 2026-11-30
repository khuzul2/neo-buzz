#nullable disable
// Neo machines shared DSP: a MIDI note's name, for the parameters whose unit is "note" (Params.def `lin 0 127 note`).
// The naming itself (which octave number middle C gets, sharps or flats) is the host's: the studio sets Source to the
// Preferences' note naming (BuzzGUI.Common.NoteNames). Without one, C3 = 60 with sharps.

using System;

namespace NeoBuzz.Dsp
{
    internal static class NoteText
    {
        static readonly string[] Letters = { "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B" };

        /// <summary>
        /// Where names come from: a note number to its name. Set once by the host; null (the default) names C3 = 60.
        /// </summary>
        public static Func<int, string> Source { get; set; }

        /// <summary>A note number (0 … 127) as its name ("C3" for 60 by default).</summary>
        public static string Name(int midi)
        {
            var source = Source;
            if (source != null)
            {
                string s = source(midi);
                if (!string.IsNullOrEmpty(s)) return s;
            }
            return Default(midi);
        }

        /// <summary>The default naming: sharps, C3 = 60.</summary>
        public static string Default(int midi)
        {
            int pc = ((midi % 12) + 12) % 12;
            int octave = (int)Math.Floor(midi / 12.0) - 2;
            return Letters[pc] + octave.ToString(System.Globalization.CultureInfo.InvariantCulture).Replace("-", ValueFormat.MinusSign);
        }
    }
}
