#nullable disable
// What a song saves for a Neo Groove machine, besides its parameters (XML through ReBuzz's MachineState): the groove template taken from a wave,
// so the song plays the same when the wave changes or goes missing. Version 1; fields are only appended.

using System;

namespace NeoBuzz.Groove
{
    public class GrooveState
    {
        public int Version { get; set; } = 1;
        /// <summary>The wave slot (1 to 200) the template was taken from, 0 for none.</summary>
        public int Slot { get; set; }
        /// <summary>The wave's name when it was analysed.</summary>
        public string WaveName { get; set; }
        /// <summary>The wave's fingerprint: length, rate and a hash of 64 frames ("frames:rate:hash").</summary>
        public string Fingerprint { get; set; }
        /// <summary>How the grid was found: 0 Loop, 1 Beats.</summary>
        public int GridFrom { get; set; }
        /// <summary>The template (GrooveTemplate.ToBytes), base64; empty for none.</summary>
        public string Template { get; set; }

        public GrooveState Copy() => (GrooveState)MemberwiseClone();
    }
}
