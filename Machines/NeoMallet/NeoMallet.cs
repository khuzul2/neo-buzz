#nullable disable
// Neo Mallet (docs/specs/neo-mallet.md): a modal synth for mallets, bars, bells and plucks. A generator that plays by notes (16 tracks
// of Note and Velocity, MIDI, note wires): each note strikes or plucks a body of up to 32 decaying modes. DSP in Engine/, parameters
// generated from Params.def, editor in NeoMalletEditor.cs. It declares one audio input (docs/sdk/inputs.md): with Source = Resonator the audio
// wired in rings one body for each held note (with Mix and Amount); with Source = Mallet (the default) the input is ignored.

using System;
using System.Collections.Generic;
using Buzz.MachineInterface;
using BuzzGUI.Common;
using BuzzGUI.Interfaces;
using NeoBuzz.Dsp;
using NeoBuzz.Machine;

namespace NeoBuzz.Mallet
{
    [MachineDecl(Name = "Neo Mallet", ShortName = "Mallet", Author = "neo-buzz", MaxTracks = 16, InputCount = 1, OutputCount = 1, Generator = true)]
    public partial class NeoMalletMachine : NeoSynthBase, IBuzzMachine
    {
        // State version 2 (SYN1c tempo sync, AI1b resonator): see MalletMigrations.
        internal override StateMigrations Migrations => MalletMigrations.Chain;

        readonly float[] left = new float[MalletEngine.MaxBlock], right = new float[MalletEngine.MaxBlock];
        int rate;

        public NeoMalletMachine(IBuzzMachineHost host) : base(host, Params.Table, Params.Tracks)
        {
            Engine = new MalletEngine(Values);
        }

        internal MalletEngine Engine { get; private set; }

        internal override void Restart()
        {
            Engine = new MalletEngine(Values);
            rate = 0;
        }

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
            Engine.Tempo = BeatsPerMinute;
            BeginBlock(Engine, true);
            n = Math.Min(n, MalletEngine.MaxBlock);
            bool resonator = Engine.WantsInput();
            if (resonator && inp != null) Split(inp, left, right, n);
            else
            {
                Array.Clear(left, 0, n);
                Array.Clear(right, 0, n);
            }
            bool sounding = ProcessBlock(Engine, left, right, n);
            if (!sounding && !(resonator && inp != null)) return false;      // the dry passes with an input wired
            return Join(left, right, o, n);
        }

        public IEnumerable<IMenuItem> Commands => new IMenuItem[]
        {
            new MenuItemVM
            {
                Text = "About Neo Mallet...",
                Command = new SimpleCommand
                {
                    CanExecuteDelegate = _ => true,
                    ExecuteDelegate = _ => NeoBuzz.Machine.NeoAbout.Show(
                        "Neo Mallet — a modal synth for mallets, bars, bells and plucks: up to 32 decaying modes a note, eleven bodies (bars, tube, bell, tine, " +
                        "stiff string, glass, plate, custom), a mallet whose hardness and strike position shape the attack, tremolo, release damping, " +
                        "16 voices. In Resonator mode the audio wired into it rings the same bodies, tuned to the notes you hold, with Mix and Amount.\n\n" +
                        "Part of neo-buzz (docs/specs/neo-mallet.md).", "Neo Mallet"),
                },
            },
        };
    }

#if AVALONIA   // the editor: Avalonia in the studio (studio-mvp.md S1); none headless
    [MachineGUIFactoryDecl(PreferWindowedGUI = true, IsGUIResizable = false, UseThemeStyles = false)]
    public class MachineGUIFactory : IMachineGUIFactory
    {
        public IMachineGUI CreateGUI(IMachineGUIHost host) => new NeoMalletEditor();
    }
#endif
}
