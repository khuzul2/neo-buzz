#nullable disable
// Neo Harmony (docs/specs/neo-harmony.md): live vocal harmonies, one to four voices in key or on the chords of the note input. DSP in Engine/ (the shared
// pitch tracker, HarmonyBank in NeoBuzz.Dsp, the control stage), parameters generated from Params.def, editor in NeoHarmonyEditor.cs. The latency is the
// range's (10 or 28 ms), reported to the app; machine_readings gets the sung note, the voices' notes, the voiced flag, the held notes and the latency.

using System;
using System.Collections.Generic;
using Buzz.MachineInterface;
using BuzzGUI.Common;
using BuzzGUI.Interfaces;
using NeoBuzz.Machine;

namespace NeoBuzz.Harmony
{
    [MachineDecl(Name = "Neo Harmony", ShortName = "Harmony", Author = "neo-buzz", MaxTracks = 0, InputCount = 1, OutputCount = 1)]
    public partial class NeoHarmonyMachine : NeoMachineBase, IBuzzMachine, INoteCapable, INoteReceiver
    {
        readonly float[] left = new float[HarmonyEngine.MaxBlock], right = new float[HarmonyEngine.MaxBlock];
        int rate;
        int quietBlocks;

        public NeoHarmonyMachine(IBuzzMachineHost host) : base(host, Params.Table)
        {
            Engine = new HarmonyEngine(Values);
            rate = SampleRate;
            Engine.SetSampleRate(rate);
        }

        internal HarmonyEngine Engine { get; }

        public bool Work(Sample[] output, Sample[] input, int n, WorkModes mode)
        {
            if (SampleRate != rate)
            {
                rate = SampleRate;
                Engine.SetSampleRate(rate);
            }
            bool hasInput = (mode & WorkModes.WM_READ) != 0 && input != null && HasSignal(input, n);
            if (!hasInput)
            {
                // The delayed audio rings out for the latency after the input stops, then the machine rests.
                if (quietBlocks > 8 + Engine.Latency / Math.Max(1, n)) return false;
                quietBlocks++;
                Array.Clear(left, 0, n);
                Array.Clear(right, 0, n);
            }
            else
            {
                quietBlocks = 0;
                Split(input, left, right, n);
            }
            if (n > HarmonyEngine.MaxBlock) throw new InvalidOperationException("block larger than 256");
            Engine.Process(left, right, n);
            return Join(left, right, output, n) || hasInput;
        }

        public int GetLatency() => Engine.Latency;

        // Note wires (docs/specs/note-wires.md): it takes notes (the chord, from Neo Chord, a clip or a keyboard) and sends none.
        bool INoteCapable.AcceptsNotes => true;
        bool INoteCapable.SendsNotes => false;

        void INoteReceiver.ReceiveNotes(ReadOnlySpan<NoteMessage> events)
        {
            // Audio thread, just before Work: the chord changes take effect at the start of this block.
            for (int i = 0; i < events.Length; i++)
            {
                var e = events[i];
                if (e.Kind == NoteMessageKind.NoteOn) Engine.MidiNote(e.Channel, e.Data1, Math.Max(1, e.Data2));
                else if (e.Kind == NoteMessageKind.NoteOff) Engine.MidiNote(e.Channel, e.Data1, 0);
                else if (e.Kind == NoteMessageKind.Controller) MidiControlChange(e.Data1, e.Channel, e.Data2);
            }
        }

        /// <summary>The chord: notes held on the note input (all channels or the one chosen).</summary>
        public void MidiNote(int channel, int value, int velocity) => Engine.MidiNote(channel, value, velocity);

        public void MidiControlChange(int ctrl, int channel, int value)
        {
            if (ctrl == 64) Engine.Sustain(channel, value);
            else if (ctrl == 123 || ctrl == 120) Engine.AllNotesOff();   // all notes off, all sound off
        }

        public void Stop() => Engine.AllNotesOff();

        /// <summary>For agents (machine_readings): sung_note, voice1_note to voice4_note, voiced, held_notes, latency_samples.</summary>
        public IReadOnlyDictionary<string, double> Readings => Engine.Readings();

        public IEnumerable<IMenuItem> Commands => new IMenuItem[]
        {
            new MenuItemVM
            {
                Text = "About Neo Harmony...",
                Command = new SimpleCommand
                {
                    CanExecuteDelegate = _ => true,
                    ExecuteDelegate = _ => NeoBuzz.Machine.NeoAbout.Show(
                        "Neo Harmony — live vocal harmonies. One to four voices sing with the lead, in key (an interval in steps of the scale) or on the " +
                        "chord held on the note input (from Neo Chord, a clip or a keyboard), each the singer's own sound moved to its note, with its own level, " +
                        "pan, detune, delay and formant. Glide, Expression (how much of the singer's vibrato the voices carry), Dry level, Amount and Mix. " +
                        "Latency 10 ms (Low latency) or 28 ms (Quality), reported to the app.\n\n" +
                        "Part of neo-buzz (docs/specs/neo-harmony.md).", "Neo Harmony"),
                },
            },
        };
    }

#if AVALONIA   // the editor: Avalonia in the studio (studio-mvp.md S1); none headless
    [MachineGUIFactoryDecl(PreferWindowedGUI = true, IsGUIResizable = false, UseThemeStyles = false)]
    public class MachineGUIFactory : IMachineGUIFactory
    {
        public IMachineGUI CreateGUI(IMachineGUIHost host) => new NeoHarmonyEditor();
    }
#endif
}
