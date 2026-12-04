// Neo modulators: what a modulator keeps with the song besides its parameters (docs/specs/neo-patch.md §3). Plain data, no host types.

using System.Collections.Generic;

namespace NeoBuzz.Machine
{
    /// <summary>One target as the song keeps it.</summary>
    public class ModTargetState
    {
        public int Slot { get; set; }
        public string Machine { get; set; } = "";
        public string Param { get; set; } = "";
        public int ParamIndex { get; set; } = -1;
        public bool IsTrack { get; set; }
        public int Track { get; set; }
        public int Depth { get; set; } = 100;
        public bool Bipolar { get; set; }
        public int RangeMin { get; set; } = int.MinValue;
        public int RangeMax { get; set; } = int.MinValue;
        public int Curve { get; set; }
        /// <summary>The parameter's own range when the target was made or saved (format 1); int.MinValue in a song saved before.</summary>
        public int ParamMin { get; set; } = int.MinValue;
        public int ParamMax { get; set; } = int.MinValue;
        /// <summary>The value the person set and the one written last: a reload resumes the modulation from them.</summary>
        public int Base { get; set; } = int.MinValue;
        public int Applied { get; set; } = int.MinValue;
    }

    /// <summary>What a modulator keeps with the song besides its parameters.</summary>
    public class ModulatorState
    {
        /// <summary>The song format of the targets: 0 (absent) saved no parameter range, 1 saves it with each target.</summary>
        public const int CurrentFormat = 1;
        public int Format { get; set; }
        public string ListenMachine { get; set; } = "";
        public int ListenTrack { get; set; } = -1;
        public List<ModTargetState> Targets { get; set; } = new List<ModTargetState>();
    }
}
