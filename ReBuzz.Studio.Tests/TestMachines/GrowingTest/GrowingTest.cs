// Fork (docs/specs/machines.md, "how to append a parameter safely"): a generator with tracks in two versions that have the same name.
// Version 1 (GrowingTest/V1) has the parameters songs were saved with; version 2 (GrowingTest/V2, built with GROWN) appends one global
// and one track parameter to the end of each list. The tests save a song with version 1 and open it with version 2.
//
//   globals: Gain 0..1000, Bias 0..1000, Mode 0..4 (a byte), [Spare 0..1000, version 2]
//   tracks:  Level 0..1000, Shift 0..200 (a byte), [Extra 0..1000, version 2]
//
// It plays a constant a block: left is Gain/1000 + Bias/1e6 + the sum of each track's Level/1000 times (track + 1); right is Mode/10 + the sum of
// each track's Shift/1000 times (track + 1). The appended parameters are held and make no sound, so a song that does not set them renders as
// it did. Built into the tests' Gear/Generators (version 1) and Gear/Growing2 (version 2, not scanned) as "Growing Test.NET.dll"; not shipped.

using Buzz.MachineInterface;
using BuzzGUI.Interfaces;

namespace ReBuzz.Studio.Tests.TestMachines
{
    [MachineDecl(Name = "Growing Test", ShortName = "Grow", Author = "neo-buzz", MaxTracks = 4, InputCount = 0, OutputCount = 1)]
    public class GrowingTestMachine : IBuzzMachine
    {
        const int Tracks = 4;
        int gain = 500, bias = 100, mode;
        readonly int[] level = new int[Tracks], shift = new int[Tracks];

        public GrowingTestMachine(IBuzzMachineHost host)
        {
        }

        [ParameterDecl(Name = "Gain", MinValue = 0, MaxValue = 1000, DefValue = 500)]
        public int Gain { get => gain; set => gain = value; }

        [ParameterDecl(Name = "Bias", MinValue = 0, MaxValue = 1000, DefValue = 100)]
        public int Bias { get => bias; set => bias = value; }

        [ParameterDecl(Name = "Mode", MinValue = 0, MaxValue = 4, DefValue = 0)]
        public int Mode { get => mode; set => mode = value; }

#if GROWN
        /// <summary>Held for the tests to read.</summary>
        [ParameterDecl(Name = "Spare", MinValue = 0, MaxValue = 1000, DefValue = 7)]
        public int Spare { get; set; } = 7;
#endif

        [ParameterDecl(Name = "Level", MinValue = 0, MaxValue = 1000, DefValue = 0)]
        public void SetLevel(int value, int track)
        {
            if ((uint)track < Tracks) level[track] = value;
        }

        [ParameterDecl(Name = "Shift", MinValue = 0, MaxValue = 200, DefValue = 0)]
        public void SetShift(int value, int track)
        {
            if ((uint)track < Tracks) shift[track] = value;
        }

#if GROWN
        readonly int[] extra = new int[Tracks];

        /// <summary>Held for the tests to read.</summary>
        [ParameterDecl(Name = "Extra", MinValue = 0, MaxValue = 1000, DefValue = 11)]
        public void SetExtra(int value, int track)
        {
            if ((uint)track < Tracks) extra[track] = value;
        }
#endif

        public bool Work(Sample[] output, int n, WorkModes mode)
        {
            float l = gain / 1000f + bias / 1e6f, r = this.mode / 10f;
            for (int t = 0; t < Tracks; t++)
            {
                l += level[t] / 1000f * (t + 1);
                r += shift[t] / 1000f * (t + 1);
            }
            for (int i = 0; i < n; i++) output[i] = new Sample(l, r);
            return true;
        }

        public void Stop()
        {
        }
    }
}
