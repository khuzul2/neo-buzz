#nullable disable
// Neo Sampler's editor (docs/specs/machines.md §4, §5): the zone map (a keyboard with each zone as
// a box over its keys and velocities, or its key in Kit mode; click to select, drag an edge to move
// a range) and the selected zone's wave (start, end and loop markers to drag, the crossfade, the
// voices playing it); below, the selected zone's wave (step through the song's waves and the
// built-ins, or load a file into the song's wavetable) and its controls; then play, the amp
// envelope, the filter and its envelope, and the output. The pictures draw on the kit's canvas with
// toolkit-free input (SamplerViews.cs), so WPF and the studio's Avalonia show the same.

using System;
using System.IO;
using System.Linq;
#if !AVALONIA   // the studio's flavour takes these names from its kit (NeoBuzz.Editor.Avalonia/WpfNames.cs)
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
#endif
using NeoBuzz.Dsp;
using NeoBuzz.Editor;

namespace NeoBuzz.Sampler
{
    internal sealed class NeoSamplerEditor : NeoEditor
    {
        // Fork (ux-overhaul.md P2a): the Sampler identity in the studio, its own colour in the classic app.
        static readonly NeoColor AccentColor = Tokens.Identity(MachineCategory.Sampler, NeoColor.FromRgb(0xF2, 0xB4, 0x4C));

        protected override string Title => "Neo Sampler";
        protected override NeoColor Accent => AccentColor;
        internal override ParamDef[] Table => Params.Table;

        /// <summary>The pictures' view of the machine: its parameters through the editor, its bank and voices.</summary>
        sealed class View : ISamplerView
        {
            readonly EditorContext ctx;
            readonly NeoSamplerMachine machine;
            readonly ParamValues mirror = new ParamValues(Params.Table);

            public View(EditorContext ctx, NeoSamplerMachine machine)
            {
                this.ctx = ctx;
                this.machine = machine;
            }

            public ZoneSettings Zone(int z)
            {
                int b = SamplerEngine.ZoneParam(z, 0);
                for (int f = 0; f < SamplerEngine.ZoneStride; f++) mirror.Set(b + f, ctx.Raw(b + f));
                return SamplerEngine.Zone(mirror, z);
            }

            public bool Kit => ctx.Raw(P.Mode) == 1;
            public int KitBase => ctx.Raw(P.KitBase);
            public int Raw(int index) => ctx.Raw(index);
            public void Set(int index, int raw) => ctx.Set(index, raw);

            public SampleLayer Layer(int z)
            {
                var slot = machine?.Bank.Get(ctx.Raw(SamplerEngine.ZoneParam(z, SamplerEngine.FWave)));
                if (slot == null || slot.Layers.Length == 0) return null;
                return slot.Layers.OrderBy(l => Math.Abs(l.Root - 60)).First();
            }

            public bool Voice(int i, out int zone, out int note, out float position)
            {
                zone = note = -1;
                position = 0;
                return machine != null && machine.Engine.VoiceInfo(i, out zone, out note, out position);
            }
        }

