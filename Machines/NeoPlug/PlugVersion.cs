#nullable disable
// Neo Plug's versioned state (docs/specs/machines.md §3.4). Its 64 slots are positional by design (what a slot drives is saved in
// PlugState.SlotIds by the plug-in's own parameter id), so its layout is the same at every version: version 0, no steps.
// Keys "slot1" … "slot64" are the slots' identity for the native song format; the plug-in's own parameter ids come with PlugState.
// "output" is the global after them (which output bus feeds the machine; index 64, appended by H1b): appending needs no version (§3.2),
// so a song saved without it (64 globals, or no "output" key in a .nbl) loads with Output at its default, 0.
// Neo Plug FX has one more global, "mix" (index 65, UX52): its version is 1; the layout and its migration are PlugStateLayout.

using System;
using System.Collections.Generic;
using System.Linq;
using Buzz.MachineInterface;

namespace NeoBuzz.Plug
{
    public partial class NeoPlugMachine : IVersionedMachine
    {
#if FX
        static readonly PlugStateLayout layout = new PlugStateLayout(PlugCore.Slots, true);
#else
        static readonly PlugStateLayout layout = new PlugStateLayout(PlugCore.Slots, false);
#endif

        public int StateVersion => layout.Version;

        public IReadOnlyList<string> ParameterKeys => layout.Keys;

        public int[] MigrateGlobals(int fromVersion, int[] saved) => layout.MigrateGlobals(fromVersion, saved);

        public IReadOnlyDictionary<string, int> MigrateKeyed(int fromVersion, IReadOnlyDictionary<string, int> saved) => layout.MigrateKeyed(fromVersion, saved);

        public byte[] MigrateData(int fromVersion, byte[] data) => fromVersion >= 0 && fromVersion <= layout.Version ? data : null;

        public int MapParameterIndex(int fromVersion, int savedIndex) => layout.MapParameterIndex(fromVersion, savedIndex);
    }
}
