// Fork (docs/specs/ui-gallery.md): the UI gallery, the editor shots of the machines that had none (UX14) and the pages and states of the machines that
// had one. A part of GalleryTests: the harness and the test methods that call these shots are in GalleryTests.cs; the shots are called from
// AutoEditors (Editors.cs), after the editors the harness opens for every Neo machine. Which shot covers which machine: CoverageTable.cs.
//
// Numbers (docs/specs/ui-gallery.md section 6): 885 to 899 and 972 to 993 are new editors (the 900s up to 971 are AutoEditors'), a page or a
// state of a machine that has a shot takes its machine's last number with a letter (803b, 816c, ...).

using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BuzzGUI.Common;
using BuzzGUI.Common.InterfaceExtensions;
using BuzzGUI.Common.Presets;
using BuzzGUI.Interfaces;
using ReBuzz.Core.AudioLibrary.AudioToMidi;
using ReBuzz.Audio;
using ReBuzz.Core;
using ReBuzz.Core.AudioLibrary;
using ReBuzz.Core.Keyboards;
using ReBuzz.Core.Session;
using ReBuzz.Gallery;
using ReBuzz.Studio.Platform;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Shell.Preferences;
using ReBuzz.Studio.Views;
using ReBuzz.Studio.Views.Machines;
using ReBuzz.Studio.Views.Sequence;
using ReBuzz.Studio.Views.Session;
using NeoBuzz.TestSupport;

namespace ReBuzz.Studio.Tests
{
    using Control = Avalonia.Controls.Control;

    public partial class GalleryTests
    {
        const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        static object RGet(object o, string name)
        {
            var t = o.GetType();
            var p = t.GetProperty(name, AnyInstance);
            if (p != null) return p.GetValue(o);
            var f = t.GetField(name, AnyInstance);
            if (f != null) return f.GetValue(o);
            throw new AssertionException($"{t.Name} has no {name}");
        }

        static object RCall(object o, string name, params object[] args)
        {
            var m = o.GetType().GetMethods(AnyInstance).FirstOrDefault(x => x.Name == name && x.GetParameters().Length == args.Length)
                ?? throw new AssertionException($"{o.GetType().Name} has no {name}({args.Length})");
            try { return m.Invoke(o, args); }
            catch (TargetInvocationException e) { throw e.InnerException ?? e; }
        }

        static void SetGlobals(MachineCore m, params (string Name, int Raw)[] values)
        {
            var group = m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global);
            foreach (var (name, raw) in values) group.Parameters.First(p => p.Name == name).SetValue(0, raw);
        }

        /// <summary>Picks the editor's page called <paramref name="page"/> (the tabs of a Pages control).</summary>
        static void CoverPage(Window editor, string page)
        {
            bool found = false;
            foreach (var pages in editor.GetVisualDescendants().OfType<Control>().Where(c => c.GetType().Name == "Pages"))
            {
                var names = (System.Collections.Generic.IReadOnlyList<string>)pages.GetType().GetProperty("Names")!.GetValue(pages)!;
                for (int k = 0; k < names.Count; k++)
                    if (names[k] == page) { pages.GetType().GetProperty("Selected")!.SetValue(pages, k); found = true; }
            }
            Assert.That(found, Is.True, $"the editor has a page called {page}");
            Dispatcher.UIThread.RunJobs();
        }

        // ------------------------------------------------------------------ a signal for the machines that take one

        static long coverFrame;

        /// <summary>One sample of a loop at 120 BPM: a kick on the beat, a hat on the off-beat and a bass line, as the 16-bit range the host works in.</summary>
        static (float L, float R) CoverLoop(long frame, System.Random rng)
        {
            double t = frame / 48000.0, beat = t * 2, inBeat = beat - System.Math.Floor(beat), s = inBeat / 2;
            double kick = System.Math.Exp(-inBeat * 9) * System.Math.Sin(2 * System.Math.PI * (52 + 110 * System.Math.Exp(-s * 60)) * s);
            double hat = (long)(beat * 2) % 2 == 1 ? (rng.NextDouble() - 0.5) * System.Math.Exp(-((beat * 2) % 1) * 18) * 0.5 : 0;
            double bass = 0.3 * System.Math.Sin(2 * System.Math.PI * ((long)(beat / 4) % 2 == 0 ? 73.4 : 98.0) * t);
            double v = (0.7 * kick + hat + bass) * 15000;
            return ((float)v, (float)(v * 0.9));
        }

