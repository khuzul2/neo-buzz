// Fork (docs/specs/neo-learn.md §5.3, ux-overhaul.md P3e): what the device view reads of a manifest entry besides its range: the
// unit its numbers are in, and the Explain text (How: what the control does to the sound; Sound: what you will hear).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BuzzGUI.Interfaces;
using ReBuzz.Agent.Model;
using ReBuzz.Core;

namespace ReBuzz.Studio.Views.Device
{
    internal static class DeviceExplain
    {
        public static string How(ManifestParameter p) => p?.How ?? "";

        public static string Sound(ManifestParameter p) => p?.Sound ?? "";

        /// <summary>The unit a manifest entry's numbers are in ("" for a count, a choice or a unit the machine's own text carries).</summary>
        public static string Unit(ManifestParameter p) => p == null ? "" : p.Mapping.Kind switch
        {
            MappingKind.Freq => "Hz",
            MappingKind.Time => "s",
            MappingKind.Db => "dB",
            MappingKind.Percent or MappingKind.Bipolar => "%",
            MappingKind.Ratio => ":1",
            MappingKind.Enum or MappingKind.Switch => "",
            _ => p.Mapping.Unit ?? "",
        };
    }

    /// <summary>
    /// "Applies when" in the Device panel (UX47, A-056 and UX13): a Neo machine's generated <c>ParamRules</c> (Params.def's `when` lines) says whether a
    /// global parameter does anything with the others as they are. The panel dims the control of one that doesn't (it stays editable) and its tooltip
    /// says when it applies. Found by reflection in the machine's own assembly: the panel knows no machine.
    /// </summary>
    internal sealed class DeviceRules
    {
        static readonly Dictionary<Type, DeviceRules> known = new();
        static readonly DeviceRules None = new DeviceRules(null, null);

        readonly Func<int, Func<int, int>, bool> applies;
        readonly Func<int, string> when;

        DeviceRules(Func<int, Func<int, int>, bool> applies, Func<int, string> when)
        {
            this.applies = applies;
            this.when = when;
        }

        /// <summary>The rules of a machine; the empty set (everything applies) for a machine without them.</summary>
        public static DeviceRules Of(IMachine machine)
        {
            var type = (machine as MachineCore)?.ManagedMachine?.GetType();
            if (type == null) return None;
            lock (known)
            {
                if (known.TryGetValue(type, out var r)) return r;
                return known[type] = Find(type);
            }
        }

        static DeviceRules Find(Type machineType)
        {
            try
            {
                var rules = machineType.Assembly.GetTypes().Where(t => t.Name == "ParamRules" && t.IsAbstract && t.IsSealed).ToList();
                var type = rules.FirstOrDefault(t => t.Namespace == machineType.Namespace) ?? (rules.Count == 1 ? rules[0] : null);
                var a = type?.GetMethod("Applies", BindingFlags.Public | BindingFlags.Static);
                if (a == null) return None;
                var w = type.GetMethod("When", BindingFlags.Public | BindingFlags.Static);
                return new DeviceRules(
                    (Func<int, Func<int, int>, bool>)Delegate.CreateDelegate(typeof(Func<int, Func<int, int>, bool>), a),
                    w == null ? null : (Func<int, string>)Delegate.CreateDelegate(typeof(Func<int, string>), w));
            }
            catch (Exception) { return None; }
        }

        /// <summary>The machine has rules (a control dims only then).</summary>
        public bool Any => applies != null;

        static int? Index(DeviceParam p) =>
            p.Parameter?.Group is { Type: ParameterGroupType.Global } && !p.IsTrack && !p.IsInput ? p.Parameter.IndexInGroup : null;

        /// <summary>Whether a parameter does anything with the others as they are now (true without rules, for a track or an input parameter).</summary>
        public bool Applies(DeviceParam p)
        {
            if (applies == null || Index(p) is not int index) return true;
            var globals = p.Parameter.Group.Parameters;
            int Raw(int i)
            {
                try { return i >= 0 && i < globals.Count ? globals[i].GetValue(0) : 0; }
                catch (Exception) { return 0; }
            }
            try { return applies(index, Raw); }
            catch (Exception) { return true; }
        }

        /// <summary>When a parameter applies, in words ("Applies when Type is SVF LP"); null when always.</summary>
        public string When(DeviceParam p) => when != null && Index(p) is int index ? when(index) : null;
    }
}
