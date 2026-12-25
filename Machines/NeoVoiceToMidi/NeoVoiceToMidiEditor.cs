#nullable disable
// Neo Voice to MIDI's editor (docs/specs/voice-to-midi.md §8): the live view (the sung pitch over the last seconds on a piano roll with the
// scale's notes lit, the chord, the controller meters), the key/scale keyboard (click a note to mute it, Shift-click to flip it in the Custom
// scale), the sound pads (they light when a trigger fires; click one to choose it) with the Train panel, and the knobs.
// One source for WPF and Avalonia (the Neo editor kit); everything draws through INeoCanvas.

using System;
#if !AVALONIA   // the studio's flavour takes these names from its kit (NeoBuzz.Editor.Avalonia/WpfNames.cs)
using System.Windows;
#endif
using NeoBuzz.Dsp;
using NeoBuzz.Editor;

namespace NeoBuzz.VoiceToMidi
{
    internal sealed class NeoVoiceToMidiEditor : NeoEditor
    {
        // Coral: a voice, clear of the meters' red and the gate's teal.
        static NeoColor AccentColor => Tokens.Identity(MachineCategory.Control, NeoColor.FromRgb(0xE8, 0x7A, 0x6A));
        static readonly NeoColor ChordColor = NeoColor.FromRgb(0xE8, 0xC1, 0x5A);
        const int HistoryLength = 600;   // 3 s at 5 ms
        static readonly bool[] BlackKey = { false, true, false, true, false, false, true, false, true, false, true, false };

        int selected;

        /// <summary>One shared hint for the key and scale keyboard of both MIDI editors (UX33): the hint style, drawn at the smallest text size.</summary>
        const string KeysHint = "Click a key to turn it off or on.";

        /// <summary>The widest a knob's label goes on a line (a knob cell is 64 wide: 8 pt between neighbours); a longer label takes a second line.</summary>
        const double LabelMax = 56;

        static ParamKnob Fit(EditorContext ctx, int index, string label = null, double diameter = 46)
            => new ParamKnob(ctx, index, label, diameter) { MaxLabelWidth = LabelMax };

        protected override string Title => "Neo Voice to MIDI";
        protected override NeoColor Accent => AccentColor;
        internal override ParamDef[] Table => Params.Table;