        /// <summary>
        /// Runs <paramref name="blocks"/> blocks of 256 frames through the machine's Work as the host calls it (a generator: after a held chord; an effect:
        /// with the loop as its input), so that meters, histories and pictures show a signal. A machine without an audio Work is left alone.
        /// </summary>
        static void CoverFeed(MachineCore m, int blocks, System.Func<long, (float L, float R)> source = null, bool notes = true)
        {
            var inst = m.ManagedMachine;
            if (inst == null) return;
            bool generator = m.DLL.Info.Type == MachineType.Generator;
            if (generator && notes && coverFrame == 0 && inst.GetType().GetMethod("MidiNote") is { } midiNote)
                foreach (int key in new[] { 48, 55, 60, 64 })
                    try { midiNote.Invoke(inst, new object[] { 0, key, 100 }); } catch (TargetInvocationException) { }
            var work = inst.GetType().GetMethods().FirstOrDefault(x => x.Name == "Work" && x.GetParameters().Length == (generator ? 3 : 4) && x.GetParameters()[0].ParameterType != typeof(void));
            if (work == null) return;
            var ps = work.GetParameters();
            var rng = new System.Random(5);
            const int n = 256;
            source ??= f => CoverLoop(f, rng);
            for (int b = 0; b < blocks; b++)
            {
                var args = new object[ps.Length];
                for (int i = 0; i < ps.Length; i++)
                {
                    var t = ps[i].ParameterType;
                    if (t == typeof(Buzz.MachineInterface.Sample[]) || t == typeof(System.Collections.Generic.IList<Buzz.MachineInterface.Sample[]>))
                    {
                        var arr = new Buzz.MachineInterface.Sample[n];
                        if (!generator && i == 1)
                            for (int k = 0; k < n; k++) { var (l, r) = source(coverFrame + k); arr[k] = new Buzz.MachineInterface.Sample(l, r); }
                        args[i] = t == typeof(Buzz.MachineInterface.Sample[]) ? arr : new System.Collections.Generic.List<Buzz.MachineInterface.Sample[]> { arr };
                    }
                    else if (t == typeof(int)) args[i] = n;
                    else if (t == typeof(Buzz.MachineInterface.WorkModes)) args[i] = generator ? Buzz.MachineInterface.WorkModes.WM_WRITE : Buzz.MachineInterface.WorkModes.WM_READWRITE;
                    else return;
                }
                coverFrame += n;
                try { lock (ReBuzzCore.AudioLock) work.Invoke(inst, args); }
                catch (TargetInvocationException) { return; }
            }
        }

        static void CoverBusy(MachineCore m)
        {
            var busy = m.ManagedMachine?.GetType().GetProperty("Busy");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (busy?.GetValue(m.ManagedMachine) is true && clock.ElapsedMilliseconds < 5000) Thread.Sleep(20);
        }

