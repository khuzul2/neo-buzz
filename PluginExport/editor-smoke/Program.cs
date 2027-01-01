using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using NeoBuzz.Dsp;

namespace NeoExport
{
    static unsafe class Smoke
    {
        static int bad;
        static void Check(bool ok, string what) { if (!ok) { bad++; Console.WriteLine("FAIL " + what); } }

        /// <summary>#376: the row says what arrives, and the button switches the machine to it.</summary>
        static unsafe void CheckSidechain(Shared* sh, EditorInstance e, SidechainBar bar, string id, string outDir)
        {
            void Shot(string name) { e.Tick(); using var bmp = e.TestWindow.CaptureRenderedFrame(); bmp?.Save(Path.Combine(outDir, id.Replace("org.neobuzz.", "") + "-sidechain-" + name + ".png")); }
            Check(bar.Now == SidechainBar.State.OwnArriving, id + ": audio arrives and the machine listens to its own: " + bar.Now);
            Shot("arriving");
            if (id.EndsWith("neo-comp"))
            {
                while (Shared.Take(sh, out _, out _, out _)) { }
                bar.Use();
                int set = -1, raw = -1;
                while (Shared.Take(sh, out int kind, out int index, out int v)) if (kind == Shared.EditValue) { set = index; raw = v; }
                Check(set >= 0 && e.TestTable[set].Name == "Sidechain" && raw == 1, id + ": the button sets Sidechain to External in the host");
                Check(bar.Now == SidechainBar.State.Arriving, id + ": and the row says it arrives");
                Shot("on");
                System.Threading.Thread.Sleep(350); e.Tick();                                   // the button's gesture ends, as a wheel turn's does
                while (Shared.Take(sh, out _, out _, out _)) { }
                SidechainBar.Steps = SidechainBar.StepsFor("Ableton Live 12 Suite");
                var q = (Shared*)NativeMemory.AllocZeroed((nuint)sizeof(Shared));
                q->Magic_ = Shared.Magic; q->Size = sizeof(Shared); q->ParamCount = e.TestTable.Length; q->Rate = 48000; q->Tempo = 120;
                for (int i = 0; i < e.TestTable.Length; i++) q->Param[i] = e.TestTable[i].Default;
                q->Param[set] = 1;
                q->TapAudio = (float*)NativeMemory.AllocZeroed((nuint)(Shared.TapFrames * 16)); q->TapEvents = (TapEvent*)NativeMemory.AllocZeroed((nuint)(Shared.TapEventCount * sizeof(TapEvent)));
                var none = EditorInstance.Create(q, id, 1.0); none.Tick();
                Check(none.TestSidechainBar.Now == SidechainBar.State.Missing && none.TestSidechainBar.Words.Contains("Audio From"), id + ": nothing arrives: the steps");
                using var bmp = none.TestWindow.CaptureRenderedFrame(); bmp?.Save(Path.Combine(outDir, "neo-comp-sidechain-missing.png"));
            }
        }