        internal override UIElement BuildBody(EditorContext ctx)
        {
            // Params.def's `label` lines (UX33): a lane's toggle names it, so its knobs read Controller, Min, Max and Channel.
            ctx.UseRules(ParamRules.Applies, ParamRules.Label, ParamRules.When);
            var machine = ctx.Machine?.ManagedMachine as NeoVoiceToMidiMachine;
            var engine = machine?.Engine;

            // ---- live view
            var roll = new GraphView(360, 150, (g, r) => DrawRoll(g, r, engine), animate: true);
            var chordStrip = new GraphView(360, 26, (g, r) => DrawChord(g, r, engine), animate: true);
            var live = new Section("Live", AccentColor, Layout.Column(roll, chordStrip));

            // ---- key and scale
            var keys = new InteractiveGraph(260, 74, (g, r) => DrawKeys(g, r, ctx, engine), new ClickInput((x, y, fine) => ClickKey(x, ctx, fine)), animate: true) { ToolTip = "Click a key to mute it, or Shift-click to switch it in the Custom scale." };
            var key = new Section("Key", AccentColor, Layout.Column(
                new ParamChoice(ctx, P.Lock, "Lock", 54),
                Layout.Row(new ParamDropdown(ctx, P.Root, "Root", 70), new ParamDropdown(ctx, P.Scale, "Scale", 120)),
                keys));

            // ---- input and pitch
            var input = new Section("Input", AccentColor, Layout.Column(
                Layout.Row(Fit(ctx, P.Monitor), Fit(ctx, P.Level)),
                Layout.Gap(1, 6),
                new ParamChoice(ctx, P.Range, "Range", 66),
                new ParamChoice(ctx, P.Response, "Response", 66)));
            var fixedKnob = Fit(ctx, P.Fixed, null, 38);
            var anchorKnob = Fit(ctx, P.Anchor, null, 38);
            var velMinKnob = Fit(ctx, P.VelMin, null, 38);
            var softKnob = Fit(ctx, P.Soft, null, 38);
            var loudKnob = Fit(ctx, P.Loud, null, 38);
            AppliesDim.Follow(fixedKnob, ctx, () => ctx.Raw(P.VelMode) != 0);
            AppliesDim.Follow(velMinKnob, ctx, () => ctx.Raw(P.VelMode) == 0);
            AppliesDim.Follow(softKnob, ctx, () => ctx.Raw(P.VelMode) == 0);
            AppliesDim.Follow(loudKnob, ctx, () => ctx.Raw(P.VelMode) == 0);
            AppliesDim.Follow(anchorKnob, ctx, () => ctx.Raw(P.Bend) > 0 && ctx.Raw(P.BendMode) == 1);
            var pitch = new Section("Pitch", AccentColor, Layout.Column(
                Layout.Row(new ParamChoice(ctx, P.Pitch, "Pitch", 38), new ParamChoice(ctx, P.Legato, "Legato", 38), new ParamChoice(ctx, P.VelMode, "Velocity", 52), new ParamChoice(ctx, P.BendMode, "Bend Mode", 60)),
                Layout.Row(Fit(ctx, P.Octave, null, 38), Fit(ctx, P.Stick, null, 38), Fit(ctx, P.Settle, null, 38), Fit(ctx, P.MinNote, null, 38), Fit(ctx, P.PitchCh, null, 38)),
                Layout.Row(Fit(ctx, P.Bend, null, 38), anchorKnob, fixedKnob, velMinKnob, softKnob, loudKnob)));

            // ---- triggers
            var pads = new InteractiveGraph(8 * PadW, 52, (g, r) => DrawPads(g, r, machine), new ClickInput((x, y, fine) => ClickPad(x)), animate: true);
            var status = new GraphView(8 * PadW, 18, (g, r) => DrawTrainStatus(g, r, machine), animate: true);
            var train = new ActionButton("Train", AccentColor, 70) { ToolTip = "Records one pass of the chosen sound: say it 10 to 20 times, and it stops by itself at 20." };
            var stop = new ActionButton("Done", AccentColor, 60) { ToolTip = "Ends the pass and trains the sounds." };
            var forget = new ActionButton("Forget", AccentColor, 66) { ToolTip = "Forgets the chosen sound's examples." };
            train.Click += () => machine?.StartTraining(selected);
            stop.Click += () => machine?.StopTraining();
            forget.Click += () => machine?.ClearSound(selected);
            // UX33: the pad is the column header (as the Audio to MIDI drum matrix has it): one cell as wide as a pad per sound, its Note, Velocity and Sensitivity knobs, no numbered labels.
            var perSound = new UIElement[24];
            for (int i = 0; i < 8; i++)
            {
                perSound[i] = Fit(ctx, P.T1Note + 3 * i, "Note", 32);
                perSound[8 + i] = Fit(ctx, P.T1Vel + 3 * i, "Velocity", 32);
                perSound[16 + i] = Fit(ctx, P.T1Sens + 3 * i, "Sensitivity", 32);
            }
            var perSoundRow = Layout.Grid(8, perSound);
            perSoundRow.Width = 8 * PadW;
            var triggers = new Section("Triggers", AccentColor, Layout.Column(
                Layout.Row(new ParamChoice(ctx, P.Triggers, "Triggers", 40), Layout.Gap(6), new ParamChoice(ctx, P.Window, "Window", 56), Layout.Gap(6), new ParamChoice(ctx, P.Overlap, "Overlap", 86)),
                Layout.Row(Fit(ctx, P.Sensitivity, null, 36), Fit(ctx, P.Gap, null, 36), Fit(ctx, P.Length, null, 36), Fit(ctx, P.TrigCh, null, 36)),
                pads, status, Layout.Row(train, stop, forget), perSoundRow));

            // ---- chords
            var chordFollow = new ParamChoice(ctx, P.ChordFollow, "Follows", 56);
            var chordType = new ParamChoice(ctx, P.ChordType, "Type", 56);
            var chordInv = new ParamDropdown(ctx, P.Inversion, "Inversion", 80);
            var chordKnobs = Layout.Row(Fit(ctx, P.Spread, null, 38), Fit(ctx, P.ChordOct, null, 38), Fit(ctx, P.ChordCh, null, 38), Fit(ctx, P.ChordVel, null, 38));
            AppliesDim.Follow(chordFollow, ctx, () => ctx.Raw(P.Chords) > 0);
            AppliesDim.Follow(chordType, ctx, () => ctx.Raw(P.Chords) > 0);
            AppliesDim.Follow(chordInv, ctx, () => ctx.Raw(P.Chords) > 0);
            AppliesDim.Follow(chordKnobs, ctx, () => ctx.Raw(P.Chords) > 0);
            var chords = new Section("Chords", ChordColor, Layout.Column(
                Layout.Row(new ParamChoice(ctx, P.Chords, "Chords", 40), chordFollow),
                Layout.Row(chordType, chordInv),
                chordKnobs));

            // ---- expression
            var lanes = Layout.Row(
                Lane(ctx, "Level", P.LvlOn, P.LvlCC, P.LvlMin, P.LvlMax, P.LvlLo, P.LvlHi, P.LvlCh, () => LevelMeter(engine)),
                Lane(ctx, "Aa", P.AaOn, P.AaCC, P.AaMin, P.AaMax, P.AaLo, P.AaHi, P.AaCh, () => engine?.VowelAa ?? 0),
                Lane(ctx, "Oo", P.OoOn, P.OoCC, P.OoMin, P.OoMax, P.OoLo, P.OoHi, P.OoCh, () => engine?.VowelOo ?? 0),
                Lane(ctx, "Ee", P.EeOn, P.EeCC, P.EeMin, P.EeMax, P.EeLo, P.EeHi, P.EeCh, () => engine?.VowelEe ?? 0));
            var expression = new Section("Expression", AccentColor, lanes);

            // ---- where the MIDI goes
            var to = new ActionButton(ToText(machine), AccentColor, 170) { ToolTip = "The machine the notes go to; click to change it, or pick one from the Commands menu." };
            var dev = new ActionButton(DevText(machine), AccentColor, 170) { ToolTip = "The external MIDI device the notes go to." };
            to.Click += () => { machine?.SetTarget(Next(machine.TargetNames(), machine.TargetName)); to.Text = ToText(machine); to.InvalidateVisual(); };
            dev.Click += () => { machine?.SetDevice(Next(machine.DeviceNames(), machine.DeviceName)); dev.Text = DevText(machine); dev.InvalidateVisual(); };
            Poll.Every(to, 0.5, () =>
            {
                string a = ToText(machine), b = DevText(machine);
                if (a != to.Text) { to.Text = a; to.InvalidateVisual(); }
                if (b != dev.Text) { dev.Text = b; dev.InvalidateVisual(); }
            });
            var output = new Section("MIDI to", AccentColor, Layout.Column(to, dev, Layout.Gap(1, 4), new ParamChoice(ctx, P.Attack, "Record at Attack", 40)));

            // UX33: both rows end together (Layout.Rows: the last panel of a row takes what is left).
            return Layout.Rows(
                Layout.Row(live, Layout.Column(input, output), key, pitch),
                Layout.Row(triggers, Layout.Column(chords, expression)));
        }