        /// <summary>
        /// One editor shot: the machine added, set up, fed, its editor opened, put on a page and arranged, then drawn. A signal keeps running into
        /// it until the frame is taken, so that a meter is lit in the shot.
        /// </summary>
        static void CoverShot(List<MachineCore> made, string id, string gear, string name, string what, string how,
            System.Action<MachineCore> prepare = null, string page = null, System.Action<Window, MachineCore> arrange = null, bool feed = true,
            System.Func<long, (float L, float R)> source = null)
        {
            Try(id, () =>
            {
                var m = Add(made, gear, name);
                var live = LiveBeforeCapture;
                try
                {
                    coverFrame = 0;
                    prepare?.Invoke(m);
                    if (feed) CoverFeed(m, 150, source);
                    Core.UiHost.OpenGui(m, null);
                    var editor = StudioMachineUiHost.GuiWindowOf(m);
                    Assert.That(editor, Is.Not.Null, "its GUI opened");
                    Dispatcher.UIThread.RunJobs();
                    CoverBusy(m);
                    if (page != null) CoverPage(editor!, page);
                    arrange?.Invoke(editor!, m);
                    Dispatcher.UIThread.RunJobs();
                    Wait(200);
                    if (feed) LiveBeforeCapture = () => CoverFeed(m, 4, source, notes: false);
                    Shot(editor!, id, what + KeyboardUnder(m), how);
                }
                finally
                {
                    LiveBeforeCapture = live;
                    Core.UiHost.CloseWindows(m);
                }
            });
        }

