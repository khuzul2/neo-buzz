using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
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
                if (traits.Live) { Check(sh->TapOn == 1, id + ": the editor listens"); for (int k = 0; k < 14; k++) { Play(sh, e, 10); System.Threading.Thread.Sleep(40); e.Tick(); } Check(e.TestError == null, id + ": its machine runs on what comes in: " + e.TestError);
                    if (e.TestMachine is NeoBuzz.Scope.NeoScopeMachine sc) { double pk = sc.Readings["peak_dbfs"]; Console.WriteLine("scope peak " + pk); Check(pk > -40 && pk < 0, id + ": the scope measures the sound"); } }
                var win = e.TestWindow;
                int errors = 0;
                foreach (var v in win.GetVisualDescendants()) if (v is TextBlock tb && tb.Text != null && tb.Text.StartsWith("Editor error")) { errors++; Console.WriteLine(id + ": " + tb.Text); }
                Check(errors == 0, id + ": no Editor error panel");
                e.GetSize(out uint w, out uint h);
                Check(w > 100 && h > 60, $"{id}: size {w}x{h}");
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
                Check(e.TestError == null, id + ": still no error: " + e.TestError);
                e.Destroy();
                Check(sh->TapOn == 0, id + ": the tap is off when the editor closes");
                NativeMemory.Free(sh);
            }
            Console.WriteLine(bad == 0 ? "ALL OK" : bad + " FAILED");
            return bad == 0 ? 0 : 1;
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

        static void Wait(EditorInstance e, int ms) { var sw = System.Diagnostics.Stopwatch.StartNew(); while (sw.ElapsedMilliseconds < ms) { e.Tick(); System.Threading.Thread.Sleep(16); } }

        /// <summary>A sample loaded with the row under the editor: the machine is set to play it and the plug-in is given it.</summary>
        static void TestWave(Shared* sh, EditorInstance e, string id, WaveUse use)
        {
            var x = new float[48000];
            for (int i = 0; i < x.Length; i++) x[i] = (float)(Math.Exp(-(i % 12000) / 2000.0) * Math.Sin(i * 0.05));
            e.TestWaveBar.Put(new PluginWave { Name = "Test", Rate = 48000, Left = x }, false);
            Wait(e, 700);
            var d = PluginData.FromBytes(kept);
            var w = PluginWave.FromBytes(d?[PluginWave.Key(1)]);
            Check(w != null && w.Left.Length == x.Length && w.Left[1234] == x[1234] && w.Name == "Test", id + ": the loaded sample reaches the plug-in");
            bool source = false;
            while (Shared.Take(sh, out int kind, out int index, out int raw)) if (kind == Shared.EditValue && index == use.Source && raw == use.SourceRaw) source = true;
            Check(source || sh->Param[use.Source] == use.SourceRaw || e.TestMachineRaw(use.Source) == use.SourceRaw, id + ": the machine is set to play it");
            if (id.EndsWith("neo-groove"))
            {
                Play(sh, e, 20); Wait(e, 1500);
                Check(PluginData.FromBytes(kept)?["groove.template"] != null, id + ": the loop's groove is analyzed and reaches the plug-in");
            }
        }

        /// <summary>A second editor on the same data shows what the first one made.</summary>
        static void TestData(Shared* sh, EditorInstance e, string id)
        {
            if (e.TestMachine is NeoBuzz.Patch.NeoPatchMachine patch)
            {
                patch.ApplyPatchText(NeoBuzz.Patch.PatchText.Save(NeoBuzz.Patch.PatchPresets.Build(3)));
                Wait(e, 400);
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
                Wait(e, 400);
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