        static int Main(string[] args)
        {
            string outDir = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "neo-editor-smoke");
            Directory.CreateDirectory(outDir);
            foreach (var id in args.Length > 1 ? args[1..] : IdsOf())
            {
                var sh = (Shared*)NativeMemory.AllocZeroed((nuint)sizeof(Shared));
                sh->Magic_ = Shared.Magic; sh->Size = sizeof(Shared);
                ParamDef[] table = TableOf(id);
                sh->ParamCount = table.Length;
                for (int i = 0; i < table.Length; i++) sh->Param[i] = table[i].Default;
                sh->Rate = 48000; sh->Tempo = 120;
                sh->TapAudio = (float*)NativeMemory.AllocZeroed((nuint)(Shared.TapFrames * 16)); sh->TapEvents = (TapEvent*)NativeMemory.AllocZeroed((nuint)(Shared.TapEventCount * sizeof(TapEvent)));
                sh->SetDataFn = (void*)(delegate* unmanaged[Cdecl]<void*, byte*, int, void>)&TakeData; sh->GetDataFn = (void*)(delegate* unmanaged[Cdecl]<void*, byte*, int, int>)&GiveData;
                kept = new PluginData().ToBytes(); given = 0;
                var traits = EditorRegistry.Traits(id);
                var e = EditorInstance.Create(sh, id, 1.0);
                Check(e != null, id + ": editor created");
                if (e == null) continue;
                for (int i = 0; i < 5; i++) e.Tick();
                var cost = System.Diagnostics.Stopwatch.StartNew(); int blocks0 = (int)(sh->TapHead / 480);
                if (traits.Live) { Check(sh->TapOn == 1, id + ": the editor listens"); for (int k = 0; k < 14; k++) { Play(sh, e, 10); System.Threading.Thread.Sleep(40); e.Tick(); } Check(e.TestError == null, id + ": its machine runs on what comes in: " + e.TestError);
                    if (e.TestMachine is NeoBuzz.Scope.NeoScopeMachine sc) { double pk = sc.Readings["peak_dbfs"]; Console.WriteLine("scope peak " + pk); Check(pk > -40 && pk < 0, id + ": the scope measures the sound"); } }
                if (e.TestMachine is NeoBuzz.Comp.NeoCompMachine cm) Check(cm.Engine.InMeter.Peak > 0.001 && cm.Engine.OutMeter.Peak > 0.001 && cm.Engine.KeyPeak > 0.001, $"{id}: the meters move (in {cm.Engine.InMeter.Peak:F3}, out {cm.Engine.OutMeter.Peak:F3}, key {cm.Engine.KeyPeak:F3})");
                Console.WriteLine($"cost {id} {(cost.ElapsedMilliseconds - 14 * 40) / 1.4:F0} ms of UI thread per second of sound");
                var win = e.TestWindow;
                int errors = 0;
                foreach (var v in win.GetVisualDescendants()) if (v is TextBlock tb && tb.Text != null && tb.Text.StartsWith("Editor error")) { errors++; Console.WriteLine(id + ": " + tb.Text); }
                Check(errors == 0, id + ": no Editor error panel");
                e.GetSize(out uint w, out uint h);
                Check(w > 100 && h > 60, $"{id}: size {w}x{h}");
                if (e.TestSidechainBar is { } bar) CheckSidechain(sh, e, bar, id, outDir);
                using (var bmp = win.CaptureRenderedFrame()) { Check(bmp != null, id + ": frame"); bmp?.Save(Path.Combine(outDir, id.Replace("org.neobuzz.", "") + ".png")); }
                Check(sh->EdFrames >= 5, id + ": frames counted");

                // drag a knob up: gesture begin, values, gesture end in the ring
                if (id.EndsWith("neo-patch")) Console.WriteLine($"{id}: {w}x{h}, a canvas: no knob to drag, drag ok");
                else if (e.Hotspot(out int x, out int y))
                {
                    e.MouseDown(x, y, 1); e.Tick();
                    for (int k = 1; k <= 10; k++) { e.MouseMove(x, y - 4 * k); e.Tick(); }
                    for (int k = 1; k <= 20; k++) { e.MouseMove(x, y - 40 + 4 * k); e.Tick(); }     // and down: a knob at its top moves only there
                    e.MouseUp(x, y + 40, 1); e.Tick();
                    int begin = 0, val = 0, end = 0, firstIndex = -1; bool order = true; bool open = false;
                    while (Shared.Take(sh, out int kind, out int index, out int raw))
                    {
                        if (kind == Shared.EditBegin) { begin++; open = true; if (firstIndex < 0) firstIndex = index; }
                        else if (kind == Shared.EditValue) { val++; if (!open) order = false; }
                        else if (kind == Shared.EditEnd) { end++; open = false; }
                    }
                    Check(begin >= 1 && begin == end && val >= 2 && order, $"{id}: drag -> {begin} begin, {val} values, {end} end, ordered={order}");
                    Console.WriteLine($"{id}: {w}x{h}, drag ok (param {firstIndex}, {val} values)");
                }
                else Check(false, id + ": a knob to drag");

                // host automation reaches the editor: change the first parameter and a tick later the machine sees it
                int p0 = 0; int nv = table[p0].Max;
                sh->Param[p0] = nv; sh->ParamSeq++;
                e.Tick();
                Check(e.TestMachineRaw(p0) == nv, id + ": host value reaches the editor");
                if (traits.Wave != null) TestWave(sh, e, id, traits.Wave);
                if (traits.Data) TestData(sh, e, id);
                sh->Param[p0] = table[p0].Default; sh->ParamSeq++; e.Tick();
                TestReset(sh, e, id, table);
                TestPresets(sh, e, id, table, outDir);
                Check((e.TestKeys != null) == traits.Keys, id + ": a keyboard for an instrument");
                if (traits.Keys) TestKeys(sh, e, id);
                Check(e.TestError == null, id + ": still no error: " + e.TestError);
                e.Destroy();
                Check(sh->TapOn == 0, id + ": the tap is off when the editor closes");
                NativeMemory.Free(sh);
            }
            Console.WriteLine(bad == 0 ? "ALL OK" : bad + " FAILED");
            return bad == 0 ? 0 : 1;
        }