        internal override UIElement BuildBody(EditorContext ctx)
        {
            // Params.def's `when` and `label` lines (UX62): in Kit mode the key and velocity ranges, root, loop and trigger do not apply and Kit Base does; the
            // loop points need a loop; the filter's knobs and envelope need a filter. They stand dimmed (still editable) until they apply.
            ctx.UseRules(ParamRules.Applies, ParamRules.Label, ParamRules.When);
            var machine = ctx.Machine?.ManagedMachine as NeoSamplerMachine;
            var view = new View(ctx, machine);
            var map = new ZoneMap(view);
            var wave = new WaveView(view, () => map.Selected);

            var mapView = new InteractiveGraph(520, 84, (g, r) => map.Draw(g, r, AccentColor), map, animate: true)
            {
                ToolTip = "The zones over the keys (across) and velocities (up); in Kit mode zone n sits on key Kit base + n − 1. " +
                          "Click a zone to select it; drag the selected zone's edges to move its keys or velocities.",
            };
            var waveView = new InteractiveGraph(480, 84, (g, r) => wave.Draw(g, r, AccentColor), wave, animate: true)
            {
                ToolTip = "The selected zone's wave: drag S and E (start, end) and, with a Forward or Ping-pong loop, L and L (loop start, end); " +
                          "the crossfade is shaded. Lines show where its voices are.",
            };
            waveView.Stretch = true;
            ctx.Changed += mapView.InvalidateVisual;
            ctx.Changed += waveView.InvalidateVisual;

            UIElement Knob(int index) => new ParamKnob(ctx, index, diameter: 28);
            UIElement KnobRow(params int[] indices)
            {
                var items = new UIElement[indices.Length];
                for (int i = 0; i < indices.Length; i++) items[i] = Knob(indices[i]);
                return Layout.Row(items);
            }
            // One panel of controls per zone; only the selected zone's is shown.
            var panels = new Grid();
            var panelOf = new UIElement[SamplerEngine.ZoneCount];
            for (int z = 0; z < SamplerEngine.ZoneCount; z++)
            {
                int Q(int f) => SamplerEngine.ZoneParam(z, f);
                var picker = new WavePicker(ctx, Q(SamplerEngine.FWave), machine, AccentColor);
                var load = new ActionButton("Load…", AccentColor, 64) { ToolTip = "Load an audio file into the song's wavetable (this zone's slot if it is empty, else the first empty one) and play it here" };
                int zone = z;
                load.Click += () => EditorFiles.Open(load, "Load a sample", "Audio (*.wav;*.aif;*.aiff;*.flac;*.ogg)|*.wav;*.aif;*.aiff;*.flac;*.ogg|All files (*.*)|*.*",
                    path => LoadInto(ctx, machine, zone, path));
                var panel = Layout.Column(
                    Layout.Row(picker, Layout.Gap(6), Layout.Column(Layout.Gap(1, 16), load), Layout.Gap(10),
                        Knob(Q(SamplerEngine.FKeyLo)), Knob(Q(SamplerEngine.FKeyHi)),
                        Knob(Q(SamplerEngine.FVelLo)), Knob(Q(SamplerEngine.FVelHi)),
                        Knob(Q(SamplerEngine.FRoot)), Knob(Q(SamplerEngine.FTune)),
                        Knob(Q(SamplerEngine.FFine)), Knob(Q(SamplerEngine.FLevel)),
                        Knob(Q(SamplerEngine.FPan)), Knob(Q(SamplerEngine.FChoke))),
                    Layout.Gap(1, 2),
                    Layout.Row(
                        Knob(Q(SamplerEngine.FStart)), Knob(Q(SamplerEngine.FEnd)),
                        Layout.Gap(8),
                        new ParamChoice(ctx, Q(SamplerEngine.FLoop), cellWidth: 64),
                        Layout.Gap(8),
                        Knob(Q(SamplerEngine.FLoopS)), Knob(Q(SamplerEngine.FLoopE)),
                        Knob(Q(SamplerEngine.FXfade)),
                        Layout.Gap(8),
                        new ParamChoice(ctx, Q(SamplerEngine.FTrig), cellWidth: 64),
                        Layout.Gap(8),
                        new ParamChoice(ctx, Q(SamplerEngine.FRev), cellWidth: 40)));
                panel.Visibility = z == map.Selected ? Visibility.Visible : Visibility.Collapsed;
                panelOf[z] = panel;
                panels.Children.Add(panel);
            }
            var tabs = new ZoneTabs(ctx, map);
            map.SelectedChanged += sel =>
            {
                for (int z = 0; z < panelOf.Length; z++) panelOf[z].Visibility = z == sel ? Visibility.Visible : Visibility.Collapsed;
                tabs.InvalidateVisual();
                mapView.InvalidateVisual();
                waveView.InvalidateVisual();
            };

            var play = Layout.Column(
                Layout.Row(Layout.Column(Layout.Gap(1, 8), new ParamChoice(ctx, P.Mode, cellWidth: 66)), Layout.Gap(6), Knob(P.KitBase)),
                Layout.Gap(1, 2),
                KnobRow(P.Polyphony, P.BendRange, P.VelAmp, P.VelXfade));

            UIElement Envelope(int a, int d, int s, int r)
            {
                var picture = Build.Envelope(ctx, a, d, s, r, 150, 56);
                picture.Stretch = true;
                return Layout.Column(picture, Layout.Gap(1, 6), KnobRow(a, d, s, r));
            }

            var filter = Layout.Column(
                Layout.Row(Layout.Column(Layout.Gap(1, 8), new ParamDropdown(ctx, P.FType, width: 108)), Layout.Gap(6), Knob(P.FCutoff), Knob(P.FReso)),
                Layout.Gap(1, 2),
                KnobRow(P.FEnv, P.FKey, P.FVel));

            // The Output section the kit builds for every machine: Volume, then the level meter at the section's right edge.
            var output = OutputSection.Create(ctx, new UIElement[] { new ParamKnob(ctx, P.Volume, diameter: OutputSection.KnobSize) },
                new UIElement[] { new Meter("Output", () => machine?.Engine.OutMeter.Peak ?? 0, AccentColor, 102) });

            Section Box(string title, UIElement content, bool stretch = false, UIElement header = null) => new Section(title, AccentColor, content, header) { Stretch = stretch };

            // Layout.Rows (UX62): every row is as wide as the widest, the stretching sections take the slack, so no row ends raggedly.
            return Layout.Rows(
                Layout.Row(Box("Zones", mapView), Box("Wave", waveView, stretch: true)),
                Box("Zone", panels, header: tabs),
                Layout.Row(
                    Box("Play", play),
                    Box("Amp Envelope", Envelope(P.AmpA, P.AmpD, P.AmpS, P.AmpR), stretch: true),
                    Box("Filter", filter),
                    Box("Filter Envelope", Envelope(P.FltA, P.FltD, P.FltS, P.FltR), stretch: true),
                    output));
        }

