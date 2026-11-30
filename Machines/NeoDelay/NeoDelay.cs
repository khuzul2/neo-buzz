#nullable disable
// Neo Delay (docs/specs/machines.md §5): a tempo-synced stereo, ping-pong and cross delay with
// filters, saturation, a little wow and ducking in its loop, which can't run away
// (docs/specs/mcp-server.md §12.5). DSP
// in Engine/, parameters generated from Params.def, editor in NeoDelayEditor.cs.

using System;
using System.Collections.Generic;
using Buzz.MachineInterface;
using BuzzGUI.Common;
using BuzzGUI.Interfaces;
using NeoBuzz.Dsp;
using NeoBuzz.Machine;

namespace NeoBuzz.Delay
{
    [MachineDecl(Name = "Neo Delay", ShortName = "Delay", Author = "neo-buzz", MinTracks = 0, MaxTracks = TapBank.MaxTaps, InputCount = 1, OutputCount = 1)]
    public partial class NeoDelayMachine : NeoMachineBase, IBuzzMachine
    {
        readonly float[] left = new float[DelayEngine.MaxBlock], right = new float[DelayEngine.MaxBlock];
        int rate;

        public NeoDelayMachine(IBuzzMachineHost host) : base(host, Params.Table)
        {
            Engine = new DelayEngine(Values);
            rate = SampleRate;
            Engine.SetSampleRate(rate);
        }

        internal DelayEngine Engine { get; }

        internal override StateMigrations Migrations => DelayEngine.Migrations;

        /// <summary>A tap's parameter set by ReBuzz's tick (the generated track parameters): the tap is the track.</summary>
        void OnTapParameter(int index, int track, int value)
        {
            if ((uint)track < TapBank.MaxTaps) Engine.Taps.Values(track).Set(index, value);
        }

        IParameter[] tapParameters;

        // Each block, every live track's tap values are read from the machine (8 tracks x 8 values: cheap), not taken from the host's
        // per-parameter change list, which keeps only one track's change when several tracks change the same parameter in one tick.
        void ReadTaps()
        {
            var machine = host?.Machine;
            if (machine == null) return;   // not hosted (tests): the engine's own taps stand
            int tracks = 0;
            try
            {
                tracks = Math.Clamp(machine.TrackCount, 0, TapBank.MaxTaps);
                if (tracks > 0)
                {
                    if (tapParameters == null)
                    {
                        var list = new List<IParameter>();
                        foreach (var p in machine.ParameterGroups[2].Parameters) list.Add(p);
                        tapParameters = list.ToArray();
                    }
                    for (int t = 0; t < tracks; t++)
                    {
                        var values = Engine.Taps.Values(t);
                        for (int k = 0; k < tapParameters.Length && k < TapP.Count; k++)
                            values.Set(k, tapParameters[k].GetValue(t));
                    }
                }
            }
            catch (Exception)
            {
                tracks = Engine.Taps.Count;
            }
            Engine.Taps.SetCount(tracks);
        }

        public bool Work(Sample[] output, Sample[] input, int n, WorkModes mode)
        {
            if (SampleRate != rate)
            {
                rate = SampleRate;
                Engine.SetSampleRate(rate);
            }
            n = Math.Min(n, DelayEngine.MaxBlock);
            Engine.Tempo = BeatsPerMinute;
            ReadTaps();
            bool hasInput = (mode & WorkModes.WM_READ) != 0 && input != null && HasSignal(input, n);
            if (hasInput) Split(input, left, right, n);
            else
            {
                // The echoes ring on until the lines have been silent for longer than the longest delay.
                if (Engine.Idle) return false;
                Array.Clear(left, 0, n);
                Array.Clear(right, 0, n);
            }
            Engine.Process(left, right, n);
            bool sound = Join(left, right, output, n);
            return sound || hasInput;
        }

        /// <summary>No latency: the dry signal is never delayed.</summary>
        public int GetLatency() => Engine.Latency;

        public IEnumerable<IMenuItem> Commands => new IMenuItem[]
        {
            new MenuItemVM
            {
                Text = "About Neo Delay...",
                Command = new SimpleCommand
                {
                    CanExecuteDelegate = _ => true,
                    ExecuteDelegate = _ => NeoBuzz.Machine.NeoAbout.Show(
                        "Neo Delay — a stereo, ping-pong and cross delay, its time free or synced to the song " +
                        "(straight, dotted, triplet), with a low cut, a high cut and tape saturation in the loop, a little " +
                        "wow, ducking by the input, width and mix. Feedback reaches ±99 % and the line can't run away. " +
                        "At Mix 0 % it passes the input bit for bit.\n\n" +
                        "Part of neo-buzz (docs/specs/machines.md).", "Neo Delay"),
                },
            },
        };
    }

#if AVALONIA   // fork: the editor: Avalonia in the studio (studio-mvp.md S1); none headless
    [MachineGUIFactoryDecl(PreferWindowedGUI = true, IsGUIResizable = false, UseThemeStyles = false)]
    public class MachineGUIFactory : IMachineGUIFactory
    {
        public IMachineGUI CreateGUI(IMachineGUIHost host) => new NeoDelayEditor();
    }
#endif
}