        static string ToText(NeoVoiceToMidiMachine m) => m == null || m.TargetName.Length == 0 ? "To machine: (none)" : "To machine: " + m.TargetName + (m.TargetFound ? "" : " (missing)");
        static string DevText(NeoVoiceToMidiMachine m) => m == null || m.DeviceName.Length == 0 ? "To device: (none)" : "To device: " + m.DeviceName;

        /// <summary>The next name in the list after <paramref name="current"/>; "" (none) after the last.</summary>
        static string Next(System.Collections.Generic.IEnumerable<string> names, string current)
        {
            var list = new System.Collections.Generic.List<string> { "" };
            list.AddRange(names);
            int at = list.IndexOf(current);
            return list[(at + 1) % list.Count];
        }

        static float LevelMeter(VoiceEngine e) => e == null ? 0 : (float)Math.Clamp((e.LevelDb + 60) / 60.0, 0, 1);

        static UIElement Lane(EditorContext ctx, string name, int on, int cc, int min, int max, int lo, int hi, int ch, Func<float> level)
        {
            // The toggle names the lane, so the knobs read Controller, Channel, Min, Max and Low/High input range, in two rows with the meter beside them.
            var knobs = Layout.Column(
                Layout.Row(Fit(ctx, cc, null, 30), Fit(ctx, ch, null, 30), Fit(ctx, lo, "Input Low", 30)),
                Layout.Row(Fit(ctx, min, null, 30), Fit(ctx, max, null, 30), Fit(ctx, hi, "Input High", 30)));
            AppliesDim.Follow(knobs, ctx, () => ctx.Raw(on) > 0);
            return Layout.Column(
                new ParamChoice(ctx, on, name, 40),
                Layout.Row(knobs, new Meter("", level, AccentColor, 112)));
        }

