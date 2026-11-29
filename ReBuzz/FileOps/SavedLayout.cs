using ReBuzz.Core;
using BuzzGUI.Common.InterfaceExtensions;
using BuzzGUI.Interfaces;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ReBuzz.FileOps
{
    /// <summary>
    /// Fork (docs/specs/machines.md, "how to append a parameter safely"): the parameters a song was saved with, and how they continue in the
    /// machine that is installed now. A .nbl keeps each machine's layout in PARA (types, names, ranges); the parts of a song that refer to a
    /// parameter by its place in the machine (PATT's rows, the MIDI section, the clip editor's data) are read by that layout and then
    /// mapped to the current one by name. A parameter the machine has gained since has no value in what was saved.
    /// </summary>
    internal static class SavedLayout
    {
        /// <summary>
        /// For each parameter of <paramref name="saved"/>, the index of the parameter that continues it in <paramref name="current"/>, or -1 when
        /// the machine has none. By name (the n-th of a name goes to the n-th of that name); a parameter renamed in place (the same place, the
        /// same type, no other taking its name) follows its place.
        /// </summary>
        internal static int[] SavedToCurrent(IReadOnlyList<ParameterCore> saved, IReadOnlyList<ParameterCore> current)
        {
            var map = new int[saved.Count];
            var claimed = new bool[current.Count];
            var byName = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            for (int j = 0; j < current.Count; j++)
            {
                string name = current[j].Name ?? "";
                if (!byName.TryGetValue(name, out var list)) byName[name] = list = new List<int>();
                list.Add(j);
            }
            var taken = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < saved.Count; i++)
            {
                map[i] = -1;
                string name = saved[i].Name ?? "";
                if (!byName.TryGetValue(name, out var list)) continue;
                taken.TryGetValue(name, out int n);
                if (n >= list.Count) continue;
                taken[name] = n + 1;
                map[i] = list[n];
                claimed[list[n]] = true;
            }
            for (int i = 0; i < saved.Count; i++)
                if (map[i] < 0 && i < current.Count && !claimed[i] && current[i].Type == saved[i].Type && !byName.ContainsKey(saved[i].Name ?? ""))
                {
                    map[i] = i;
                    claimed[i] = true;
                }
            return map;
        }

        /// <summary>True when the saved parameters are the current ones, in the same order (what a machine that has not changed gives).</summary>
        internal static bool Same(IReadOnlyList<ParameterCore> saved, IReadOnlyList<ParameterCore> current)
        {
            if (saved.Count != current.Count) return false;
            for (int i = 0; i < saved.Count; i++)
                if (saved[i].Name != current[i].Name || saved[i].Type != current[i].Type) return false;
            return true;
        }

        internal static IReadOnlyList<ParameterCore> Group(MachineCore machine, int group) =>
            group < machine.ParameterGroupsList.Count ? machine.ParameterGroupsList[group].ParametersList : (IReadOnlyList<ParameterCore>)Array.Empty<ParameterCore>();

        /// <summary>
        /// The current parameter that a MIDI binding of a song names, given the index it was saved with: the place among the machine's state
        /// parameters (its inputs' first, then its global and track parameters) in the layout the song was saved with.
        /// </summary>
        internal static ParameterCore MidiParameter(MachineCore machine, MachineCore saved, int index)
        {
            var current = machine.AllParameters().Where(p => p.Flags.HasFlag(ParameterFlags.State)).ToList();
            if (saved == null || ReferenceEquals(saved, machine)) return current.ElementAtOrDefault(index) as ParameterCore;

            int inputs = Group(machine, 0).Count(p => p.Flags.HasFlag(ParameterFlags.State));
            if (index < inputs) return current.ElementAtOrDefault(index) as ParameterCore;

            // The saved state parameters after the inputs: the global group's, then the track group's.
            int k = index - inputs;
            for (int group = 1; group <= 2; group++)
            {
                var list = Group(saved, group);
                var states = Enumerable.Range(0, list.Count).Where(i => list[i].Flags.HasFlag(ParameterFlags.State)).ToList();
                if (k >= states.Count) { k -= states.Count; continue; }
                var target = SavedToCurrent(list, Group(machine, group))[states[k]];
                if (target < 0) return null;
                var param = Group(machine, group)[target];
                return param.Flags.HasFlag(ParameterFlags.State) ? param : null;
            }
            return null;
        }
    }
}