        static void Click(EditorInstance e, Control c, double fx, double fy, bool up = true)
        {
            var p = c.TranslatePoint(new Avalonia.Point(c.Bounds.Width * fx, c.Bounds.Height * fy), e.TestWindow).Value;
            e.MouseDown(p.X, p.Y, 1); if (up) e.MouseUp(p.X, p.Y, 1); e.Tick();
        }

        /// <summary>A double-click on a knob: back to its default.</summary>
        static void TestReset(Shared* sh, EditorInstance e, string id, ParamDef[] table)
        {
            if (id.EndsWith("neo-patch")) return;
            System.Threading.Thread.Sleep(600);                      // not the third click of the drag before
            NeoBuzz.Editor.ParamKnob knob = null;
            foreach (var v in e.TestWindow.GetVisualDescendants()) if (v is NeoBuzz.Editor.ParamKnob k && k.IsEffectivelyVisible && k.Bounds.Width > 8 && (knob == null || k.ParamIndex < knob.ParamIndex)) knob = k;
            if (knob == null) { Check(false, id + ": a knob to reset"); return; }
            var d = table[knob.ParamIndex];
            int last = int.MinValue;
            // (The clicks are timed by the clock: on a busy machine the second can come later than a double-click may, so a miss is tried again.)
            for (int attempt = 0; attempt < 6 && last != d.Default; attempt++)
            {
                if (attempt > 0) System.Threading.Thread.Sleep(600);
                sh->Param[d.Index] = d.Default == d.Max ? d.Min : d.Max; sh->ParamSeq++; e.Tick();
                while (Shared.Take(sh, out _, out _, out _)) { }
                var at = knob.TranslatePoint(new Avalonia.Point(knob.Bounds.Width * 0.5, knob.Bounds.Height * 0.45), e.TestWindow).Value;
                for (int i = 0; i < 2; i++) { e.MouseDown(at.X, at.Y, 1); e.MouseUp(at.X, at.Y, 1); }
                e.Tick();
                while (Shared.Take(sh, out int kind, out int index, out int raw)) if (kind == Shared.EditValue && index == d.Index) last = raw;
            }
            Check(last == d.Default, $"{id}: a double-click on {d.Name} gives its default {d.Default}, got {last}");
        }