        // ------------------------------------------------------------------------------------------------------------ drawing

        void DrawRoll(INeoCanvas g, NeoRect r, VoiceEngine e)
        {
            g.Rect(r, Palette.Panel, NeoStroke.None);
            // The window follows the voice: 36 semitones centred on the last sung note (kept to MIDI 24-96).
            double centre = 60;
            int head = e?.TrailHead ?? 0;
            float Past(int ago) => e == null ? 0f : e.Trail[((head - 1 - ago) % VoiceEngine.TrailLength + VoiceEngine.TrailLength) % VoiceEngine.TrailLength];
            for (int k = 0; k < HistoryLength; k++)
            {
                float v = Past(k);
                if (v > 0) { centre = v; break; }
            }
            double lo = Math.Clamp(Math.Round(centre) - 18, 24, 60), hi = lo + 36;
            double rowH = r.Height / 36;
            int mask = e?.ActiveMask ?? 0xFFF;
            for (int n = (int)lo; n < hi; n++)
            {
                double y = r.Bottom - (n - lo + 1) * rowH;
                int pc = n % 12;
                bool inScale = (mask & (1 << pc)) != 0;
                if (inScale) g.Rect(new NeoRect(r.X, y, r.Width, rowH), BlackKey[pc] ? NeoColor.FromArgb(0x30, 0xE8, 0x7A, 0x6A) : NeoColor.FromArgb(0x1C, 0xE8, 0x7A, 0x6A), NeoStroke.None);
                if (pc == 0) { g.Line(r.X, y + rowH, r.Right, y + rowH, new NeoStroke(Palette.Grid, 1, false)); g.Text(NoteText.Name(n), r.X + 3, y + rowH - 10, 8, Palette.DimText); }
            }
            var path = new NeoPath();
            bool open = false;
            for (int k = 0; k < HistoryLength; k++)
            {
                float v = Past(HistoryLength - 1 - k);
                if (v <= 0) { open = false; continue; }
                double px = r.X + k / (double)(HistoryLength - 1) * r.Width, py = r.Bottom - (v - lo + 0.5) * rowH;
                if (!open) { path.MoveTo(px, py); open = true; } else path.LineTo(px, py);
            }
            g.Path(path, NeoFill.None, new NeoStroke(AccentColor, 2));
            if (e != null && e.NoteSounding)
                g.Text(NoteText.Name(e.CurrentNote), r.Right - 4, r.Y + 3, 12, Palette.Text, true, NeoAlign.Right);
        }

        static void DrawChord(INeoCanvas g, NeoRect r, VoiceEngine e)
        {
            g.Rect(r, Palette.Panel, NeoStroke.None);
            string now = e != null && e.ChordSounding ? ChordBuilder.ChordName(e.ChordRoot, e.ChordQuality) : "-";
            g.Text("Chord " + now, r.X + 6, r.Y + 5, 12, ChordColor, true);
            string suggest = Suggestion(e);
            if (suggest.Length > 0) g.Text("Fits: " + suggest, r.Right - 6, r.Y + 6, 10, Palette.DimText, false, NeoAlign.Right, r.Width - 110);
        }