        static void CoverageShots(GallerySong.Song demo, List<MachineCore> made)
        {
            // 1. The effects whose editor was never drawn: a drum and bass loop through each, at the settings a new machine has.
            string Fx(string what) => what + " A drum and bass loop runs through it, so that its meters and pictures are live.";
            string addFx(string gear) => $"Add {gear}; open its editor (double-click the machine in the Machine View).";
            void Effect(string id, string gear, string what) =>
                CoverShot(made, id, gear, gear.Replace("Neo ", ""), $"{gear}'s editor at its starting settings. " + Fx(what), addFx(gear));
            Effect("885-neo-clipper-editor", "Neo Clipper", "The sections of a clipper in one row: the curve, the drive and the Output section (Amount, Mix, Output, the meters at its edge).");
            Effect("886-neo-de-esser-editor", "Neo De-esser", "The sibilance band, its detector and the reduction.");
            Effect("887-neo-dither-editor", "Neo Dither", "The word length, the noise shape and the Output section.");
            Effect("888-neo-exciter-editor", "Neo Exciter", "The bands the harmonics are added to and the blend.");
            Effect("889-neo-gate-editor", "Neo Gate", "The threshold, the timing and the detector.");
            Effect("890-neo-imager-editor", "Neo Imager", "The bands' width and the stereo picture.");
            Effect("891-neo-low-end-editor", "Neo Low End", "Two justified rows (UX35): the band, response, dynamics and balance over the shaping and the Output section; 1440 pt is no longer the limit.");
            Effect("892-neo-limiter-editor", "Neo Limiter", "Drive, History, Release, Stages and the Output section (Amount, Mix, the meters at its edge) in one row.");
            Effect("893-neo-spectral-editor", "Neo Spectral", "The spectral processing and its picture.");
            Effect("894-neo-tape-editor", "Neo Tape", "The tape sections and the Output section in one row.");
            Effect("895-neo-transient-editor", "Neo Transient", "The attack and sustain controls and the Output section.");
            Effect("896-neo-ensemble-editor", "Neo Ensemble", "Two justified rows (UX35): effect, LFO and sweep over the sound and the Output section; the knob reads Center.");
            Effect("897-neo-multiband-editor", "Neo Multiband", "Two justified rows: the bands picture, the gain change and the Output section over the band, crossovers and detector; the Key row reads Internal and External in full.");
            Effect("898-neo-strip-editor", "Neo Strip", "Three justified rows of sections (two, one and three) with the Output section last.");

            // 2. The analysers, the sound sources and the modulators.
            Effect("899-neo-analyzer-editor", "Neo Analyzer", "The analyser's picture (it stretches with the window) and its controls.");
            Effect("972-neo-scope-editor", "Neo Scope", "The scope's picture (it stretches with the window) and its controls.");
            CoverShot(made, "973-neo-sampler-editor", "Neo Sampler", "Sampler", "Neo Sampler's editor with no sample loaded, a chord held (the largest editor that had no shot: three rows, 325 parameters).",
                "Add Neo Sampler; open its editor.");
            CoverShot(made, "974-neo-wave-editor", "Neo Wave", "Wave", "Neo Wave's editor at its starting settings, a chord held (four rows of sections).",
                "Add Neo Wave; open its editor.");
            CoverShot(made, "975-neo-lfo-editor", "Neo LFO", "LFO", "Neo LFO's editor (the modulator editor it shares with Neo Macro).",
                "Add Neo LFO; open its editor.", feed: false);
            CoverShot(made, "976-neo-macro-editor", "Neo Macro", "Macro", "Neo Macro's editor (the modulator editor it shares with Neo LFO).",
                "Add Neo Macro; open its editor.", feed: false);

            // 4. The plug-in host: the plug-in's own parameters in its editor. The test plug-ins are there when the host's library was built (tools/ci-plugin-host.sh).
            void Plug(string id, string gear, string plug, string name)
            {
                string instrument = Core.Instruments.FirstOrDefault(i => i.MachineDLL?.Name == gear && i.Name != null && i.Name.Contains(plug))?.Name;
                string what = instrument != null
                    ? $"{gear}'s window with the test plug-in \"{instrument}\" loaded: its first 64 parameters (the host has no editor of its own, so this is its parameter window)."
                    : $"{gear}'s parameter window (the host has no editor of its own) with nothing loaded: the plug-in host's library and its test plug-ins were not built on this machine (tools/ci-plugin-host.sh builds them), so no plug-in could be loaded.";
                Try(id, () =>
                {
                    Core.SongCore.CreateMachine(gear, instrument, name, null, null, null, -1, 0.5f, 0.8f);
                    var m = Core.SongCore.MachinesList.Last(x => x.Name == name);
                    made.Add(m);
                    Wait(500);
                    Core.UiHost.OpenGui(m, null);
                    // The host has no editor of its own: a double click opens the Device panel; the gallery shows the machine's parameter window.
                    var editor = StudioMachineUiHost.GuiWindowOf(m);
                    if (editor == null) { Core.UiHost.OpenParameterWindow(m, null); editor = StudioMachineUiHost.ParameterWindowOf(m); }
                    Assert.That(editor, Is.Not.Null, "a window opened for it");
                    Wait(300);
                    Shot(editor!, id, what, $"Add {gear}" + (instrument != null ? $", pick {instrument};" : ";") + " open its editor.");
                    Core.UiHost.CloseWindows(m);
                });
            }
            Plug("977-neo-plug-editor", "Neo Plug", "NeoPlug Test Synth", "Plug");
            Plug("978-neo-plug-fx-editor", "Neo Plug FX", "NeoPlug Test Gain", "Plug FX");

            // 3. Neo Learn: one editor for the thirteen machines (header, picture, a deck of twelve controls, Explain); each one's picture and labels differ.
            // Formant and Vector have the longest decks (119 characters of labels); Physical has the longest single labels (17).
            foreach (var (kind, id) in new[] { ("Subtractive", "979-neo-learn-subtractive-editor"), ("FM", "980-neo-learn-fm-editor"), ("Wavetable", "981-neo-learn-wavetable-editor"), ("Additive", "982-neo-learn-additive-editor"), ("Granular", "983-neo-learn-granular-editor"), ("Physical", "984-neo-learn-physical-editor"), ("String", "985-neo-learn-string-editor"), ("Formant", "986-neo-learn-formant-editor"), ("Wavefolder", "987-neo-learn-wavefolder-editor"), ("Phase Distortion", "988-neo-learn-phase-distortion-editor"), ("Vector", "989-neo-learn-vector-editor"), ("Sampler", "990-neo-learn-sampler-editor"), ("Spectral", "991-neo-learn-spectral-editor") })
            {
                string gear = "Neo Learn " + kind;
                string note = kind == "Formant" || kind == "Vector" ? " It has the longest deck of the thirteen (119 characters of knob labels)." : "";
                CoverShot(made, id, gear, "Learn " + kind, $"{gear}'s editor: the header, the picture, the deck of twelve controls (Core and Global) and the Explain strip, a chord held.{note}",
                    $"Add {gear}; open its editor.");
            }

            // 5. Pages and states of machines that have a shot.
            var pagesOfDye = new (string Id, string Page, string Text)[]
            {
                ("803b-dye-oscillators", "Oscillators", "Dye Essence on its Oscillators page (the first of five)."),
                ("803c-dye-mix-and-filters", "Mix and Filters", "Dye Essence on its Mix and Filters page: the sub and the noise, the two filters and their routing, the amp and filter envelopes."),
                ("803d-dye-effects", "Effects", "Dye Essence on its Effects page."),
            };
            foreach (var (id, page, text) in pagesOfDye)
                CoverShot(made, id, "Dye Essence", "Dye " + page, text + " A chord is held.", "Add Dye Essence; open its editor and pick the " + page + " page.", page: page);

            CoverShot(made, "816b-neo-chop-repeat", "Neo Chop", "Chop Repeat", "Neo Chop on its Repeat page, switched on, with the loop through it.",
                "Add Neo Chop; open its editor and pick the Repeat page.", m => SetGlobals(m, ("Stutter", 0), ("Repeat", 1)), page: "Repeat");
            CoverShot(made, "816c-neo-chop-retrigger", "Neo Chop", "Chop Retrigger", "Neo Chop on its Retrigger page, switched on, with the loop through it.",
                "Add Neo Chop; open its editor and pick the Retrigger page.", m => SetGlobals(m, ("Stutter", 0), ("Retrigger", 1)), page: "Retrigger");
            CoverShot(made, "862b-neo-prism-freeze", "Neo Prism", "Prism Freeze", "Neo Prism on its Freeze page, switched on, with the loop through it.",
                "Add Neo Prism; open its editor and pick the Freeze page.", m => SetGlobals(m, ("Freeze", 1)), page: "Freeze");
            CoverShot(made, "862c-neo-prism-blur", "Neo Prism", "Prism Blur", "Neo Prism on its Blur page, switched on, with the loop through it.",
                "Add Neo Prism; open its editor and pick the Blur page.", m => SetGlobals(m, ("Blur", 1)), page: "Blur");

            // Neo Patch: the Templates list and Learn mode.
            void PatchState(string id, string kind, string what, string how, System.Action<Window> arrange)
            {
                Try(id, () =>
                {
                    var m = Add(made, "Neo Patch", "Patch " + kind);
                    var editor = NeoPatchStudioTests.GalleryShot(kind, m);
                    arrange(editor);
                    Settle();
                    Wait(200);
                    Shot(editor, id, what, how);
                    Core.UiHost.CloseWindows(m);
                });
            }
            PatchState("854b-neo-patch-templates", "empty", "Neo Patch's Templates list over an empty patch: one patch for each lesson of the build-a-synth guide.",
                "Open a Neo Patch machine's editor and click Templates in its toolbar.",
                w => RCall(RGet(StudioMachineUiHost.ContentOf(w), "Surface"), "OpenTemplates", 508.0, 32.0));
            PatchState("854c-neo-patch-learn", "big20", "Neo Patch's Learn mode on the 20-node patch: each wire says what it carries.",
                "Open a Neo Patch machine's editor and click Learn in its toolbar.",
                w => RGet(StudioMachineUiHost.ContentOf(w), "Surface").GetType().GetProperty("Learn")!.SetValue(RGet(StudioMachineUiHost.ContentOf(w), "Surface"), true));

            LooperStates(made);
            VoiceToMidiTraining(made);
            Fm6Bank(made);

            // An editor in a narrow window (the work area is 640 pt wide: the editor scrolls) and one with the machine keyboard hidden.
            {
                var fit = MachineWindowFit.WorkArea;
                try
                {
                    MachineWindowFit.WorkArea = _ => new Size(640, 560);
                    CoverShot(made, "992-neo-low-end-narrow-window", "Neo Low End", "Low End narrow", "Neo Low End's editor in a window kept inside a 640 × 560 pt work area (a small laptop screen): the seven sections scroll.",
                        "Open the editor on a small screen.");
                }
                finally { MachineWindowFit.WorkArea = fit; }
            }
            CoverShot(made, "993-neo-keys-keyboard-hidden", "Neo Keys", "Keys hidden", "Neo Keys' editor with the machine keyboard hidden: the strip stays, its button shows the keys again.",
                $"The Keyboard button under the editor, or {(System.OperatingSystem.IsMacOS() ? "⌘K" : "Ctrl+K")} in the window.",
                arrange: (w, m) => StudioMachineUiHost.KeyboardOf(w)!.SetShown(false));
        }

