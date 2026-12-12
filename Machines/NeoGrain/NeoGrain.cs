#nullable disable
// Neo Grain (docs/specs/neo-grain.md): a granular synth. A generator that plays by notes (16 tracks of Note and Velocity, MIDI, note wires): each note
// is a cloud of grains cut from a built-in source or a wave of the song. DSP in Engine/, the song's wave in through GrainWaveSource.cs, parameters
// generated from Params.def, editor in NeoGrainEditor.cs. It declares one audio input (docs/sdk/inputs.md): with Grains from = Live the audio wired in is
// recorded into a rolling four-second buffer the grains are cut from (with Freeze, Mix and Amount); with Wave (the default) the input is ignored. The audio of
// an audio clip as a source comes later (a machine has no way to read a clip's audio).

using System;
using System.Collections.Generic;
using Buzz.MachineInterface;
using BuzzGUI.Common;
using BuzzGUI.Interfaces;
using NeoBuzz.Dsp;
using NeoBuzz.Machine;

namespace NeoBuzz.Grain
{
    [MachineDecl(Name = "Neo Grain", ShortName = "Grain", Author = "neo-buzz", MaxTracks = 16, InputCount = 1, OutputCount = 1, Generator = true)]
    public partial class NeoGrainMachine : NeoSynthBase, IBuzzMachine, IDisposable
    {
        readonly float[] left = new float[GrainEngine.MaxBlock], right = new float[GrainEngine.MaxBlock];
        int rate;

        public NeoGrainMachine(IBuzzMachineHost host) : base(host, Params.Table, Params.Tracks)
        {
            Engine = new GrainEngine(Values);
            Waves = new GrainWaveSource(() => Wavetable, WantedSlot, w => Engine.SetWave(w));
        }

        internal GrainEngine Engine { get; private set; }
        internal GrainWaveSource Waves { get; }

        /// <summary>The wave slot the cloud reads (1 to 200) when Source is Song wave, else 0.</summary>
        int WantedSlot() => GrainWaveSource.SlotFor(HostValue(P.Source, out int source) ? source : Raw(P.Source), HostValue(P.Wave, out int wave) ? wave : Raw(P.Wave));

        IParameter[] hostParams;

        /// <summary>
        /// A parameter as the host holds it: a value set (param_set, automation) reaches the engine's Values at the next tick, the host at once, so a render
        /// waiting on Busy reads in the wave it has just been given (as Neo Sampler does for its zones). Off the audio thread (the scans); false where there is no host.
        /// </summary>
        bool HostValue(int index, out int value)
        {
            value = 0;
            try
            {
                var ps = hostParams ??= HostParameters();
                if (ps == null) return false;
                value = ps[index].GetValue(0);
                return true;
            }
            catch (Exception) { return false; }
        }

        IParameter[] HostParameters()
        {
            var groups = host?.Machine?.ParameterGroups;
            if (groups == null || groups.Count < 2) return null;
            var globals = groups[1].Parameters;
            if (globals.Count <= P.Wave || globals[P.Source].Name != "Source" || globals[P.Wave].Name != "Wave") return null;
            var found = new IParameter[P.Wave + 1];
            for (int i = 0; i < found.Length; i++) found[i] = globals[i];
            return found;
        }

        int Raw(int index) => Values[index];

        internal override void Restart()
        {
            var wave = Engine?.SongWave;
            Engine = new GrainEngine(Values);
            if (Raw(P.Source) == 3 && wave != null) Engine.SetWave(wave);
            rate = 0;
        }

        /// <summary>The song's wavetable (null before the machine is in a song).</summary>
        internal IWavetable Wavetable
        {
            get
            {
                try { return host?.Machine?.Graph?.Buzz?.Song?.Wavetable; }
                catch (Exception) { return null; }
            }
        }

        /// <summary>
        /// Agent server (mcp-server.md §3.5): true while the song's wave is being copied in. Renders ask first (on the song's thread, where reading the wave
        /// is safe), and asking copies it at once, so a render starts with the wave.
        /// </summary>
        public bool Busy => Waves.Synchronise();

        internal override StateMigrations Migrations => GrainState.Chain;

        public string GetChannelName(bool input, int index) => input ? "Audio" : "Output";

        internal override bool Render(float[] left, float[] right, int n) => Engine.Process(left, right, n);

        public bool Work(IList<Sample[]> output, IList<Sample[]> input, int n, WorkModes mode)
        {
            var o = output[0];
            var inp = input != null && input.Count > 0 ? input[0] : null;     // null: nothing is wired in
            if (SampleRate != rate)
            {
                rate = SampleRate;
                Engine.SetSampleRate(rate);
            }
            // Under the audio lock: the song's wave cannot change while it is copied in.
            Waves.Pump(GrainWaveSource.FramesPerBlock);
            Engine.Playing = IsPlaying();
            BeginBlock(Engine, true);
            n = Math.Min(n, GrainEngine.MaxBlock);
            bool live = Engine.WantsInput();
            if (live && inp != null) Split(inp, left, right, n);
            else
            {
                Array.Clear(left, 0, n);
                Array.Clear(right, 0, n);
            }
            bool sounding = ProcessBlock(Engine, left, right, n);
            if (!sounding && !(live && inp != null)) return false;      // the dry passes with an input wired
            return Join(left, right, o, n);
        }

        /// <summary>The transport runs (the Drone plays only then); read every block, as the stop edge is.</summary>
        bool IsPlaying()
        {
            try { return host?.Machine?.Graph?.Buzz?.Playing ?? false; }
            catch (Exception) { return false; }
        }

        public void Dispose() => Waves.Dispose();

        public IEnumerable<IMenuItem> Commands => new IMenuItem[]
        {
            new MenuItemVM
            {
                Text = "About Neo Grain...",
                Command = new SimpleCommand
                {
                    CanExecuteDelegate = _ => true,
                    ExecuteDelegate = _ => NeoBuzz.Machine.NeoAbout.Show(
                        "Neo Grain — a granular synth: each note is a cloud of up to 128 grains in all, 5 to 500 ms long, started 1 to 200 a second from a place in a " +
                        "built-in chord, bells or noise, or a wave of your song, with a random spread of position, pitch and pan, reversed grains, three windows " +
                        "and phase alignment that keeps a tonal source in tune; an ADSR, a Drone switch, 16 voices. With Grains from set to Live the audio wired into it is " +
                        "recorded into a four-second buffer the grains are cut from, with Freeze, Mix and Amount.\n\n" +
                        "Part of neo-buzz (docs/specs/neo-grain.md).", "Neo Grain"),
                },
            },
        };
    }

#if AVALONIA   // the editor: Avalonia in the studio (studio-mvp.md S1); none headless
    [MachineGUIFactoryDecl(PreferWindowedGUI = true, IsGUIResizable = false, UseThemeStyles = false)]
    public class MachineGUIFactory : IMachineGUIFactory
    {
        public IMachineGUI CreateGUI(IMachineGUIHost host) => new NeoGrainEditor();
    }
#endif
}
