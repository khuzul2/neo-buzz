#nullable disable
// Neo Plug's saved layout (docs/specs/machines.md §3.4): the keys of its globals, its state version and the migration of a song saved
// at an earlier one. Plain code with no native calls, so the machine tests compile this file and check both machines' layouts.
//
// Both machines save the slots "slot1" ... "slotN", then "output" (which output bus feeds the machine; appended by H1b at version 0).
// Neo Plug FX adds "mix" after them (UX52, version 1): a song saved at version 0 has no Mix and loads with it at 100 %, which is
// only the plug-in, the sound the effect always had. The instrument stays at version 0.

using System.Collections.Generic;
using System.Linq;

namespace NeoBuzz.Plug
{
    sealed class PlugStateLayout
    {
        public const string OutputKey = "output";
        public const string MixKey = "mix";
        public const int OutputDefault = 0;
        public const int MixDefault = 1000;

        readonly int slots;
        public int Version { get; }
        public string[] Keys { get; }

        public PlugStateLayout(int slots, bool effect)
        {
            this.slots = slots;
            Version = effect ? 1 : 0;
            var keys = Enumerable.Range(1, slots).Select(i => "slot" + i).Append(OutputKey);
            Keys = (effect ? keys.Append(MixKey) : keys).ToArray();
        }

        /// <summary>Every version up to this one saved the same slots and only appended, so each reads as the current layout.</summary>
        bool Known(int fromVersion) => fromVersion >= 0 && fromVersion <= Version;

        int DefaultOf(int index) => index == slots ? OutputDefault : index == slots + 1 ? MixDefault : 0;

        public int[] MigrateGlobals(int fromVersion, int[] saved)
        {
            if (!Known(fromVersion)) return null;
            var r = new int[Keys.Length];
            for (int i = 0; i < r.Length; i++)
                r[i] = saved != null && i < saved.Length && saved[i] != int.MinValue ? saved[i] : DefaultOf(i);
            return r;
        }

        public IReadOnlyDictionary<string, int> MigrateKeyed(int fromVersion, IReadOnlyDictionary<string, int> saved)
        {
            if (!Known(fromVersion)) return null;
            var r = new Dictionary<string, int>();
            for (int i = 0; i < Keys.Length; i++)
                r[Keys[i]] = saved != null && saved.TryGetValue(Keys[i], out int v) ? v : DefaultOf(i);
            return r;
        }

        public int MapParameterIndex(int fromVersion, int savedIndex) => Known(fromVersion) && savedIndex >= 0 && savedIndex < Keys.Length ? savedIndex : -1;
    }
}