        static int[] picked; static int pickedData;
        [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
        static void TakePreset(void* ctx, int* raw, int n, byte* data, int size) { picked = new ReadOnlySpan<int>(raw, n).ToArray(); pickedData = size; }

        /// <summary>Every preset loads as a whole and is named by the bar, an edit is marked, and the list opens and loads.</summary>
        static void TestPresets(Shared* sh, EditorInstance e, string id, ParamDef[] table, string outDir)
        {
            sh->PresetFn = (void*)(delegate* unmanaged[Cdecl]<void*, int*, int, byte*, int, void>)&TakePreset;
            var p = e.TestPresets; var book = p.Book;
            Check(book.List.Count > 0 && p.BarView != null, id + ": presets and their bar");
            if (p.BarView == null) return;
            Check(book.Names.Length == table.Length, $"{id}: {book.Names.Length} preset parameters, {table.Length} in the plug-in");
            for (int i = 0; i < table.Length && i < book.Names.Length; i++) Check(book.Names[i] == table[i].Name, $"{id}: preset parameter {i} is {book.Names[i]}, the plug-in's {table[i].Name}");
            for (int i = 0; i < book.List.Count; i++)
            {
                var q = book.List[i];
                for (int k = 0; k < table.Length; k++) if (q.Raw[k] < table[k].Min || q.Raw[k] > table[k].Max) Check(false, $"{id}: {q.Name}: {table[k].Name} = {q.Raw[k]} is out of its range");
                picked = null; pickedData = 0;
                p.Load(i);
                if (i % 16 == 0 || i == book.List.Count - 1) e.Tick();
                Check(picked != null && picked.AsSpan().SequenceEqual(q.Raw) && (pickedData > 0) == (q.Data != null), id + ": the plug-in gets " + q.Name);
                Check(p.Text == q.Name && !p.Edited, id + ": the bar says " + q.Name + ", not " + p.Text);
            }
            // moved by the host: "edited"; back: the preset again
            int at = 0; while (table[at].Max == table[at].Min) at++;
            int was = book.List[^1].Raw[at];
            for (int k = 0; k < table.Length; k++) sh->Param[k] = book.List[^1].Raw[k];
            sh->Param[at] = was == table[at].Max ? table[at].Min : table[at].Max; sh->ParamSeq++; e.Tick();
            Check(p.Edited || p.Text != book.List[^1].Name, id + ": an edit shows");
            sh->Param[at] = was; sh->ParamSeq++; e.Tick();
            Check(p.Text == book.List[^1].Name && !p.Edited, id + ": and goes: " + p.Text);
            // by the mouse: next, the list, a row, outside
            Click(e, p.BarView, 0.96, 0.5);
            Check(p.Text == book.List[0].Name, id + ": next: " + p.Text);
            Click(e, p.BarView, 0.5, 0.5); e.Tick();
            Check(p.ListOpen, id + ": the list opens");
            var second = book.List.FindAll(x => x.Group == book.List[0].Group); var want = second[Math.Min(1, second.Count - 1)];
            var row = p.TestRow(want.Short);
            Check(row != null, id + ": a row for " + want.Short);
            if (row != null) Click(e, row, 0.4, 0.5);
            Check(p.Text == want.Name && p.ListOpen, id + ": a click on a row loads it, the list stays: " + p.Text);
            Wait(e, 400);
            Check(p.Text == want.Name, id + ": and it is still that preset: " + p.Text + (p.Edited ? " (edited)" : ""));
            using (var bmp = e.TestWindow.CaptureRenderedFrame()) bmp?.Save(Path.Combine(outDir, id.Replace("org.neobuzz.", "") + "-list.png"));
            e.MouseDown(5, 40, 1); e.MouseUp(5, 40, 1); e.Tick();
            Check(!p.ListOpen, id + ": a click outside closes it");
            p.Load(-1); e.Tick();
            for (int k = 0; k < table.Length; k++) Check(picked[k] == table[k].Default, id + ": Init gives every default");
            for (int k = 0; k < table.Length; k++) sh->Param[k] = table[k].Default;
            sh->ParamSeq++; e.Tick();
            while (Shared.Take(sh, out _, out _, out _)) { }
        }

        static int askedW, askedH;
        [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })] static int Ask(void* ctx, int w, int h) { askedW = w; askedH = h; return 1; }

        /// <summary>A key plays while it is pressed, a host's note lights its key, and hiding the keys gives the window their height back.</summary>
        static void TestKeys(Shared* sh, EditorInstance e, string id)
        {
            sh->ResizeFn = (void*)(delegate* unmanaged[Cdecl]<void*, int, int, int>)&Ask;
            var view = e.TestKeys.View;
            NeoBuzz.Editor.KeyElement key = null;
            foreach (var k in view.Keys.Elements) if (k.Note >= 48 && !NeoBuzz.Editor.KeyboardLayout.IsBlack(k.Note)) { key = k; break; }
            Check(key != null, id + ": keys are drawn");
            if (key == null) return;
            Click(e, key, 0.5, 0.85, up: false);
            bool on = false, off = false; int vel = 0;
            while (Shared.Take(sh, out int kind, out int index, out int raw)) if (kind == Shared.NoteOn && index == key.Note) { on = true; vel = raw; }
            Check(on && vel > 60, $"{id}: a pressed key plays {key.Note} at {vel}");
            var p = key.TranslatePoint(new Avalonia.Point(3, 3), e.TestWindow).Value;
            e.MouseUp(p.X, p.Y, 1); e.Tick();
            while (Shared.Take(sh, out int kind, out int index, out _)) if (kind == Shared.NoteOff && index == key.Note) off = true;
            Check(off, id + ": and ends when it is let go");
            sh->Notes[key.Note] = 90; sh->NoteSeq++;
            Until(e, () => key.Look.Velocity == 90);
            Check(key.Look.Velocity == 90, $"{id}: a host's note lights its key ({key.Look.Velocity})");
            sh->Notes[key.Note] = 0; sh->NoteSeq++;
            Until(e, () => key.Look.Velocity == 0);
            Check(key.Look.Velocity == 0, id + ": and goes out");
            e.GetSize(out _, out uint h0);
            view.Toggle.Press(); e.Tick(); e.GetSize(out _, out uint h1);
            Check(askedH == h1 && h1 < h0 - 30, $"{id}: hidden, the window is lower ({h0} to {h1})");
            view.Toggle.Press(); e.Tick(); e.GetSize(out _, out uint h2);
            Check(h2 == h0, $"{id}: shown again as it was ({h2})");
            if (id.EndsWith("neo-drums")) Check(key.Label != null || view.Keys.NameOf(36) != null, id + ": the drums are named");
        }

        // ---- the plug-in's side of the data: what the editor handed over, what it gets
        static byte[] kept; static int given;
        [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })] static void TakeData(void* ctx, byte* p, int n) { kept = new ReadOnlySpan<byte>(p, n).ToArray(); given++; }
        [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })] static int GiveData(void* ctx, byte* p, int cap) { if (p != null && kept.Length <= cap) kept.CopyTo(new Span<byte>(p, cap)); return kept.Length; }

        static double beat;
        /// <summary>Blocks of a decaying 220 Hz pluck every half second, with a note held, as the DSP side taps them; the editor ticks every two blocks.</summary>
        static void Play(Shared* sh, EditorInstance e, int blocks)
        {
            const int N = 480;
            for (int b = 0; b < blocks; b++)
            {
                if (b % 25 == 0) sh->TapEvents[sh->TapEventHead++ & (Shared.TapEventCount - 1)] = new TapEvent { Frame = sh->TapHead, Kind = 1, A = b % 50 == 0 ? 0x90 : 0x80, B = 60, C = 100 };
                for (int i = 0; i < N; i++)
                {
                    long at = sh->TapHead + i; double t = at % 24000 / 48000.0; float x = (float)(0.5 * Math.Exp(-6 * t) * Math.Sin(2 * Math.PI * 220 * t));
                    float* f = sh->TapAudio + (at & (Shared.TapFrames - 1)) * 4; f[0] = x; f[1] = 0.7f * x; f[2] = f[3] = 0.3f * x;
                }
                sh->TapEvents[sh->TapEventHead & (Shared.TapEventCount - 1)] = new TapEvent { Frame = sh->TapHead, Kind = 0, Frames = N, Playing = 1, Beat = beat, Tempo = 120, A = 4 };
                sh->TapEventHead++; sh->TapHead += N; beat += N / 24000.0;
                if (b % 2 == 1) e.Tick();
            }
        }

        /// <summary>Ticks the editor until <paramref name="done"/> (or 20 s): a busy machine takes longer, it does not fail. What must not happen is waited for with <see cref="Wait"/>.</summary>
        static void Until(EditorInstance e, Func<bool> done)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 20000 && !done()) { e.Tick(); System.Threading.Thread.Sleep(16); }
        }

        static void Wait(EditorInstance e, int ms) { var sw = System.Diagnostics.Stopwatch.StartNew(); while (sw.ElapsedMilliseconds < ms) { e.Tick(); System.Threading.Thread.Sleep(16); } }

        /// <summary>A sample loaded with the row under the editor: the machine is set to play it and the plug-in is given it.</summary>
        static void TestWave(Shared* sh, EditorInstance e, string id, WaveUse use)
        {
            var x = new float[48000];
            for (int i = 0; i < x.Length; i++) x[i] = (float)(Math.Exp(-(i % 12000) / 2000.0) * Math.Sin(i * 0.05));
            e.TestWaveBar.Put(new PluginWave { Name = "Test", Rate = 48000, Left = x }, false);
            PluginWave Kept() => PluginWave.FromBytes(PluginData.FromBytes(kept)?[PluginWave.Key(1)]);
            Until(e, () => Kept()?.Name == "Test");
            var w = Kept();
            Check(w != null && w.Left.Length == x.Length && w.Left[1234] == x[1234] && w.Name == "Test", id + ": the loaded sample reaches the plug-in");
            bool source = false;
            while (Shared.Take(sh, out int kind, out int index, out int raw)) if (kind == Shared.EditValue && index == use.Source && raw == use.SourceRaw) source = true;
            Check(source || sh->Param[use.Source] == use.SourceRaw || e.TestMachineRaw(use.Source) == use.SourceRaw, id + ": the machine is set to play it");
            if (id.EndsWith("neo-groove"))
            {
                Play(sh, e, 20); Until(e, () => PluginData.FromBytes(kept)?["groove.template"] != null);
                Check(PluginData.FromBytes(kept)?["groove.template"] != null, id + ": the loop's groove is analyzed and reaches the plug-in");
            }
        }

        /// <summary>A second editor on the same data shows what the first one made.</summary>
        static void TestData(Shared* sh, EditorInstance e, string id)
        {
            if (e.TestMachine is NeoBuzz.Patch.NeoPatchMachine patch)
            {
                patch.ApplyPatchText(NeoBuzz.Patch.PatchText.Save(NeoBuzz.Patch.PatchPresets.Build(3)));
                Until(e, () => PluginData.FromBytes(kept)?.Text("patch") == patch.MachineState.Patch);
                string text = PluginData.FromBytes(kept).Text("patch");
                Check(text == patch.MachineState.Patch && text.Length > 50, id + ": an edited patch reaches the plug-in");
                var e2 = EditorInstance.Create(sh, id, 1.0); e2.Tick();
                string again = ((NeoBuzz.Patch.NeoPatchMachine)e2.TestMachine).MachineState.Patch;
                Check(again.Substring(again.IndexOf(";w ")) == text.Substring(text.IndexOf(";w ")), id + ": and a new editor opens with it");      // (it lays out nodes that lie on one spot)
                e2.Destroy();
            }
            if (e.TestMachine is NeoBuzz.Mutate.NeoMutateMachine mutate)
            {
                mutate.MachineState = new NeoBuzz.Mutate.NeoMutateState { Seed = 7, Register = 1234, Rng = "00000000DEADBEEF" };
                Until(e, () => PluginData.FromBytes(kept)?.Text("mutate") == "7 1234 00000000DEADBEEF");
                Check(PluginData.FromBytes(kept).Text("mutate") == "7 1234 00000000DEADBEEF", id + ": a kept loop reaches the plug-in (" + PluginData.FromBytes(kept).Text("mutate") + ")");
            }
            // a state the host loads while the editor is open shows in it
            int before = given; sh->DataSeq++; Wait(e, 400);
            Check(given == before, id + ": a loaded state is not sent back");
        }

        static string[] IdsOf() => EditorRegistry.Ids;
        static ParamDef[] TableOf(string id) { EditorRegistry.TryMake(id, null, out var ed, out _); return ed.Table; }
    }
}
