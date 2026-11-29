#nullable disable
// The scales a note machine offers (Neo Mutate; Neo Notes and Neo Chord use the same words): a key (C to B) and a scale type, as a bit mask of the twelve
// notes (bit n = the note n semitones above C). Pure; no allocation after the tables are built. NeoNotesEngine.ScaleMask and Neo Chord's ChordTheory.Scales
// hold the first ten (a test compares them); this helper adds Major and Minor pentatonic after them.

using System;

namespace NeoBuzz.Dsp
{
    internal static class NoteScale
    {
        /// <summary>The Scale type choices, in Neo Notes' order: Chromatic, nine seven-note scales, then the two pentatonics.</summary>
        public static readonly string[] Names =
        {
            "Chromatic", "Major", "Natural minor", "Harmonic minor", "Melodic minor", "Dorian", "Phrygian", "Lydian", "Mixolydian", "Locrian",
            "Major pentatonic", "Minor pentatonic",
        };

        public const int Chromatic = 0, Count = 12;

        /// <summary>The key names, C to B.</summary>
        public static readonly string[] Keys = { "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B" };

        /// <summary>Each scale's notes in semitones above its first note (Chromatic: all twelve). Entries 1 to 9 are Neo Chord's nine scales.</summary>
        public static readonly int[][] Steps =
        {
            new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11 },
            new[] { 0, 2, 4, 5, 7, 9, 11 },     // Major
            new[] { 0, 2, 3, 5, 7, 8, 10 },     // Natural minor
            new[] { 0, 2, 3, 5, 7, 8, 11 },     // Harmonic minor
            new[] { 0, 2, 3, 5, 7, 9, 11 },     // Melodic minor (the rising form)
            new[] { 0, 2, 3, 5, 7, 9, 10 },     // Dorian
            new[] { 0, 1, 3, 5, 7, 8, 10 },     // Phrygian
            new[] { 0, 2, 4, 6, 7, 9, 11 },     // Lydian
            new[] { 0, 2, 4, 5, 7, 9, 10 },     // Mixolydian
            new[] { 0, 1, 3, 5, 6, 8, 10 },     // Locrian
            new[] { 0, 2, 4, 7, 9 },            // Major pentatonic
            new[] { 0, 3, 5, 7, 10 },           // Minor pentatonic
        };

        /// <summary>The twelve notes of a key and scale as a mask (bit n = the note n semitones above C). An unknown scale is Chromatic.</summary>
        public static int Mask(int key, int scale)
        {
            if (scale <= 0 || scale >= Steps.Length) return 0xFFF;
            var steps = Steps[scale];
            int mask = 0;
            for (int i = 0; i < steps.Length; i++) mask |= 1 << ((steps[i] + key) % 12);
            return mask;
        }

        /// <summary>How many of the notes <paramref name="low"/> to <paramref name="low"/> + <paramref name="span"/> - 1 (kept inside 0 to 127) are in the mask.</summary>
        public static int CountIn(int mask, int low, int span)
        {
            int n = 0;
            for (int p = low; p < low + span; p++)
                if (p >= 0 && p <= 127 && (mask >> (p % 12) & 1) != 0) n++;
            return n;
        }

        /// <summary>The <paramref name="index"/>-th (0 based) of those notes, or -1 when there is none.</summary>
        public static int Nth(int mask, int low, int span, int index)
        {
            int n = 0;
            for (int p = low; p < low + span; p++)
            {
                if (p < 0 || p > 127 || (mask >> (p % 12) & 1) == 0) continue;
                if (n++ == index) return p;
            }
            return -1;
        }
    }
}
