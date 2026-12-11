#nullable disable
// Neo machines' Buzz glue (docs/specs/machines.md §3): what the Neo synths share. Notes from
// tracks and MIDI are queued and applied at the start of each block; the transport stopping
// (or ReBuzz's Stop) releases every note, and Stop again once stopped silences everything (a
// panic for sounds that ring on after release, such as six-operator FM patches whose last envelope level isn't 0).

using System;
using Buzz.MachineInterface;
using BuzzGUI.Interfaces;
using NeoBuzz.Dsp;

namespace NeoBuzz.Machine
{
    public abstract class NeoSynthBase : NeoMachineBase, INoteCapable, INoteReceiver, INoteFlags
    {
        volatile bool stopRequested;

        internal NeoSynthBase(IBuzzMachineHost host, ParamDef[] table, int tracks) : base(host, table)
        {
            Notes = new NoteInput(tracks);
            piece = new Piece(this);
        }

        /// <summary>Pattern and MIDI notes waiting for the next block (generated track setters write here).</summary>
        internal NoteInput Notes { get; }

        /// <summary>ReBuzz: a MIDI note for this machine (velocity 0 releases).</summary>
        public void MidiNote(int channel, int value, int velocity) => Notes.MidiNote(channel, value, velocity);

        /// <summary>ReBuzz (FU2b): the MIDI note that follows is a clip note with its Slide flag. A synth that has no slide ignores it (its sink does not take the flag).</summary>
        public void NextNoteSlides() => Notes.SlideNext();

        /// <summary>ReBuzz: a MIDI controller, pitch bend (0xE0/0xFF) or channel pressure (0xD0/0xFC).</summary>
        public void MidiControlChange(int ctrl, int channel, int value) => Notes.MidiControl(ctrl, channel, value);

        // Note wires (docs/specs/note-wires.md): every Neo synth takes notes. What a wire carried this block is queued with its sample offset; the synth
        // renders the block in pieces and applies each event at its offset (ProcessBlock), so a wire note is as exact as a note in a song.
        bool INoteCapable.AcceptsNotes => true;
        bool INoteCapable.SendsNotes => false;
        void INoteReceiver.ReceiveNotes(ReadOnlySpan<NoteMessage> events) => Notes.Receive(events);

        /// <summary>ReBuzz: stop (release everything at the next block; silence everything if already stopped).</summary>
        public void Stop() => stopRequested = true;

        /// <summary>
        /// ReBuzz's offline render (and nothing else) calls this under the audio lock before it runs any audio: everything the sound has
        /// built up (voice allocation and age, oscillator and LFO phases, the analog drift and the random streams, filter memory, queued
        /// notes) goes back to what a machine made a moment ago has, so two renders of one song are the same samples in one process,
        /// as they are in two (docs/specs/ux-overhaul.md P4a). The parameters, the machine's own data (a bank, a user table) stay.
        /// </summary>
        public void ResetForRender()
        {
            stopRequested = false;
            Notes.Clear();
            ResetTransport();
            Restart();
        }

        /// <summary>A new engine for the same parameters, and the sample rate asked for again at the next block (the machines that drift or
        /// keep a random stream override it; the others start every render the same already).</summary>
        internal virtual void Restart() { }

        /// <summary>At the start of each block: transport stop, then the queued notes and controllers (the wire's too, all at the block's start).</summary>
        internal void BeginBlock(INoteSink sink) => BeginBlock(sink, false);

        /// <summary>At the start of each block: transport stop, then the queued notes and controllers. With <paramref name="atOffsets"/> the note-wire events
        /// after the block's first sample wait for <see cref="ProcessBlock"/>, which applies them at their offsets.</summary>
        internal void BeginBlock(INoteSink sink, bool atOffsets)
        {
            bool edge = TransportStopped();
            bool stop = stopRequested;
            stopRequested = false;
            if (edge) sink.AllNotesOff(false);
            else if (stop) sink.AllNotesOff(StoppedForAWhile);
            Notes.Drain(sink, atOffsets);
        }

        /// <summary>Renders <paramref name="n"/> samples of the engine into the buffers (in place: what they hold goes in, as it does into the engine).</summary>
        internal virtual bool Render(float[] left, float[] right, int n) => throw new NotSupportedException();

        sealed class Piece : IBlockRender
        {
            readonly NeoSynthBase owner;
            public Piece(NeoSynthBase owner) { this.owner = owner; }
            public bool Render(float[] left, float[] right, int n) => owner.Render(left, right, n);
        }

        readonly Piece piece;

        /// <summary>
        /// Renders the block, split where note-wire events fall: each piece is rendered, then the events due at its end are applied (needs
        /// <c>BeginBlock(sink, true)</c> first). A block with no later wire events is one <see cref="Render"/> call, exactly as before.
        /// Returns whether anything sounds.
        /// </summary>
        internal bool ProcessBlock(INoteSink sink, float[] left, float[] right, int n) =>
            Notes.ProcessBlock(sink, piece, left, right, n);
    }
}
