// The app's piano keyboard (Machines/NeoBuzz.ManifestEditor/Keyboard/MachineKeyboard.cs) under a plug-in's editor. The keyboard is the app's own source; what
// it asks the app for (the machine, how it takes notes, who shows a keyboard) is answered here, with the plug-in behind it: keys go to the engine through
// the edit ring, and the keys that sound come back in Shared.Notes.
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using BuzzGUI.Interfaces;
using NeoBuzz.Editor;
using ReBuzz.Core;
using ReBuzz.Core.Keyboards;

namespace NeoExport
{
    internal sealed unsafe class KeyboardHost
    {
        readonly EditorInstance owner;
        readonly byte[] was = new byte[128];
        int seen;
        public readonly MachineKeyboard View;
        public readonly MachineCore Machine;

        // The drum names of a kit are read by name from the machine (KeyNames, KeyShortNames): kept in the library.
        [DynamicDependency(DynamicallyAccessedMemberTypes.PublicProperties, typeof(NeoBuzz.Drums.NeoDrumsMachine))]
        [DynamicDependency(DynamicallyAccessedMemberTypes.PublicProperties, typeof(NeoBuzz.Sampler.NeoSamplerMachine))]
        public KeyboardHost(EditorInstance owner, object machine, string pluginId, NeoColor accent)
        {
            this.owner = owner;
            Machine = new MachineCore { Owner = owner, ManagedMachine = machine, DLL = new GearStub { Name = pluginId }, NoteMonitor = new NoteMonitor() };
            View = new MachineKeyboard(Machine, accent);
        }

        /// <summary>The keys that sound, to the keyboard's monitor.</summary>
        public void Tick()
        {
            var sh = owner.Sh;
            int seq = Volatile.Read(ref sh->NoteSeq);
            if (seq == seen) return;
            seen = seq;
            for (int k = 0; k < 128; k++)
            {
                byte v = sh->Notes[k];
                if (v == was[k]) continue;
                was[k] = v;
                Machine.NoteMonitor.Note(0, k, v);
            }
        }

        public void Release() => View.Release();
    }

    internal sealed class GearStub { public string Name; }
}

namespace ReBuzz.Core
{
    /// <summary>The machine as the keyboard sees it.</summary>
    internal class MachineCore
    {
        public NeoExport.EditorInstance Owner;
        public object ManagedMachine;
        public NeoExport.GearStub DLL;
        public NoteMonitor NoteMonitor;
        public ISong Graph => null;
        public int TrackCount => 1;
    }

    internal sealed class ReBuzzCore : NeoExport.BuzzStub { }
}

namespace ReBuzz.Agent
{
    internal sealed class ManifestStub { public NotesStub Notes = null; }
    internal sealed class NotesStub { public Dictionary<string, int> Map = null; }
    internal static class SongModel { public static ManifestStub Manifest(NeoExport.GearStub gear) => null; }
}

namespace ReBuzz.Core.Keyboards
{
    internal enum KeyboardInput { None, Midi, Tracks }

    internal sealed class KeyboardRoute
    {
        public static KeyboardRoute For(MachineCore machine) => new KeyboardRoute();
        public bool Shows => true;
        public KeyboardInput Input => KeyboardInput.Midi;
        public int Offset => 0;
        public int Lowest => 0;
        public int Highest => 127;
        public string Description => "Plays the plug-in. Notes from the host light up here too.";
        public bool Plays(int written) => written >= 0 && written <= 127;
    }

    internal sealed class KeyboardPlayer
    {
        readonly MachineCore machine;
        readonly Dictionary<int, int> held = new Dictionary<int, int>();
        public KeyboardPlayer(MachineCore machine) => this.machine = machine;
        public KeyboardRoute Route { get; } = new KeyboardRoute();
        public IReadOnlyCollection<int> Keys => held.Keys;
        public bool IsHeld(int key) => held.ContainsKey(key);
        public int VelocityOf(int key) => held.GetValueOrDefault(key);

        public bool On(int key, int velocity)
        {
            if (!Route.Plays(key) || held.ContainsKey(key)) return false;
            held[key] = Math.Clamp(velocity, 1, 127);
            machine.Owner.PostNote(true, key, held[key]);
            return true;
        }

        public void Off(int key) { if (held.Remove(key)) machine.Owner.PostNote(false, key, 0); }

        public void AllOff()
        {
            foreach (int key in held.Keys) machine.Owner.PostNote(false, key, 0);
            held.Clear();
        }
    }

    /// <summary>Shown or hidden, per plug-in, while the host runs.</summary>
    internal static class KeyboardSettings
    {
        static readonly HashSet<string> hidden = new HashSet<string>();
        public static event Action<string> Changed;
        public static bool Shown(NeoExport.GearStub gear) => gear == null || !hidden.Contains(gear.Name);

        public static void Set(NeoExport.GearStub gear, bool shown)
        {
            if (shown) hidden.Remove(gear.Name); else hidden.Add(gear.Name);
            Changed?.Invoke(gear.Name);
        }
    }
}