        /// <summary>Loads a file into the song's wavetable and points the zone at it (the UI thread, which owns the song).</summary>
        static void LoadInto(EditorContext ctx, NeoSamplerMachine machine, int zone, string path)
        {
            try
            {
                var table = machine?.Wavetable;
                if (table == null) return;
                int param = SamplerEngine.ZoneParam(zone, SamplerEngine.FWave);
                int slot = ctx.Raw(param);
                var waves = table.Waves;
                bool emptyHere = slot >= 1 && slot <= waves.Count && (waves[slot - 1] == null || waves[slot - 1].Layers.Count == 0);
                if (!emptyHere)
                {
                    slot = -1;
                    for (int i = 0; i < waves.Count; i++)
                        if (waves[i] == null) { slot = i + 1; break; }
                    if (slot < 0)
                    {
                        MessageBox.Show("The song's wavetable is full.", "Neo Sampler");
                        return;
                    }
                }
                table.LoadWave(slot - 1, path, Path.GetFileNameWithoutExtension(path), false);
                ctx.Edits?.Begin();
                ctx.Set(param, slot);
                ctx.Edits?.End();
                ctx.RaiseChanged();
            }
            catch (Exception e)
            {
                MessageBox.Show($"Couldn't load {Path.GetFileName(path)}: {e.Message}", "Neo Sampler");
            }
        }

        /// <summary>
        /// A zone's wave: its name, stepped (arrows, or the wheel) through Off, the song's filled
        /// slots and the built-in samples.
        /// </summary>
        sealed class WavePicker : FrameworkElement
        {
            const double W = 240, Arrow = 22;
            readonly NeoSamplerMachine machine;
            readonly NeoColor accent;
            readonly WpfCanvas canvas;
            readonly ParamBinding binding;
            readonly EditGesture gesture;

            public WavePicker(EditorContext ctx, int index, NeoSamplerMachine machine, NeoColor accent)
            {
                this.machine = machine;
                this.accent = accent;
                canvas = new WpfCanvas(this);
                gesture = new EditGesture(this);
                Width = W;
                Height = DropdownFace.Height;
                binding = ctx.Bind(index, _ => InvalidateVisual());
                ToolTip = "The zone's wave: arrows (or the wheel) step through Off, the song's waves and the built-in samples";
                Cursor = Cursors.Hand;
            }

            /// <summary>The waves to step through: Off, the song's filled slots, the built-ins.</summary>
            int[] Choices()
            {
                var list = new System.Collections.Generic.List<int> { 0 };
                try
                {
                    var waves = machine?.Wavetable?.Waves;
                    if (waves != null)
                        for (int i = 0; i < waves.Count && i < SampleBank.SongSlots; i++)
                            if (waves[i] != null && waves[i].Layers.Count > 0) list.Add(i + 1);
                }
                catch (Exception) { }
                for (int n = 1; n <= BuiltIns.Count; n++) list.Add(SampleBank.SongSlots + n);
                return list.ToArray();
            }

