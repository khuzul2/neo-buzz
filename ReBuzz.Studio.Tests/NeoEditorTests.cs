// Fork (docs/specs/studio-mvp.md S1): the Neo machines' editors in the studio, headless. Each
// opens as its machine's GUI and renders (a screenshot each, the size it was recorded at); a knob
// drag changes its parameter and undo restores it; a preset loads from the bar; the live parts
// (meters, Neo Analyzer's spectrum, Neo EQ's response) draw what the audio does.

using System.Reflection;
using System.Text.Json.Nodes;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BuzzGUI.Common.InterfaceExtensions;
using BuzzGUI.Interfaces;
using NeoBuzz.Editor;
using ReBuzz.Agent.Mcp;
using ReBuzz.Audio;
using ReBuzz.Core;
using ReBuzz.Core.Session;
using ReBuzz.Studio.Platform;
using NeoBuzz.TestSupport;

namespace ReBuzz.Studio.Tests
{
    // Inside the namespace: the engine's ReBuzz.Control namespace would hide Avalonia's Control.
    using Control = Avalonia.Controls.Control;

    public class NeoEditorTests
    {
        /// <summary>Each Neo machine, its editor, its screenshot, and the size its editor was recorded at (CI's neo-*-editor.png; the WPF editors are gone, so this is a reference, kept within 6 % so growth shows).</summary>
        internal static readonly (string Machine, string Editor, string Shot, int WpfWidth, int WpfHeight)[] Editors =
        {
            ("Neo Organ", "NeoOrganEditor", "neo-organ-editor", 902, 496),
            ("Neo Mallet", "NeoMalletEditor", "neo-mallet-editor", 932, 544),   // MAL1: Model, Exciter and Decay on top, Tremolo and Output below
            ("Neo Grain", "NeoGrainEditor", "neo-grain-editor", 856, 498),   // GRN1: Source and Grain on top, Pitch, Envelope and Output below; measured in CI (GRN1)
            ("Neo Keys", "NeoKeysEditor", "neo-keys-editor", 877, 482),   // KEY1: Model and pickup, Hammer, Decay on top; Preamp, Tremolo and Output below
            ("Neo Chord", "NeoChordEditor", "neo-chord-editor", 1186, 453),   // CHD1: the chord and mode on top, the keyboard, then voicing, velocity and strum (the size the editor draws at)
            ("Neo Random", "NeoRandomEditor", "neo-random-editor", 694, 769),   // UX33: 793 tall before; the tempo control costs +24 px, not +48 | UX38: 692 wide before (the table is 656 px at least)
            ("Neo Pulse", "NeoPulseEditor", "neo-pulse-editor", 846, 709),   // UX33: 733 tall before; the tempo control costs +24 px, not +48 | PUL1: Clock & Probability, 8-lane Euclidean strips, synced Lane 1..8 detail pages
            ("Neo Mutate", "NeoMutateEditor", "neo-mutate-editor", 842, 599),   // UX29: 1002 wide before (the rows end together, the roll is narrower) | TUR1: the ring and the last notes on top, then Clock, Loop and Pitch, Rhythm and Output
            ("Neo Notes", "NeoNotesEditor", "neo-notes-editor", 994, 542),   // UX29: 662 tall before (the stages in three rows of one line each, the title lines carry the On switches) | UX33: 710 tall before; the tempo control costs +24 px, not +48 | SYN1: +38 px for the tempo-time control (624 before); NOT1: the keyboard strip on top, then the seven sections in the order they work (the size the editor draws at)
            ("Neo Groove", "NeoGrooveEditor", "neo-groove-editor", 1132, 507),   // AUD3-04 (#350): WaveSlotPicker + Load… (1044 x 543 before)
            ("Neo Poly", "NeoPolyEditor", "neo-poly-editor", 1005, 721),   // UX26: the Synth page in three rows under one strip and a segmented switch (875 tall before: two strips, a 90 pt blank band, Accent and Slide cut by the keyboard)
            ("Neo Wave", "NeoWaveEditor", "neo-wave-editor", 1146, 1010),
            ("Neo FM6", "NeoFm6Editor", "neo-fm6-editor", 1347, 747),   // UX27: full labels and the operator at the row's width, the bank under Output (1386 x 725 before) | P5a: an operator overview with one operator open (the classic editor shows all six: 1276 x 946)
            ("Neo Comp", "NeoCompEditor", "neo-comp-editor", 911, 303),   // UX34: 880 x 315 before   // FX1: Amount and Mix, two 40 px knobs, in its Output section (880 x 294 before)
            ("Neo Drive", "NeoDriveEditor", "neo-drive-editor", 810, 319),   // UX34: 810 x 322 before   // FX1: Amount and Mix, two 40 px knobs, in its Output section (746 x 322 before)
            ("Neo EQ", "NeoEqEditor", "neo-eq-editor", 924, 604),   // UX34: 892 x 598 before
            ("Neo Limiter", "NeoLimiterEditor", "neo-limiter-editor", 1070, 363),   // UX35: 940 x 363 before (the Output section: Amount, Mix, Output, the choices and the meters in one panel; rows justified)
            ("Neo Utility", "NeoUtilityEditor", "neo-utility-editor", 786, 295),   // UX60: Output in one column (columns: 1), 850 before   // UX34: 679 x 367 before   // its switches as toggles, 92 px each (627 before); M1's Matrix drop-down, 96 px, widens the column (675 before); FX1: Amount and Mix, two 40 px knobs, under its channel switches (679 x 296 before)
            ("Neo Verb", "NeoVerbEditor", "neo-verb-editor", 966, 363),   // UX31: Early and Late under the response, the Output section in two columns (960 x 363 before) | UX33: 387 tall before; the tempo control costs +24 px, not +48 | SYN1c: the shared tempo-time control for the pre-delay (332 before)
            ("Neo Analyzer", "NeoAnalyzerEditor", "neo-analyzer-editor", 1118, 398),
            ("Neo Ensemble", "NeoEnsembleEditor", "neo-ensemble-editor", 764, 522),   // UX35: 1122 x 321 before (the Output section: Amount, Mix, Output, the choices and the meters in one panel; rows justified)  |UX33: 345 tall before; the tempo control costs +24 px, not +48 | SYN1: the tempo-time control; this build draws the old editor 1032 wide (978 in the WPF table)
            ("Neo Delay", "NeoDelayEditor", "neo-delay-editor", 1071, 363),   // UX31: Width joins Amount, Mix and Output in two columns of the Output section; the page strip under the title (1065 x 361 before) | UX33: 385 tall before; the tempo control costs +24 px, not +48 | FX1: Amount and Mix, two 40 px knobs, in its Output section (994 x 343 before)
            ("Neo Multiband", "NeoMultibandEditor", "neo-multiband-editor", 1170, 564),   // UX33: 578 tall before; the tempo control costs +24 px, not +48
            ("Neo Sampler", "NeoSamplerEditor", "neo-sampler-editor", 1322, 512),   // AUD3-04 (#350): compacted width (<= 1380) and height (<= 680 with keyboard) for laptop work-area fit (1317 x 778 before)
            ("Neo Scope", "NeoScopeEditor", "neo-scope-editor", 1098, 458),
            ("Neo Drums", "NeoDrumsEditor", "neo-drums-editor", 1126, 484),   // P5a: the pads, the selected pad's panel and the mix strip (the classic editor is 1232 x 738)
            ("Neo Filter", "NeoFilterEditor", "neo-filter-editor", 1044, 596),   // UX33: 648 tall before; the tempo control costs +24 px, not +48 | the WPF editor was 802 wide: the Vowel section (EXT1, #190) is 78 px more
            ("Dye Essence", "DyeEssenceEditor", "dye-essence-editor", 1299, 532),
            ("Neo Clipper", "NeoClipperEditor", "neo-clipper-editor", 1096, 277),   // UX35: 956 x 341 before (the Output section: Amount, Mix, Output, the choices and the meters in one panel; rows justified)  |FX1: Amount and Mix, two 40 px knobs, in its Output section (956 x 277 before)
            ("Neo Transient", "NeoTransientEditor", "neo-transient-editor", 1160, 311),   // UX35: 1020 x 311 before (the Output section: Amount, Mix, Output, the choices and the meters in one panel; rows justified)
            ("Neo Low End", "NeoLowEndEditor", "neo-low-end-editor", 738, 442),   // AUD3-04 (#350): added Lookahead in Dynamics and aligned Shaping/Output row (688 x 514 before)
            ("Neo Imager", "NeoImagerEditor", "neo-imager-editor", 1195, 277),   // UX35: 1034 x 299 before (the Output section: Amount, Mix, Output, the choices and the meters in one panel; rows justified)  |FX1: Amount and Mix, two 40 px knobs, in its Output section (1034 x 277 before)
            ("Neo Exciter", "NeoExciterEditor", "neo-exciter-editor", 1138, 277),   // UX35: 977 x 299 before (the Output section: Amount, Mix, Output, the choices and the meters in one panel; rows justified)  |FX1: Amount and Mix, two 40 px knobs, in its Output section (977 x 277 before)
            ("Neo Tape", "NeoTapeEditor", "neo-tape-editor", 1040, 351),   // UX35: 879 x 351 before (the Output section: Amount, Mix, Output, the choices and the meters in one panel; rows justified)
            ("Neo De-esser", "NeoDeEsserEditor", "neo-deesser-editor", 997, 297),   // UX35: 833 x 341 before (the Output section: Amount, Mix, Output, the choices and the meters in one panel; rows justified)  |FX1: Amount and Mix, two 40 px knobs, in its Output section (833 x 300 before)
            ("Neo Gate", "NeoGateEditor", "neo-gate-editor", 1182, 277),   // UX35: 1000 x 299 before (the Output section: Amount, Mix, Output, the choices and the meters in one panel; rows justified)  |FX1: Amount and Mix, two 40 px knobs, in its Output section (1000 x 277 before)
            ("Neo Spectral", "NeoSpectralEditor", "neo-spectral-editor", 1144, 300),   // UX35: 1004 x 300 before (the Output section: Amount, Mix, Output, the choices and the meters in one panel; rows justified)
            ("Neo Voice to MIDI", "NeoVoiceToMidiEditor", "neo-voice-to-midi-editor", 1380, 844),   // AUD3-04 (#350): added 13 missing Params.def controls (1190 x 779 before)
            ("Neo Lo-Fi", "NeoLoFiEditor", "neo-lofi-editor", 1041, 241),   // LF2: Amount and Mix over Tone and Output (1000 x 330 with the three knobs in a column)
            ("Neo Chop", "NeoChopEditor", "neo-chop-editor", 794, 433),   // UX30: 463 tall before (the sixteen steps are one row of cells, 48 small buttons before) | SYN1b: +49 px for the tempo-time controls (546 before); CHP1: the mode row, the mode pages, the sixteen steps and Output (the size is read from the first CI run)
            ("Neo Looper", "NeoLooperEditor", "neo-looper-editor", 1071, 517),   // UX34: 1095 x 533 before   // LOO1: the loop, the state banner, the pads, then Timing, Loop, Memory and Output (read from the headless run)
            ("Neo Prism", "NeoPrismEditor", "neo-prism-editor", 558, 531),   // PRI1: the spectrum, the section lights, the section page and Output (the size is read from the first CI run)
            ("Neo Shift", "NeoShiftEditor", "neo-shift-editor", 682, 531),   // UX30: 558 x 652 before (the Notes and Output panels share a row; the spectrum is as wide as the editor) | SHF1: the spectrum with the shift, the mode tabs and page, Notes and Output (read from the first CI run)
            ("Neo Space", "NeoSpaceEditor", "neo-space-editor", 1064, 257),   // SPC1: Room, the response picture, Tone and Output (the size is read from the first CI run)
            ("Neo Split", "NeoSplitEditor", "neo-split-editor", 920, 444),   // UX32: 422 tall before (the band names in a 22 px strip under the plot) | SPL1: the mode tabs, the crossover strip, the controls and four meters (read from the first run)
            ("Neo Vocoder", "NeoVocoderEditor", "neo-vocoder-editor", 1044, 492),   // UX32: 1207 x 331 before (two rows: Carrier, Synth envelope, Followers and Voice over Bands and Output) | VOC1: Carrier, the live bands, Voice and Output
            ("Neo Amp", "NeoAmpEditor", "neo-amp-editor", 1284, 614),   // UX57: Tube preamp, Speaker, Microphones and Waves side by side in the second row, no third row (1284 x 739 after the UX33 merge, 1216 x 739 before it) | AMP1: Input, Amp, Cabinet (with its picture), Tuner and Output; AMP2a: the microphones and waves (1190 x 496 before); AMP2d: the Preamp, Power amp and Cabinet model choices, the Tube preamp and Speaker sections in a second row with the Waves, and the Microphones in a third (read from the local headless run)
            ("Neo Tune", "NeoTuneEditor", "neo-tune-editor", 1122, 482),   // UX33: 1364 x 381 before | FX1: Amount and Mix, two 40 px knobs, in its Engine column (1364 x 341 before)
            ("Neo Harmony", "NeoHarmonyEditor", "neo-harmony-editor", 1252, 527),   // HAR1: the sections and the keyboard over the four voices (read from the local run)
            ("Neo Audio to MIDI", "NeoAudioToMidiEditor", "neo-audio-to-midi-editor", 936, 929),   // AUD3-04 (#350): added 4 missing Params.def controls (936 x 883 before)
            ("Neo Dither", "NeoDitherEditor", "neo-dither-editor", 794, 277),   // UX35: 667 x 277 before (the Output section: Amount, Mix, Output, the choices and the meters in one panel; rows justified)
            ("Neo Strip", "NeoStripEditor", "neo-strip-editor", 1001, 563),   // AUD3-04 (#350): moved stage On toggles into compact section headers (966 x 605 before)
            ("Neo Chip", "NeoChipEditor", "neo-chip-editor", 1127, 526),   // UX33: 598 tall before; the tempo control costs +24 px, not +48 | SYN1b: the tempo-time controls under the PWM rates, the envelope period, the arpeggio rate and the vibrato rate (496 before)
            ("Neo Follow", "NeoFollowEditor", "neo-follow-editor", 694, 737),   // FOL1: the mode tabs, the Envelope controls and Shape, the live meter and the targets (read from the first CI run)
        };

        static ReBuzzCore Core => Studio.Host.Core;

        internal static MachineCore Add(string machine, string name, float x = 0.3f, float y = 0.3f)
        {
            Core.SongCore.CreateMachine(machine, null, name, null, null, null, -1, x, y);
            var m = Core.SongCore.MachinesList.First(m => m.Name == name);
            return m;
        }

        internal static void Remove(params MachineCore[] machines)
        {
            foreach (var m in machines) Core.UiHost.ReleaseMachine(m);
            Core.SongCore.DeleteMachines(machines);
        }

        static IParameter Global(IMachine m, string name) =>
            m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global).Parameters.First(p => p.Name == name);

        /// <summary>Opens the machine's GUI as the engine does, laid out and drawn once.</summary>
        internal static Window OpenEditor(MachineCore m)
        {
            Core.UiHost.OpenGui(m, null);
            var window = StudioMachineUiHost.GuiWindowOf(m);
            Assert.That(window, Is.Not.Null, $"{m.Name}: its GUI opened in a window");
            Dispatcher.UIThread.RunJobs();
            window!.CaptureRenderedFrame();
            return window;
        }

        /// <summary>Waits (up to 5 s) while the machine prepares in the background (Neo Wave's tables), then redraws.</summary>
        internal static void WaitReady(MachineCore m, Window window)
        {
            var target = m.ManagedMachine;
            var busy = target?.GetType().GetProperty("Busy");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (busy?.GetValue(target) is true && clock.ElapsedMilliseconds < 5000) Thread.Sleep(20);
            foreach (var v in window.GetVisualDescendants()) v.InvalidateVisual();
            Dispatcher.UIThread.RunJobs();
        }

        static IEnumerable<Control> Controls(Window window, string type) =>
            window.GetVisualDescendants().OfType<Control>().Where(c => c.GetType().Name == type);

        static Control Find(Window window, string type, string name) =>
            Controls(window, type).Single(c => AutomationProperties.GetName(c) == name);

