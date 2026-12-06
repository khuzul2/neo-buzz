#nullable disable
// Neo Verb (docs/specs/machines.md §5): the reverb machine. DSP in Engine/, parameters generated
// from Params.def, editor in NeoVerbEditor.cs.

using System;
using System.Collections.Generic;
using Buzz.MachineInterface;
using BuzzGUI.Common;
using BuzzGUI.Interfaces;
using NeoBuzz.Dsp;
using NeoBuzz.Machine;

namespace NeoBuzz.Verb
{
    [MachineDecl(Name = "Neo Verb", ShortName = "Verb", Author = "neo-buzz", MaxTracks = 0, InputCount = 1, OutputCount = 1)]
    public partial class NeoVerbMachine : NeoMachineBase, IBuzzMachine
    {
        // State version 1 (SYN1c, tempo sync): see VerbMigrations.
        internal override StateMigrations Migrations => VerbMigrations.Chain;

        readonly float[] left = new float[VerbEngine.MaxBlock], right = new float[VerbEngine.MaxBlock];
        int rate;

        public NeoVerbMachine(IBuzzMachineHost host) : base(host, Params.Table)
        {
            Engine = new VerbEngine(Values);
        }

        internal VerbEngine Engine { get; }

        public bool Work(Sample[] output, Sample[] input, int n, WorkModes mode)
        {
            if (SampleRate != rate)
            {
                rate = SampleRate;
                Engine.SetSampleRate(rate);
            }
            Engine.Tempo = BeatsPerMinute;
            n = Math.Min(n, VerbEngine.MaxBlock);
            bool hasInput = (mode & WorkModes.WM_READ) != 0 && HasSignal(input, n);
            if (hasInput) Split(input, left, right, n);
            else
            {
                if (Engine.Idle) return false;   // quiet for longer than the pre-delay and the longest line: nothing more can come out
                Array.Clear(left, 0, n);
                Array.Clear(right, 0, n);
            }
            Engine.Process(left, right, n);
            bool sound = Join(left, right, output, n);
            Engine.NoteActivity(sound || hasInput, n);
            return sound || hasInput;
        }

        public IEnumerable<IMenuItem> Commands => new IMenuItem[]
        {
            new MenuItemVM
            {
                Text = "About Neo Verb...",
                Command = new SimpleCommand
                {
                    CanExecuteDelegate = _ => true,
                    ExecuteDelegate = _ => NeoBuzz.Machine.NeoAbout.Show(
                        "Neo Verb — algorithmic reverb: hall, room, chamber and plate on a 16-line feedback " +
                        "delay network with modulation, exact decay per band, freeze and shimmer.\n\n" +
                        "Part of neo-buzz (docs/specs/machines.md).", "Neo Verb"),
                },
            },
        };
    }

#if AVALONIA   // fork: the editor: Avalonia in the studio (studio-mvp.md S1); none headless
    [MachineGUIFactoryDecl(PreferWindowedGUI = true, IsGUIResizable = false, UseThemeStyles = false)]
    public class MachineGUIFactory : IMachineGUIFactory
    {
        public IMachineGUI CreateGUI(IMachineGUIHost host) => new NeoVerbEditor();
    }
#endif
}
