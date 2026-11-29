using ReBuzz.Core;
using System;
using System.Collections.Generic;
using System.Text;

namespace ReBuzz.FileOps
{
    /// <summary>
    /// Fork (machines.md, "how to append a parameter safely"): a clip editor's data blob (PatternXP versions 1 to 3, the Modern Pattern Editor's
    /// version 1) names the parameter of each column by one number: the place among the machine's global parameters, then its track parameters
    /// (the number of globals plus the track parameter's place). Appending a global moves every track parameter's number. This reads the
    /// blob's columns (the same layout as BuzzGUI.Common.ClipBlob and the editor's ClipEditorUtils) and gives each its number in the layout the
    /// machine has now. A parameter the machine no longer has gets a number past its parameters, which no reader finds.
    /// </summary>
    internal static class EditorBlobLayout
    {
        /// <summary>A machine's layout in the song and now.</summary>
        internal sealed class Machine
        {
            readonly IReadOnlyList<ParameterCore> savedGlobals, savedTracks, globals, tracks;
            readonly int[] globalMap, trackMap;
            readonly bool unchanged;

            public Machine(MachineCore saved, MachineCore current)
            {
                savedGlobals = SavedLayout.Group(saved, 1);
                savedTracks = SavedLayout.Group(saved, 2);
                globals = SavedLayout.Group(current, 1);
                tracks = SavedLayout.Group(current, 2);
                unchanged = SavedLayout.Same(savedGlobals, globals) && SavedLayout.Same(savedTracks, tracks);
                globalMap = SavedLayout.SavedToCurrent(savedGlobals, globals);
                trackMap = SavedLayout.SavedToCurrent(savedTracks, tracks);
            }

            /// <summary>The number the column has now: a global on track 0 is its place, anything else a track parameter (globals first).</summary>
            public int Map(int number, int track)
            {
                if (unchanged || number < 0) return number;
                if (number < savedGlobals.Count && track == 0)
                    return globalMap[number] >= 0 ? globalMap[number] : int.MaxValue;
                int place = number - savedGlobals.Count;
                if (place < 0 || place >= savedTracks.Count) return number;
                return trackMap[place] >= 0 ? globals.Count + trackMap[place] : int.MaxValue;
            }
        }

        /// <summary>
        /// The blob with its columns' numbers mapped (a new array), or null when nothing moved or the blob is not one of the two formats.
        /// <paramref name="layoutOf"/> gives a machine's layout by the name the blob holds (null: not a machine of the song, left as it is).
        /// </summary>
        public static byte[] Map(byte[] blob, Func<string, Machine> layoutOf)
        {
            if (blob == null || blob.Length < 2) return null;
            byte[] copy = null;
            int pos;
            byte version = blob[0];
            bool mpe;
            if (version >= 1 && version <= 3) { mpe = false; pos = 1; }
            else if (version == 255 && blob[1] == 1) { mpe = true; pos = 2; }
            else return null;

            bool Int(out int value)
            {
                if (pos + 4 > blob.Length) { value = 0; pos = blob.Length; return false; }
                value = BitConverter.ToInt32(blob, pos);
                pos += 4;
                return true;
            }
            string Text()
            {
                var sb = new StringBuilder();
                while (pos < blob.Length)
                {
                    byte b = blob[pos++];
                    if (b == 0) break;
                    sb.Append((char)b);
                }
                return sb.ToString();
            }

            if (mpe && !Int(out _)) return null;                     // the data size
            if (!Int(out int clips) || clips < 0 || clips > 1 << 20) return null;
            for (int c = 0; c < clips; c++)
            {
                Text();                                              // the clip's name
                int beats = 0;
                if (mpe)
                {
                    if (!Int(out beats) || beats < 0 || beats > 1 << 20) break;
                    if (!Int(out _)) break;                          // rows per beat
                }
                else if (version > 1 && !Int(out _)) break;
                if (!Int(out int columns) || columns < 0 || columns > 1 << 20) break;
                for (int k = 0; k < columns; k++)
                {
                    string name = Text();
                    int at = pos;
                    if (!Int(out int number) || !Int(out int track)) return copy;
                    if (mpe || version >= 3) pos += 1;               // graphical
                    if (!Int(out int events) || events < 0 || events > (blob.Length - pos) / 8 + 1) return copy;
                    pos += events * 8;
                    if (mpe) pos += beats * 4;
                    if (pos > blob.Length) return copy;

                    var machine = layoutOf(name);
                    if (machine == null) continue;
                    int now = machine.Map(number, track);
                    if (now == number) continue;
                    copy ??= (byte[])blob.Clone();
                    BitConverter.GetBytes(now).CopyTo(copy, at);
                }
            }
            return copy;
        }
    }
}
