#nullable disable
// Neo Mutate (docs/specs/neo-mutate.md): a looping melody that changes bit by bit, on note wires. Sends notes out to any machine with a note input
// at sample-exact offsets synced to the song clock; makes no audio itself. Mirrors Neo Pulse (Machines/NeoPulse/NeoPulse.cs).

using System;
using System.Collections.Generic;
using System.Globalization;
using Buzz.MachineInterface;
using BuzzGUI.Common;
using BuzzGUI.Interfaces;
using NeoBuzz.Dsp;
using NeoBuzz.Machine;

namespace NeoBuzz.Mutate
{
    /// <summary>Saved with the song: the stored loop (the seed it belongs to, the register and the random generator's state as hex). Copy on write: a new object for each change.</summary>
    public class NeoMutateState
    {
        public int Seed { get; set; } = 1;
        public int Register { get; set; }
        public string Rng { get; set; } = "";
    }

    [MachineDecl(Name = "Neo Mutate", ShortName = "Mutate", Author = "neo-buzz", MaxTracks = 0, InputCount = 0, OutputCount = 1)]
    public partial class NeoMutateMachine : NeoMachineBase, IBuzzMachine, INoteCapable
    {
        readonly MutateEngine engine;
        INoteEmitter emitter;
        int rate;
        volatile bool stopRequested;
        NeoMutateState state;

        public NeoMutateMachine(IBuzzMachineHost host) : base(host, Params.Table)
        {
            engine = new MutateEngine(Values);
        }

        internal MutateEngine Engine => engine;

        // Note wires (docs/specs/note-wires.md): a melody generator (notes out only).
        bool INoteCapable.AcceptsNotes => false;
        bool INoteCapable.SendsNotes => true;

        static string Hex(ulong v) => v.ToString("X16", CultureInfo.InvariantCulture);

        /// <summary>The stored loop, as the song keeps it.</summary>
        public NeoMutateState MachineState
        {
            get
            {
                var s = engine.Stored;
                var cur = state;
                if (cur != null && cur.Seed == s.Seed && cur.Register == s.Register && cur.Rng == Hex(s.Rng)) return cur;
                return state = new NeoMutateState { Seed = s.Seed, Register = s.Register, Rng = Hex(s.Rng) };
            }
            set
            {
                state = value;
                if (value == null || value.Seed < 1) return;
                if (ulong.TryParse(value.Rng, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong g))
                    engine.LoadStored(new MutateStored { Seed = value.Seed, Register = value.Register, Rng = g });
            }
        }

        /// <summary>The editor's Keep: the loop as it plays now becomes the stored loop (UI thread; the editor wraps it in one undo step).</summary>
        internal void KeepNow()
        {
            var w = engine.Working;
            MachineState = new NeoMutateState { Seed = w.Seed, Register = w.Register, Rng = Hex(w.Rng) };
        }

        /// <summary>The Panic command: release every active note immediately.</summary>
        public void Panic() => engine.RequestPanic();

        /// <summary>ReBuzz: stop. The held note ends at the next block.</summary>
        public void Stop() => stopRequested = true;

        /// <summary>Offline render: starts from nothing, as a new machine does.</summary>
        public void ResetForRender()
        {
            stopRequested = false;
            engine.Restart();
            ResetTransport();
        }

        public bool Work(Sample[] output, int n, WorkModes mode)
        {
            Array.Clear(output, 0, n);
            if (SampleRate != rate)
            {
                rate = SampleRate;
                engine.SetSampleRate(rate);
            }
            emitter ??= host.Machine as INoteEmitter;
            if (stopRequested) { stopRequested = false; engine.RequestPanic(); }

            var block = new MutateBlock { Samples = n };
            ReadClock(ref block);
            engine.Process(in block);

            if (emitter != null)
            {
                var o = engine.Out;
                for (int i = 0; i < engine.OutCount; i++)
                {
                    ref var e = ref o[i];
                    if (e.Offset >= n) continue;
                    emitter.EmitNote(new NoteMessage
                    {
                        Offset = e.Offset,
                        Kind = (NoteMessageKind)e.Kind,
                        Channel = e.Channel,
                        Data1 = e.Data1,
                        Data2 = e.Data2,
                    });
                }
            }
            return false;
        }

        void ReadClock(ref MutateBlock block)
        {
            var mi = host?.MasterInfo;
            if (mi == null) return;
            int spt = Math.Max(1, mi.SamplesPerTick), tpb = Math.Max(1, mi.TicksPerBeat);
            block.SamplesPerBeat = (double)spt * tpb;
            try
            {
                var buzz = host.Machine?.Graph?.Buzz;
                if (buzz != null && buzz.Playing)
                {
                    block.Playing = true;
                    block.Beat = (buzz.Song.PlayPosition + mi.PosInTick / (double)spt) / tpb;
                }
            }
            catch (Exception)
            {
                block.Playing = false;
            }
        }

        public IEnumerable<IMenuItem> Commands => new IMenuItem[]
        {
            new MenuItemVM
            {
                Text = "Panic: release every note",
                Command = new SimpleCommand { CanExecuteDelegate = _ => true, ExecuteDelegate = _ => Panic() },
            },
            new MenuItemVM
            {
                Text = "About Neo Mutate...",
                Command = new SimpleCommand
                {
                    CanExecuteDelegate = _ => true,
                    ExecuteDelegate = _ => NeoAbout.Show(
                        "Neo Mutate — a looping melody that changes bit by bit, on note wires. A 16-bit shift register of 2 to 16 steps turns once a step and the bit that leaves " +
                        "the end comes back flipped with the probability Change (0 % locks the loop, 100 % inverts it every pass). The register sets the pitch (over 1 to 4 octaves " +
                        "of a key and scale), whether a step plays (Density) and the velocity (Accent). Mutate, Reset, Write 1, Write 0 and Keep act on it, Lock freezes it, " +
                        "and a seed makes every play identical. Steps follow the song's tempo or run in milliseconds. Makes no audio itself.\n\n" +
                        "Part of neo-buzz (docs/specs/neo-mutate.md).", "Neo Mutate"),
                },
            },
        };
    }

#if AVALONIA   // fork: the editor: Avalonia in the studio (studio-mvp.md S1); none headless
    [MachineGUIFactoryDecl(PreferWindowedGUI = true, IsGUIResizable = false, UseThemeStyles = false)]
    public class MachineGUIFactory : IMachineGUIFactory
    {
        public IMachineGUI CreateGUI(IMachineGUIHost host) => new NeoMutateEditor();
    }
#endif
}