            void Step(int dir, bool fromWheel = false)
            {
                var choices = Choices();
                int now = binding.Value;
                int i = Array.IndexOf(choices, now);
                if (i < 0)
                {
                    // Not in the list (an empty slot): the next one on that side.
                    i = dir > 0 ? Array.FindIndex(choices, c => c > now) - 1 : Array.FindLastIndex(choices, c => c < now) + 1;
                    if (i < -1) i = choices.Length - 1;
                }
                i = Math.Clamp(i + dir, 0, choices.Length - 1);
                if (choices[i] == now) return;
                if (fromWheel) gesture.Wheel(); else gesture.Begin();
                binding.Set(choices[i]);
                if (!fromWheel) gesture.End();
                InvalidateVisual();
            }

            protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
            {
                double x = e.GetPosition(this).X;
                Step(x < Arrow ? -1 : 1);
                e.Handled = true;
            }

            protected override void OnMouseWheel(MouseWheelEventArgs e)
            {
                Step(e.Delta > 0 ? -1 : 1, fromWheel: true);
                e.Handled = true;
            }

            protected override void OnRender(DrawingContext dc)
            {
                var c = canvas.On(dc);
                c.Text("Wave", 1, 0, 11, Palette.DimText);
                var r = new NeoRect(0, 18, W, 22);
                c.Rect(r, Palette.Background, new NeoStroke(Palette.PanelEdge, 1), 3);
                c.Text("◀", Arrow / 2, 21, 11, accent, align: NeoAlign.Center);
                c.Text("▶", W - Arrow / 2, 21, 11, accent, align: NeoAlign.Center);
                int raw = binding.Value;
                string text = raw <= 0 ? "Off" : raw <= SampleBank.SongSlots ? $"{raw}: {SamplerText.Wave(raw)}" : SamplerText.Wave(raw);
                c.Text(text, Arrow + 4, 21, 11.5, Palette.Text, maxWidth: W - 2 * Arrow - 8);
            }
        }

        /// <summary>The zone shown below: 16 compact tabs in the Zone header, each with its colour and whether it plays a wave.</summary>
        sealed class ZoneTabs : FrameworkElement
        {
            const double CellW = 28, CellH = 20;
            static readonly string[] Names = Enumerable.Range(1, SamplerEngine.ZoneCount).Select(i => i.ToString()).ToArray();
            readonly EditorContext ctx;
            readonly ZoneMap map;
            readonly WpfCanvas canvas;
            int hover = -1;

            public ZoneTabs(EditorContext ctx, ZoneMap map)
            {
                this.ctx = ctx;
                this.map = map;
                canvas = new WpfCanvas(this);
                Width = CellW * Names.Length;
                Height = CellH + 8;
                Cursor = Cursors.Hand;
                ToolTip = "The zone shown below (also: click it in the zone map)";
                ctx.Changed += InvalidateVisual;
            }

            int CellAt(double x, double y)
            {
                if (y < 0 || y > Height || x < 0 || x >= Width) return -1;
                return Math.Clamp((int)(x / CellW), 0, Names.Length - 1);
            }

            protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
            {
                var p = e.GetPosition(this);
                int i = CellAt(p.X, p.Y);
                if (i >= 0) map.Select(i);
                e.Handled = true;
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                var p = e.GetPosition(this);
                int i = CellAt(p.X, p.Y);
                if (i == hover) return;
                hover = i;
                InvalidateVisual();
            }

            protected override void OnMouseLeave(MouseEventArgs e)
            {
                hover = -1;
                InvalidateVisual();
            }

            protected override void OnRender(DrawingContext dc)
            {
                var c = canvas.On(dc);
                for (int i = 0; i < Names.Length; i++)
                {
                    var cell = new NeoRect(i * CellW + 1, 0, CellW - 2, CellH);
                    bool sel = i == map.Selected;
                    bool hot = i == hover;
                    var fill = sel ? AccentColor.WithAlpha(0x38) : hot ? Palette.Track : Palette.Panel;
                    var edge = sel ? AccentColor : Palette.PanelEdge;
                    var fg = sel ? Palette.Text : Palette.DimText;
                    c.Rect(cell, fill, new NeoStroke(edge, 1), 3);
                    c.Text(Names[i], cell.X + cell.Width / 2, cell.Y + 3, 10.5, fg, sel, NeoAlign.Center);
                    var colour = ZoneColors.Of(i);
                    var centre = new NeoPoint(cell.X + cell.Width / 2, cell.Bottom + 4);
                    bool on = ctx.Raw(SamplerEngine.ZoneParam(i, SamplerEngine.FWave)) > 0;
                    c.Ellipse(centre, 2.5, 2.5, on ? (NeoFill)colour : NeoFill.None, new NeoStroke(colour, 1.2));
                }
            }
        }
    }
}