        // ------------------------------------------------------------------ Neo Looper while recording and overdubbing

        static void LooperStates(List<MachineCore> made)
        {
            object Engine(MachineCore m)
            {
                var inst = m.ManagedMachine!;
                var engine = RGet(inst, "Engine");
                RCall(engine, "ApplyLimitsNow");
                return engine;
            }
            void Command(object engine, string name)
            {
                var type = engine.GetType().GetMethod("Enqueue")!.GetParameters()[0].ParameterType;
                RCall(engine, "Enqueue", System.Enum.Parse(type, name));
            }
            void Run(MachineCore m, int blocks, bool signal)
            {
                var inst = m.ManagedMachine!;
                var work = inst.GetType().GetMethod("Work")!;
                var output = new Buzz.MachineInterface.Sample[256];
                var rng = new System.Random(7);
                for (int b = 0; b < blocks; b++)
                {
                    var input = new Buzz.MachineInterface.Sample[256];
                    if (signal) for (int k = 0; k < 256; k++) { var (l, r) = CoverLoop(coverFrame + k, rng); input[k] = new Buzz.MachineInterface.Sample(l, r); }
                    coverFrame += 256;
                    work.Invoke(inst, new object[] { output, input, 256, Buzz.MachineInterface.WorkModes.WM_READWRITE });
                }
            }
            void Shoot(MachineCore m, string id, string what, string how)
            {
                Core.UiHost.OpenGui(m, null);
                var editor = StudioMachineUiHost.GuiWindowOf(m);
                Assert.That(editor, Is.Not.Null, "its GUI opened");
                Dispatcher.UIThread.RunJobs();
                Wait(200);
                Shot(editor!, id, what, how);
                Core.UiHost.CloseWindows(m);
            }
            Try("841b-neo-looper-recording", () =>
            {
                var m = Add(made, "Neo Looper", "Looper Rec");
                coverFrame = 0;
                var engine = Engine(m);
                Run(m, 2, false);
                Command(engine, "Record");
                Run(m, 190, true);
                Shoot(m, "841b-neo-looper-recording", "Neo Looper while it records the first pass: the state banner says Recording, the waveform grows with the input, the loop has no length yet.", "Add Neo Looper, press Record with a signal coming in, open its editor.");
            });
            Try("841c-neo-looper-overdubbing", () =>
            {
                var m = Add(made, "Neo Looper", "Looper Dub");
                coverFrame = 0;
                var engine = Engine(m);
                int frames = 2 * 96000 / 2;
                var l = new float[frames]; var r = new float[frames];
                var rng = new System.Random(5);
                for (int i = 0; i < frames; i++) { var (a, b) = CoverLoop(i, rng); l[i] = a / 32768f; r[i] = b / 32768f; }
                RCall(engine, "Load", l, r, frames, 4.0);
                // UX60: Load leaves the machine Stopped, and Record on a stopped loop plays it (DoRecord): start it first, then press Record on the playing loop.
                Command(engine, "Play");
                Run(m, 60, false);
                Command(engine, "Record");
                Run(m, 140, true);
                Shoot(m, "841c-neo-looper-overdubbing", "Neo Looper after Record was pressed on a playing loop with a signal coming in: the banner says Overdub, the first pad says END DUB.", "Load or record a loop, press Record while it plays, open its editor.");
            });
        }