        static Point Centre(Control c, Window window) => c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), window)!.Value;

        static Point At(Control c, Window window, double x, double y) => c.TranslatePoint(new Point(x, y), window)!.Value;

        static Rect BoundsIn(Control c, Window window) => new Rect(At(c, window, 0, 0), c.Bounds.Size);

        static object Get(object o, string property) =>
            o.GetType().GetProperty(property, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(o);

        static void Click(Window window, Point p, MouseButton button = MouseButton.Left)
        {
            window.MouseDown(p, button);
            window.MouseUp(p, button);
        }

        // ------------------------------------------------------------------ audio, offline

        static WorkManager work;

        /// <summary>Runs the engine for <paramref name="seconds"/> (no audio device here), then the UI's queue.</summary>
        static void Run(double seconds)
        {
            work = Studio.Live(work, () => new WorkManager(Core, new WorkThreadEngine(1), 0, Core.EngineSettings));
            var buffer = new float[512];
            int blocks = (int)Math.Ceiling(seconds * ReBuzzCore.masterInfo.SamplesPerSec / 256.0);
            lock (ReBuzzCore.AudioLock)
            {
                for (int i = 0; i < blocks; i++) work.MainAudioFillBuffer(buffer, 0, 512);
            }
            Dispatcher.UIThread.RunJobs();
        }

        // ------------------------------------------------------------------ pixels

        /// <summary>The window drawn now (every control redrawn), as rows of 0xRRGGBB pixels.</summary>
        static (uint[] Pixels, int Width, int Height) Frame(Window window, string screenshot = null)
        {
            foreach (var v in window.GetVisualDescendants()) v.InvalidateVisual();
            Dispatcher.UIThread.RunJobs();
            if (screenshot != null) Studio.Screenshot(window, screenshot);
            var bitmap = window.CaptureRenderedFrame();
            Assert.That(bitmap, Is.Not.Null);
            using var fb = bitmap!.Lock();
            int w = fb.Size.Width, h = fb.Size.Height;
            bool rgba = fb.Format == Avalonia.Platform.PixelFormat.Rgba8888;
            var pixels = new uint[w * h];
            var row = new int[w];
            for (int y = 0; y < h; y++)
            {
                Marshal.Copy(fb.Address + y * fb.RowBytes, row, 0, w);
                for (int x = 0; x < w; x++)
                {
                    uint p = (uint)row[x];
                    pixels[y * w + x] = rgba ? ((p & 0xFF) << 16) | (p & 0xFF00) | ((p >> 16) & 0xFF) : p & 0xFFFFFF;
                }
            }
            return (pixels, w, h);
        }

        /// <summary>Pixels in <paramref name="area"/> within <paramref name="tolerance"/> of an RGB colour.</summary>
        /// <summary>A category's identity colour as the pixels have it (ux-overhaul.md P2a: the editors' accents).</summary>
        static uint Rgb(MachineCategory category) => Tokens.Identity(category).Argb & 0xFFFFFF;

        /// <summary>A level meter over 0 dB (Tokens.MeterOver).</summary>
        static readonly uint Over = Tokens.MeterOver.Argb & 0xFFFFFF;

        static int Count((uint[] Pixels, int Width, int Height) f, Rect area, uint rgb, int tolerance = 40)
        {
            int n = 0;
            for (int y = (int)area.Top; y < (int)area.Bottom && y < f.Height; y++)
                for (int x = (int)area.Left; x < (int)area.Right && x < f.Width; x++)
                {
                    uint p = f.Pixels[y * f.Width + x];
                    int dr = (int)((p >> 16) & 0xFF) - (int)((rgb >> 16) & 0xFF);
                    int dg = (int)((p >> 8) & 0xFF) - (int)((rgb >> 8) & 0xFF);
                    int db = (int)(p & 0xFF) - (int)(rgb & 0xFF);
                    if (Math.Abs(dr) + Math.Abs(dg) + Math.Abs(db) <= tolerance) n++;
                }
            return n;
        }

        /// <summary>Pixels in <paramref name="area"/> that differ between two frames.</summary>
        static int Changed((uint[] Pixels, int Width, int Height) a, (uint[] Pixels, int Width, int Height) b, Rect area)
        {
            int n = 0;
            for (int y = (int)area.Top; y < (int)area.Bottom && y < a.Height; y++)
                for (int x = (int)area.Left; x < (int)area.Right && x < a.Width; x++)
                    if (a.Pixels[y * a.Width + x] != b.Pixels[y * b.Width + x]) n++;
            return n;
        }

        // ------------------------------------------------------------------ tests

        static object Static(Type type, string member) =>
            type.GetProperty(member, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(null);

        [AvaloniaTest]
        public void AnimatedGraphsShareOneTimerAndAnUnchangedOneIsNotRedrawn()
        {
            // UI-24: every animated graph had a 33 ms timer of its own (77 of them across 45 editors); now one ticker serves them all, and a
            // graph given a revision redraws only when it moves.
            var m = Add("Neo Analyzer", "Ticker Analyzer");
            Window window = null;
            try
            {
                window = OpenEditor(m);
                var graphs = Controls(window, "GraphView").Where(g => (bool)Get(g, "Animating")).ToList();
                var ticker = graphs[0].GetType().Assembly.GetType("NeoBuzz.Editor.GraphTicker")!;
                int served = (int)Static(ticker, "Count");
                TestContext.Out.WriteLine($"UI-24 gate: {graphs.Count} animated graphs in Neo Analyzer, {served} on the ticker, {Static(ticker, "Timers")} timer");
                Assert.That(graphs.Count, Is.GreaterThanOrEqualTo(3), "Neo Analyzer has several animated graphs");
                Assert.That(served, Is.GreaterThanOrEqualTo(graphs.Count), "every one is on the shared ticker");
                Assert.That(Static(ticker, "Timers"), Is.EqualTo(1), "one timer for all of them");

                // A graph with a revision: drawn once, then only when the revision moves.
                var type = graphs[0].GetType();
                while (type.Name != "GraphView") type = type.BaseType!;
                var canvas = type.Assembly.GetType("NeoBuzz.Editor.INeoCanvas")!;
                var rect = type.Assembly.GetType("NeoBuzz.Editor.NeoRect")!;
                var args = new[] { System.Linq.Expressions.Expression.Parameter(canvas), System.Linq.Expressions.Expression.Parameter(rect) };
                var draw = System.Linq.Expressions.Expression.Lambda(typeof(Action<,>).MakeGenericType(canvas, rect), System.Linq.Expressions.Expression.Empty(), args).Compile();
                long revision = 7;
                Func<long> read = () => revision;
                var graph = (Control)Activator.CreateInstance(type, 60.0, 30.0, draw, true, read)!;
                var host = new Window { Content = graph, Width = 100, Height = 80 };
                host.Show();
                Dispatcher.UIThread.RunJobs();
                Assert.That(Static(ticker, "Count"), Is.EqualTo(served + 1), "the new graph joined the ticker");
                var tick = ticker.GetMethod("Tick", BindingFlags.Static | BindingFlags.NonPublic)!;
                for (int i = 0; i < 5; i++) tick.Invoke(null, null);
                Assert.That(Get(graph, "Redraws"), Is.EqualTo(1), "five ticks, one revision: drawn once");
                revision = 8;
                tick.Invoke(null, null);
                tick.Invoke(null, null);
                Assert.That(Get(graph, "Redraws"), Is.EqualTo(2), "the revision moved: drawn again, once");
                TestContext.Out.WriteLine("UI-24 gate: 5 ticks at one revision = 1 redraw, then 1 more after it moved");
                host.Close();
                Dispatcher.UIThread.RunJobs();
                Assert.That(Static(ticker, "Count"), Is.EqualTo(served), "a graph that is closed leaves the ticker");
            }
            finally
            {
                window?.Close();
                Remove(m);
            }
        }

        [AvaloniaTest]
        public void AnEditorThatIsNotShownDoesNotPoll()
        {
            // UI-31: an editor started its 33 ms poll when its machine was set, shown or not; one made and never attached kept the timer
            // (and the machine) for ever.
            var m = Add("Neo Comp", "Poll Comp");
            try
            {
                var window = OpenEditor(m);
                var editor = (Control)StudioMachineUiHost.ContentOf(window)!;
                Assert.That((bool)Get(editor, "IsPolling"), Is.True, "a shown editor polls");
                window.Close();
                Dispatcher.UIThread.RunJobs();

                var loose = (Control)Activator.CreateInstance(editor.GetType(), true)!;
                loose.GetType().GetProperty("Machine")!.SetValue(loose, m);
                Assert.That((bool)Get(loose, "IsPolling"), Is.False, "an editor with its machine set but never attached does not poll");

                var host = new Window { Content = loose, Width = 400, Height = 300 };
                host.Show();
                Dispatcher.UIThread.RunJobs();
                Assert.That((bool)Get(loose, "IsPolling"), Is.True, "attached: it polls");
                host.Close();
                Dispatcher.UIThread.RunJobs();
                Assert.That((bool)Get(loose, "IsPolling"), Is.False, "detached: it stops");
                TestContext.Out.WriteLine("UI-31 gate: IsPolling false unattached, true attached, false detached");
            }
            finally
            {
                Remove(m);
            }
        }

        [AvaloniaTest]
        public void EveryNeoEditorOpensAndRendersWithItsWpfLayout()
        {
            Assert.Multiple(() =>
            {
                foreach (var e in Editors)
                {
                    var m = Add(e.Machine, "Editor " + e.Machine);
                    try
                    {
                        var window = OpenEditor(m);
                        Assert.That(StudioMachineUiHost.ContentOf(window)?.GetType().Name, Is.EqualTo(e.Editor), $"{e.Machine}: its own editor, not the parameter window");
                        WaitReady(m, window);
                        Studio.Screenshot(window, e.Shot);
                        Assert.That(Controls(window, "TextBlock").Select(t => ((TextBlock)t).Text ?? ""), Has.None.StartsWith("Editor error"), $"{e.Machine}: the body built");
                        Assert.That(Controls(window, "ParamKnob").Count(), Is.GreaterThan(1), $"{e.Machine}: knobs");
                        Assert.That(Controls(window, "Section").Count(), Is.GreaterThan(2), $"{e.Machine}: sections");
                        Assert.That(Controls(window, "PresetBar").Count(), Is.EqualTo(1), $"{e.Machine}: the preset bar");
                        // The recorded size of the editor, give or take the fonts' metrics; the window is the
                        // editor's size and the keyboard's under it (the machine keyboard), the editor never squashed:
                        // where the screen can't hold both (Neo Wave's on the 1080 px test screen), the editor scrolls.
                        var size = StudioMachineUiHost.ContentOf(window)!.Bounds.Size;
                        var view = (Control)NeoBuzz.Editor.MachineKeyboardFrame.TopOf(window.Content)!;
                        double extra = NeoBuzz.Editor.MachineKeyboardFrame.ExtraHeightOf(window.Content);
                        Assert.That(window.ClientSize.Height, Is.EqualTo(view.Bounds.Height + extra).Within(1), $"{e.Machine}: the window is the editor and its keyboard");
                        bool fits = view.Bounds.Height >= size.Height - 1;
                        Assert.That(fits || view is ScrollViewer { Extent.Height: var reach } && reach >= size.Height - 1, Is.True,
                            $"{e.Machine}: shown whole, or scrolled where the screen can't hold it and the keyboard ({view.Bounds.Height:0} of {size.Height:0} px shown)");
                        if (!fits) TestContext.Out.WriteLine($"{e.Machine}: {view.Bounds.Height:0} of {size.Height:0} px shown, the rest scrolled (screen {window.ClientSize.Height:0} px)");
                        Assert.That(size.Width, Is.EqualTo(e.WpfWidth).Within(6).Percent, $"{e.Machine}: width (recorded size {e.WpfWidth})");
                        Assert.That(size.Height, Is.EqualTo(e.WpfHeight).Within(6).Percent, $"{e.Machine}: height (recorded size {e.WpfHeight})");
                        TestContext.Out.WriteLine($"{e.Machine}: {size.Width:0} x {size.Height:0} (recorded {e.WpfWidth} x {e.WpfHeight})");
                    }
                    finally
                    {
                        Remove(m);
                    }
                }
            });
        }

        [AvaloniaTest]
        public void AKnobDragChangesItsParameterAndUndoRestoresIt()
        {
            var m = Add("Neo Comp", "Drag Comp");
            try
            {
                var window = OpenEditor(m);
                var knob = Find(window, "ParamKnob", "Threshold");
                var threshold = Global(m, "Threshold");
                var stack = Core.SongCore.ActionStack;
                int before = threshold.GetValue(0), steps = stack.Actions.Count();

                // Drag up 60 pixels: the value rises, as one undo step.
                var c = Centre(knob, window);
                window.MouseDown(c, MouseButton.Left);
                for (int dy = 10; dy <= 60; dy += 10) window.MouseMove(c - new Point(0, dy));
                window.MouseUp(c - new Point(0, 60), MouseButton.Left);
                int after = threshold.GetValue(0);
                Assert.That(after, Is.GreaterThan(before), "dragging up raises the threshold");
                Assert.That(stack.Actions.Count(), Is.EqualTo(steps + 1), "the drag is one undo step");
                Run(0.05);
                double shown = (double)Get(knob, "Value");
                Studio.Screenshot(window, "neo-comp-editor-dragged");

                Core.SongCore.Undo();
                Assert.That(threshold.GetValue(0), Is.EqualTo(before), "undo restores the parameter");
                Run(0.05);
                Assert.That((double)Get(knob, "Value"), Is.LessThan(shown), "and the knob follows");

                Core.SongCore.Redo();
                Assert.That(threshold.GetValue(0), Is.EqualTo(after), "redo sets it again");
                Run(0.05);   // the engine tells the editor (on its next tick)
                Assert.That((double)Get(knob, "Value"), Is.EqualTo(shown));

                // A double-click puts it back to its default, also undoable.
                int clickCount = 0;
                knob.AddHandler(InputElement.PointerPressedEvent, (s, a) => clickCount = a.ClickCount, RoutingStrategies.Tunnel);
                MachineViewTests.DoubleClick(window, c);
                Assert.That(clickCount, Is.EqualTo(2), "the knob had the double click");
                Assert.That(threshold.GetValue(0), Is.EqualTo(700), "a double-click resets the knob to its default");
                Core.SongCore.Undo();
                Assert.That(threshold.GetValue(0), Is.EqualTo(after));

                // A choice button: one click, one step.
                var mode = Find(window, "ParamChoice", "Mode");
                var modeParam = Global(m, "Mode");
                int oldMode = modeParam.GetValue(0);
                var cell = (Rect)mode.GetType().GetMethod("CellBounds")!.Invoke(mode, new object[] { 2 })!;
                Click(window, At(mode, window, cell.Center.X, cell.Center.Y));
                Assert.That(modeParam.GetValue(0), Is.EqualTo(2), "a click picks the choice");
                Core.SongCore.Undo();
                Assert.That(modeParam.GetValue(0), Is.EqualTo(oldMode), "undo puts the choice back");
            }
            finally
            {
                Remove(m);
            }
        }

        /// <summary>
        /// One UI tick of the window's editor: what its 33 ms timer does (the headless platform runs timers only now and then, so the
        /// test makes the tick). The engine is not run: a change from outside must show without a tick of the engine's, which is when a
        /// parameter's events are sent.
        /// </summary>
        static void UiTick(Window window)
        {
            var editor = window.GetVisualDescendants().OfType<Control>().First(c => c.GetType().BaseType?.Name == "NeoEditor" || c.GetType().BaseType?.BaseType?.Name == "NeoEditor");
            Assert.That((bool)Get(editor, "IsPolling"), Is.True, "the editor looks at its parameters every UI tick");
            editor.GetType().GetMethod("PollNow", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!.Invoke(editor, null);
            Dispatcher.UIThread.RunJobs();
        }

        static JsonObject CallAgent(string tool, JsonObject args)
        {
            var message = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = 1,
                ["method"] = "tools/call",
                ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = args },
            };
            var task = Studio.Host.Agent.Host.Server.HandleAsync(message, new McpSession(), _ => Task.CompletedTask, CancellationToken.None);
            var until = DateTime.UtcNow.AddSeconds(60);
            while (!task.IsCompleted)
            {
                Dispatcher.UIThread.RunJobs();
                if (DateTime.UtcNow > until) Assert.Fail($"{tool} didn't answer in time");
                Thread.Sleep(2);
            }
            var result = task.GetAwaiter().GetResult()!["result"]!.AsObject();
            Assert.That(result["isError"]?.GetValue<bool>() == true, Is.False, result.ToJsonString());
            return result;
        }

        // Outside changes (an agent's, a MIDI map's, automation's, a modulator's) all reach a parameter through SetValue, flagged as not
        // for recording (1 << 16) or not. The parameter's events tell the editor in the engine's next tick; the editor also looks at the
        // parameters it shows every UI tick (NeoEditor, EditorContext.PollOutside), so a knob is the parameter's value whatever the
        // engine is doing. One place for every Neo editor (the shared editor kit).
        [AvaloniaTest]
        public void AKnobFollowsAChangeFromTheAgentAndFromAutomationWithinOneTick()
        {
            var m = Add("Neo Comp", "Follow Comp");
            try
            {
                var window = OpenEditor(m);
                var knob = Find(window, "ParamKnob", "Threshold");
                var threshold = Global(m, "Threshold");
                double Shown() => (double)Get(knob, "Value");
                // The editor kit is compiled into each machine's assembly: its types are reached by name.
                var binding = Get(knob, "Binding");
                double Norm(int raw) => (double)binding.GetType().GetMethod("Normalized")!.Invoke(binding, new object[] { raw })!;
                var def = Get(binding, "Def");
                string Describe(int raw) => (string)def.GetType().GetMethod("Describe")!.Invoke(def, new object[] { raw })!;

                // The agent's tool path: param_set.
                int start = threshold.GetValue(0);
                double was = Shown();
                CallAgent("param_set", new JsonObject
                {
                    ["machine"] = "Follow Comp",
                    ["changes"] = new JsonArray(new JsonObject { ["param"] = "Threshold", ["value"] = "-20 dB" }),
                });
                int viaAgent = threshold.GetValue(0);
                Assert.That(viaAgent, Is.Not.EqualTo(start), "param_set moved the parameter");
                UiTick(window);
                Assert.That(Shown(), Is.Not.EqualTo(was).And.EqualTo(Norm(viaAgent)).Within(1e-9), "the knob followed the agent within one tick");
                Assert.That(Get(knob, "ValueText"), Is.EqualTo(Describe(viaAgent)), "and shows its value");

                // Automation: the engine writes the played value with the not-recorded flag, as WorkManager does for a clip's envelope.
                was = Shown();
                int viaAutomation = viaAgent > 400 ? 150 : 850;
                threshold.SetValue(0 | (1 << 16), viaAutomation);
                UiTick(window);
                Assert.That(Shown(), Is.Not.EqualTo(was).And.EqualTo(Norm(viaAutomation)).Within(1e-9), "the knob followed automation within one tick");
                Assert.That(Get(knob, "ValueText"), Is.EqualTo(Describe(viaAutomation)));

                // A recorded write (a MIDI map's knob while the song records) too.
                was = Shown();
                int viaMap = viaAutomation > 400 ? 100 : 900;
                threshold.SetValue(0, viaMap);
                UiTick(window);
                Assert.That(Shown(), Is.Not.EqualTo(was).And.EqualTo(Norm(viaMap)).Within(1e-9), "the knob followed a MIDI map within one tick");
            }
            finally
            {
                Remove(m);
            }
        }

        // SYN1 (docs/sdk/tempo-sync.md): param_set takes "1/8 dotted" for a timing's division, sets its Feel (and puts a Free time on Song
        // tempo) through the manifest's timings, and the editor's tempo-time knob shows it.
        [AvaloniaTest]
        public void AnAgentSetsADivisionWithItsFeelThroughParamSetAndTheKnobShowsIt()
        {
            JsonObject Set(string machine, params (string Param, string Value)[] changes) => CallAgent("param_set", new JsonObject
            {
                ["machine"] = machine,
                ["changes"] = new JsonArray(changes.Select(c => (JsonNode)new JsonObject { ["param"] = c.Param, ["value"] = c.Value }).ToArray()),
            });
            int Raw(IMachine m, string name) => Global(m, name).GetValue(0);
            string Text(IMachine m, string name) { var p = Global(m, name); return p.DescribeValue(p.GetValue(0)); }

            // Free is an entry of the division list (Neo LFO): "1/8 dotted" is the division 1/8 and the Feel Dotted.
            var lfo = Add("Neo LFO", "Syn Lfo");
            var arp = Add("Neo Arp", "Syn Arp");
            var filter = Add("Neo Filter", "Syn Filter");
            try
            {
                var window = OpenEditor(lfo);
                var knob = Find(window, "TimingKnob", "Rate");
                Set("Syn Lfo", ("Sync", "1/8 dotted"));
                Assert.That(Text(lfo, "Sync"), Is.EqualTo("1/8"));
                Assert.That(Text(lfo, "Feel"), Is.EqualTo("Dotted"));
                UiTick(window);
                Assert.That(Get(knob, "ValueText"), Is.EqualTo("1/8 dotted"), "the knob reads what the agent set");
                Set("Syn Lfo", ("Sync", "1/16 quintuplet"));
                Assert.That((Text(lfo, "Sync"), Text(lfo, "Feel")), Is.EqualTo(("1/16", "Quintuplet")));
                Set("Syn Lfo", ("Sync", "1 bar triplet"));
                Assert.That((Text(lfo, "Sync"), Text(lfo, "Feel")), Is.EqualTo(("1 bar", "Triplet")));
                Set("Syn Lfo", ("Sync", "1/4"));
                Assert.That(Text(lfo, "Sync"), Is.EqualTo("1/4"));
                Assert.That(Text(lfo, "Feel"), Is.EqualTo("Triplet"), "a plain division leaves the Feel as it is");
                Set("Syn Lfo", ("Sync", "Free"));
                Assert.That(Raw(lfo, "Sync"), Is.EqualTo(0));
                Assert.That(() => Set("Syn Lfo", ("Sync", "1/8 sextuplet")), Throws.Exception, "a feel the machine does not have is refused");

                // A separate Timing switch (Neo Arp): a division puts it on Song tempo, a Free time machine too.
                Set("Syn Arp", ("Timing", "Free time"));
                Assert.That(Raw(arp, "Timing"), Is.EqualTo(1));
                Set("Syn Arp", ("Rate", "1/16 triplet"));
                Assert.That((Text(arp, "Rate"), Text(arp, "Feel"), Raw(arp, "Timing")), Is.EqualTo(("1/16", "Triplet", 0)), "the division, its Feel and Song tempo");
                Set("Syn Arp", ("Rate", "2 bars"));
                Assert.That(Text(arp, "Rate"), Is.EqualTo("2 bars"), "the appended divisions are named too");

                // "1/16 triplet" is the plain 1/16 with the Feel (Neo Filter).
                Set("Syn Filter", ("LFO sync", "1/16 triplet"));
                Assert.That((Text(filter, "LFO sync"), Text(filter, "LFO feel")), Is.EqualTo(("1/16", "Triplet")));
                Set("Syn Filter", ("LFO sync", "1/8d"));
                Assert.That(Text(filter, "LFO sync"), Is.EqualTo("1/8D"), "the list's own word is taken as it is (the old inline entry, the same song as before)");
            }
            finally
            {
                Remove(lfo, arp, filter);
            }
        }

        // The same through every editor kit knob of several machines: each knob of the editor, written from outside, shows it after a tick.
        [AvaloniaTest]
        [TestCase("Neo Comp")]
        [TestCase("Neo Lo-Fi")]
        [TestCase("Neo Poly")]
        [TestCase("Neo Filter")]
        [TestCase("Neo Drums")]
        public void EveryKnobOfAnEditorFollowsAnOutsideWrite(string gear)
        {
            var m = Add(gear, "Follow " + gear);
            try
            {
                var window = OpenEditor(m);
                var knobs = Controls(window, "ParamKnob").ToList();
                Assert.That(knobs, Is.Not.Empty, gear + " has knobs");
                var group = m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global);
                int checkedKnobs = 0;
                foreach (var knob in knobs)
                {
                    int index = (int)Get(knob, "ParamIndex");
                    var binding = Get(knob, "Binding");
                    var parameter = group.Parameters[index];
                    int now = parameter.GetValue(0);
                    int target = now - parameter.MinValue > parameter.MaxValue - now ? (parameter.MinValue + now) / 2 : (now + parameter.MaxValue) / 2;
                    if (target == now) continue;
                    parameter.SetValue(0 | (1 << 16), target);
                    UiTick(window);
                    Assert.That((double)Get(knob, "Value"), Is.EqualTo((double)binding.GetType().GetMethod("Normalized")!.Invoke(binding, new object[] { target })!).Within(1e-9), $"{gear}: {AutomationProperties.GetName(knob)} followed");
                    checkedKnobs++;
                }
                Assert.That(checkedKnobs, Is.GreaterThan(0));
            }
            finally
            {
                Remove(m);
            }
        }

        [AvaloniaTest]
        public void APresetLoadsFromTheBar()
        {
            var m = Add("Neo Comp", "Preset Comp");
            try
            {
                var window = OpenEditor(m);
                var bar = Find(window, "PresetBar", "Presets");
                var names = m.GetPresetNames().Where(n => n != "<default>").OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
                Assert.That(names, Has.Count.GreaterThan(3), "Neo Comp ships presets");
                var globals = m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global).Parameters;
                int[] Values() => globals.Select(p => p.GetValue(0)).ToArray();
                int[] Expected(string preset) => globals.Select(p => m.GetPreset(preset).GetValueOrDefault(p, 0)).ToArray();
                var defaults = Values();

                // The next arrow: the first preset.
                Click(window, At(bar, window, 203, 12));
                Assert.That(Get(bar, "Current"), Is.EqualTo(names[0]));
                Assert.That(Values(), Is.EqualTo(Expected(names[0])), "its values are set");

                // The list: grouped by the name's prefix; pick one.
                Click(window, At(bar, window, 100, 12));
                var menu = (ContextMenu)Get(bar, "Menu");
                Assert.That(menu, Is.Not.Null, "the name opens the list");
                Assert.That(menu.IsOpen, Is.True);
                string pick = names.First(n => n.StartsWith("Glue"));
                var group = menu.Items.OfType<MenuItem>().Single(i => (string)i.Header! == "Glue");
                var item = group.Items.OfType<MenuItem>().Single(i => (string)i.Header! == pick);
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                menu.Close();
                Assert.That(Get(bar, "Current"), Is.EqualTo(pick));
                Assert.That(Values(), Is.EqualTo(Expected(pick)));
                Run(0.05);
                Studio.Screenshot(window, "neo-comp-editor-preset");

                // Each load is one undo step.
                Core.SongCore.Undo();
                Assert.That(Values(), Is.EqualTo(Expected(names[0])), "undo goes back to the previous preset");
                Core.SongCore.Undo();
                Assert.That(Values(), Is.EqualTo(defaults), "and to the sound before it");
            }
            finally
            {
                Remove(m);
            }
        }

        [AvaloniaTest]
        public void ThePresetBarNamesTheSoundsPresetAndMarksItEdited()
        {
            // UI gallery review: the bar said "Presets" until a preset was picked in the open editor, so a reopened editor
            // never named the sound. It names the preset loaded last (or the one the sound matches), marked "edited" once
            // a parameter moves off it.
            var m = Add("Neo Comp", "Named Comp");
            try
            {
                var window = OpenEditor(m);
                var bar = Find(window, "PresetBar", "Presets");
                Assert.That(Get(bar, "Current"), Is.EqualTo("Init"), "at its defaults: Init");
                Assert.That(Get(bar, "Edited"), Is.False);

                // A preset from the list.
                var names = m.GetPresetNames().Where(n => n != "<default>").OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
                string pick = names.First(n => n.StartsWith("Glue"));
                Click(window, At(bar, window, 100, 12));
                var menu = (ContextMenu)Get(bar, "Menu");
                var item = menu.Items.OfType<MenuItem>().Single(i => (string)i.Header! == "Glue").Items.OfType<MenuItem>().Single(i => (string)i.Header! == pick);
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                menu.Close();
                Assert.That(Get(bar, "Current"), Is.EqualTo(pick));

                // Closed and opened again: the bar still names it.
                Core.UiHost.CloseWindows(m);
                window = OpenEditor(m);
                bar = Find(window, "PresetBar", "Presets");
                Assert.That(Get(bar, "Current"), Is.EqualTo(pick), "a reopened editor names the sound's preset");
                Assert.That(Get(bar, "Edited"), Is.False);

                // A parameter moved off it: edited; back: not.
                var threshold = Global(m, "Threshold");
                int was = threshold.GetValue(0);
                threshold.SetValue(0, was + 50);
                Run(0.05);
                Assert.That(Get(bar, "Current"), Is.EqualTo(pick), "still that preset …");
                Assert.That(Get(bar, "Edited"), Is.True, "… edited");
                Frame(window, "neo-comp-editor-preset-edited");
                threshold.SetValue(0, was);
                Run(0.05);
                Assert.That(Get(bar, "Edited"), Is.False, "its own values again: not edited");

                // Undoing the load: the defaults again.
                Core.SongCore.Undo();
                Run(0.05);
                Assert.That(Get(bar, "Current"), Is.EqualTo("Init"), "undo: the sound is the defaults again");
            }
            finally
            {
                Remove(m);
            }
        }

        [AvaloniaTest]
        public void SwitchesAreTogglesThatLightOnlyWhenOn()
        {
            // UI gallery review (mac-401, mac-410, mac-414): a switch was drawn "Off | On" with the lit segment "Off", so an
            // accent-lit control could mean off. One toggle named for its function, lit only when on; one click, one step.
            var m = Add("Neo Comp", "Toggle Comp");
            try
            {
                var window = OpenEditor(m);
                var makeup = Find(window, "ParamChoice", "Auto Makeup");
                Assert.That((bool)Get(makeup, "IsToggle"), Is.True, "Auto makeup is a toggle");
                Assert.That(Controls(window, "ParamChoice").Where(c => (bool)Get(c, "IsToggle")).Select(c => AutomationProperties.GetName(c)),
                    Is.EquivalentTo(new[] { "Auto Release", "Auto Makeup" }), "Neo Comp's two switches; its choices stay rows");
                var area = BoundsIn(makeup, window);
                var param = Global(m, "Auto makeup");
                Assert.That(param.GetValue(0), Is.EqualTo(0));
                var off = Frame(window);
                Assert.That(Count(off, area, Rgb(MachineCategory.Dynamics), 60), Is.EqualTo(0), "off: nothing in the accent");
                var stack = Core.SongCore.ActionStack;
                int steps = stack.Actions.Count();
                var button = (Rect)makeup.GetType().GetMethod("CellBounds")!.Invoke(makeup, new object[] { 0 })!;
                Click(window, At(makeup, window, button.Center.X, button.Center.Y));
                Assert.That(param.GetValue(0), Is.EqualTo(1), "a click switches it on");
                Assert.That(stack.Actions.Count(), Is.EqualTo(steps + 1), "one undo step");
                Assert.That((bool)Get(makeup, "IsOn"), Is.True);
                var on = Frame(window, "neo-comp-editor-toggle-on");
                Assert.That(Count(on, area, Rgb(MachineCategory.Dynamics), 60), Is.GreaterThan(30), "on: lit in the accent");
                Click(window, At(makeup, window, button.Center.X, button.Center.Y));
                Assert.That(param.GetValue(0), Is.EqualTo(0), "and off again");
            }
            finally
            {
                Remove(m);
            }
        }

        [AvaloniaTest]
        public void AFixedMachineWindowIsClampedAgainWhenTheScreenChanges()
        {
            // The work area changes (another screen, another scale): a fixed window follows it, content scrolling inside.
            var area = MachineWindowFit.WorkArea;
            var size = new Size(1920, 1080);
            MachineWindowFit.WorkArea = w => size;
            var poly = Add("Neo Poly", "Fit Poly Screen");
            try
            {
                var window = OpenEditor(poly);
                window.UpdateLayout();
                Assert.That(window.CanResize, Is.False);
                Assert.That(window.MaxHeight, Is.EqualTo(1080 - MachineWindowFit.FrameHeight));
                size = new Size(1280, 600);
                MachineWindowFit.Apply(window);
                Dispatcher.UIThread.RunJobs();
                window.CaptureRenderedFrame();
                Assert.That(window.MaxHeight, Is.EqualTo(600 - MachineWindowFit.FrameHeight), "clamped to the smaller screen");
                Assert.That(window.ClientSize.Height, Is.LessThanOrEqualTo(600 - MachineWindowFit.FrameHeight + 0.5));
                Assert.That(window.CanResize, Is.False, "still fixed");
                var scroller = StudioMachineUiHost.ContentOf(window)!.GetVisualAncestors().OfType<ScrollViewer>().First();
                Assert.That(scroller.Extent.Height, Is.GreaterThan(scroller.Viewport.Height), "the rest scrolls inside the window");
                size = new Size(1920, 1080);
                MachineWindowFit.Apply(window);
                Dispatcher.UIThread.RunJobs();
                window.CaptureRenderedFrame();
                Assert.That(window.ClientSize.Height, Is.GreaterThan(600), "a larger screen gives it its whole size back");
                Assert.That(window.CanResize, Is.False, "and it stays fixed");
            }
            finally
            {
                MachineWindowFit.WorkArea = area;
                Remove(poly);
            }
        }

        [AvaloniaTest]
        public void NeoTuneDrawsTheVoiceAndTheCorrectedVoiceAndItsKeyboardMutesANote()
        {
            // neo-tune.md §6: a voice sung through the machine (its Work, offline) is drawn on the piano roll, the voice in grey and the
            // corrected voice in the accent colour; a click on a key of the scale keyboard mutes that note (the scale turns into Custom
            // with the notes it had, without that one), and a second click enables it again.
            var m = Add("Neo Tune", "Tune Live");
            try
            {
                var window = OpenEditor(m);
                WaitReady(m, window);
                var instance = m.ManagedMachine;
                var work = instance.GetType().GetMethod("Work", new[] { typeof(Buzz.MachineInterface.Sample[]), typeof(Buzz.MachineInterface.Sample[]), typeof(int), typeof(Buzz.MachineInterface.WorkModes) })!;
                int rate = ReBuzzCore.masterInfo.SamplesPerSec;
                Global(m, "Retune speed").SetValue(0, 0);
                var input = new Buzz.MachineInterface.Sample[256];
                var output = new Buzz.MachineInterface.Sample[256];
                double phase = 0;
                long n = 0;
                // 6 s of a vowel-like voice: harmonics that fall off, 5.5 Hz vibrato of +/-30 cents, a note every 0.75 s on a slightly flat A major scale.
                int[] steps = { 0, 2, 4, 5, 7, 9, 11, 12 };
                for (int block = 0; block < 6 * rate / 256; block++)
                {
                    for (int i = 0; i < 256; i++, n++)
                    {
                        double t = n / (double)rate;
                        double midi = 57 + steps[(int)(t / 0.75) % steps.Length] - 0.35 + 0.3 * Math.Sin(2 * Math.PI * 5.5 * t);
                        double f = 440.0 * Math.Pow(2, (midi - 69) / 12);
                        phase += 2 * Math.PI * f / rate;
                        double v = 0;
                        for (int h = 1; h <= 12; h++) v += Math.Sin(h * phase) / (h * h * 0.6 + 1);
                        input[i] = new Buzz.MachineInterface.Sample((float)(v * 7000), (float)(v * 7000));
                    }
                    lock (ReBuzzCore.AudioLock) work.Invoke(instance, new object[] { output, input, 256, Buzz.MachineInterface.WorkModes.WM_READWRITE });
                }
                Dispatcher.UIThread.RunJobs();
                var frame = Frame(window, "neo-tune-editor-live");
                var roll = Controls(window, "GraphView").Single(g => g.Bounds.Width >= 379 && Math.Abs(g.Bounds.Height - 150) < 1);   // UX33: the picture takes the editor's width
                var area = BoundsIn(roll, window);
                uint accent = Rgb(MachineCategory.Modulation), grey = 0x8A92A0;
                int corrected = Count(frame, area, accent, 60), heard = Count(frame, area, grey, 40);
                TestContext.Out.WriteLine($"Neo Tune's roll: {corrected} accent pixels, {heard} grey");
                Assert.That(corrected, Is.GreaterThan(150), "the corrected voice is drawn");
                Assert.That(heard, Is.GreaterThan(40), "the voice is drawn");

                // The scale keyboard: C major from C (the default), then a click on E (the third white key) mutes it.
                var keys = Controls(window, "InteractiveGraph").Single(g => g.Bounds.Width >= 379 && Math.Abs(g.Bounds.Height - 46) < 1);
                var scale = Global(m, "Scale");
                var notes = Global(m, "Custom notes");
                Assert.That(scale.GetValue(0), Is.EqualTo(1), "Major to start with");
                double x = 2 + 2.5 * (keys.Bounds.Width - 4) / 7.0, y = 2 + (46 - 4) * 0.85;
                Click(window, At(keys, window, x, y));
                Dispatcher.UIThread.RunJobs();
                int cMajor = 0b101010110101;
                Assert.That(scale.GetValue(0), Is.EqualTo(12), "the scale turned into Custom");
                Assert.That(notes.GetValue(0), Is.EqualTo(cMajor & ~(1 << 4)), "C major without E");
                Click(window, At(keys, window, x, y));
                Dispatcher.UIThread.RunJobs();
                Assert.That(notes.GetValue(0), Is.EqualTo(cMajor), "E enabled again");
                Frame(window, "neo-tune-editor-custom");
            }
            finally
            {
                lock (ReBuzzCore.AudioLock) Core.Playing = false;
                Remove(m);
            }
        }

        [AvaloniaTest]
        public void MachineWindowsStayInsideTheScreensWorkAreaAndScroll()
        {
            // UI gallery review: Neo FM6's, Neo Poly's and Neo Wave's editors (942–1000 pt tall) were fixed in size and the
            // parameter window 1080 pt, taller than a laptop's screen. On a 1280 × 720 work area each window stays inside it;
            // an editor window is a fixed size (not resizable, no maximise) and keeps its own layout, scrolling inside the
            // clamped window; the parameter window stays resizable.
            var area = MachineWindowFit.WorkArea;
            MachineWindowFit.WorkArea = w => new Size(1280, 720);
            var wave = Add("Neo Wave", "Fit Wave");
            var poly = Add("Neo Poly", "Fit Poly", 0.3f, 0.6f);
            try
            {
                double maxH = 720 - MachineWindowFit.FrameHeight;
                var window = OpenEditor(wave);
                WaitReady(wave, window);
                window.UpdateLayout();
                var editor = StudioMachineUiHost.ContentOf(window)!;
                Assert.That(editor.GetType().Name, Is.EqualTo("NeoWaveEditor"));
                Assert.That(window.ClientSize.Height, Is.LessThanOrEqualTo(maxH + 0.5), "the window inside the work area");
                Assert.That(window.CanResize, Is.False, "a fixed size, not resizable");
                Assert.That(window.CanMaximize, Is.False, "no zoom or maximise");
                editor.Measure(Size.Infinity);
                Assert.That(editor.Bounds.Height, Is.EqualTo(editor.DesiredSize.Height).Within(1), "the editor at its own height: never squashed");
                Assert.That(editor.Bounds.Height, Is.GreaterThan(window.ClientSize.Height + 100), "taller than the window");
                var scroller = editor.GetVisualParent() as ScrollViewer ?? editor.GetVisualAncestors().OfType<ScrollViewer>().First();
                Assert.That(scroller.Extent.Height, Is.EqualTo(editor.Bounds.Height).Within(1), "all of it can be scrolled to");
                scroller.Offset = new Vector(0, editor.Bounds.Height);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.That(scroller.Offset.Y, Is.EqualTo(scroller.Extent.Height - scroller.Viewport.Height).Within(1), "scrolled to its bottom");
                Studio.Screenshot(window, "neo-wave-editor-small-screen");

                Core.UiHost.OpenParameterWindow(poly, null);
                var parameters = StudioMachineUiHost.ParameterWindowOf(poly)!;
                Dispatcher.UIThread.RunJobs();
                parameters.UpdateLayout();
                parameters.CaptureRenderedFrame();
                Assert.That(parameters.ClientSize.Height, Is.LessThanOrEqualTo(maxH + 0.5), "the parameter window inside the work area");
                Assert.That(parameters.CanResize, Is.True, "the parameter window is under its own design review: resizable as before");
                Studio.Screenshot(parameters, "parameters-neo-poly-small-screen");
            }
            finally
            {
                MachineWindowFit.WorkArea = area;
                Remove(poly, wave);
            }
        }

        [AvaloniaTest]
        public void TheLivePartsDrawWhatTheAudioDoes()
        {
            // Neo Poly → Neo EQ → Neo Analyzer → Master, a chord held.
            var master = Core.SongCore.MachinesList.First(m => m.DLL.Info.Type == MachineType.Master);
            var poly = Add("Neo Poly", "Live Poly", -0.6f, 0);
            var eq = Add("Neo EQ", "Live EQ", -0.2f, 0);
            var analyzer = Add("Neo Analyzer", "Live Analyzer", 0.2f, 0);
            try
            {
                Core.SongCore.ConnectMachines(poly, eq, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                Core.SongCore.ConnectMachines(eq, analyzer, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                Core.SongCore.ConnectMachines(analyzer, master, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                var polyWindow = OpenEditor(poly);
                var eqWindow = OpenEditor(eq);
                var analyzerWindow = OpenEditor(analyzer);
                Run(0.2);
                var polyQuiet = Frame(polyWindow);
                var eqQuiet = Frame(eqWindow);
                var analyzerQuiet = Frame(analyzerWindow);

                poly.TrackCount = Math.Max(poly.TrackCount, 3);
                var note = poly.ParameterGroups[2].Parameters.First(p => p.Name == "Note");
                int[] chord = { (3 << 4) + 1, (3 << 4) + 5, (3 << 4) + 8 };   // C-3, E-3, G-3
                for (int t = 0; t < chord.Length; t++) note.SetValue(t, chord[t]);
                Run(1.0);
                var polyLoud = Frame(polyWindow, "neo-poly-editor-live");
                var eqLoud = Frame(eqWindow, "neo-eq-editor-live");
                var analyzerLoud = Frame(analyzerWindow, "neo-analyzer-editor-live");

                Assert.Multiple(() =>
                {
                    // Neo Poly's output meter: its bar, in the accent (or red above 0 dB).
                    var meter = BoundsIn(Find(polyWindow, "Meter", "Output"), polyWindow);
                    Assert.That(Count(polyQuiet, meter, Rgb(MachineCategory.Synth)), Is.EqualTo(0), "silent: no bar");
                    Assert.That(Count(polyLoud, meter, Rgb(MachineCategory.Synth)) + Count(polyLoud, meter, Over), Is.GreaterThan(40), "Neo Poly's meter shows the chord");

                    // Neo EQ: the response curve always; the output spectrum under it once audio runs.
                    var graph = BoundsIn(Controls(eqWindow, "InteractiveGraph").Single(), eqWindow);
                    Assert.That(Count(eqQuiet, graph, Rgb(MachineCategory.EqFilter)), Is.GreaterThan(300), "Neo EQ's response curve");
                    Assert.That(Changed(eqQuiet, eqLoud, graph), Is.GreaterThan(1500), "Neo EQ's spectrum shows the chord");
                    var eqOut = BoundsIn(Find(eqWindow, "Meter", "Output"), eqWindow);
                    Assert.That(Count(eqLoud, eqOut, Rgb(MachineCategory.EqFilter)) + Count(eqLoud, eqOut, Over), Is.GreaterThan(40), "Neo EQ's output meter");

                    // Neo Analyzer: the spectrum (and loudness, stereo) from the engine's snapshots.
                    var spectrum = BoundsIn(Controls(analyzerWindow, "GraphView").First(g => g.Bounds.Width >= 590), analyzerWindow);
                    Assert.That(Changed(analyzerQuiet, analyzerLoud, spectrum), Is.GreaterThan(3000), "Neo Analyzer's spectrum shows the chord");
                    var loudness = BoundsIn(Controls(analyzerWindow, "GraphView").First(g => Math.Abs(g.Bounds.Width - 250) < 1), analyzerWindow);
                    Assert.That(Changed(analyzerQuiet, analyzerLoud, loudness), Is.GreaterThan(300), "its loudness meters move");

                    // They redraw on their own while shown.
                    Assert.That(Controls(analyzerWindow, "GraphView").Count(g => (bool)Get(g, "Animating")), Is.GreaterThan(3), "the analyzer's graphs animate");
                });

                for (int t = 0; t < chord.Length; t++) note.SetValue(t, BuzzGUI.Common.BuzzNote.Off);
                Run(0.1);
            }
            finally
            {
                Remove(analyzer, eq, poly);
            }
        }

        /// <summary>The sequence number of the newest snapshot a Neo Analyzer's or Neo Scope's engine has published (through reflection).</summary>
        static long NewestSnapshot(MachineCore m)
        {
            var engine = Get(m.ManagedMachine, "Engine");
            var read = engine.GetType().GetMethod("Read")!;
            var snapshot = Activator.CreateInstance(read.GetParameters()[0].ParameterType)!;
            read.Invoke(engine, new[] { snapshot });
            return (long)snapshot.GetType().GetField("Sequence")!.GetValue(snapshot)!;
        }

        [AvaloniaTest]
        public void TheAnalysisEditorsDrawTheNewestSnapshotAfterEveryRender()
        {
            // Neo Poly (a chord held) → Neo Analyzer → Neo Scope → Master, both editors open. A frame of one of an editor's
            // graphs, a short offline render (a few blocks, a few ms of wall clock here), another frame: the second draws the
            // engine's newest snapshot, not the first frame's. The editors copied the snapshot at most every 10 ms of wall
            // clock, so a render that outran that left the next frame drawing the one before (Fork Mac 41966698814: Neo
            // Scope's; Neo Analyzer's had the same throttle). The frames are one graph each, the smallest, drawn into a bitmap:
            // a whole window's frame can take the 10 ms by itself.
            var master = Core.SongCore.MachinesList.First(m => m.DLL.Info.Type == MachineType.Master);
            var poly = Add("Neo Poly", "Fresh Poly", -0.6f, 0);
            var analyzer = Add("Neo Analyzer", "Fresh Analyzer", -0.2f, 0);
            var scope = Add("Neo Scope", "Fresh Scope", 0.2f, 0);
            var note = poly.ParameterGroups[2].Parameters.First(p => p.Name == "Note");
            int[] chord = { (3 << 4) + 1, (3 << 4) + 5, (3 << 4) + 8 };   // C-3, E-3, G-3
            try
            {
                Core.SongCore.ConnectMachines(poly, analyzer, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                Core.SongCore.ConnectMachines(analyzer, scope, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                Core.SongCore.ConnectMachines(scope, master, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                poly.TrackCount = Math.Max(poly.TrackCount, 3);
                for (int t = 0; t < chord.Length; t++) note.SetValue(t, chord[t]);
                var editors = new[] { (Machine: analyzer, Window: OpenEditor(analyzer)), (Machine: scope, Window: OpenEditor(scope)) };
                Run(0.2);
                Assert.Multiple(() =>
                {
                    foreach (var (machine, window) in editors)
                    {
                        var live = Get(StudioMachineUiHost.ContentOf(window)!, "Data");
                        var snapshot = Field(live, "Snapshot");
                        var graph = Controls(window, "GraphView").OrderBy(g => g.Bounds.Width * g.Bounds.Height).First();
                        using var bitmap = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(graph.Bounds.Width), (int)Math.Ceiling(graph.Bounds.Height)));
                        long Drawn()
                        {
                            bitmap.Render(graph);
                            return (long)Field(snapshot, "Sequence");
                        }
                        long drawn = Drawn();
                        Assert.That(drawn, Is.EqualTo(NewestSnapshot(machine)), $"{machine.Name}: the first frame draws the newest snapshot");
                        for (int k = 0; k < 8; k++)
                        {
                            var clock = System.Diagnostics.Stopwatch.StartNew();
                            Run(0.05);
                            long next = Drawn();
                            double ms = clock.Elapsed.TotalMilliseconds;
                            long newest = NewestSnapshot(machine);
                            Assert.That(next, Is.Not.EqualTo(drawn), $"{machine.Name}: the frame after a render {ms:F1} ms long draws another snapshot than the one before");
                            Assert.That(next, Is.EqualTo(newest), $"{machine.Name}: the engine's newest");
                            drawn = next;
                        }
                    }
                });
            }
            finally
            {
                for (int t = 0; t < chord.Length; t++) note.SetValue(t, BuzzGUI.Common.BuzzNote.Off);
                Run(0.1);
                Remove(scope, analyzer, poly);
            }
        }

        [AvaloniaTest]
        public void NeoEnsemblesSweepFollowsItsModeAndItsLfo()
        {
            // Neo Poly → Neo Ensemble → Master, a chord held. In each mode the sweep's picture moves with the
            // LFO (the chorus voices' delays, the flanger's comb, the phaser's notches), and the output meter
            // shows the chord.
            var master = Core.SongCore.MachinesList.First(m => m.DLL.Info.Type == MachineType.Master);
            var poly = Add("Neo Poly", "Sweep Poly", -0.6f, 0);
            var ensemble = Add("Neo Ensemble", "Sweep Ensemble", 0, 0);
            try
            {
                Core.SongCore.ConnectMachines(poly, ensemble, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                Core.SongCore.ConnectMachines(ensemble, master, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                var window = OpenEditor(ensemble);
                poly.TrackCount = Math.Max(poly.TrackCount, 3);
                var note = poly.ParameterGroups[2].Parameters.First(p => p.Name == "Note");
                int[] chord = { (3 << 4) + 1, (3 << 4) + 5, (3 << 4) + 8 };   // C-3, E-3, G-3
                for (int t = 0; t < chord.Length; t++) note.SetValue(t, chord[t]);
                Global(ensemble, "Rate").SetValue(0, 700);       // 2 Hz: the picture moves between frames
                var sweepView = Controls(window, "GraphView").First(g => Math.Abs(g.Bounds.Width - 300) < 1);
                var sweep = BoundsIn(sweepView, window);
                var meter = BoundsIn(Find(window, "Meter", "Output"), window);
                Assert.Multiple(() =>
                {
                    foreach (var (mode, shot) in new[] { (0, "neo-ensemble-editor-chorus"), (1, "neo-ensemble-editor-flanger"), (2, "neo-ensemble-editor-phaser") })
                    {
                        Global(ensemble, "Mode").SetValue(0, mode);
                        if (mode == 1) Global(ensemble, "Feedback").SetValue(0, 1700);
                        Run(0.3);
                        var a = Frame(window);
                        Run(0.12);
                        var b = Frame(window, shot);
                        Assert.That(Changed(a, b, sweep), Is.GreaterThan(400), $"mode {mode}: the sweep's picture moves with the LFO");
                        Assert.That(Count(b, meter, Rgb(MachineCategory.Modulation)) + Count(b, meter, Over), Is.GreaterThan(40), $"mode {mode}: the output meter shows the chord");
                    }
                    Assert.That((bool)Get(sweepView, "Animating"), Is.True, "the sweep redraws on its own while shown");
                });
                for (int t = 0; t < chord.Length; t++) note.SetValue(t, BuzzGUI.Common.BuzzNote.Off);
                Run(0.1);
            }
            finally
            {
                Remove(ensemble, poly);
            }
        }

        [AvaloniaTest]
        public void NeoDelaysEchoesFollowItsModeAndTimeAndItsMetersTheSound()
        {
            // Neo Poly → Neo Delay → Master, a chord held. The echoes' picture changes with the mode and the time (Stereo, then
            // Ping-pong, then Cross a dotted quarter with the right line longer), the output meter shows the chord, and with
            // Duck on the ducking meter shows the echoes turned down while the chord plays.
            var master = Core.SongCore.MachinesList.First(m => m.DLL.Info.Type == MachineType.Master);
            var poly = Add("Neo Poly", "Echo Poly", -0.6f, 0);
            var delay = Add("Neo Delay", "Echo Delay", 0, 0);
            try
            {
                Core.SongCore.ConnectMachines(poly, delay, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                Core.SongCore.ConnectMachines(delay, master, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                var window = OpenEditor(delay);
                poly.TrackCount = Math.Max(poly.TrackCount, 3);
                var note = poly.ParameterGroups[2].Parameters.First(p => p.Name == "Note");
                int[] chord = { (3 << 4) + 1, (3 << 4) + 5, (3 << 4) + 8 };   // C-3, E-3, G-3
                for (int t = 0; t < chord.Length; t++) note.SetValue(t, chord[t]);
                var echoView = Controls(window, "GraphView").First(g => ToolTip.GetTip(g) is string tip && tip.StartsWith("The echoes"));   // UX31: the picture stretches, so no fixed width to find it by
                var echoes = BoundsIn(echoView, window);
                var meter = BoundsIn(Find(window, "Meter", "Output"), window);
                var ducking = BoundsIn(Find(window, "Meter", "Ducking"), window);
                Assert.Multiple(() =>
                {
                    var before = Frame(window);
                    foreach (var (mode, sync, offset, shot) in new[] { (0, 4, 500, "neo-delay-editor-stereo"), (1, 4, 500, "neo-delay-editor-pingpong"), (2, 5, 800, "neo-delay-editor-cross") })
                    {
                        Global(delay, "Mode").SetValue(0, mode);
                        Global(delay, "Sync").SetValue(0, sync);
                        Global(delay, "Offset").SetValue(0, offset);
                        Global(delay, "Feedback").SetValue(0, 1600);
                        Run(0.3);
                        var after = Frame(window, shot);
                        Assert.That(Changed(before, after, echoes), Is.GreaterThan(200), $"mode {mode}: the echoes' picture follows the mode and the time");
                        Assert.That(Count(after, meter, Rgb(MachineCategory.DelayReverb)) + Count(after, meter, Over), Is.GreaterThan(40), $"mode {mode}: the output meter shows the chord");
                        before = after;
                    }
                    Global(delay, "Duck").SetValue(0, 240);
                    Global(delay, "Duck threshold").SetValue(0, 300);
                    Run(0.3);
                    var ducked = Frame(window, "neo-delay-editor-ducking");
                    Assert.That(Count(ducked, ducking, Rgb(MachineCategory.DelayReverb)), Is.GreaterThan(30), "the ducking meter shows the echoes turned down");
                });
                for (int t = 0; t < chord.Length; t++) note.SetValue(t, BuzzGUI.Common.BuzzNote.Off);
                Run(0.1);
            }
            finally
            {
                Remove(delay, poly);
            }
        }

        [AvaloniaTest]
        public void NeoMultibandsCrossoversDragAndItsMetersShowEachBandsGainChange()
        {
            // Neo Poly → Neo Multiband → Master, a chord held, every band compressing hard. Dragging crossover 2's grip moves its
            // frequency as one undo step; each band's meter shows its cut in the band's colour; a click on band 3 in the graph
            // shows its controls; upward expansion on band 1 grows its meter up instead.
            var master = Core.SongCore.MachinesList.First(m => m.DLL.Info.Type == MachineType.Master);
            var poly = Add("Neo Poly", "Bands Poly", -0.6f, 0);
            var m = Add("Neo Multiband", "Bands", 0, 0);
            try
            {
                Core.SongCore.ConnectMachines(poly, m, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                Core.SongCore.ConnectMachines(m, master, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                for (int b = 1; b <= 4; b++)
                {
                    Global(m, $"B{b} threshold").SetValue(0, 0);    // −60 dB
                    Global(m, $"B{b} ratio").SetValue(0, 800);      // 8:1
                    Global(m, $"B{b} attack").SetValue(0, 300);     // fast
                }
                Global(m, "Phase").SetValue(0, 1);                  // minimum phase: the meters move at once
                var window = OpenEditor(m);
                poly.TrackCount = Math.Max(poly.TrackCount, 3);
                var note = poly.ParameterGroups[2].Parameters.First(p => p.Name == "Note");
                int[] chord = { (2 << 4) + 1, (4 << 4) + 5, (5 << 4) + 8 };   // C-2, E-4, G-5: something in every band
                for (int t = 0; t < chord.Length; t++) note.SetValue(t, chord[t]);
                Run(0.6);
                var graph = Controls(window, "InteractiveGraph").Single();
                var area = BoundsIn(graph, window);
                var meters = Controls(window, "GraphView").Where(g => Math.Abs(g.Bounds.Width - 30) < 1).OrderBy(g => BoundsIn(g, window).X).ToList();
                Assert.That(meters, Has.Count.EqualTo(4), "a meter per band");
                uint[] colours = Tokens.Series.Take(4).Select(c => c.Argb & 0xFFFFFF).ToArray();     // the series (ux-overhaul.md P2a)
                var f = Frame(window, "neo-multiband-editor-compressing");
                Assert.Multiple(() =>
                {
                    for (int b = 0; b < 4; b++)
                        Assert.That(Count(f, BoundsIn(meters[b], window), colours[b], 30), Is.GreaterThan(30), $"band {b + 1}'s meter shows its cut");
                });

                // Crossover 2's grip: at its frequency (1 kHz), the top of the plot (ResponseGraph's layout: 30 px left, 8 px top).
                var xo2 = Global(m, "Crossover 2");
                double hz0 = 20 * Math.Pow(1000, xo2.GetValue(0) / 10000.0);
                double plotW = area.Width - 38;
                double gx = area.X + 30 + Math.Log(hz0 / 20) / Math.Log(1000) * plotW, gy = area.Y + 8 + 6.5;
                int raw0 = xo2.GetValue(0), steps = Core.SongCore.ActionStack.Actions.Count();
                var grip = new Point(gx, gy + 40);
                MachineViewTests.Drag(window, grip, grip + new Point(60, 0));
                Assert.That(xo2.GetValue(0), Is.GreaterThan(raw0), "dragging right raises crossover 2");
                Assert.That(Core.SongCore.ActionStack.Actions.Count(), Is.EqualTo(steps + 1), "the drag is one undo step");
                Run(0.2);
                Frame(window, "neo-multiband-editor-dragged");
                Core.SongCore.Undo();
                Assert.That(xo2.GetValue(0), Is.EqualTo(raw0), "undo puts it back");

                // A click in band 3 (between 1 and 6 kHz) shows its controls.
                double x3 = area.X + 30 + Math.Log(2500 / 20.0) / Math.Log(1000) * plotW;
                MachineViewTests.Click(window, new Point(x3, area.Y + area.Height / 2));
                Run(0.05);
                Frame(window, "neo-multiband-editor-band3");
                var threshold = Controls(window, "ParamKnob").Where(k => k.IsEffectivelyVisible && AutomationProperties.GetName(k) == "Threshold").ToList();
                Assert.That(threshold, Has.Count.EqualTo(1), "one band's controls are shown");
                // It is band 3's: dragging it up raises B3 threshold.
                var b3 = Global(m, "B3 threshold");
                int t0 = b3.GetValue(0);
                var c = Centre(threshold[0], window);
                MachineViewTests.Drag(window, c, c - new Point(0, 40));
                Assert.That(b3.GetValue(0), Is.GreaterThan(t0), "the knob shown is band 3's threshold");

                // Upward expansion on band 1: its meter grows up from 0 dB.
                Global(m, "B1 ratio").SetValue(0, 0);                    // 0.5:1
                Global(m, "B1 threshold").SetValue(0, 300);             // −30 dB
                Global(m, "B1 range").SetValue(0, 120);                 // 12 dB
                Run(0.6);
                var up = Frame(window, "neo-multiband-editor-expanding");
                var box = BoundsIn(meters[0], window);
                var upper = new Rect(box.X, box.Y, box.Width, box.Height * 0.3);
                Assert.That(Count(up, upper, Tokens.Series[0].Argb & 0xFFFFFF, 120), Is.GreaterThan(20), "band 1's meter grows up while it expands");
                for (int t = 0; t < chord.Length; t++) note.SetValue(t, BuzzGUI.Common.BuzzNote.Off);
                Run(0.1);
            }
            finally
            {
                Remove(m, poly);
            }
        }

        [AvaloniaTest]
        public void DraggingABandInNeoEqsGraphIsOneUndoStep()
        {
            var m = Add("Neo EQ", "Drag EQ");
            try
            {
                var window = OpenEditor(m);
                var graph = Controls(window, "InteractiveGraph").Single();
                var area = BoundsIn(graph, window);
                // Band 3's handle (selected, 250 Hz, 0 dB): its colour's pixels, below the graph's caption.
                var f = Frame(window);
                double sx = 0, sy = 0;
                int n = 0;
                for (int y = (int)area.Top + 24; y < (int)area.Bottom - 16; y++)
                    for (int x = (int)area.Left + 30; x < (int)area.Right; x++)
                        if (Count(f, new Rect(x, y, 1, 1), 0xF5D547, 24) == 1) { sx += x; sy += y; n++; }
                Assert.That(n, Is.GreaterThan(30), "band 3's handle is drawn");
                var handle = new Point(sx / n, sy / n);
                var freq = Global(m, "B3 freq");
                var gain = Global(m, "B3 gain");
                int freq0 = freq.GetValue(0), gain0 = gain.GetValue(0), steps = Core.SongCore.ActionStack.Actions.Count();

                window.MouseDown(handle, MouseButton.Left);
                for (int d = 8; d <= 40; d += 8) window.MouseMove(handle + new Point(d, -d));
                window.MouseUp(handle + new Point(40, -40), MouseButton.Left);
                Assert.That(gain.GetValue(0), Is.GreaterThan(gain0), "dragging up raises the band's gain");
                Assert.That(freq.GetValue(0), Is.GreaterThan(freq0), "and right its frequency");
                Assert.That(Core.SongCore.ActionStack.Actions.Count(), Is.EqualTo(steps + 1), "the drag is one undo step");
                Run(0.05);
                Studio.Screenshot(window, "neo-eq-editor-dragged");

                Core.SongCore.Undo();
                Assert.That((freq.GetValue(0), gain.GetValue(0)), Is.EqualTo((freq0, gain0)), "undo puts the band back");
            }
            finally
            {
                Remove(m);
            }
        }

        [AvaloniaTest]
        public void NeoEqsGraphicModeShowsItsSlidersAndTheirCurve()
        {
            // machine-safety.md §4 (H2): Mode Graphic shows the 31 sliders on the graph with the response through them,
            // and the selected slider's knob below; the editor keeps its size. Drawing across the sliders sets them, as
            // one undo step; with a chord playing, the output spectrum shows under the curve.
            var master = Core.SongCore.MachinesList.First(m => m.DLL.Info.Type == MachineType.Master);
            var poly = Add("Neo Poly", "Graphic Poly", -0.6f, 0);
            var m = Add("Neo EQ", "Graphic EQ", 0, 0);
            try
            {
                Core.SongCore.ConnectMachines(poly, m, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                Core.SongCore.ConnectMachines(m, master, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                var window = OpenEditor(m);
                var size = window.ClientSize;
                var graph = Controls(window, "InteractiveGraph").Single();
                var area = BoundsIn(graph, window);
                var parametric = Frame(window);
                var stack = Core.SongCore.ActionStack;
                int steps = stack.Actions.Count();

                // The mode: a click on "Graphic".
                var mode = Find(window, "ParamChoice", "Mode");
                var cell = (Rect)mode.GetType().GetMethod("CellBounds")!.Invoke(mode, new object[] { 1 })!;
                Click(window, At(mode, window, cell.Center.X, cell.Center.Y));
                Assert.That(Global(m, "Mode").GetValue(0), Is.EqualTo(1), "a click picks Graphic");
                Assert.That(stack.Actions.Count(), Is.EqualTo(steps + 1), "one undo step");
                Run(0.05);
                var graphic = Frame(window, "neo-eq-editor-graphic");
                Assert.That(Changed(parametric, graphic, area), Is.GreaterThan(2000), "the graph shows the sliders");
                Assert.That(window.ClientSize.Width, Is.EqualTo(size.Width).Within(0.5), "the editor keeps its width");
                Assert.That(window.ClientSize.Height, Is.EqualTo(size.Height).Within(0.5), "and its height");
                var knob = Controls(window, "ParamKnob").Single(k => AutomationProperties.GetName(k) == "1 kHz");
                Assert.That(knob.IsEffectivelyVisible && knob.Opacity > 0 && knob.IsHitTestVisible, Is.True, "the selected slider's knob shows");

                // Draw: press beside the 1 kHz cap at +12 dB and drag right to the 2 kHz track at the same height.
                // The plot inside the graph, with the handles' room (11 px) around it: 41 px in, 12 down, 627 × 257 for
                // 20 Hz – 20 kHz and ±24 dB.
                double X(double hz) => 41 + Math.Log(hz / 20) / Math.Log(1000) * (graph.Bounds.Width - 53);
                double Y(double db) => 12 + (graph.Bounds.Height - 41) * (24 - db) / 48;
                double y12 = Y(12);
                window.MouseDown(At(graph, window, X(1000), y12), MouseButton.Left);
                for (double hz = 1000; hz <= 2000; hz *= Math.Pow(2, 1 / 12.0)) window.MouseMove(At(graph, window, X(hz), y12));
                window.MouseMove(At(graph, window, X(1995.3), y12));
                window.MouseUp(At(graph, window, X(1995.3), y12), MouseButton.Left);
                foreach (var name in new[] { "G 1 kHz", "G 1.25 kHz", "G 1.6 kHz", "G 2 kHz" })
                    Assert.That(Global(m, name).GetValue(0), Is.EqualTo(300).Within(3), $"{name}: drawn at +12 dB");
                foreach (var name in new[] { "G 800 Hz", "G 2.5 kHz" })
                    Assert.That(Global(m, name).GetValue(0), Is.EqualTo(180), $"{name}: untouched");
                Assert.That(stack.Actions.Count(), Is.EqualTo(steps + 2), "the drawing is one undo step");
                Run(0.05);
                var drawn = Frame(window, "neo-eq-editor-graphic-drawn");
                Assert.That(Changed(graphic, drawn, area), Is.GreaterThan(300), "the curve and the caps moved");

                // A chord: the output spectrum shows under the curve.
                poly.TrackCount = Math.Max(poly.TrackCount, 3);
                var note = poly.ParameterGroups[2].Parameters.First(p => p.Name == "Note");
                int[] chord = { (3 << 4) + 1, (3 << 4) + 5, (3 << 4) + 8 };
                for (int t = 0; t < chord.Length; t++) note.SetValue(t, chord[t]);
                Run(1.0);
                var loud = Frame(window, "neo-eq-editor-graphic-live");
                Assert.That(Changed(drawn, loud, area), Is.GreaterThan(1500), "the spectrum shows the chord");
                for (int t = 0; t < chord.Length; t++) note.SetValue(t, BuzzGUI.Common.BuzzNote.Off);
                Run(0.1);

                Core.SongCore.Undo();
                Assert.That(Global(m, "G 1.25 kHz").GetValue(0), Is.EqualTo(180), "undo takes the drawing back");
                Core.SongCore.Undo();
                Assert.That(Global(m, "Mode").GetValue(0), Is.EqualTo(0), "and the mode");
                Run(0.05);
                Assert.That(window.ClientSize.Height, Is.EqualTo(size.Height).Within(0.5));
            }
            finally
            {
                Remove(m, poly);
            }
        }

        [AvaloniaTest]
        public void AnEditorsOwnInputTakesThePointerAsOnWpf()
        {
            // Neo FM6's algorithm diagram overrides the WPF-shaped mouse callbacks: click for the next
            // algorithm, right click for the previous one.
            var m = Add("Neo FM6", "Input FM6");
            try
            {
                var window = OpenEditor(m);
                var view = Controls(window, "AlgorithmView").Single();
                var algorithm = Global(m, "Algorithm");
                int before = algorithm.GetValue(0);
                var c = Centre(view, window);
                Click(window, c);
                Assert.That(algorithm.GetValue(0), Is.EqualTo((before + 1) % 32), "a click: the next algorithm");
                Click(window, c, MouseButton.Right);
                Assert.That(algorithm.GetValue(0), Is.EqualTo(before), "a right click: back");
                Core.SongCore.Undo();
                Assert.That(algorithm.GetValue(0), Is.EqualTo((before + 1) % 32), "each is an undo step");
                Core.SongCore.Undo();
                Assert.That(algorithm.GetValue(0), Is.EqualTo(before));

                // Closed and opened again, the editor is built anew.
                window.Close();
                Dispatcher.UIThread.RunJobs();
                Assert.That(StudioMachineUiHost.GuiWindowOf(m), Is.Null);
                var again = OpenEditor(m);
                Assert.That(again, Is.Not.SameAs(window));
                Assert.That(Controls(again, "AlgorithmView").Count(), Is.EqualTo(1));
            }
            finally
            {
                Remove(m);
            }
        }

        [AvaloniaTest]
        public void NeoSamplersWaveAndZonesShowTheSongsWaveAndItsMarkersAndTabsWork()
        {
            // A sine in the song's wavetable (slot 1, ReBuzz's default root C-4), played by the default zone on C-4. The wave
            // view draws it in zone 1's colour with its voice; dragging S moves Z1 start as one undo step; zone 2's tab shows
            // its controls, and its wave picker steps from Off to the song's wave.
            var path = TestTemp.Path("neo-sampler-editor-" + Guid.NewGuid().ToString("N") + ".wav");
            using (var w = new BinaryWriter(File.Create(path)))
            {
                int n = 48000;
                w.Write("RIFF"u8.ToArray()); w.Write(36 + n * 4); w.Write("WAVE"u8.ToArray());
                w.Write("fmt "u8.ToArray()); w.Write(16); w.Write((short)3); w.Write((short)1); w.Write(48000); w.Write(48000 * 4); w.Write((short)4); w.Write((short)32);
                w.Write("data"u8.ToArray()); w.Write(n * 4);
                for (int i = 0; i < n; i++) w.Write((float)(0.5 * Math.Sin(2 * Math.PI * 441 * i / 48000) * (1 - i / (double)n)));
            }
            Core.SongCore.Wavetable.LoadWave(0, path, "Editor sine", false);
            var master = Core.SongCore.MachinesList.First(m => m.DLL.Info.Type == MachineType.Master);
            var m = Add("Neo Sampler", "Editor Sampler", 0, 0);
            try
            {
                Core.SongCore.ConnectMachines(m, master, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                var window = OpenEditor(m);
                WaitReady(m, window);
                if (m.TrackCount < 1) m.TrackCount = 1;
                var note = m.ParameterGroups[2].Parameters.First(p => p.Name == "Note");
                note.SetValue(0, (4 << 4) + 1);
                Run(0.3);
                var waveView = Controls(window, "InteractiveGraph").Last(g => g.Bounds.Width >= 513);   // UX62: the wave takes the slack of its row (the zone map, 560 wide, comes first)
                var area = BoundsIn(waveView, window);
                var f = Frame(window, "neo-sampler-editor-playing");
                Assert.That(Count(f, area, 0xFF6B6B, 60), Is.GreaterThan(300), "the wave drawn in zone 1's colour");

                // S (start) sits at the left of the wave; drag it right.
                var start = Global(m, "Z1 start");
                int s0 = start.GetValue(0), steps = Core.SongCore.ActionStack.Actions.Count();
                var from = new Point(area.X + 8, area.Y + 16 + (area.Height - 30) / 2);
                MachineViewTests.Drag(window, from, from + new Point(100, 0));
                Assert.That(start.GetValue(0), Is.GreaterThan(s0), "dragging S right moves the zone's start");
                Assert.That(Core.SongCore.ActionStack.Actions.Count(), Is.EqualTo(steps + 1), "as one undo step");
                Run(0.1);
                Frame(window, "neo-sampler-editor-start");
                Core.SongCore.Undo();
                Assert.That(start.GetValue(0), Is.EqualTo(s0), "undo puts it back");

                // Zone 2's tab, then its picker's right arrow: Off → the song's wave (slot 1).
                var tabs = Controls(window, "ZoneTabs").Single();
                MachineViewTests.Click(window, At(tabs, window, 28 * 1 + 14, 10));
                Run(0.05);
                var picker = Controls(window, "WavePicker").Single(c => c.IsEffectivelyVisible);
                var z2 = Global(m, "Z2 wave");
                Assert.That(z2.GetValue(0), Is.EqualTo(0));
                MachineViewTests.Click(window, At(picker, window, picker.Bounds.Width - 8, 29));
                Assert.That(z2.GetValue(0), Is.EqualTo(1), "zone 2's picker stepped to the song's wave");
                Run(0.05);
                Frame(window, "neo-sampler-editor-zone2");
                note.SetValue(0, BuzzGUI.Common.BuzzNote.Off);
                Run(0.1);
            }
            finally
            {
                Remove(m);
                Core.SongCore.Wavetable.LoadWave(0, null, null, false);
            }
        }
    

        // ------------------------------------------------------------------ Neo Drums

        [AvaloniaTest]
        public void NeoDrumsPadsPlayTheirVoicesAndTheHitPictureFollowsTheKnobs()
        {
            // Neo Drums → Master. A click on a pad plays its voice, harder towards the pad's top, lights the pad and shows the
            // voice's hit; a voice's knob redraws the hit (one undo step), and a double click puts it back to its default.
            var master = Core.SongCore.MachinesList.First(m => m.DLL.Info.Type == MachineType.Master);
            var m = Add("Neo Drums", "Editor Drums", 0, 0);
            try
            {
                Core.SongCore.ConnectMachines(m, master, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                var window = OpenEditor(m);
                var pads = Controls(window, "InteractiveGraph").Single(g => Math.Abs(g.Bounds.Width - 480) < 1);
                var hit = Controls(window, "GraphView").Single(g => Math.Abs(g.Bounds.Width - 400) < 1);
                Rect padArea = BoundsIn(pads, window), hitArea = BoundsIn(hit, window);
                var machine = m.ManagedMachine;
                var engine = machine.GetType().GetProperty("Engine", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(machine)!;
                var peaks = (float[])engine.GetType().GetField("VoicePeak")!.GetValue(engine)!;

                // The pads: six columns, two rows, 6 px apart and from the edge (DrumsViews.cs); the snare is column 1, row 0.
                double w = (480 - 12 - 5 * 6) / 6.0, h = (200 - 12 - 6) / 2.0;
                Point Pad(int voice, double fromTop) => At(pads, window, 6 + voice % 6 * (w + 6) + w / 2, 6 + voice / 6 * (h + 6) + fromTop);
                var idle = Frame(window);
                Click(window, Pad(1, 3));
                Run(0.05);
                float hard = peaks[1];
                Assert.That(hard, Is.GreaterThan(0.05f), "a click on the snare's pad plays the snare");
                Assert.That(peaks.Where((p, v) => v != 1), Is.All.EqualTo(0f), "and nothing else");
                var playing = Frame(window, "neo-drums-editor-snare");
                Assert.That(Changed(idle, playing, padArea), Is.GreaterThan(400), "its pad lights");
                Assert.That(Changed(idle, playing, hitArea), Is.GreaterThan(400), "the hit picture shows the snare's hit");

                Run(1.5);
                Click(window, Pad(1, h - 3));
                Run(0.05);
                Assert.That(peaks[1], Is.LessThan(hard * 0.4f), "lower on the pad plays softer (velocity 40 against 127)");
                Run(1.5);

                // The snare's Decay knob: dragged up, the decay lengthens as one undo step and the hit picture redraws.
                var section = Controls(window, "Section").Single(c => AutomationProperties.GetName(c) == "Snare");
                var knob = section.GetVisualDescendants().OfType<Control>().Single(c => c.GetType().Name == "ParamKnob" && AutomationProperties.GetName(c) == "Decay");
                var decay = Global(m, "Snare decay");
                int before = decay.GetValue(0), steps = Core.SongCore.ActionStack.Actions.Count();
                var shown = Frame(window);
                var c = Centre(knob, window);
                MachineViewTests.Drag(window, c, c - new Point(0, 80));
                Assert.That(decay.GetValue(0), Is.GreaterThan(before), "dragging up lengthens the snare's decay");
                Assert.That(Core.SongCore.ActionStack.Actions.Count(), Is.EqualTo(steps + 1), "as one undo step");
                Run(0.05);
                var longer = Frame(window, "neo-drums-editor-decay");
                Assert.That(Changed(shown, longer, hitArea), Is.GreaterThan(400), "the hit picture follows the knob");

                MachineViewTests.DoubleClick(window, c);
                Assert.That(decay.GetValue(0), Is.EqualTo(decay.DefValue), "a double click puts the decay back to its default");
                Core.SongCore.Undo();
                Assert.That(decay.GetValue(0), Is.GreaterThan(before), "undo: the dragged decay again");
                Core.SongCore.Undo();
                Assert.That(decay.GetValue(0), Is.EqualTo(before), "and the decay before");
            }
            finally
            {
                Remove(m);
            }
        }

        // ------------------------------------------------------------------ Neo Clipper

        [AvaloniaTest]
        public void NeoClippersMatchSetsOutputFromItsGainMatchAsOneUndoStep()
        {
            // Neo Poly → Neo Clipper (+12 dB of drive) → Master, a chord held: after 3 s the gain-match reading is known, the
            // button shows it, and a click sets Output so the loudness comes back to the input's, as one undo step.
            var master = Core.SongCore.MachinesList.First(m => m.DLL.Info.Type == MachineType.Master);
            var poly = Add("Neo Poly", "Match Poly", -0.6f, 0);
            var m = Add("Neo Clipper", "Match", 0, 0);
            try
            {
                Core.SongCore.ConnectMachines(poly, m, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                Core.SongCore.ConnectMachines(m, master, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                Global(m, "Drive").SetValue(0, 240);   // +12 dB
                var window = OpenEditor(m);
                poly.TrackCount = Math.Max(poly.TrackCount, 3);
                var note = poly.ParameterGroups[2].Parameters.First(p => p.Name == "Note");
                int[] chord = { (3 << 4) + 1, (3 << 4) + 5, (3 << 4) + 8 };
                for (int t = 0; t < chord.Length; t++) note.SetValue(t, chord[t]);
                Run(3.6);
                var engine = Get(m.ManagedMachine, "Engine");
                double db = (double)Get(engine, "GainMatchDb");
                Assert.That(double.IsFinite(db) && db > 1, Is.True, $"the clipper made it louder: gain match {db:F2} dB");
                foreach (var v in window.GetVisualDescendants()) v.InvalidateVisual();
                Thread.Sleep(300);
                Dispatcher.UIThread.RunJobs();
                var button = Controls(window, "ActionButton").Single(c => AutomationProperties.GetName(c)?.StartsWith("Match") == true);
                var output = Global(m, "Output");
                int before = output.GetValue(0), steps = Core.SongCore.ActionStack.Actions.Count();
                Click(window, Centre(button, window));
                int after = output.GetValue(0);
                double set = (after - before) * 0.1;
                TestContext.Out.WriteLine($"[notice] Neo Clipper's Match: gain match {db:F2} dB, Output {set:+0.0;-0.0} dB");
                Assert.That(set, Is.EqualTo(-db).Within(0.15), "Output takes back what the clipper added");
                Assert.That(Core.SongCore.ActionStack.Actions.Count(), Is.EqualTo(steps + 1), "one undo step");
                Studio.Screenshot(window, "neo-clipper-editor-matched");
                Core.SongCore.Undo();
                Assert.That(output.GetValue(0), Is.EqualTo(before), "undo puts Output back");
            }
            finally
            {
                Remove(m, poly);
            }
        }

        // ------------------------------------------------------------------ Neo Filter

        [AvaloniaTest]
        public void NeoFiltersResponseFollowsItsLfoAndEnvelopeAndItsHandleDrags()
        {
            // Neo Poly → Neo Filter → Master, a chord held. With the LFO sweeping the cutoff the response's live curve moves from
            // frame to frame; with the envelope on, its meter shows the chord. The handle on the cutoff drags the cutoff (across)
            // and the resonance (up) as one undo step, and the response redraws there.
            var master = Core.SongCore.MachinesList.First(m => m.DLL.Info.Type == MachineType.Master);
            var poly = Add("Neo Poly", "Filter Poly", -0.6f, 0);
            var filter = Add("Neo Filter", "Sweep Filter", 0, 0);
            try
            {
                Core.SongCore.ConnectMachines(poly, filter, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                Core.SongCore.ConnectMachines(filter, master, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                var window = OpenEditor(filter);
                poly.TrackCount = Math.Max(poly.TrackCount, 3);
                var note = poly.ParameterGroups[2].Parameters.First(p => p.Name == "Note");
                int[] chord = { (3 << 4) + 1, (3 << 4) + 5, (3 << 4) + 8 };   // C-3, E-3, G-3
                for (int t = 0; t < chord.Length; t++) note.SetValue(t, chord[t]);
                var graph = Controls(window, "InteractiveGraph").Single(g => g.Bounds.Width >= 585);   // the Response takes the slack of its row (UX13): 586 is its least
                var area = BoundsIn(graph, window);
                var envelope = BoundsIn(Find(window, "Meter", "Envelope"), window);
                Assert.Multiple(() =>
                {
                    Global(filter, "LFO retrig").SetValue(0, 0);
                    Global(filter, "LFO rate").SetValue(0, Params(filter, "LFO rate", "4 Hz"));
                    Global(filter, "LFO depth").SetValue(0, 200);
                    Run(0.1);
                    var a = Frame(window);
                    Run(0.07);
                    var b = Frame(window, "neo-filter-editor-sweeping");
                    Assert.That(Changed(a, b, area), Is.GreaterThan(300), "the live curve follows the LFO");

                    Global(filter, "LFO depth").SetValue(0, 0);
                    Global(filter, "Env amount").SetValue(0, 900);
                    Global(filter, "Env sensitivity").SetValue(0, 360);
                    Run(0.3);
                    var c = Frame(window, "neo-filter-editor-envelope");
                    Assert.That(Count(c, envelope, Rgb(MachineCategory.EqFilter)), Is.GreaterThan(30), "the envelope meter shows the chord");

                    // The handle: at the cutoff (2 kHz) and 20·log10 Q (−3 dB at Q 0.71) on the graph (ResponseGraph's plot with the
                    // handles' room, 11 px, kept around it: 41 px in, 12 down, 53 px narrower and 41 lower, −42 … +24 dB).
                    Global(filter, "Env amount").SetValue(0, 600);
                    Run(0.1);
                    var cutoff = Global(filter, "Cutoff");
                    var resonance = Global(filter, "Resonance");
                    int cutoff0 = cutoff.GetValue(0), resonance0 = resonance.GetValue(0), steps = Core.SongCore.ActionStack.Actions.Count();
                    double plotW = area.Width - 53, plotH = area.Height - 41;
                    var handle = new Point(area.Left + 41 + Math.Log(2000.9 / 20) / Math.Log(1000) * plotW, area.Top + 12 + (24 + 3) / 66.0 * plotH);
                    var before = Frame(window);
                    window.MouseDown(handle, MouseButton.Left);
                    for (int d = 8; d <= 40; d += 8) window.MouseMove(handle + new Point(d, -d));
                    window.MouseUp(handle + new Point(40, -40), MouseButton.Left);
                    Assert.That(cutoff.GetValue(0), Is.GreaterThan(cutoff0), "dragging right raises the cutoff");
                    Assert.That(resonance.GetValue(0), Is.GreaterThan(resonance0), "and up the resonance");
                    Assert.That(Core.SongCore.ActionStack.Actions.Count(), Is.EqualTo(steps + 1), "the drag is one undo step");
                    Run(0.05);
                    var after = Frame(window, "neo-filter-editor-dragged");
                    Assert.That(Changed(before, after, area), Is.GreaterThan(300), "the response redraws where the handle went");
                    Core.SongCore.Undo();
                    Assert.That((cutoff.GetValue(0), resonance.GetValue(0)), Is.EqualTo((cutoff0, resonance0)), "undo puts both back");
                });
                for (int t = 0; t < chord.Length; t++) note.SetValue(t, BuzzGUI.Common.BuzzNote.Off);
                Run(0.1);
            }
            finally
            {
                Remove(filter, poly);
            }
        }

        /// <summary>Pixels in <paramref name="area"/> of a saturated colour: a curve or a trace, not the grey of labels, grid, frame or background.</summary>
        static int Coloured((uint[] Pixels, int Width, int Height) f, Rect area, int spread = 60)
        {
            int n = 0;
            for (int y = Math.Max(0, (int)area.Top); y < (int)area.Bottom && y < f.Height; y++)
                for (int x = Math.Max(0, (int)area.Left); x < (int)area.Right && x < f.Width; x++)
                {
                    uint p = f.Pixels[y * f.Width + x];
                    int r = (int)((p >> 16) & 0xFF), g = (int)((p >> 8) & 0xFF), b = (int)(p & 0xFF);
                    if (Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) > spread) n++;
                }
            return n;
        }

        [AvaloniaTest]
        public void NeoFiltersSlopeIsDimmedButEditableWhereTheTypeHasNone()
        {
            // UX13: Params.def's `when` line says Slope applies in the state-variable low-pass, band-pass, high-pass and notch. In the ladder,
            // the peak and the Vowel type it is dimmed (Tokens.DimmedOpacity) but stays editable: it keeps its pointer, a value set there is
            // kept across Type changes, and its tooltip says when it applies.
            var filter = Add("Neo Filter", "Slope Filter", 0, 0);
            try
            {
                var window = OpenEditor(filter);
                var slope = Find(window, "ParamChoice", "Slope");
                var type = Global(filter, "Type");
                var slopeParam = Global(filter, "Slope");
                Assert.That(Avalonia.Controls.ToolTip.GetTip(slope) as string, Does.Contain("Applies when Type is SVF LP, SVF BP, SVF HP or SVF Notch"), "its tooltip says when it applies");
                // Type: Ladder 24, Ladder 12, SVF LP, SVF BP, SVF HP, SVF Notch, SVF Peak, Vowel.
                foreach (var (raw, has) in new[] { (0, false), (2, true), (6, false), (3, true), (7, false), (1, false), (5, true), (4, true) })
                {
                    type.SetValue(0, raw);
                    UiTick(window);
                    Assert.That(slope.Opacity, Is.EqualTo(has ? 1 : NeoBuzz.Editor.Tokens.DimmedOpacity).Within(1e-6), $"type {raw}: Slope is " + (has ? "lit" : "dimmed"));
                    Assert.That(slope.IsHitTestVisible, Is.True, $"type {raw}: Slope keeps its pointer");
                }
                // Set in a type that has none, then switch: the value is still there.
                type.SetValue(0, 0);
                UiTick(window);
                slopeParam.SetValue(0, 1);
                type.SetValue(0, 2);
                UiTick(window);
                Assert.That(slopeParam.GetValue(0), Is.EqualTo(1), "a Slope set while dimmed is kept");
            }
            finally { Core.UiHost.CloseWindows(filter); Remove(filter); }
        }

        [AvaloniaTest]
        public void GraphsKeepToTheirPlotsAndLeaveTheirLabelsAndCaptionsClear()
        {
            // UI gallery review (mac-408, win-808, mac-410, win-811, mac-416): Neo Filter's and Neo Multiband's response curves
            // ran past the plot's floor over the frequency labels, and Neo Wave's traces over its caption. At their defaults
            // each curve falls below the plot's floor; the strip of labels under the plot keeps only their grey.
            var filter = Add("Neo Filter", "Clip Filter", -0.3f, -0.3f);
            var multiband = Add("Neo Multiband", "Clip Multiband", 0.3f, -0.3f);
            var wave = Add("Neo Wave", "Clip Wave", 0, 0.5f);
            try
            {
                Assert.Multiple(() =>
                {
                    foreach (var (m, width) in new[] { (filter, 586.0), (multiband, 600.0) })
                    {
                        var window = OpenEditor(m);
                        var graph = Controls(window, "InteractiveGraph").Single(g => g.Bounds.Width >= width - 1);   // Neo Filter's Response takes the slack of its row (UX13); Neo Multiband's Bands picture too (UX35)
                        var area = BoundsIn(graph, window);
                        var f = Frame(window);
                        var plot = new Rect(area.Left + 50, area.Top + 30, area.Width - 70, area.Height - 70);
                        Assert.That(Coloured(f, plot), Is.GreaterThan(200), $"{m.Name}: its curves are drawn");
                        var labels = new Rect(area.Left + 2, area.Bottom - 16, area.Width - 4, 14);
                        Assert.That(Coloured(f, labels), Is.EqualTo(0), $"{m.Name}: nothing but the labels' grey under the plot");
                        Core.UiHost.CloseWindows(m);
                    }

                    var waveWindow = OpenEditor(wave);
                    WaitReady(wave, waveWindow);
                    var tables = Controls(waveWindow, "GraphView").Where(g => g.Bounds.Width >= 383 && Math.Abs(g.Bounds.Height - 112) < 1).ToList();   // UX62: the table pictures take the slack of their row
                    Assert.That(tables, Has.Count.EqualTo(2), "Neo Wave: a picture per oscillator");
                    var w = Frame(waveWindow, "neo-wave-editor-captions");
                    foreach (var t in tables)
                    {
                        var area = BoundsIn(t, waveWindow);
                        Assert.That(Coloured(w, new Rect(area.Left + 2, area.Top + 24, area.Width - 4, area.Height - 26)), Is.GreaterThan(200), "Neo Wave: the traces are drawn");
                        Assert.That(Coloured(w, new Rect(area.Left + 2, area.Top + 2, area.Width - 4, 17)), Is.EqualTo(0), "Neo Wave: the caption's strip holds only the caption");
                    }
                });
            }
            finally
            {
                Remove(wave, multiband, filter);
            }
        }

        [AvaloniaTest]
        public void EditorsShowTheSongsTempoWhileItIsStopped()
        {
            // UI gallery review (mac-402, mac-413): with the song at 124 BPM and the transport stopped, Neo Delay's and Neo
            // Scope's editors said 120 BPM, their engines' start-up tempo: an engine hears the tempo only while it runs.
            int bpm = Core.BPM;
            var delay = Add("Neo Delay", "Tempo Delay", -0.3f, 0.4f);
            var scope = Add("Neo Scope", "Tempo Scope", 0.3f, 0.4f);
            try
            {
                Core.BPM = 124;
                Assert.That(Core.Playing, Is.False, "the transport is stopped");
                var dw = OpenEditor(delay);
                Frame(dw);
                var delayEditor = Controls(dw, "NeoDelayEditor").Single();
                Assert.That((string)Get(delayEditor, "Caption"), Does.EndWith("· 124 BPM"), "Neo Delay's echoes say the song's tempo");
                var sw = OpenEditor(scope);
                Frame(sw);
                var view = Get(Controls(sw, "NeoScopeEditor").Single(), "View");
                string left = (string)view.GetType().GetField("Left")!.GetValue(view)!;
                Assert.That(left, Does.Contain("124 BPM"), "Neo Scope's time base says the song's tempo");
            }
            finally
            {
                Core.BPM = bpm;
                Remove(scope, delay);
            }
        }

        [AvaloniaTest]
        public void NeoDelaysDuckThresholdLabelClearsTheDuckMeter()
        {
            // UI gallery review (mac-402, win-802): the duck meter cut off the "Duck threshold" label, wider than its knob.
            var m = Add("Neo Delay", "Label Delay");
            try
            {
                var window = OpenEditor(m);
                var knob = Find(window, "ParamKnob", "Duck Threshold");
                double label = (double)Get(knob, "LabelWidth");
                Assert.That(label, Is.GreaterThan(60), "the label was measured");
                Assert.That(knob.Bounds.Width, Is.GreaterThanOrEqualTo(label), "the knob is as wide as its label");
                var k = BoundsIn(knob, window);
                var meter = BoundsIn(Find(window, "Meter", "Ducking"), window);
                Assert.That(meter.Left, Is.GreaterThanOrEqualTo(k.Center.X + label / 2), "the label ends before the meter");
                foreach (var other in Controls(window, "ParamKnob"))
                    Assert.That(other.Bounds.Width, Is.GreaterThanOrEqualTo((double)Get(other, "LabelWidth") - 0.5), $"{AutomationProperties.GetName(other)}: as wide as its label");
            }
            finally
            {
                Remove(m);
            }
        }

        /// <summary>A parameter's raw value for a value as its machine describes it ("4 Hz"): the nearest by its own texts.</summary>
        static int Params(IMachine m, string name, string text)
        {
            var p = Global(m, name);
            int best = p.MinValue;
            double want = double.Parse(text.Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture), bestErr = double.MaxValue;
            for (int raw = p.MinValue; raw <= p.MaxValue; raw++)
            {
                var d = p.DescribeValue(raw).Split(' ');
                if (d.Length == 0 || !double.TryParse(d[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v)) continue;
                if (Math.Abs(v - want) < bestErr) { bestErr = Math.Abs(v - want); best = raw; }
            }
            return best;
        }

        // ------------------------------------------------------------------ Neo Scope

        static object Field(object o, string name) =>
            o.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(o)!;

        /// <summary>A Neo Scope's newest snapshot (its engine's, through reflection: the types are the machine's own).</summary>
        static object ScopeSnapshot(MachineCore scope)
        {
            var engine = Get(scope.ManagedMachine, "Engine");
            var snapshot = Activator.CreateInstance(engine.GetType().Assembly.GetType("NeoBuzz.Scope.ScopeSnapshot")!)!;
            engine.GetType().GetMethod("Read")!.Invoke(engine, new[] { snapshot });
            return snapshot;
        }

        /// <summary>
        /// What a frame of an editor costs to draw (ms): its content rendered into a bitmap with every graph invalidated,
        /// the audio run a frame's worth between (outside the timing), the best average of three runs of 20 frames.
        /// </summary>
        static double EditorFrameMs(Window window)
        {
            var content = StudioMachineUiHost.ContentOf(window)!;
            var size = new PixelSize((int)Math.Ceiling(content.Bounds.Width), (int)Math.Ceiling(content.Bounds.Height));
            using var bitmap = new RenderTargetBitmap(size);
            bitmap.Render(content);
            var graphs = content.GetVisualDescendants().OfType<Control>().Where(c => c.GetType().Name == "GraphView").ToList();
            double best = double.MaxValue;
            for (int run = 0; run < 3; run++)
            {
                var timer = new System.Diagnostics.Stopwatch();
                for (int k = 0; k < 20; k++)
                {
                    Run(1.0 / 30);                                      // the editors read the snapshot the render published
                    timer.Start();
                    foreach (var g in graphs) g.InvalidateVisual();
                    bitmap.Render(content);
                    timer.Stop();
                }
                best = Math.Min(best, timer.Elapsed.TotalMilliseconds / 20);
            }
            return best;
        }

        /// <summary>
        /// What each of Neo Scope's graphs costs to draw, one setting at a time (noise, then a sine): the numbers behind
        /// its painter's choices (machines.md, Neo Scope). Run by name.
        /// </summary>
        [AvaloniaTest, Explicit("measurements for Neo Scope's painters; run by name")]
        public void NeoScopeEditorCostProbe()
        {
            var song = Core.SongCore;
            var master = song.MachinesList.First(m => m.DLL.Info.Type == MachineType.Master);
            var sampler = Add("Neo Sampler", "Probe Sampler", -0.6f, 0);
            var scope = Add("Neo Scope", "Probe Scope", 0, 0);
            try
            {
                song.ConnectMachines(sampler, scope, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                song.ConnectMachines(scope, master, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                Global(sampler, "Z1 wave").SetValue(0, 226);   // noise
                var busy = sampler.ManagedMachine.GetType().GetProperty("Busy")!;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (busy.GetValue(sampler.ManagedMachine) is true && clock.ElapsedMilliseconds < 20000) Thread.Sleep(20);
                var note = sampler.ParameterGroups[2].Parameters.First(p => p.Name == "Note");
                note.SetValue(0, (5 << 4) + 1);
                var window = OpenEditor(scope);
                Run(1.0);
                var content = StudioMachineUiHost.ContentOf(window)!;
                var graphs = content.GetVisualDescendants().OfType<Control>().Where(c => c.GetType().Name == "GraphView").ToList();
                double Time(Control c)
                {
                    var size = new PixelSize((int)Math.Ceiling(c.Bounds.Width), (int)Math.Ceiling(c.Bounds.Height));
                    using var bitmap = new RenderTargetBitmap(size);
                    bitmap.Render(c);
                    var t = new System.Diagnostics.Stopwatch();
                    for (int k = 0; k < 20; k++) { Run(1.0 / 30); t.Start(); c.InvalidateVisual(); bitmap.Render(c); t.Stop(); }
                    return t.Elapsed.TotalMilliseconds / 20;
                }
                foreach (var (name, value, label) in new[] { ("Trail", 0, "trail off"), ("Trail", 3, "trail long"), ("Display", 0, "L only"), ("Display", 4, "L&R"), ("Sync", 0, "free 2ms"), ("Sync", 5, "1 bar"), ("Vector", 1, "polar"), ("Vector", 0, "lissajous"),
                    ("Z1 wave", 216, "sine"), ("Sync", 0, "sine free"), ("Sync", 3, "sine 1/4") })
                {
                    (name == "Z1 wave" ? Global(sampler, name) : Global(scope, name)).SetValue(0, value);
                    Run(0.3);
                    TestContext.Out.WriteLine($"[notice] {label}: " + string.Join(", ", graphs.Select(g => $"{g.Bounds.Width:0}x{g.Bounds.Height:0} {Time(g):F2} ms")));
                }
                TestContext.Out.WriteLine($"[notice] the whole editor: {EditorFrameMs(window):F1} ms");
            }
            finally
            {
                Remove(scope, sampler);
            }
        }

        [AvaloniaTest]
        public void NeoScopeStandsALoopStillLocksOnASineAndItsControlsWork()
        {
            // Neo Sampler's built-in kick on the first beat of a one-bar loop → Neo Scope (synced to a bar) → Master. Each pass of
            // the loop draws the same sweep, from the bar's first sample. Then a held sine and the free time base with the trigger:
            // it locks at the level, rising. The controls are one undo step each; Freeze holds the picture; Polar redraws the
            // vectorscope. The scope passes its input bit for bit, and its editor's frames are timed.
            // A new song first: after ExitTests' songs the loop's first wrap came a column (82 samples) late, so pass 2 drew
            // the kick shifted and passes 1 and 3 didn't (on main too, run after ExitTests alone).
            lock (ReBuzzCore.AudioLock) Core.Playing = false;
            Core.ExecuteCommand(BuzzCommand.Stop);
            Core.Modified = false;
            Core.ExecuteCommand(BuzzCommand.NewFile);
            Run(0.1);
            var song = Core.SongCore;
            var master = song.MachinesList.First(m => m.DLL.Info.Type == MachineType.Master);
            var sampler = Add("Neo Sampler", "Scope Kick", -0.6f, 0);
            var scope = Add("Neo Scope", "Scope", 0, 0);
            bool looping = Core.Looping;
            int loopStart = song.LoopStart, loopEnd = song.LoopEnd, songEnd = song.SongEnd, bpm = Core.BPM, tpb = Core.TPB;
            try
            {
                // Each pass draws the same sweep from a known start: 126 BPM at 4 ticks a beat (5250 samples a tick at
                // 44.1 kHz), and the transport starting on a tick (below). The engine keeps its place in the tick while
                // stopped and rescales it when the tempo changes, so earlier tests (ExitTests types 132 BPM) left it
                // anywhere: from 1458 samples into a tick the second pass drew another sweep than the third.
                Core.BPM = 126;
                Core.TPB = 4;
                song.ConnectMachines(sampler, scope, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                song.ConnectMachines(scope, master, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                Global(sampler, "Mode").SetValue(0, 1);                       // Kit: zone 1 on C2
                Global(sampler, "Z1 wave").SetValue(0, 201);                  // the built-in kick
                var busy = sampler.ManagedMachine.GetType().GetProperty("Busy")!;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (busy.GetValue(sampler.ManagedMachine) is true && clock.ElapsedMilliseconds < 20000) Thread.Sleep(20);
                sampler.CreateClip("00", 16);
                var clip = sampler.Clips.First(p => p.Name == "00");
                Core.SessionLayout.EditNotes(clip, null, new[] { new ReBuzz.Core.Session.ClipNote(0, ClipEvent.TimeBase * 2, 36, 120) });
                song.AddSequence(sampler, song.Sequences.Count);
                song.Sequences.Last().SetEvent(0, new SequenceEvent(SequenceEventType.PlayClip, clip));
                Core.Looping = true;
                song.LoopStart = 0;
                song.LoopEnd = 16;
                song.SongEnd = 16;
                Global(scope, "Sync").SetValue(0, 5);                         // 1 bar
                var window = OpenEditor(scope);
                var editor = StudioMachineUiHost.ContentOf(window)!;
                Run(0.1);
                var quiet = Frame(window);

                // ---- Synced: three passes of the loop, the transport starting on a tick.
                var sweeps = new List<(long Number, double Start, bool Synced, int Filled, int Columns, float[] Max, float[] Min)>();
                lock (ReBuzzCore.AudioLock)
                {
                    ReBuzzCore.masterInfo.PosInTick = 0;
                    Core.Playing = true;
                }
                double bar = 16.0 * ReBuzzCore.masterInfo.SamplesPerTick / ReBuzzCore.masterInfo.SamplesPerSec;
                for (int k = 0; k < (int)(3.6 * bar / 0.05); k++)
                {
                    Run(0.05);
                    var snap = ScopeSnapshot(scope);
                    if (!(bool)Field(snap, "HasFrame")) continue;
                    var f = Field(snap, "Frame");
                    long number = (long)Field(f, "Number");
                    if (sweeps.Count > 0 && sweeps[^1].Number == number) continue;
                    int columns = (int)Field(f, "Columns");
                    sweeps.Add((number, (double)Field(f, "StartBeat"), (bool)Field(f, "Synced"), (int)Field(f, "Filled"), columns,
                        ((float[])Field(f, "AMax")).Take(columns).ToArray(), ((float[])Field(f, "AMin")).Take(columns).ToArray()));
                }
                var synced = Frame(window, "neo-scope-editor-synced");
                Assert.That(sweeps.Count(x => x.Synced), Is.GreaterThanOrEqualTo(3), "a sweep a pass: " + string.Join(", ", sweeps.Select(x => $"#{x.Number} at {x.Start}")));
                var passes = sweeps.Where(x => x.Synced).ToList();
                Assert.Multiple(() =>
                {
                    foreach (var x in passes)
                    {
                        Assert.That(x.Start, Is.EqualTo(0), "each pass's sweep starts on the bar");
                        Assert.That(x.Filled, Is.EqualTo(x.Columns), "and fills the screen");
                        Assert.That(Math.Max(x.Max[0], -x.Min[0]), Is.GreaterThan(0.05f), "the kick starts in the first column");
                    }
                    for (int i = 2; i < passes.Count; i++)
                    {
                        Assert.That(passes[i].Max, Is.EqualTo(passes[1].Max), $"pass {i + 1} draws pass 2's sweep");
                        Assert.That(passes[i].Min, Is.EqualTo(passes[1].Min));
                    }
                    Assert.That((string)Field(Get(editor, "View"), "Right"), Does.StartWith("bar 1.1"), "the editor names the bar");
                    var scopeView = Controls(window, "GraphView").First(g => g.Bounds.Width >= 670);
                    Assert.That(Changed(quiet, synced, BoundsIn(scopeView, window)), Is.GreaterThan(1500), "the scope draws the kick");
                });
                lock (ReBuzzCore.AudioLock) Core.Playing = false;
                Core.ExecuteCommand(BuzzCommand.Stop);
                Run(0.2);

                // ---- Free, triggered: a held sine (the built-in one, looped) at C4, rising through 25 %.
                Global(sampler, "Mode").SetValue(0, 0);
                Global(sampler, "Z1 wave").SetValue(0, 216);
                Global(sampler, "Z1 key low").SetValue(0, 0);
                Global(sampler, "Z1 key high").SetValue(0, 127);
                var note = sampler.ParameterGroups[2].Parameters.First(p => p.Name == "Note");
                note.SetValue(0, (5 << 4) + 1);
                var sync = Global(scope, "Sync");
                var trigger = Global(scope, "Trigger");
                var level = Global(scope, "Level");
                sync.SetValue(0, 0);
                Global(scope, "Time/div").SetValue(0, 303);                    // 1 ms a division
                level.SetValue(0, 1250);                                       // +25 %
                Run(0.5);
                var readings = (IReadOnlyDictionary<string, double>)Get(scope.ManagedMachine, "Readings");
                var snapshot = ScopeSnapshot(scope);
                var frame = Field(snapshot, "Frame");
                float first = ((float[])Field(frame, "AMin"))[0], second = ((float[])Field(frame, "AMin"))[1];
                var triggered = Frame(window, "neo-scope-editor-triggered");
                Assert.Multiple(() =>
                {
                    Assert.That(readings["trigger_locked"], Is.EqualTo(1), "locked: " + string.Join(", ", readings.Select(kv => $"{kv.Key} {kv.Value:F2}")));
                    Assert.That((bool)Field(frame, "Triggered"), Is.True);
                    Assert.That(first, Is.InRange(0.25f, 0.30f), "the sweep starts where the sine crosses +25 %");
                    Assert.That(second, Is.GreaterThan(first), "going up");
                    Assert.That(readings["peak_dbfs"], Is.InRange(-12.0, 0.0), "the sine's peak");
                    Assert.That(readings["correlation"], Is.EqualTo(1).Within(1e-6), "a mono sine");
                    Assert.That((string)Field(Get(editor, "View"), "Status"), Is.EqualTo("Trig'd"));
                });

                // ---- The controls: a click on Display's Side, one undo step; Level's knob dragged up; Freeze; Polar.
                var stack = song.ActionStack;
                var display = Find(window, "ParamChoice", "Display");
                var displayParam = Global(scope, "Display");
                int steps = stack.Actions.Count();
                var cell = (Rect)display.GetType().GetMethod("CellBounds")!.Invoke(display, new object[] { 3 })!;
                Click(window, At(display, window, cell.Center.X, cell.Center.Y));
                Assert.That(displayParam.GetValue(0), Is.EqualTo(3), "a click picks Side");
                Assert.That(stack.Actions.Count(), Is.EqualTo(steps + 1), "one undo step");
                song.Undo();
                Assert.That(displayParam.GetValue(0), Is.EqualTo(4), "undo: L & R again");
                int level0 = level.GetValue(0);
                var knob = Find(window, "ParamKnob", "Level");
                var c = Centre(knob, window);
                MachineViewTests.Drag(window, c, c - new Point(0, 30));
                Assert.That(level.GetValue(0), Is.GreaterThan(level0), "dragging Level up raises it");
                song.Undo();
                Assert.That(level.GetValue(0), Is.EqualTo(level0));

                var freeze = Find(window, "ParamChoice", "Freeze");
                var on = (Rect)freeze.GetType().GetMethod("CellBounds")!.Invoke(freeze, new object[] { 1 })!;
                Click(window, At(freeze, window, on.Center.X, on.Center.Y));
                Assert.That(Global(scope, "Freeze").GetValue(0), Is.EqualTo(1), "Freeze on");
                Run(0.1);
                var held = Frame(window);
                note.SetValue(0, (6 << 4) + 8);                                // another note: the frozen picture stays
                Run(0.3);
                var stillHeld = Frame(window, "neo-scope-editor-frozen");
                var scopeArea = BoundsIn(Controls(window, "GraphView").First(g => g.Bounds.Width >= 670), window);
                Assert.That(Changed(held, stillHeld, scopeArea), Is.LessThan(200), "frozen, the scope holds (the status aside)");
                Assert.That((string)Field(Get(editor, "View"), "Status"), Is.EqualTo("Frozen"));
                Global(scope, "Freeze").SetValue(0, 0);

                var vectorArea = BoundsIn(Controls(window, "GraphView").First(g => Math.Abs(g.Bounds.Width - 240) < 1 && g.Bounds.Height > 200), window);
                Global(sampler, "Z1 pan").SetValue(0, 30);                      // −70 %: the goniometer leans left
                Run(0.3);
                var lissajous = Frame(window);
                var vector = Find(window, "ParamChoice", "Vector");
                var polarCell = (Rect)vector.GetType().GetMethod("CellBounds")!.Invoke(vector, new object[] { 1 })!;
                Click(window, At(vector, window, polarCell.Center.X, polarCell.Center.Y));
                Assert.That(Global(scope, "Vector").GetValue(0), Is.EqualTo(1), "Polar");
                Run(0.1);
                var polar = Frame(window, "neo-scope-editor-polar");
                Assert.That(Changed(lissajous, polar, vectorArea), Is.GreaterThan(300), "the vectorscope redraws as polar");

                // ---- The editor's cost: the whole editor drawn into a bitmap, every graph redrawn, with the audio running
                // (the trail on, so the last sweeps are drawn too), against Neo Analyzer's editor on the same sound.
                Global(scope, "Trail").SetValue(0, 3);
                Global(scope, "Sync").SetValue(0, 3);
                var analyzer = Add("Neo Analyzer", "Scope Analyzer", 0.4f, 0);
                try
                {
                    song.ConnectMachines(sampler, analyzer, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                    var analyzerWindow = OpenEditor(analyzer);
                    Run(0.5);
                    // GuardPolicy: both measured again (up to 3 times) until the scope's frame is within its limit.
                    var frames = NeoBuzz.TestSupport.GuardPolicy.Retry(() => (Scope: EditorFrameMs(window), Analyzer: EditorFrameMs(analyzerWindow)),
                                                                          f => f.Scope < Math.Max(3 * f.Analyzer, 20), out _);
                    double scopeMs = frames.Scope, analyzerMs = frames.Analyzer;
                    TestContext.Out.WriteLine($"[notice] Neo Scope's editor in the studio (headless, Skia in software, {window.ClientSize.Width:0} x {window.ClientSize.Height:0}): " +
                                              $"{scopeMs:F1} ms a frame, every graph redrawn; Neo Analyzer's {analyzerMs:F1} ms ({analyzerWindow.ClientSize.Width:0} x {analyzerWindow.ClientSize.Height:0})");
                    Assert.That(scopeMs, Is.LessThan(Math.Max(3 * analyzerMs, 20)), "a frame costs about what Neo Analyzer's does");
                }
                finally
                {
                    Remove(analyzer);
                }

                // ---- Bit for bit: the machine's Work, loud random samples in.
                var instance = scope.ManagedMachine;
                var work = instance.GetType().GetMethod("Work", new[] { typeof(Buzz.MachineInterface.Sample[]), typeof(Buzz.MachineInterface.Sample[]), typeof(int), typeof(Buzz.MachineInterface.WorkModes) })!;
                var rng = new Random(7);
                var input = Enumerable.Range(0, 1024).Select(i => new Buzz.MachineInterface.Sample(
                    i == 3 ? float.MaxValue : i == 4 ? -0f : (float)(rng.NextDouble() * 2 - 1) * 32000f, (float)(rng.NextDouble() * 2 - 1) * 40000f)).ToArray();
                var output = new Buzz.MachineInterface.Sample[1024];
                lock (ReBuzzCore.AudioLock) work.Invoke(instance, new object[] { output, input, 1024, Buzz.MachineInterface.WorkModes.WM_READWRITE });
                Assert.That(output.Zip(input).All(p => BitConverter.SingleToInt32Bits(p.First.L) == BitConverter.SingleToInt32Bits(p.Second.L)
                    && BitConverter.SingleToInt32Bits(p.First.R) == BitConverter.SingleToInt32Bits(p.Second.R)), Is.True, "the output is the input, bit for bit");

                note.SetValue(0, BuzzGUI.Common.BuzzNote.Off);
                Run(0.1);
            }
            finally
            {
                lock (ReBuzzCore.AudioLock) Core.Playing = false;
                Core.Looping = looping;
                song.LoopStart = 0;
                song.LoopEnd = loopEnd;
                song.LoopStart = loopStart;
                song.SongEnd = songEnd;
                Core.BPM = bpm;
                Core.TPB = tpb;
                foreach (var seq in song.Sequences.Where(q => q.Machine == sampler).ToList()) song.RemoveSequence(seq);
                Remove(scope, sampler);
            }
        }
        // ------------------------------------------------------------------ Neo Learn (neo-learn.md §5.3, §5.4)

        static (string Name, string Badge, string How) Strip(Window window)
        {
            var line = Get(Controls(window, "ExplainStrip").Single(), "Line");
            return line == null ? (null, null, null) : ((string)Get(line, "Name"), (string)Get(line, "Badge"), (string)Get(line, "How"));
        }

        [AvaloniaTest]
        public void NeoLearnsEditorHasTheTemplatesFourZonesAndFits1280x720()
        {
            var m = Add("Neo Learn Subtractive", "Learn Zones");
            try
            {
                var window = OpenEditor(m);
                Assert.That(StudioMachineUiHost.ContentOf(window)?.GetType().Name, Is.EqualTo("NeoLearnSubtractiveEditor"));
                Studio.Screenshot(window, "neo-learn-subtractive-editor");
                Assert.That(Controls(window, "TextBlock").Select(t => ((TextBlock)t).Text ?? ""), Has.None.StartsWith("Editor error"));
                Assert.That(Controls(window, "ParamKnob").Count(), Is.EqualTo(12), "the deck: six core and six global controls");
                Assert.That(Controls(window, "InteractiveGraph").Count(), Is.EqualTo(1), "the picture");
                Assert.That(Controls(window, "ExplainStrip").Count(), Is.EqualTo(1), "the Explain strip");
                Assert.That(Controls(window, "PresetBar").Count(), Is.EqualTo(1), "the header's presets");
                var size = StudioMachineUiHost.ContentOf(window)!.Bounds.Size;
                double extra = NeoBuzz.Editor.MachineKeyboardFrame.ExtraHeightOf(window.Content);
                Assert.That(size.Width, Is.LessThanOrEqualTo(1280), "fits 1280 wide");
                Assert.That(size.Height + extra, Is.LessThanOrEqualTo(720), $"fits 720 high with the keyboard ({size.Height:0} + {extra:0})");
                TestContext.Out.WriteLine($"Neo Learn Subtractive editor: {size.Width:0} x {size.Height:0} + keyboard {extra:0}");
            }
            finally
            {
                Remove(m);
            }
        }

        // Neo Learn L1a: FM, Wavetable and Additive on the same template, each with its own picture.
        [AvaloniaTest]
        [TestCase("Neo Learn FM", "NeoLearnFMEditor", "neo-learn-fm-editor", "Mod Ratio")]
        [TestCase("Neo Learn Wavetable", "NeoLearnWavetableEditor", "neo-learn-wavetable-editor", "Frame Position")]
        [TestCase("Neo Learn Additive", "NeoLearnAdditiveEditor", "neo-learn-additive-editor", "Odd / Even")]
        [TestCase("Neo Learn Granular", "NeoLearnGranularEditor", "neo-learn-granular-editor", "Scan Position")]
        [TestCase("Neo Learn Physical", "NeoLearnPhysicalEditor", "neo-learn-physical-editor", "Exciter Mode")]
        [TestCase("Neo Learn String", "NeoLearnStringEditor", "neo-learn-string-editor", "Pick Position")]
        [TestCase("Neo Learn Formant", "NeoLearnFormantEditor", "neo-learn-formant-editor", "Tract Size")]
        [TestCase("Neo Learn Wavefolder", "NeoLearnWavefolderEditor", "neo-learn-wavefolder-editor", "Wavefold")]
        [TestCase("Neo Learn Phase Distortion", "NeoLearnPhaseDistortionEditor", "neo-learn-phase-distortion-editor", "Phase Bend")]
        [TestCase("Neo Learn Vector", "NeoLearnVectorEditor", "neo-learn-vector-editor", "Corner Palette")]
        [TestCase("Neo Learn Sampler", "NeoLearnSamplerEditor", "neo-learn-sampler-editor", "Start Offset")]
        [TestCase("Neo Learn Spectral", "NeoLearnSpectralEditor", "neo-learn-spectral-editor", "Time Smear")]
        public void NeoLearnL1EditorsHaveTheTemplatesZonesFitAndExplainTheirKnobs(string gear, string editor, string shot, string knobName)
        {
            var m = Add(gear, "Learn L1");
            try
            {
                var window = OpenEditor(m);
                Assert.That(StudioMachineUiHost.ContentOf(window)?.GetType().Name, Is.EqualTo(editor));
                Studio.Screenshot(window, shot);
                Assert.That(Controls(window, "TextBlock").Select(t => ((TextBlock)t).Text ?? ""), Has.None.StartsWith("Editor error"));
                var deckControls = Controls(window, "ParamKnob")
                    .Concat(Controls(window, "ParamDropdown"))
                    .Concat(Controls(window, "ParamChoice"))
                    .ToList();
                Assert.That(deckControls.Count, Is.EqualTo(12), "the deck: six core and six global controls");
                Assert.That(Controls(window, "InteractiveGraph").Count(), Is.EqualTo(1), "the picture");
                Assert.That(Controls(window, "ExplainStrip").Count(), Is.EqualTo(1), "the Explain strip");
                Assert.That(Controls(window, "PresetBar").Count(), Is.EqualTo(1), "the header's presets");
                var size = StudioMachineUiHost.ContentOf(window)!.Bounds.Size;
                double extra = NeoBuzz.Editor.MachineKeyboardFrame.ExtraHeightOf(window.Content);
                Assert.That(size.Width, Is.LessThanOrEqualTo(1280), "fits 1280 wide");
                Assert.That(size.Height + extra, Is.LessThanOrEqualTo(720), $"fits 720 high with the keyboard ({size.Height:0} + {extra:0})");

                var knob = deckControls.Single(c => AutomationProperties.GetName(c) == knobName);
                window.MouseMove(Centre(knob, window));
                Assert.That(Strip(window).Name, Is.EqualTo(knobName));
                Assert.That(Strip(window).How, Is.Not.Empty, "the How line");
            }
            finally
            {
                Remove(m);
            }
        }

        [AvaloniaTest]
        public void NeoLearnsExplainStripFollowsTheHoveredKnobAndShowsWhoWroteIt()
        {
            var m = Add("Neo Learn Subtractive", "Learn Explain");
            try
            {
                var window = OpenEditor(m);
                Assert.That(Strip(window).Name, Is.Null, "nothing touched yet");
                var knob = Find(window, "ParamKnob", "Resonance");
                window.MouseMove(Centre(knob, window));
                Assert.That(Strip(window).Name, Is.EqualTo("Resonance"));
                Assert.That(Strip(window).How, Is.Not.Empty, "the How line");

                // The agent's write (param_set marks it first) shows with the Agent badge, and names the control.
                var drive = Global(m, "Drive");
                ParamSource.MarkAgent(drive, 0);
                drive.SetValue(0, 800);
                Run(0.05);
                var agent = Strip(window);
                Assert.That(agent.Name, Is.EqualTo("Drive"));
                Assert.That(agent.Badge, Is.EqualTo("Agent"));

                // The same control written by anything else (a clip, a peer machine) is automation.
                var attack = Global(m, "Attack");
                window.MouseMove(new Point(2, 2));
                Thread.Sleep((int)ExplainState.AutomationHoldMs + 100);
                attack.SetValue(0, 300);
                Run(0.05);
                Assert.That(Strip(window).Badge, Is.EqualTo("Automation"));

                // The inspector's card is the editor's.
                Assert.That(ExplainBoard.IsRegistered(m), Is.True);
                Assert.That(ExplainBoard.Get(m)?.Name, Is.EqualTo("Attack"));
            }
            finally
            {
                Remove(m);
            }
        }

        // K1 (agent-knowledge.md): a mix and master machine with Explain text on every control feeds the inspector's card from its own
        // editor (the strip itself belongs to the template editors), and the editor keeps its size.
        [AvaloniaTest]
        public void NeoCompsEditorFeedsTheInspectorsExplainCardFromItsHoveredKnob()
        {
            var m = Add("Neo Comp", "Comp Explain");
            try
            {
                var window = OpenEditor(m);
                Assert.That(ExplainBoard.IsRegistered(m), Is.True, "Neo Comp's controls have Explain text");
                var knob = Find(window, "ParamKnob", "Threshold");
                window.MouseMove(Centre(knob, window));
                var card = ExplainBoard.Get(m);
                Assert.That(card?.Name, Is.EqualTo("Threshold"));
                Assert.That(card?.How, Is.Not.Empty);
                Assert.That(card?.Sound, Is.Not.Empty);
                Studio.Screenshot(window, "neo-comp-editor-explain");
                var size = StudioMachineUiHost.ContentOf(window)!.Bounds.Size;
                Assert.That(size.Width, Is.LessThanOrEqualTo(1280));
                Assert.That(size.Height, Is.LessThanOrEqualTo(720));
            }
            finally
            {
                Remove(m);
            }
        }

        [AvaloniaTest]
        public void DraggingNeoLearnsPictureMovesCutoffAndResonanceAsOneUndoStep()
        {
            var m = Add("Neo Learn Subtractive", "Learn Picture");
            try
            {
                var window = OpenEditor(m);
                var picture = Controls(window, "InteractiveGraph").Single();
                var cutoff = Global(m, "Cutoff");
                var reso = Global(m, "Resonance");
                var stack = Core.SongCore.ActionStack;
                int c0 = cutoff.GetValue(0), r0 = reso.GetValue(0), steps = stack.Actions.Count();

                var from = At(picture, window, picture.Bounds.Width * 0.3, picture.Bounds.Height * 0.7);
                var to = At(picture, window, picture.Bounds.Width * 0.7, picture.Bounds.Height * 0.3);
                window.MouseDown(from, MouseButton.Left);
                window.MouseMove(new Point((from.X + to.X) / 2, (from.Y + to.Y) / 2));
                Assert.That(Strip(window).Name, Is.EqualTo("Cutoff + Resonance"), "the strip names both controls");
                window.MouseMove(to);
                window.MouseUp(to, MouseButton.Left);
                Assert.That(cutoff.GetValue(0), Is.GreaterThan(c0), "dragging right raises the cutoff");
                Assert.That(reso.GetValue(0), Is.GreaterThan(r0), "dragging up raises the resonance");
                Assert.That(stack.Actions.Count(), Is.EqualTo(steps + 1), "both controls: one undo step");
                int c1 = cutoff.GetValue(0), r1 = reso.GetValue(0);

                Core.SongCore.Undo();
                Assert.That((cutoff.GetValue(0), reso.GetValue(0)), Is.EqualTo((c0, r0)), "one undo puts both back");
                Core.SongCore.Redo();
                Assert.That((cutoff.GetValue(0), reso.GetValue(0)), Is.EqualTo((c1, r1)));

                // A double-click on the picture resets both (one step too).
                MachineViewTests.DoubleClick(window, to);
                Assert.That((cutoff.GetValue(0), reso.GetValue(0)), Is.EqualTo((666, 150)), "double-click: both to their defaults");
                Core.SongCore.Undo();
                Assert.That((cutoff.GetValue(0), reso.GetValue(0)), Is.EqualTo((c1, r1)));

                // A knob's double-click resets it.
                var knob = Find(window, "ParamKnob", "Drive");
                var drive = Global(m, "Drive");
                drive.SetValue(0, 600);
                Run(0.05);
                MachineViewTests.DoubleClick(window, Centre(knob, window));
                Assert.That(drive.GetValue(0), Is.EqualTo(100), "a knob's double-click resets it");
            }
            finally
            {
                Remove(m);
            }
        }

        // ------------------------------------------------------------------ P5a: Neo Drums around its pads, FM6 and Poly in pages (ux-overhaul.md)

        static readonly string[] DrumVoices = { "Kick", "Snare", "Clap", "Rim", "Closed hat", "Open hat", "Low tom", "Mid tom", "High tom", "Cowbell", "Crash", "Ride" };

        /// <summary>Global parameters the machine's editor never binds a control to (the classic layout neither): the hit columns, notes and the like.</summary>
        static readonly Dictionary<string, string[]> NotShown = new()
        {
            ["Neo Drums"] = new string[0],
            ["Neo Poly"] = new string[0],
            ["Neo FM6"] = new string[0],
        };

        static void Press(Window window, PhysicalKey key)
        {
            window.KeyPressQwerty(key, RawInputModifiers.None);
            window.KeyReleaseQwerty(key, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
        }

        /// <summary>The global parameters the window's knobs, choices and drop-downs are bound to (on any page, shown or not).</summary>
        static SortedSet<string> BoundGlobals(Window window) =>
            new(window.GetVisualDescendants().OfType<Control>().Where(c => c.GetType().Name is "ParamKnob" or "ParamChoice" or "ParamDropdown")
                .Select(c => (string)Get(Get(Get(c, "Binding"), "Def"), "Name"))
                // SYN1: a timing's division, Feel and Timing switch are bound by the shared tempo-time control.
                .Concat(window.GetVisualDescendants().OfType<Control>().Where(c => c.GetType().Name == "ParamTempoTime")
                    .SelectMany(c => (IEnumerable<string>)Get(c, "BoundNames"))));

        static SortedSet<string> GlobalsOf(IMachine m) =>
            new(m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global).Parameters.Select(p => p.Name));

        static Control Visible1(Window window, string type, string name) =>
            Controls(window, type).Single(c => AutomationProperties.GetName(c) == name && c.IsEffectivelyVisible);

        /// <summary>Every control that takes the pointer or the keyboard has a name for a screen reader.</summary>
        static void AssertNamed(Window window, string machine)
        {
            var unnamed = window.GetVisualDescendants().OfType<Control>()
                .Where(c => c.GetType().Name is "ParamKnob" or "ParamChoice" or "ParamDropdown" or "InteractiveGraph" or "PageTabs" or "ActionButton" or "Button" or "ToggleButton")
                .Where(c => string.IsNullOrWhiteSpace(AutomationProperties.GetName(c))).Select(c => c.GetType().Name).Distinct().ToList();
            Assert.That(unnamed, Is.Empty, $"{machine}: every control has a name");
        }

        [AvaloniaTest]
        public void NeoDrumsPadSelectsOneVoicePanelAndTheMixStripHasEveryPadsLevelAndPan()
        {
            var m = Add("Neo Drums", "P5a Drums", 0, 0);
            try
            {
                var window = OpenEditor(m);
                var pads = Controls(window, "InteractiveGraph").Single(g => Math.Abs(g.Bounds.Width - 480) < 1);
                double w = (480 - 12 - 5 * 6) / 6.0, h = (200 - 12 - 6) / 2.0;
                Point Pad(int voice) => At(pads, window, 6 + voice % 6 * (w + 6) + w / 2, 6 + voice / 6 * (h + 6) + h / 2);

                // One voice panel at a time, the one of the pad selected last; the kick's at the start.
                for (int v = 0; v < 12; v++)
                {
                    if (v > 0) Click(window, Pad(v));
                    Dispatcher.UIThread.RunJobs();
                    var shown = Controls(window, "Section").Where(c => DrumVoices.Contains(AutomationProperties.GetName(c)) && c.IsEffectivelyVisible).Select(c => AutomationProperties.GetName(c)).ToList();
                    Assert.That(shown, Is.EqualTo(new[] { DrumVoices[v] }), $"pad {v}: its panel alone");
                    var panel = Controls(window, "Section").Single(c => AutomationProperties.GetName(c) == DrumVoices[v]);
                    Assert.That(panel.GetVisualDescendants().OfType<Control>().Count(c => c.GetType().Name == "ParamKnob"), Is.GreaterThanOrEqualTo(2), $"{DrumVoices[v]}: its knobs");
                    Studio.Screenshot(window, "neo-drums-p5a-" + DrumVoices[v].ToLowerInvariant().Replace(' ', '-'));
                }

                // The mix strip: a level and a pan for each of the twelve pads, named for them, whichever pad is selected.
                var mix = Controls(window, "Section").Single(c => AutomationProperties.GetName(c) == "Mix");
                var knobs = mix.GetVisualDescendants().OfType<Control>().Where(c => c.GetType().Name == "ParamKnob").ToList();
                Assert.That(knobs, Has.Count.EqualTo(24));
                foreach (var v in DrumVoices)
                    foreach (var kind in new[] { "level", "pan" })
                        Assert.That(knobs.Count(k => k.IsEffectivelyVisible && AutomationProperties.GetName(k) == v + " " + kind), Is.EqualTo(1), $"{v} {kind} is in the strip");

                // A level knob in the strip is the parameter: dragged, one undo step, and undo puts it back.
                var level = Global(m, "Snare level");
                int before = level.GetValue(0), steps = Core.SongCore.ActionStack.Actions.Count();
                var knob = knobs.Single(k => AutomationProperties.GetName(k) == "Snare level");
                var c = Centre(knob, window);
                MachineViewTests.Drag(window, c, c - new Point(0, 40));
                Assert.That(level.GetValue(0), Is.Not.EqualTo(before), "dragging the strip's snare level changes the snare's level");
                Assert.That(Core.SongCore.ActionStack.Actions.Count(), Is.EqualTo(steps + 1), "as one undo step");
                Core.SongCore.Undo();
                Assert.That(level.GetValue(0), Is.EqualTo(before));

                // The names in the strip select the pad as the pads do.
                var names = Controls(window, "InteractiveGraph").Single(g => AutomationProperties.GetName(g) == "Mix: pad names");
                Click(window, At(names, window, 56 * 5 + 20, 10));
                Assert.That(Visible1(window, "Section", "Open hat"), Is.Not.Null, "a click on the open hat's name selects its pad");
                Studio.Screenshot(window, "neo-drums-p5a-mix");

                // Nothing the classic layout had is lost: the same parameters are bound.
                var bound = BoundGlobals(window);
                Assert.That(GlobalsOf(m).Except(bound), Is.EquivalentTo(NotShown["Neo Drums"]), "every global parameter has its control, as before");
                AssertNamed(window, "Neo Drums");
            }
            finally
            {
                Remove(m);
            }
        }

        [AvaloniaTest]
        public void NeoDrumsPadsFlashOnAHitAndTheKeyboardSelectsAndPlaysThem()
        {
            var master = Core.SongCore.MachinesList.First(m => m.DLL.Info.Type == MachineType.Master);
            var m = Add("Neo Drums", "P5a Flash", 0, 0);
            try
            {
                Core.SongCore.ConnectMachines(m, master, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                var window = OpenEditor(m);
                var pads = Controls(window, "InteractiveGraph").Single(g => Math.Abs(g.Bounds.Width - 480) < 1);
                var names = Controls(window, "InteractiveGraph").Single(g => AutomationProperties.GetName(g) == "Mix: pad names");
                var engine = m.ManagedMachine.GetType().GetProperty("Engine", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(m.ManagedMachine)!;
                var peaks = (float[])engine.GetType().GetField("VoicePeak")!.GetValue(engine)!;
                double w = (480 - 12 - 5 * 6) / 6.0, h = (200 - 12 - 6) / 2.0;
                Rect PadArea(int v) => new Rect(At(pads, window, 6 + v % 6 * (w + 6), 6 + v / 6 * (h + 6)), new Size(w, h));
                Rect NameArea(int v) => new Rect(At(names, window, 56 * v + 2, 1), new Size(52, 20));

                // The keyboard: Tab-focus the grid, the arrows move the selection (one pad, then a row down), Enter plays the pad.
                ((Control)pads).Focus(NavigationMethod.Tab);
                Assert.That(pads.IsFocused && pads.Focusable, Is.True, "the pad grid takes the keyboard focus");
                Press(window, PhysicalKey.ArrowRight);
                Assert.That(Visible1(window, "Section", "Snare"), Is.Not.Null, "Right: the snare");
                Press(window, PhysicalKey.ArrowDown);
                Assert.That(Visible1(window, "Section", "Mid tom"), Is.Not.Null, "Down: a row on, the mid tom");
                Press(window, PhysicalKey.ArrowRight);
                Press(window, PhysicalKey.ArrowUp);
                Assert.That(Visible1(window, "Section", "Clap"), Is.Not.Null, "Right, Up: the clap's pad above the high tom");
                Press(window, PhysicalKey.Home);
                Assert.That(Visible1(window, "Section", "Kick"), Is.Not.Null, "Home: the kick");

                // A hit flashes its pad and its name in the strip (they read the voice's level now, on the UI thread).
                Run(0.1);
                var idle = Frame(window);
                Press(window, PhysicalKey.Enter);
                Run(0.05);
                Assert.That(peaks[0], Is.GreaterThan(0.05f), "Enter plays the selected pad");
                var hit = Frame(window, "neo-drums-p5a-flash");
                Assert.That(Changed(idle, hit, PadArea(0)), Is.GreaterThan(400), "the kick's pad flashes");
                Assert.That(Changed(idle, hit, NameArea(0)), Is.GreaterThan(100), "and its name in the mix strip");
                Assert.That(Changed(idle, hit, PadArea(7)), Is.EqualTo(0), "no other pad does");
                Run(2.5);
                var quiet = Frame(window);
                Assert.That(Changed(hit, quiet, PadArea(0)), Is.GreaterThan(400), "and it goes out when the hit has died away");
                AssertNamed(window, "Neo Drums");
            }
            finally
            {
                Remove(m);
            }
        }

        [AvaloniaTest]
        public void NeoPolysTwoPagesSwitchByPointerAndKeyboardAndKeepEveryControl()
        {
            // UX26: one strip holds the views (Full | Acid); inside Full a segmented switch holds the pages (Synth | Modulation).
            var m = Add("Neo Poly", "P5a Poly", 0, 0);
            Control views = null;
            try
            {
                var window = OpenEditor(m);
                views = Controls(window, "Pages").Single();
                var switcher = Controls(window, "PageSwitch").Single();
                Assert.That((IReadOnlyList<string>)Get(views, "Names"), Is.EqualTo(new[] { "Full", "Acid" }));
                Assert.That((IReadOnlyList<string>)Get(switcher, "Names"), Is.EqualTo(new[] { "Synth", "Modulation" }));
                Assert.That(AutomationProperties.GetName(Controls(window, "PageTabs").Single()), Is.EqualTo("Page tabs"));
                int Shown() => (int)Get(switcher, "Selected");
                views.GetType().GetProperty("Selected")!.SetValue(views, 0);   // the Full view
                Dispatcher.UIThread.RunJobs();
                IEnumerable<string> Visible() => Controls(window, "ParamKnob").Concat(Controls(window, "TimingKnob")).Where(k => k.IsEffectivelyVisible).Select(k => AutomationProperties.GetName(k));

                Assert.That(Visible(), Does.Contain("Cutoff").And.Not.Contain("Slot 1 amount"), "the Synth page: the filter, not the matrix's amounts");
                Studio.Screenshot(window, "neo-poly-p5a-synth");

                // The pointer: the second segment.
                Click(window, At(switcher, window, 130, 10));
                Assert.That(Shown(), Is.EqualTo(1), "a click on Modulation");
                Assert.That(Visible(), Does.Contain("Slot 1 amount").And.Contain("Rate").And.Not.Contain("Cutoff"), "the Modulation page: the LFOs and the matrix, not the filter");
                Studio.Screenshot(window, "neo-poly-p5a-modulation");

                // The keyboard: the switch takes the focus; Left and Right switch, Home and End go to the ends.
                ((Control)switcher).Focus(NavigationMethod.Tab);
                Assert.That(switcher.IsFocused && switcher.Focusable, Is.True, "the switch is a tab stop");
                Press(window, PhysicalKey.ArrowLeft);
                Assert.That(Shown(), Is.EqualTo(0), "Left: Synth");
                Press(window, PhysicalKey.ArrowRight);
                Assert.That(Shown(), Is.EqualTo(1), "Right: Modulation");
                Press(window, PhysicalKey.Home);
                Assert.That(Shown(), Is.EqualTo(0), "Home");
                Press(window, PhysicalKey.End);
                Assert.That(Shown(), Is.EqualTo(1), "End");
                Studio.Screenshot(window, "neo-poly-p5a-tabs-focus");

                // Every parameter the classic layout had has its control, across the pages, and the page change moves no value.
                Assert.That(GlobalsOf(m).Except(BoundGlobals(window)), Is.EquivalentTo(NotShown["Neo Poly"]), "every global parameter has its control, as before");
                AssertNamed(window, "Neo Poly");
            }
            finally
            {
                Remove(m);
            }
        }

        [AvaloniaTest]
        public void NeoFm6ShowsAnOperatorOverviewWithOneOperatorOpen()
        {
            var master = Core.SongCore.MachinesList.First(m => m.DLL.Info.Type == MachineType.Master);
            var m = Add("Neo FM6", "P5a FM6", 0, 0);
            try
            {
                Core.SongCore.ConnectMachines(m, master, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                var window = OpenEditor(m);
                var tiles = Controls(window, "InteractiveGraph").Single(g => AutomationProperties.GetName(g) == "Operator overview");
                IEnumerable<string> Open() => Controls(window, "Section").Where(c => (AutomationProperties.GetName(c) ?? "").StartsWith("Operator ") && c.IsEffectivelyVisible).Select(c => AutomationProperties.GetName(c));
                double TileWidth() => tiles.Bounds.Width / 6;   // UX27: the tiles share the width of the row
                Point Tile(int op) => At(tiles, window, op * TileWidth() + TileWidth() / 2, 32);

                Assert.That(Open(), Is.EqualTo(new[] { "Operator 1" }), "one operator open, the first");
                double Right(Control c) => c.TranslatePoint(new Point(c.Bounds.Width, 0), window)!.Value.X;
                var overviewPanel = Controls(window, "Section").Single(c => AutomationProperties.GetName(c) == "Operators");
                var openPanel = Controls(window, "Section").Single(c => AutomationProperties.GetName(c) == "Operator 1");
                Assert.That(tiles.Bounds.Width, Is.GreaterThanOrEqualTo(6 * 150), "six tiles in a row, each at least as wide as its text");
                Assert.That(Right(tiles), Is.EqualTo(Right(overviewPanel) - 11).Within(1.5), "UX27: the tiles run edge to edge in their panel");
                Assert.That(Right(openPanel), Is.EqualTo(Right(overviewPanel)).Within(1), "and the open operator is as wide as the tiles' panel");
                for (int op = 0; op < 6; op++)
                {
                    Click(window, Tile(op));
                    Assert.That(Open(), Is.EqualTo(new[] { "Operator " + (op + 1) }), $"a click on tile {op + 1}");
                }
                Studio.Screenshot(window, "neo-fm6-p5a-operator6");

                // The keyboard: the tiles are a tab stop; arrows, Home, End and the digits choose.
                ((Control)tiles).Focus(NavigationMethod.Tab);
                Assert.That(tiles.IsFocused && tiles.Focusable, Is.True);
                Press(window, PhysicalKey.ArrowLeft);
                Assert.That(Open(), Is.EqualTo(new[] { "Operator 5" }), "Left");
                Press(window, PhysicalKey.Home);
                Assert.That(Open(), Is.EqualTo(new[] { "Operator 1" }), "Home");
                Press(window, PhysicalKey.Digit4);
                Assert.That(Open(), Is.EqualTo(new[] { "Operator 4" }), "the digit 4");
                Press(window, PhysicalKey.ArrowRight);
                Press(window, PhysicalKey.ArrowRight);
                Press(window, PhysicalKey.ArrowRight);
                Assert.That(Open(), Is.EqualTo(new[] { "Operator 6" }), "and it stops at the last");

                // The open operator's controls are the machine's: operator 4's level changes through its knob (one undo step).
                Press(window, PhysicalKey.Digit4);
                var section = Controls(window, "Section").Single(c => AutomationProperties.GetName(c) == "Operator 4");
                var level = section.GetVisualDescendants().OfType<Control>().Single(c => c.GetType().Name == "ParamKnob" && AutomationProperties.GetName(c) == "Level");
                var param = Global(m, "Op4 level");
                int before = param.GetValue(0), steps = Core.SongCore.ActionStack.Actions.Count();
                var c = Centre(level, window);
                MachineViewTests.Drag(window, c, c - new Point(0, 30));
                Assert.That(param.GetValue(0), Is.Not.EqualTo(before), "operator 4's level moved");
                Assert.That(Core.SongCore.ActionStack.Actions.Count(), Is.EqualTo(steps + 1), "as one undo step");
                Core.SongCore.Undo();

                Assert.That(GlobalsOf(m).Except(BoundGlobals(window)), Is.EquivalentTo(NotShown["Neo FM6"]), "every global parameter has its control, as before");
                AssertNamed(window, "Neo FM6");
                Studio.Screenshot(window, "neo-fm6-p5a-overview");
            }
            finally
            {
                Remove(m);
            }
        }

        [AvaloniaTest]
        public void NeoFm6EnvelopesAreShapedByDraggingTheirPoints()
        {
            var master = Core.SongCore.MachinesList.First(m => m.DLL.Info.Type == MachineType.Master);
            var m = Add("Neo FM6", "Env FM6", 0, 0);
            try
            {
                Core.SongCore.ConnectMachines(m, master, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                foreach (var (name, value) in new[] { ("Op1 wave", 5), ("Op1 rate 1", 60), ("Op1 rate 2", 45), ("Op1 level 2", 80), ("Op1 rate 3", 35), ("Op1 level 3", 55), ("Op1 rate 4", 50) })
                    Global(m, name).SetValue(0, value);
                var window = OpenEditor(m);
                var picture = Controls(window, "InteractiveGraph").Single(g => AutomationProperties.GetName(g) == "Operator 1 envelope");
                object shape = picture.GetType().GetField("input", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(picture);
                Point PointAt(int i)
                {
                    object p = shape!.GetType().GetMethod("Point")!.Invoke(shape, new object[] { i });
                    double Read(string n) => (double)(p!.GetType().GetProperty(n)?.GetValue(p) ?? p.GetType().GetField(n)!.GetValue(p))!;
                    return picture.TranslatePoint(new Point(Read("X"), Read("Y")), window)!.Value;
                }
                int V(string name) => Global(m, name).GetValue(0);
                Studio.Screenshot(window, "neo-fm6-envelope");
                Assert.That(Enumerable.Range(0, 3).All(i => PointAt(i + 1).X > PointAt(i).X + 8), Is.True, "the points stand apart, in order");

                // Up and to the right: louder and slower; one undo step; the point stands where it was let go, the ones before it did not move.
                int steps = Core.SongCore.ActionStack.Actions.Count(), level = V("Op1 level 2"), rate = V("Op1 rate 2");
                Point first = PointAt(0), from = PointAt(1), to = from + new Point(30, -10);
                MachineViewTests.Drag(window, from, to);
                Assert.That(V("Op1 level 2"), Is.GreaterThan(level), "up: a higher level");
                Assert.That(V("Op1 rate 2"), Is.LessThan(rate), "right: a longer stage");
                Assert.That(Core.SongCore.ActionStack.Actions.Count(), Is.EqualTo(steps + 1), "one undo step");
                Assert.That(PointAt(1).X, Is.EqualTo(to.X).Within(8));
                Assert.That(PointAt(1).Y, Is.EqualTo(to.Y).Within(2));
                Assert.That(PointAt(0), Is.EqualTo(first));
                Core.SongCore.Undo();
                Assert.That((V("Op1 level 2"), V("Op1 rate 2")), Is.EqualTo((level, rate)), "undone");

                // The release: only its own two parameters move.
                var others = new[] { "Op1 rate 1", "Op1 rate 2", "Op1 rate 3", "Op1 level 1", "Op1 level 2", "Op1 level 3" };
                var before = others.Select(V).ToArray();
                rate = V("Op1 rate 4");
                from = PointAt(3);
                MachineViewTests.Drag(window, from, from - new Point(25, 0));
                Assert.That(V("Op1 rate 4"), Is.GreaterThan(rate), "left: a shorter release");
                Assert.That(others.Select(V), Is.EqualTo(before));

                // The knob reads the time, and a double-click puts a point back.
                var knob = Controls(window, "ParamKnob").First(k => AutomationProperties.GetName(k) == "Rate 2" && k.IsEffectivelyVisible && k.TranslatePoint(default, window)!.Value.Y > picture.TranslatePoint(default, window)!.Value.Y);
                string text = (string)knob.GetType().GetProperty("ValueText")!.GetValue(knob);
                Assert.That(text, Does.EndWith("ms").Or.EndWith("s"));
                from = PointAt(2);
                MachineViewTests.DoubleClick(window, from);
                Assert.That((V("Op1 rate 3"), V("Op1 level 3")), Is.EqualTo((99, 99)), "a double-click: the defaults");
            }
            finally
            {
                Remove(m);
            }
        }

        /// <summary>#360: an envelope is drawn: points added, moved, bent and removed, the hold and the loop set, each gesture one undo step, small and large.</summary>
        [AvaloniaTest]
        public void NeoFm6EnvelopesAreDrawn()
        {
            var master = Core.SongCore.MachinesList.First(m => m.DLL.Info.Type == MachineType.Master);
            var m = Add("Neo FM6", "Draw FM6", 0, 0);
            try
            {
                Core.SongCore.ConnectMachines(m, master, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                foreach (var (name, value) in new[] { ("Op1 rate 1", 70), ("Op1 rate 2", 45), ("Op1 level 2", 80), ("Op1 rate 3", 35), ("Op1 level 3", 55), ("Op1 rate 4", 50) })
                    Global(m, name).SetValue(0, value);
                var window = OpenEditor(m);
                var size = window.ClientSize;
                Control View(string name) => Controls(window, "InteractiveGraph").Single(g => AutomationProperties.GetName(g) == name);
                object Input(Control view) => view.GetType().GetField("input", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(view)!;
                Point PointAt(Control view, string method, int i)
                {
                    object p = Input(view).GetType().GetMethod(method)!.Invoke(Input(view), new object[] { i })!;
                    double Read(string n) => (double)p.GetType().GetProperty(n)!.GetValue(p)!;
                    return view.TranslatePoint(new Point(Read("X"), Read("Y")), window)!.Value;
                }
                object Shape(Control view) => Input(view).GetType().GetProperty("Shape")!.GetValue(Input(view))!;
                int Count(Control view) => (int)Shape(view).GetType().GetProperty("Count")!.GetValue(Shape(view))!;
                double Curve(Control view, int i) => (double)Shape(view).GetType().GetMethod("Curve")!.Invoke(Shape(view), new object[] { i })!;
                string State() => (string)Get(Get(m.ManagedMachine, "MachineState"), "Op1Envelope");
                int Steps() => Core.SongCore.ActionStack.Actions.Count();
                void Press1(string button) => Click(window, Centre(Controls(window, "ActionButton").Where(b => AutomationProperties.GetName(b) == button && b.IsEffectivelyVisible && b.IsEffectivelyEnabled).MinBy(b => Centre(b, window).Y)!, window));   // (the large view's, over the operator's own)
                Studio.Screenshot(window, "neo-fm6-draw-classic");

                // A click on the classic picture's line makes the envelope a drawn one with a point more; the undo step takes both back.
                var classic = View("Operator 1 envelope");
                var mode = Global(m, "Op1 envelope");
                int steps = Steps();
                Point a = PointAt(classic, "Point", 0), b = PointAt(classic, "Point", 1);
                Click(window, new Point((a.X + b.X) / 2, (a.Y + b.Y) / 2));
                Assert.That(mode.GetValue(0), Is.EqualTo(1), "Drawn");
                Assert.That(Steps(), Is.EqualTo(steps + 1), "one undo step");
                var view = View("Operator 1 drawn envelope");
                Assert.That(view.IsEffectivelyVisible && !classic.IsEffectivelyVisible, Is.True, "the drawn picture is in its place");
                Assert.That(window.ClientSize, Is.EqualTo(size), "and the editor keeps its size");
                int count = Count(view);
                Studio.Screenshot(window, "neo-fm6-draw-operator");
                Core.SongCore.Undo();
                Assert.That((mode.GetValue(0), State()), Is.EqualTo((0, "")), "undone");
                Core.SongCore.Redo();
                Assert.That((mode.GetValue(0), Count(view)), Is.EqualTo((1, count)), "redone");

                // The large view: the same envelope over the panels on top.
                Press1("Operator 1 envelope, large view");
                var large = View("Large envelope");
                Assert.That(window.ClientSize, Is.EqualTo(size), "the editor keeps its size");
                Assert.That(large.Bounds.Width, Is.GreaterThan(1200));
                Studio.Screenshot(window, "neo-fm6-draw-large");
                Point At1(double x, double y) => large.TranslatePoint(new Point(large.Bounds.Width * x, large.Bounds.Height * y), window)!.Value;

                // A press on empty space adds a point, dragged on; one undo step.
                steps = Steps();
                MachineViewTests.Drag(window, At1(0.5, 0.2), At1(0.55, 0.3));
                Assert.That((Count(view), Steps()), Is.EqualTo((count + 1, steps + 1)));
                // Alt and a drag bend a segment.
                window.MouseMove(At1(0.7, 0.5), RawInputModifiers.Alt);
                window.MouseDown(At1(0.7, 0.5), MouseButton.Left, RawInputModifiers.Alt);
                window.MouseMove(At1(0.7, 0.7), RawInputModifiers.Alt | RawInputModifiers.LeftMouseButton);
                window.MouseUp(At1(0.7, 0.7), MouseButton.Left, RawInputModifiers.Alt);
                Assert.That(Enumerable.Range(0, Count(view)).Any(i => Math.Abs(Curve(view, i)) > 0.2), Is.True, "a segment is bent");
                Assert.That(Steps(), Is.EqualTo(steps + 2));
                // The loop, then a freehand line.
                Press1("Loop");
                Studio.Screenshot(window, "neo-fm6-draw-large-edited");
                Assert.That(State(), Does.Contain("loop:"));
                Press1("Freehand");
                window.MouseMove(At1(0.05, 0.9), RawInputModifiers.None);
                window.MouseDown(At1(0.05, 0.9), MouseButton.Left, RawInputModifiers.None);
                for (int i = 0; i <= 80; i++) window.MouseMove(At1(0.05 + 0.85 * i / 80, 0.5 - 0.35 * Math.Cos(i / 9.0)), RawInputModifiers.LeftMouseButton);
                Studio.Screenshot(window, "neo-fm6-draw-freehand");
                window.MouseUp(At1(0.9, 0.5), MouseButton.Left, RawInputModifiers.None);
                Assert.That(Count(view), Is.InRange(8, 16));
                Assert.That(Steps(), Is.EqualTo(steps + 4));
                Press1("Freehand");
                Studio.Screenshot(window, "neo-fm6-draw-freehand-done");

                // The shapes on the menus: each text is an envelope, under a name of its own.
                var drawing = m.ManagedMachine.GetType().Assembly.GetType("NeoBuzz.Fm6.Fm6Drawing")!;
                var parse = m.ManagedMachine.GetType().Assembly.GetType("NeoBuzz.Fm6.DrawnEnvelope")!.GetMethod("TryParse", BindingFlags.Public | BindingFlags.Static)!;
                foreach (var (field, pitch) in new[] { ("OperatorShapes", false), ("PitchShapes", true) })
                {
                    var shapes = ((string, string)[])drawing.GetField(field, BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
                    Assert.That(shapes.Select(s => s.Item1), Is.Unique);
                    foreach (var (name, text) in shapes)
                    {
                        var args = new object[] { text, pitch, null!, null! };
                        Assert.That(parse.Invoke(null, args), Is.True, $"{name}: {args[3]}");
                    }
                }

                // The pitch, large; and closed again.
                Press1("Pitch");
                Studio.Screenshot(window, "neo-fm6-draw-pitch");
                MachineViewTests.Drag(window, At1(0.4, 0.4), At1(0.4, 0.25));
                Assert.That((string)Get(Get(m.ManagedMachine, "MachineState"), "PitchEnvelope"), Is.Not.Empty);
                Press1("Done");
                Assert.That(large.IsEffectivelyVisible, Is.False);
                Assert.That(window.ClientSize, Is.EqualTo(size));
                Studio.Screenshot(window, "neo-fm6-draw-pitch-small");
                Assert.That(GlobalsOf(m).Except(BoundGlobals(window)), Is.EquivalentTo(NotShown["Neo FM6"]), "every global parameter has its control");
                AssertNamed(window, "Neo FM6");
            }
            finally
            {
                Remove(m);
            }
        }

        // ------------------------------------------------------------------ Neo Follow (FOL1, #199)

        /// <summary>Runs the machine's Work as the host calls it: one block of <paramref name="input"/> (and <paramref name="key"/>) in, the output out.</summary>
        static void WorkOnce(object instance, Buzz.MachineInterface.Sample[] output, Buzz.MachineInterface.Sample[] input, Buzz.MachineInterface.Sample[] key)
        {
            var work = instance.GetType().GetMethod("Work")!;
            work.Invoke(instance, new object[] { new[] { output }, new[] { input, key }, output.Length, Buzz.MachineInterface.WorkModes.WM_READWRITE });
        }

        [AvaloniaTest]
        public void NeoFollowPassesTheAudioThroughBitIdenticalInEveryMode()
        {
            AudioHygieneTests.NewSong();
            var m = Add("Neo Follow", "Follow Pass");
            try
            {
                var rng = new Random(199);
                var input = new Buzz.MachineInterface.Sample[256];
                var key = new Buzz.MachineInterface.Sample[256];
                var output = new Buzz.MachineInterface.Sample[256];
                foreach (int listen in new[] { 0, 1 })
                    foreach (int mode in new[] { 0, 1, 2 })
                    {
                        Global(m, "Listen to").SetValue(0, listen);
                        Global(m, "Mode").SetValue(0, mode);
                        for (int block = 0; block < 60; block++)
                        {
                            for (int i = 0; i < 256; i++)
                            {
                                double s = 12000 * Math.Sin(2 * Math.PI * 220 * (block * 256 + i) / 44100.0) + rng.Next(-3000, 3000);
                                input[i] = new Buzz.MachineInterface.Sample((float)s, (float)(-0.7 * s));
                                key[i] = new Buzz.MachineInterface.Sample(rng.Next(-20000, 20000), rng.Next(-20000, 20000));
                                output[i] = new Buzz.MachineInterface.Sample(float.NaN, float.NaN);
                            }
                            WorkOnce(m.ManagedMachine, output, input, key);
                            for (int i = 0; i < 256; i++)
                            {
                                Assert.That(BitConverter.SingleToInt32Bits(output[i].L), Is.EqualTo(BitConverter.SingleToInt32Bits(input[i].L)), $"listen {listen}, mode {mode}, block {block}, left {i}");
                                Assert.That(BitConverter.SingleToInt32Bits(output[i].R), Is.EqualTo(BitConverter.SingleToInt32Bits(input[i].R)), $"listen {listen}, mode {mode}, block {block}, right {i}");
                            }
                        }
                    }
            }
            finally
            {
                Remove(m);
            }
        }

        [AvaloniaTest]
        public void NeoFollowWritesItsTargetsAndASongKeepsThemLikeNeoRandomsAreKept()
        {
            AudioHygieneTests.NewSong();
            string path = TestTemp.Path("neo-follow-targets-" + Guid.NewGuid().ToString("N") + ".nbl");
            try
            {
                // A Neo Poly playing a clip, through Neo Follow, into a Neo Filter: the follower listens to what it passes on.
                var poly = AudioHygieneTests.AddPoly("Follow Poly");
                poly.CreateClip("00", 16);
                var clip = (ClipCore)poly.Clips.First();
                Core.SessionLayout.EditNotes(clip, null, Enumerable.Range(0, 16).Select(i => new ClipNote(i * ClipEvent.TimeBase, ClipEvent.TimeBase / 2, 48 + (i * 5) % 12, 60 + i * 4)).ToArray());
                AudioHygieneTests.Arrange(poly, clip);
                var filter = AudioHygieneTests.InsertFilter(poly, "Follow Filter");
                var follow = Add("Neo Follow", "Follow Mod");
                var song = Core.SongCore;
                song.DisconnectMachines(poly.Outputs.First(c => c.Destination == filter));
                song.ConnectMachines(poly, follow, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                song.ConnectMachines(follow, filter, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                var mod = ModulationBoard.Of(follow)!;
                Assert.That(mod, Is.Not.Null, "Neo Follow is a modulator");
                var cutoff = Global(filter, "Cutoff");
                var reso = Global(filter, "Resonance");
                int baseValue = (cutoff.MinValue + cutoff.MaxValue) / 3;
                cutoff.SetValue(1 << 16, baseValue);
                Global(follow, "Mode").SetValue(0, 0);
                Global(follow, "Attack").SetValue(0, 300);
                Global(follow, "Floor").SetValue(0, 0);          // -80 dB: any sound counts
                Global(follow, "Write glide").SetValue(0, 100);
                Assert.That(mod.SetTarget(-1, filter, cutoff, 0, new ModulationInfo { Depth = 80, Bipolar = false, Curve = 0 }, out _), Is.Null);
                Assert.That(mod.SetTarget(-1, filter, reso, 0, new ModulationInfo { Depth = -40, Bipolar = true, RangeMin = reso.MinValue, RangeMax = reso.MaxValue / 2 }, out _), Is.Null);

                // The engine plays the song for a while: the target moves off its base, within its range.
                int moved = baseValue;
                lock (ReBuzzCore.AudioLock) Core.Playing = true;
                Run(1.5);
                lock (ReBuzzCore.AudioLock) Core.Playing = false;
                AudioHygieneTests.Pump();
                moved = cutoff.GetValue(0);
                Assert.That(moved, Is.GreaterThan(baseValue), "a loud tone opens the cutoff (positive depth) from its base");
                Assert.That(moved, Is.LessThanOrEqualTo(cutoff.MaxValue));
                Assert.That(mod.Targets.Select(x => x.Base).First(), Is.EqualTo(baseValue), "the modulator keeps the base");

                Core.SaveSongCopy(path);
                Core.Modified = false;
                ReBuzz.Studio.Shell.Dialogs.Responder = (mm, c, b) => UserAnswer.No;
                Core.OpenSongFile(path);
                AudioHygieneTests.Pump();
                var opened = Core.SongCore.MachinesList.Single(x => x.Name == "Follow Mod");
                var again = ModulationBoard.Of(opened)!;
                Assert.That(again, Is.Not.SameAs(mod), "the song was opened");
                int wait = Environment.TickCount + 6000;
                while (Environment.TickCount < wait && again.Targets.Count != 2) { AudioHygieneTests.Pump(); Thread.Sleep(20); }
                var targets = again.Targets;
                Assert.That(targets.Count, Is.EqualTo(2), "both targets are back");
                Assert.That(targets[0].Param, Is.EqualTo("Cutoff"));
                Assert.That(targets[0].Depth, Is.EqualTo(80));
                Assert.That(targets[0].Bipolar, Is.False);
                Assert.That(targets[1].Param, Is.EqualTo("Resonance"));
                Assert.That(targets[1].Depth, Is.EqualTo(-40));
                Assert.That(targets[1].RangeMax, Is.EqualTo(reso.MaxValue / 2));
                Assert.That(Global(opened, "Mode").GetValue(0), Is.EqualTo(0));
                Assert.That(Global(opened, "Attack").GetValue(0), Is.EqualTo(300), "the settings came back too");
            }
            finally
            {
                lock (ReBuzzCore.AudioLock) Core.Playing = false;
                ReBuzz.Studio.Shell.Dialogs.Responder = null;
                try { File.Delete(path); } catch (IOException) { }
                AudioHygieneTests.NewSong();
            }
        }
        // ------------------------------------------------------------------ Neo Delay's taps (EXT2, #191)

        static IParameter TapParam(IMachine m, string name) => m.ParameterGroups.First(g => g.Type == ParameterGroupType.Track).Parameters.First(p => p.Name == name);

        static object TapBank(object managed) =>
            Get(managed, "Engine").GetType().GetField("Taps", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(Get(managed, "Engine"))!;

        static object TapValues(object managed, int tap) =>
            TapBank(managed).GetType().GetMethod("Values")!.Invoke(TapBank(managed), new object[] { tap })!;

        static int TapRaw(object values, int index) => (int)values.GetType().GetProperty("Item")!.GetValue(values, new object[] { index })!;

        static void WorkEffect(object managed, Buzz.MachineInterface.Sample[] output, Buzz.MachineInterface.Sample[] input) =>
            managed.GetType().GetMethod("Work")!.Invoke(managed, new object[] { output, input, output.Length, Buzz.MachineInterface.WorkModes.WM_READWRITE });

        [AvaloniaTest]
        public void NeoDelayStartsWithNoTapAndItsTapsPageKeepsTheWindowSizeAndShowsTheTracksTheMachineHas()
        {
            AudioHygieneTests.NewSong();
            var m = Add("Neo Delay", "Taps Delay");
            try
            {
                Assert.That(m.TrackCount, Is.EqualTo(0), "a new Neo Delay has no tap");
                var window = OpenEditor(m);
                var editor = Controls(window, "NeoDelayEditor").Single();
                var size = (window.Bounds.Width, window.Bounds.Height);
                var pages = Get(editor, "Pages");
                var tabs = Get(pages, "Tabs");
                var taps = Get(pages, "Taps");
                void Poll() { taps.GetType().GetMethod("Poll", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!.Invoke(taps, null); Dispatcher.UIThread.RunJobs(); }
                int Rows() => (int)Get(taps, "ShownRows");
                string Shown(int tap, string column) => (string)Get(((Func<int, string, Control>)(Delegate.CreateDelegate(typeof(Func<int, string, Control>), taps, taps.GetType().GetMethod("Cell")!)))(tap, column), "Shown");
                tabs.GetType().GetProperty("Selected")!.SetValue(tabs, 1);
                Poll();
                Frame(window, "neo-delay-taps-none");
                var tapsSize = (window.Bounds.Width, window.Bounds.Height);
                Assert.Multiple(() =>
                {
                    Assert.That(window.Bounds.Width, Is.EqualTo(size.Width), "the Taps page has the Main page's width (UX31: the window sizes to the page shown)");
                    Assert.That(window.Bounds.Height, Is.GreaterThanOrEqualTo(size.Height), "and at least its height: room for all eight taps");
                    Assert.That(Rows(), Is.EqualTo(0), "no track, no row");
                });
                m.TrackCount = 3;
                Poll();
                var level = TapParam(m, "Tap level");
                level.SetValue(1, 114);   // -3 dB
                var pan = TapParam(m, "Tap pan");
                pan.SetValue(2, 40);      // -60 %
                TapParam(m, "Tap sync").SetValue(0, 0);                  // Free
                TapParam(m, "Tap time").SetValue(0, 6959);
                Poll();
                var after = Frame(window, "neo-delay-taps-3");
                Assert.Multiple(() =>
                {
                    Assert.That((window.Bounds.Width, window.Bounds.Height), Is.EqualTo(tapsSize), "the Taps page keeps its size whatever number of taps there are");
                    Assert.That(Rows(), Is.EqualTo(3), "a row for each track");
                    Assert.That(Shown(1, "Level"), Is.EqualTo("−3.0\u00A0dB"));
                    Assert.That(Shown(2, "Pan"), Does.Contain("60"));
                    Assert.That(Shown(0, "Level"), Is.EqualTo("−6.0\u00A0dB"), "a new tap starts at -6 dB");
                    Assert.That((string[])Get(taps, "Labels"), Is.EqualTo(new[] { "1", "2·3" }), "taps 2 and 3 stand at one place: one joined label, not two numbers drawn over each other");
                });
                m.TrackCount = 8;
                Poll();
                Frame(window, "neo-delay-taps-8");
                Assert.That(Rows(), Is.EqualTo(8));
                Assert.That((window.Bounds.Width, window.Bounds.Height), Is.EqualTo(tapsSize), "eight taps: still the Taps page's size");
                tabs.GetType().GetProperty("Selected")!.SetValue(tabs, 0);
                Poll();
                Frame(window, "neo-delay-taps-main");
                Assert.That((window.Bounds.Width, window.Bounds.Height), Is.EqualTo(size), "back on Main: the same size");
                m.TrackCount = 0;
            }
            finally
            {
                Remove(m);
            }
        }

        [AvaloniaTest]
        public void NeoDelayReadsEveryTracksTapEvenWhenEightTracksChangeOneParameterInOneTick()
        {
            AudioHygieneTests.NewSong();
            var m = Add("Neo Delay", "Same Tick Delay");
            try
            {
                m.TrackCount = 8;
                var level = TapParam(m, "Tap level");
                var pan = TapParam(m, "Tap pan");
                for (int t = 0; t < 8; t++)
                {
                    level.SetValue(t, 20 + 10 * t);   // the same parameter on all 8 tracks, no tick between
                    pan.SetValue(t, 5 + 25 * t);
                }
                var input = new Buzz.MachineInterface.Sample[256];
                var output = new Buzz.MachineInterface.Sample[256];
                WorkEffect(m.ManagedMachine, output, input);
                Assert.Multiple(() =>
                {
                    Assert.That(Get(TapBank(m.ManagedMachine), "Count"), Is.EqualTo(8), "the engine runs 8 taps");
                    for (int t = 0; t < 8; t++)
                    {
                        var values = TapValues(m.ManagedMachine, t);
                        Assert.That(TapRaw(values, 3), Is.EqualTo(20 + 10 * t), $"tap {t}: level");
                        Assert.That(TapRaw(values, 4), Is.EqualTo(5 + 25 * t), $"tap {t}: pan");
                    }
                });
                m.TrackCount = 2;
                WorkEffect(m.ManagedMachine, output, input);
                Assert.That(Get(TapBank(m.ManagedMachine), "Count"), Is.EqualTo(2), "removing tracks removes taps");
            }
            finally
            {
                Remove(m);
            }
        }

        [AvaloniaTest]
        public void NeoDelaysTapsAndTheirTrackCountSurviveSavingAndOpeningTheSongAndSoundTheSame()
        {
            AudioHygieneTests.NewSong();
            string path = TestTemp.Path("neo-delay-taps-" + Guid.NewGuid().ToString("N") + ".nbl");
            try
            {
                var m = Add("Neo Delay", "Saved Taps");
                m.TrackCount = 5;
                string[] names = { "Tap sync", "Tap feel", "Tap time", "Tap level", "Tap pan", "Tap feedback", "Tap tone", "Tap on" };
                var rng = new Random(191);
                var expected = new int[5, names.Length];
                for (int t = 0; t < 5; t++)
                    for (int k = 0; k < names.Length; k++)
                    {
                        var p = TapParam(m, names[k]);
                        int v = names[k] == "Tap on" ? 1 : rng.Next(p.MinValue, p.MaxValue + 1);
                        if (names[k] == "Tap feedback") v = Math.Min(v, 60);
                        p.SetValue(t, v);
                        expected[t, k] = v;
                    }
                Global(m, "Mix").SetValue(0, 600);
                Core.SaveSongCopy(path);
                Core.Modified = false;
                var before = Render(m);
                ReBuzz.Studio.Shell.Dialogs.Responder = (mm, c, b) => UserAnswer.No;
                Core.OpenSongFile(path);
                AudioHygieneTests.Pump();
                var opened = Core.SongCore.MachinesList.Single(x => x.Name == "Saved Taps");
                Assert.That(opened, Is.Not.SameAs(m), "the song was opened");
                Assert.That(opened.TrackCount, Is.EqualTo(5), "the taps are back");
                Assert.Multiple(() =>
                {
                    for (int t = 0; t < 5; t++)
                        for (int k = 0; k < names.Length; k++)
                            Assert.That(TapParam(opened, names[k]).GetValue(t), Is.EqualTo(expected[t, k]), $"tap {t}: {names[k]}");
                });
                var after = Render(opened);
                Assert.That(after, Is.EqualTo(before), "the same sound after the song is opened");
                Assert.That(before.Any(x => x != 0), Is.True, "and there is a sound");
            }
            finally
            {
                ReBuzz.Studio.Shell.Dialogs.Responder = null;
                try { File.Delete(path); } catch (IOException) { }
                AudioHygieneTests.NewSong();
            }

            static float[] Render(MachineCore machine)
            {
                var rng = new Random(5);
                var input = new Buzz.MachineInterface.Sample[256];
                var output = new Buzz.MachineInterface.Sample[256];
                var all = new List<float>();
                for (int block = 0; block < 120; block++)
                {
                    for (int i = 0; i < 256; i++)
                    {
                        float s = block < 20 ? (float)(rng.NextDouble() - 0.5) * 16000 : 0;
                        input[i] = new Buzz.MachineInterface.Sample(s, -s);
                    }
                    WorkEffect(machine.ManagedMachine, output, input);
                    foreach (var o in output) { all.Add(o.L); all.Add(o.R); }
                }
                return all.ToArray();
            }
        }

        [AvaloniaTest]
        public void NeoDelaysPresetsCarryTheirTapsAndAnOldPresetTakesThemAway()
        {
            AudioHygieneTests.NewSong();
            var m = Add("Neo Delay", "Preset Taps");
            try
            {
                Assert.That(m.TrackCount, Is.EqualTo(0));
                m.GetPreset("Taps — Dotted Cascade").Apply(m, true);
                Assert.That(m.TrackCount, Is.EqualTo(4), "the preset adds its four taps");
                Assert.That(TapParam(m, "Tap level").GetValue(0), Is.EqualTo(112), "tap 1: -4 dB");
                Assert.That(TapParam(m, "Tap pan").GetValue(1), Is.EqualTo(160), "tap 2: +60 %");
                m.GetPreset("Taps — Ping-pong Ladder").Apply(m, true);
                Assert.That(m.TrackCount, Is.EqualTo(6), "another preset: its own count");
                m.GetPreset("Mix — Slapback").Apply(m, true);
                Assert.That(m.TrackCount, Is.EqualTo(0), "an older preset has no taps");
                // A preset made from the machine keeps its taps.
                m.TrackCount = 3;
                var saved = new BuzzGUI.Common.Presets.Preset(m, false, false);
                m.TrackCount = 0;
                saved.Apply(m, true);
                Assert.That(m.TrackCount, Is.EqualTo(3), "a saved preset brings its taps back");
            }
            finally
            {
                Remove(m);
            }
        }
    }
}
