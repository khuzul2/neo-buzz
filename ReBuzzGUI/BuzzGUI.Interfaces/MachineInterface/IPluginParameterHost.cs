#nullable enable
// Fork (AUD3-05, User Decision #3): what the studio's Detail ▸ Device view asks of a plug-in host machine
// (Neo Plug and Neo Plug FX): the scanned VST3/CLAP plug-ins it can load when empty, every native parameter
// of the loaded plug-in (even hundreds beyond the 64 automatable slots), live normalized value editing and
// auditioning, and 1-click remapping of any native parameter into Slot 1..64 while keeping the 64-slot .nbl
// state format unchanged. UI thread only; never called on the audio thread.

using System;
using System.Collections.Generic;

namespace Buzz.MachineInterface
{
    /// <summary>One native parameter reported by a hosted VST3 or CLAP plug-in.</summary>
    public readonly struct PluginParameterEntry : IEquatable<PluginParameterEntry>
    {
        public PluginParameterEntry(
            uint id,
            int index,
            string name,
            string group,
            string units,
            string valueText,
            double normalizedValue,
            double defaultNormalizedValue,
            int steps,
            bool isAutomatable,
            bool isReadOnly,
            int boundSlot)
        {
            Id = id;
            Index = index;
            Name = name ?? "";
            Group = group ?? "";
            Units = units ?? "";
            ValueText = valueText ?? "";
            NormalizedValue = normalizedValue;
            DefaultNormalizedValue = defaultNormalizedValue;
            Steps = steps;
            IsAutomatable = isAutomatable;
            IsReadOnly = isReadOnly;
            BoundSlot = boundSlot;
        }

        /// <summary>The plug-in's stable parameter identifier (stored in PlugState.SlotIds when bound).</summary>
        public uint Id { get; }

        /// <summary>Zero-based index in the plug-in's native parameter list (0 .. ParameterCount - 1).</summary>
        public int Index { get; }

        /// <summary>The parameter's display title from the plug-in.</summary>
        public string Name { get; }

        /// <summary>Optional module or group path reported by the plug-in (empty when none).</summary>
        public string Group { get; }

        /// <summary>Optional unit label reported by the plug-in (empty when none).</summary>
        public string Units { get; }

        /// <summary>The formatted text of the current value as the plug-in describes it.</summary>
        public string ValueText { get; }

        /// <summary>Current normalized value in [0, 1].</summary>
        public double NormalizedValue { get; }

        /// <summary>Default normalized value in [0, 1].</summary>
        public double DefaultNormalizedValue { get; }

        /// <summary>Discrete step count (> 0 for stepped parameters, 0 for continuous).</summary>
        public int Steps { get; }

        /// <summary>Whether the plug-in marks this parameter automatable.</summary>
        public bool IsAutomatable { get; }

        /// <summary>Whether the plug-in marks this parameter read-only.</summary>
        public bool IsReadOnly { get; }

        /// <summary>Bound slot index (0 .. SlotCount - 1), or -1 when not bound to a slot.</summary>
        public int BoundSlot { get; }

        public bool Equals(PluginParameterEntry other) =>
            Id == other.Id && Index == other.Index && Name == other.Name && Group == other.Group && Units == other.Units
            && ValueText == other.ValueText && NormalizedValue.Equals(other.NormalizedValue)
            && DefaultNormalizedValue.Equals(other.DefaultNormalizedValue) && Steps == other.Steps
            && IsAutomatable == other.IsAutomatable && IsReadOnly == other.IsReadOnly && BoundSlot == other.BoundSlot;

        public override bool Equals(object? obj) => obj is PluginParameterEntry e && Equals(e);

        public override int GetHashCode() => HashCode.Combine(Id, Index, BoundSlot, NormalizedValue);
    }

    /// <summary>
    /// Implemented by Neo Plug and Neo Plug FX so Detail ▸ Device can offer an interactive searchable plug-in picker
    /// when empty, browse and edit all native plug-in parameters (beyond Slot 64), and bind any parameter to Slot 1..64.
    /// </summary>
    public interface IPluginParameterHost
    {
        /// <summary>True for an effect host (Neo Plug FX), false for an instrument host (Neo Plug).</summary>
        bool IsEffectHost { get; }

        /// <summary>Whether a plug-in is currently open in this machine.</summary>
        bool HasLoadedPlugin { get; }

        /// <summary>Display name of the loaded (or missing) plug-in, or empty when nothing is loaded.</summary>
        string LoadedPluginDisplay { get; }

        /// <summary>Number of automatable host slots (64 on Neo Plug / Neo Plug FX).</summary>
        int SlotCount { get; }

        /// <summary>Total number of native parameters on the loaded plug-in (0 when none is open).</summary>
        int ParameterCount { get; }

        /// <summary>Scanned compatible plug-ins ("Vendor/Name (VST3)", "Vendor/Name (CLAP)") sorted by name.</summary>
        IReadOnlyList<string> GetAvailablePlugins();

        /// <summary>Starts a plug-in library rescan in the background.</summary>
        void RescanPlugins();

        /// <summary>Loads the scanned plug-in matching <paramref name="display"/>. Returns true when loaded.</summary>
        bool ChoosePlugin(string display);

        /// <summary>Captures an opaque snapshot of the host's current plug-in state (including empty state) for Undo/Redo.</summary>
        object CapturePluginState();

        /// <summary>Restores a snapshot previously returned by <see cref="CapturePluginState"/>.</summary>
        void RestorePluginState(object state);

        /// <summary>All native parameters of the loaded plug-in, in native index order.</summary>
        IReadOnlyList<PluginParameterEntry> GetParameters();

        /// <summary>Reads the current normalized [0, 1] value of native parameter <paramref name="parameterId"/>.</summary>
        double GetParameterNormalized(uint parameterId);

        /// <summary>Sets native parameter <paramref name="parameterId"/> to <paramref name="normalizedValue"/> in [0, 1] live.</summary>
        void SetParameterNormalized(uint parameterId, double normalizedValue);

        /// <summary>Formats <paramref name="normalizedValue"/> in [0, 1] using the plug-in's own value formatter.</summary>
        string DescribeParameter(uint parameterId, double normalizedValue);

        /// <summary>Binds native parameter <paramref name="parameterId"/> into <paramref name="slotIndex"/> (0 .. SlotCount - 1).</summary>
        bool BindParameterToSlot(uint parameterId, int slotIndex);

        /// <summary>Frees <paramref name="slotIndex"/> (0 .. SlotCount - 1) so no plug-in parameter is bound to it.</summary>
        bool UnbindSlot(int slotIndex);
    }
}