        // ------------------------------------------------------------------ Neo Voice to MIDI while training

        static void VoiceToMidiTraining(List<MachineCore> made)
        {
            CoverShot(made, "570b-voice-to-midi-training", "Neo Voice to MIDI", "Voice Train", "Neo Voice to MIDI's Train panel while it learns the first sound: the status line says what is being trained and how many were heard, with the sound pads and the Done button.",
                "Choose a sound pad, press Train and say the sound.",
                prepare: m =>
                {
                    var inst = m.ManagedMachine!;
                    RCall(inst, "StartTraining", 0);
                },
                source: f =>
                {
                    // Four short sung notes with gaps, as a voice phrase of onsets.
                    double t = f / 48000.0, phase = t % 0.6;
                    if (phase > 0.25) return (0, 0);
                    double v = 0, env = System.Math.Min(1, phase * 60) * System.Math.Exp(-phase * 5);
                    for (int h = 1; h <= 6; h++) v += System.Math.Sin(2 * System.Math.PI * 196 * h * t) / h;
                    return ((float)(v * env * 9000), (float)(v * env * 9000));
                });
        }

        // ------------------------------------------------------------------ Neo FM6 with a bank loaded

        static void Fm6Bank(List<MachineCore> made)
        {
            Try("831b-neo-fm6-bank-loaded", () =>
            {
                var m = Add(made, "Neo FM6", "FM6 Bank");
                var inst = m.ManagedMachine!;
                var asm = inst.GetType().Assembly;
                var sysex = asm.GetType("NeoBuzz.Fm6.Sysex")!;
                var voiceType = asm.GetType("NeoBuzz.Fm6.Sysex+Voice")!;
                var voices = (System.Collections.IList)System.Activator.CreateInstance(typeof(System.Collections.Generic.List<>).MakeGenericType(voiceType))!;
                string[] names = { "BRASS 1", "BRASS 2", "STRINGS 1", "STRINGS 2", "BELL 1", "BELL 2", "BASS 1", "BASS 2", "BASS 3", "PAD 1", "PAD 2", "PAD 3", "LEAD 1", "LEAD 2", "LEAD 3", "ORGAN 1",
                    "ORGAN 2", "PLUCK 1", "PLUCK 2", "PLUCK 3", "KEYS 1", "KEYS 2", "KEYS 3", "MALLET 1", "MALLET 2", "CHOIR 1", "CHOIR 2", "FLUTE 1", "FLUTE 2", "HARP 1", "HARP 2", "DRUM 1" };
                foreach (var name in names)
                {
                    var data = (byte[])sysex.GetMethod("InitVoice")!.Invoke(null, null)!;
                    var text = Encoding.ASCII.GetBytes(name.PadRight(10));
                    for (int i = 0; i < 10; i++) data[145 + i] = text[i];
                    voices.Add(System.Activator.CreateInstance(voiceType, name, data));
                }
                var file = (byte[])sysex.GetMethod("WriteBank")!.Invoke(null, new object[] { voices })!;
                string path = Path.Combine(Path.GetTempPath(), "gallery-bank.syx");
                File.WriteAllBytes(path, file);
                try { RCall(inst, "LoadBank", path); }
                finally { File.Delete(path); }
                Core.UiHost.OpenGui(m, null);
                var editor = StudioMachineUiHost.GuiWindowOf(m);
                Assert.That(editor, Is.Not.Null, "its GUI opened");
                Dispatcher.UIThread.RunJobs();
                Wait(700);   // the bank panel reads the machine twice a second
                var button = editor!.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.GetType().Name == "ActionButton" && (c.GetType().GetProperty("Text")?.GetValue(c) as string) == "Choose a voice ▾");
                Assert.That(button, Is.Not.Null, "the Voices button reads Choose a voice once a bank is loaded");
                ClickIn(editor, button!, button!.Bounds.Width / 2, button.Bounds.Height / 2);
                Wait(200);
                Shot(editor, "831b-neo-fm6-bank-loaded", "Neo FM6 with a 32-voice bank loaded: the panel names the bank and its size, and the Voices menu lists the voices by number and name.", "Click Load bank… in the editor and pick a .syx file, then click Choose a voice.");
                CloseMenus();
                Core.UiHost.CloseWindows(m);
            });
        }
    }
}