        static string Suggestion(VoiceEngine e)
        {
            var s = e?.Suggester;
            if (s == null || s.Count == 0) return "";
            var parts = new string[Math.Min(s.Count, ChordSuggester.Top)];
            for (int i = 0; i < parts.Length; i++) parts[i] = ChordBuilder.ChordName(s.RootPc[i], s.Quality[i]);
            return string.Join("  ", parts);
        }

        static void DrawKeys(INeoCanvas g, NeoRect r, EditorContext ctx, VoiceEngine e)
        {
            int mask = e?.ActiveMask ?? 0xFFF, muted = (int)ctx.Value(P.Muted), root = e?.ActiveRoot ?? 0;
            double w = r.Width / 12.0;
            for (int pc = 0; pc < 12; pc++)
            {
                var cell = new NeoRect(r.X + pc * w + 1, r.Y + (BlackKey[pc] ? 0 : 14), w - 2, BlackKey[pc] ? 28 : r.Height - 30);
                bool inScale = (mask & (1 << pc)) != 0, off = (muted & (1 << pc)) != 0;
                NeoColor fill = off ? NeoColor.FromRgb(0x2A, 0x2E, 0x36) : inScale ? (pc == root ? AccentColor : NeoColor.FromRgb(0xA8, 0x5A, 0x50)) : Palette.Track;
                g.Rect(cell, fill, new NeoStroke(Palette.PanelEdge, 1, false), 2);
                g.Text(Scales.NoteNames[pc], cell.X + cell.Width / 2, cell.Bottom - 14, 8, off ? Palette.DimText : Palette.Text, false, NeoAlign.Center);
            }
            g.Text(KeysHint, r.X, r.Bottom - 15, Tokens.FontCaption, Palette.DimText);
        }

        bool ClickKey(double x, EditorContext ctx, bool shift)
        {
            int pc = Math.Clamp((int)(x / (260 / 12.0)), 0, 11);
            int p = shift ? P.Custom : P.Muted;
            int v = (int)ctx.Value(p) ^ (1 << pc);
            ctx.Set(p, Params.Table[p].Raw(v));
            ctx.RaiseChanged();
            return true;
        }

        const int PadW = 60;

        void DrawPads(INeoCanvas g, NeoRect r, NeoVoiceToMidiMachine m)
        {
            var e = m?.Engine;
            for (int i = 0; i < 8; i++)
            {
                var cell = new NeoRect(r.X + i * PadW + 2, r.Y + 2, PadW - 4, r.Height - 4);
                bool lit = e != null && e.LitAt[i] > 0 && e.Total - e.LitAt[i] < e.Rate * 0.15 && e.Total >= e.LitAt[i];
                int count = e?.Classifier.ExamplesOf(i) ?? 0;
                g.Rect(cell, lit ? AccentColor : Palette.Track, new NeoStroke(i == selected ? Palette.Text : Palette.PanelEdge, i == selected ? 2 : 1, false), 4);
                g.Text(m?.SoundName(i) ?? "", cell.X + PadW / 2 - 2, cell.Y + 6, 9, lit ? Palette.Background : Palette.Text, true, NeoAlign.Center, PadW - 6);
                g.Text(count > 0 ? count + " ex" : "untrained", cell.X + PadW / 2 - 2, cell.Y + 28, 8, lit ? Palette.Background : Palette.DimText, false, NeoAlign.Center, PadW - 6);
            }
        }

        bool ClickPad(double x)
        {
            selected = Math.Clamp((int)(x / PadW), 0, 7);
            return true;
        }

        void DrawTrainStatus(INeoCanvas g, NeoRect r, NeoVoiceToMidiMachine m)
        {
            var e = m?.Engine;
            if (e == null) return;
            string text = e.Learning >= 0
                ? $"Training {m.SoundName(e.Learning)}: {e.LearnedThisPass} heard. Say it again, and press Done when finished."
                : e.Classifier.Count > 0 ? $"{e.Classifier.ClassesTrained} sounds trained; chosen: {m.SoundName(selected)}." : "Choose a sound, press Train, and say it 10 to 20 times.";
            g.Text(text, r.X + 2, r.Y + 3, 10, Palette.DimText, false, NeoAlign.Left, r.Width - 4);
        }
    }
}
