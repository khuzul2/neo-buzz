using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using NeoBuzz.Dsp;

namespace NeoExport
{
    static unsafe class Program
    {
        static int failures;
        static void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + what); if (!ok) failures++; }

        // ---- a host's event list, output list and streams, in native memory
        const int MaxEv = 40;
        static byte* evMem;              // MaxEv slots of 64 bytes
        static int evCount;
        [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })] static uint EvSize(ClapInputEvents* l) => (uint)evCount;
        [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })] static ClapEventHeader* EvGet(ClapInputEvents* l, uint i) => (ClapEventHeader*)(evMem + 64 * i);
        static readonly List<(int Type, uint Id, double Value)> outEv = new List<(int, uint, double)>(4096);
        [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
        static byte OutPush(ClapOutputEvents* l, ClapEventHeader* h)
        {
            if (h->Type <= 2 || h->Type == 10)
            {
                if (h->Type == 10) { var m = (ClapEventMidi*)h; outNotes.Add((h->Time, m->Data[0], m->Data[1], m->Data[2])); }
                else { var n = (ClapEventNote*)h; outNotes.Add((h->Time, (h->Type == 0 ? 0x90 : 0x80) | n->Channel, n->Key, n->Velocity)); }
                return 1;
            }
            uint id = h->Type == 5 ? ((ClapEventParamValue*)h)->ParamId : ((ClapEventParamGesture*)h)->ParamId;
            outEv.Add((h->Type, id, h->Type == 5 ? ((ClapEventParamValue*)h)->Value : 0));
            return 1;
        }
        static readonly List<(uint Time, int Status, int Key, double Value)> outNotes = new List<(uint, int, int, double)>(65536);
        static byte[] saved = new byte[8 << 20]; static int savedLen, readPos;
        [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })] static long StWrite(ClapOStream* s, void* b, ulong n) { for (ulong i = 0; i < n; i++) saved[savedLen++] = ((byte*)b)[i]; return (long)n; }
        [UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })] static long StRead(ClapIStream* s, void* b, ulong n) { long k = 0; while ((ulong)k < n && readPos < savedLen) { ((byte*)b)[k++] = saved[readPos++]; } return k; }

        // test events: kind 0 param (a = id, v = raw), 1 note on (a = key, v = velocity), 2 note off (a = key)
        struct Ev { public int Time, Kind, A; public double V; }

        static int Main(string[] args)
        {
            if (Environment.GetEnvironmentVariable("NEO_TIME_TABLES") == "1")
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (!new NeoBuzz.DyeEssence.DyeEngine(new ParamValues(NeoBuzz.DyeEssence.Params.Table)).TablesBuilding == false) { }
                Console.WriteLine($"tables: {sw.ElapsedMilliseconds} ms"); return 0;
            }
            Check(sizeof(ClapPlugin) == 96 && sizeof(ClapDescriptor) == 88 && sizeof(ClapFactory) == 24, "plugin, descriptor, factory sizes");
            Check(sizeof(ClapEventHeader) == 16 && sizeof(ClapEventParamValue) == 56 && sizeof(ClapEventTransport) == 104 && sizeof(ClapEventNote) == 40 && sizeof(ClapEventParamGesture) == 20 && sizeof(ClapEventMidi) == 24, "event sizes");
            Check(sizeof(ClapProcess) == 64 && sizeof(ClapAudioBuffer) == 32 && sizeof(ClapInputEvents) == 24 && sizeof(ClapOutputEvents) == 16, "process, buffer, event list sizes");
            Check(sizeof(ClapAudioPortInfo) == 288 && sizeof(ClapParamInfo) == 1320 && sizeof(ClapPluginParams) == 48 && sizeof(ClapPluginGui) == 120 && sizeof(ClapNotePortInfo) == 268, "port, param info, params, gui, note port sizes");
            Check(sizeof(ClapHost) == 88 && sizeof(ClapResizeHints) == 12 && sizeof(ClapHostTimerSupport) == 16, "host, resize hints, timer sizes");
            Check((int)Marshal.OffsetOf<ClapEventParamValue>("Value") == 48 && (int)Marshal.OffsetOf<ClapEventNote>("Velocity") == 32 && (int)Marshal.OffsetOf<ClapEventTransport>("Tempo") == 40 && (int)Marshal.OffsetOf<ClapProcess>("InEvents") == 48, "field offsets");

            evMem = (byte*)NativeMemory.AllocZeroed(64 * MaxEv);
            var dir = Marshal.StringToCoTaskMemUTF8("/nonexistent");
            delegate* unmanaged[Cdecl]<byte*, byte> init = &ClapExports.EntryInit;
            Check(init((byte*)dir) == 1, "entry init");
            delegate* unmanaged[Cdecl]<byte*, void*> getFactory = &ClapExports.EntryGetFactory;
            var fac = (ClapFactory*)getFactory((byte*)Marshal.StringToCoTaskMemUTF8("clap.plugin-factory"));
            Check(fac != null && fac->Count(fac) == (uint)Registry.All.Length && Registry.All.Length >= 6, $"factory lists {Registry.All.Length} plug-ins");
            for (int i = 0; i < Registry.All.Length; i++) if (args.Length == 0 || Array.IndexOf(args, Registry.All[i].Name) >= 0) TestPlugin(fac, i);
            if (args.Length == 0 || args[0] == "data") { TestDataAndOutputs(fac); }
            Console.WriteLine(failures == 0 ? "ALL OK" : $"{failures} FAILED");
            return failures == 0 ? 0 : 1;
        }

        static void* Ext(ClapPlugin* p, string id) => p->GetExtension(p, (byte*)Marshal.StringToCoTaskMemUTF8(id));

        static void TestPlugin(ClapFactory* fac, int which)
        {
            var info = Registry.All[which];
            Console.WriteLine($"--- {info.Name}");
            var d = fac->Descriptor(fac, (uint)which);
            Check(Marshal.PtrToStringUTF8((IntPtr)d->Name) == info.Name && (info.Name.StartsWith(info.Machine) && (info.Machine.StartsWith("Neo ") || info.Machine == "Dye Essence")), "descriptor name is a Neo name or Dye Essence");
            var p = fac->Create(fac, null, d->Id);
            Check(p != null && p->Init(p) == 1 && p->Activate(p, 48000, 1, 256) == 1, "create, init, activate");

            // reference: the engine on its own through the same adapter
            var refEng = info.Make(); var table = refEng.Table; var refValues = new ParamValues(table); refEng.Create(refValues); refEng.SetSampleRate(48000);
            { var sw = System.Diagnostics.Stopwatch.StartNew(); var pinst = System.Runtime.CompilerServices.Unsafe.As<Instance>(GCHandle.FromIntPtr((IntPtr)p->PluginData).Target); while ((pinst.Eng.Preparing || refEng.Preparing) && sw.ElapsedMilliseconds < 30000) System.Threading.Thread.Sleep(10); Check(!pinst.Eng.Preparing && !refEng.Preparing, "tables built (" + sw.ElapsedMilliseconds + " ms after activation)"); }

            var pe = (ClapPluginParams*)Ext(p, "clap.params");
            Check(pe != null && pe->Count(p) == (uint)table.Length, $"{table.Length} parameters match the machine's table");
            var pinfo = (ClapParamInfo*)NativeMemory.AllocZeroed((nuint)sizeof(ClapParamInfo));
            bool infosOk = true, roundTrip = true; int units = 0;
            byte* txt = (byte*)NativeMemory.AllocZeroed(256);
            for (uint i = 0; i < pe->Count(p); i++)
            {
                bool one = pe->GetInfo(p, i, pinfo) == 1 && pinfo->Id == i && pinfo->Max >= pinfo->Min && pinfo->Default >= pinfo->Min && pinfo->Default <= pinfo->Max
                           && Marshal.PtrToStringUTF8((IntPtr)pinfo->Name) == table[i].Name;
                if (!one) Console.WriteLine($"     parameter {i}: id {pinfo->Id}, {pinfo->Min}..{pinfo->Max} def {pinfo->Default}, name '{Marshal.PtrToStringUTF8((IntPtr)pinfo->Name)}' vs '{table[i].Name}'");
                infosOk &= one;
                pe->ValueToText(p, i, pinfo->Default, txt, 256);
                string s = Marshal.PtrToStringUTF8((IntPtr)txt);
                if (s.Contains("Hz") || s.Contains("dB") || s.Contains("oct") || s.Contains("°") || s.Contains("%") || s.Contains("ms") || s.Contains(" s")) units++;
                // text_to_value inverts value_to_text (within a raw step) for a few values of each parameter
                foreach (double v in new[] { pinfo->Min, Math.Round((pinfo->Min + pinfo->Max) / 2), pinfo->Max })
                {
                    pe->ValueToText(p, i, v, txt, 256);
                    double back;
                    if (pe->TextToValue(p, i, txt, &back) == 0) { if (table[i].Kind != MapKind.Enum) { roundTrip = false; Console.WriteLine($"     no text_to_value for {table[i].Name} '{Marshal.PtrToStringUTF8((IntPtr)txt)}'"); } continue; }
                    // the text may name the same value for neighbouring raws (rounding): compare texts
                    byte* t2 = (byte*)NativeMemory.AllocZeroed(256);
                    pe->ValueToText(p, i, back, t2, 256);
                    if (Marshal.PtrToStringUTF8((IntPtr)t2) != Marshal.PtrToStringUTF8((IntPtr)txt)) { roundTrip = false; Console.WriteLine($"     {table[i].Name}: '{Marshal.PtrToStringUTF8((IntPtr)txt)}' -> {back} -> '{Marshal.PtrToStringUTF8((IntPtr)t2)}'"); }
                    NativeMemory.Free(t2);
                }
            }
            Check(infosOk, "parameter infos are consistent (ids, ranges, names)");
            Check(roundTrip, "value_to_text / text_to_value round trip");
            Check(units >= 1 || info.NotesOut, $"{units} parameters print a unit at their default");

            var ap = (ClapPluginAudioPorts*)Ext(p, "clap.audio-ports");
            var pi = (ClapAudioPortInfo*)NativeMemory.AllocZeroed((nuint)sizeof(ClapAudioPortInfo));
            uint wantIn = (uint)info.Inputs, wantOut = 1u + (uint)info.ExtraOutputs.Length;
            Check(ap->Count(p, 1) == wantIn && ap->Count(p, 0) == wantOut && ap->Get(p, 0, 0, pi) == 1 && pi->ChannelCount == 2, $"audio ports: {wantIn} in, {wantOut} out");
            var np = (ClapPluginNotePorts*)Ext(p, "clap.note-ports");
            Check((np != null) == (info.TakesNotes || info.NotesOut) && (np == null || np->Count(p, 1) == (info.TakesNotes ? 1u : 0u) && np->Count(p, 0) == (info.NotesOut ? 1u : 0u)),
                  $"note ports: {(info.TakesNotes ? 1 : 0)} in, {(info.NotesOut ? 1 : 0)} out");
            var lat = (ClapPluginLatency*)Ext(p, "clap.latency"); var tail = (ClapPluginTail*)Ext(p, "clap.tail");
            Check(lat->Get(p) == (uint)refEng.Latency && tail->Get(p) >= lat->Get(p), $"latency {lat->Get(p)}, tail {tail->Get(p)} samples");

            // ---- a render with sample-accurate events against the engine used directly
            const int N = 480;
            float* inL = (float*)NativeMemory.AllocZeroed(N * 4), inR = (float*)NativeMemory.AllocZeroed(N * 4), kL = (float*)NativeMemory.AllocZeroed(N * 4), kR = (float*)NativeMemory.AllocZeroed(N * 4);
            float* oL = (float*)NativeMemory.AllocZeroed(N * 4), oR = (float*)NativeMemory.AllocZeroed(N * 4);
            float** inP = (float**)NativeMemory.AllocZeroed(32), outP = (float**)NativeMemory.AllocZeroed(16);
            inP[0] = inL; inP[1] = inR; outP[0] = oL; outP[1] = oR;
            float** skP = (float**)NativeMemory.AllocZeroed(16); skP[0] = kL; skP[1] = kR;
            var ibs = (ClapAudioBuffer*)NativeMemory.AllocZeroed((nuint)(2 * sizeof(ClapAudioBuffer)));
            ibs[0] = new ClapAudioBuffer { Data32 = inP, ChannelCount = 2 }; ibs[1] = new ClapAudioBuffer { Data32 = skP, ChannelCount = 2 };
            var ob = new ClapAudioBuffer { Data32 = outP, ChannelCount = 2 };
            var list = new ClapInputEvents { Size = &EvSize, Get = &EvGet };
            var outList = new ClapOutputEvents { TryPush = &OutPush };
            var pr = new ClapProcess { FramesCount = N, AudioInputs = ibs, AudioOutputs = &ob, AudioInputsCount = wantIn, AudioOutputsCount = 1, InEvents = &list, OutEvents = &outList };

            var rnd = new Random(7);
            var rL = new float[refEng.MaxBlock]; var rR = new float[refEng.MaxBlock]; var rKL = new float[refEng.MaxBlock]; var rKR = new float[refEng.MaxBlock];
            var refOutL = new float[N]; var refOutR = new float[N];
            // the engines that build something (a cabinet, a room, tables) once they are asked: both sides are settled before the comparison
            bool settled = Settle(p, refEng);
            Check(settled, "nothing is being built when the render starts");
            bool identical = true, audible = false; double worst = 0; int firstDiff = -1; long allocBefore = 0, allocAfter = 0;
            int pidx = Math.Min(2, table.Length - 1);   // a parameter to move: index 2
            if (info.Machine == "Neo Space") pidx = Array.FindIndex(table, t => t.Name == "Mix");   // its first ones ask for a new room, which a thread builds: it lands at whichever block comes then
            const int Blocks = 400;
            // No collection during the loop: with them, macOS now and then counted one block of 5 to 7 KB in some plug-in (2 of 48 runs; 0 of 96 without).
            bool noGc = false;
            try { noGc = GC.TryStartNoGCRegion(100_000_000); } catch (InvalidOperationException) { }
            for (int blk = 0; blk < Blocks; blk++)
            {
                var evs = new List<Ev>();
                if (info.TakesNotes)
                {
                    if (blk % 20 == 0) { evs.Add(new Ev { Time = 100, Kind = 1, A = 48 + (blk / 20) % 12, V = 0.8 }); evs.Add(new Ev { Time = 101, Kind = 1, A = 55 + (blk / 20) % 5, V = 0.5 }); }
                    if (blk % 20 == 10) { evs.Add(new Ev { Time = 300, Kind = 2, A = 48 + (blk / 20) % 12 }); evs.Add(new Ev { Time = 301, Kind = 2, A = 55 + (blk / 20) % 5 }); }
                }
                if (blk % 3 == 0)
                {
                    var t = table[pidx];
                    evs.Add(new Ev { Time = 100 + blk % 200, Kind = 0, A = pidx, V = t.Min + (t.Max - t.Min) * ((blk * 37) % 100) / 100 });
                }
                evs.Sort((a, b) => a.Time.CompareTo(b.Time));
                evCount = evs.Count;
                for (int i = 0; i < evs.Count; i++) WriteEvent(evMem + 64 * i, evs[i]);
                for (int i = 0; i < N; i++)
                {
                    inL[i] = info.Inputs == 0 ? 0 : (float)(rnd.NextDouble() * 2 - 1) * 0.5f; inR[i] = info.Inputs == 0 ? 0 : (float)(rnd.NextDouble() * 2 - 1) * 0.5f;
                    kL[i] = (float)(rnd.NextDouble() * 2 - 1) * 0.3f; kR[i] = (float)(rnd.NextDouble() * 2 - 1) * 0.3f;
                }
                                Reference(info, refEng, refValues, evs, inL, inR, kL, kR, N, rL, rR, rKL, rKR, refOutL, refOutR, wantIn == 2);
                outNotes.Clear(); outEv.Clear();
                long a0 = GC.GetAllocatedBytesForCurrentThread();
                int status = p->Process(p, &pr);
                if (blk >= 100 && GC.GetAllocatedBytesForCurrentThread() != a0) Console.WriteLine($"     block {blk}: {GC.GetAllocatedBytesForCurrentThread() - a0} bytes allocated");
                if (blk >= 100) allocAfter += GC.GetAllocatedBytesForCurrentThread() - a0;
                for (int i = 0; i < N; i++)
                {
                    identical &= BitConverter.SingleToInt32Bits(oL[i]) == BitConverter.SingleToInt32Bits(refOutL[i]) && BitConverter.SingleToInt32Bits(oR[i]) == BitConverter.SingleToInt32Bits(refOutR[i]);
                    double df = Math.Max(Math.Abs(oL[i] - refOutL[i]), Math.Abs(oR[i] - refOutR[i]));
                    if (df > 0 && firstDiff < 0) firstDiff = blk * N + i;
                    if (df > worst) worst = df;
                    if (Math.Abs(oL[i]) > 1e-4f) audible = true;
                }
                if (status != 1) identical = false;
            }
            Check(identical, $"{Blocks} blocks with parameter{(info.TakesNotes ? " and note" : "")} events: bit-identical to the engine used directly" + (identical ? "" : $" (first difference at sample {firstDiff}, largest {worst:G3})"));
            if (!info.NotesOut || !info.Instrument) Check(audible || info.Id == "org.neobuzz.neo-sampler", "the render is audible");
            if (noGc && System.Runtime.GCSettings.LatencyMode == System.Runtime.GCLatencyMode.NoGCRegion) GC.EndNoGCRegion();
            Check(allocAfter - allocBefore == 0, $"process allocates nothing over 300 blocks ({allocAfter - allocBefore} bytes)");

            // ---- real notes: velocity, a chord, sixteen notes, and a note-off that ends only its own note (instruments only)
            if (info.NotesOut) TestNotesOut(fac, d, info, &pr);
            if (info.Instrument && !info.NotesOut)
            {
                bool drums = info.Machine == "Neo Drums";
                int[] chord = drums ? new[] { 36, 38, 42, 46 } : new[] { 60, 64, 67, 72 };
                var sixteen = new int[16]; for (int i = 0; i < 16; i++) sixteen[i] = drums ? 36 + i : 48 + 2 * i;
                const int Win = 30;   // 0.3 s
                double Peak(double[] pk) { double m = 0; for (int i = 0; i < Win && i < pk.Length; i++) m = Math.Max(m, pk[i]); return m; }
                // Neo FM6's Init patch has velocity sensitivity 0 (its presets set it): give operator 1 the full 7 first
                bool fm6 = info.Machine == "Neo FM6"; int sensId = fm6 ? Array.FindIndex(table, t => t.Name == "Op1 vel sens") : -1;
                var pre = new List<(int, Ev)>(); if (fm6) pre.Add((0, new Ev { Time = 0, Kind = 0, A = sensId, V = 7 }));
                if (info.Id == "org.neobuzz.neo-sampler") pre.Add((0, new Ev { Time = 0, Kind = 0, A = Array.FindIndex(table, t => t.Name == "Z1 wave"), V = 201 }));   // its zones name slots, which are empty: a built-in sample
                var lv = new double[4]; int[] vels = { 30, 60, 90, 127 };
                for (int k = 0; k < 4; k++)
                {
                    var e = new List<(int, Ev)>(pre); foreach (int key in chord) e.Add((0, new Ev { Time = 0, Kind = 1, A = key, V = vels[k] / 127.0 }));
                    lv[k] = Peak(Render(fac, d, &pr, oL, oR, e, Win).peak);
                }
                double dbSpan = 20 * Math.Log10(lv[3] / Math.Max(lv[0], 1e-9));
                Console.WriteLine($"     chord peaks at velocity 30/60/90/127: {lv[0]:F4} {lv[1]:F4} {lv[2]:F4} {lv[3]:F4} ({dbSpan:F1} dB from 30 to 127)");
                Check(lv[0] > 1e-5 && dbSpan >= (info.Machine == "Neo Organ" ? 0 : info.Machine == "Neo Patch" ? 4.0 : 6.0), info.Machine == "Neo Organ" ? "an organ plays every velocity alike" : "a chord is louder at velocity 127 than at 30 (6 dB or more; the patch synth's output saturates: 4 dB)");
                var many = new List<(int, Ev)>(pre); foreach (int key in sixteen) many.Add((0, new Ev { Time = 0, Kind = 1, A = key, V = 0.7 }));
                var mr = Render(fac, d, &pr, oL, oR, many, Win);
                Check(Peak(mr.peak) > 1e-5 && double.IsFinite(Peak(mr.peak)) && Peak(mr.peak) < 16, "sixteen notes at once sound and stay finite");
                // note A and B held, A released: late level matches B alone (A's voice ended, B's did not)
                int ka = chord[0], kb = chord[1];
                var both = new List<(int, Ev)>(pre) { (0, new Ev { Kind = 1, A = ka, V = 0.8 }), (0, new Ev { Kind = 1, A = kb, V = 0.8 }), (10, new Ev { Kind = 2, A = ka }) };
                var only = new List<(int, Ev)>(pre) { (0, new Ev { Kind = 1, A = kb, V = 0.8 }) };
                var held = new List<(int, Ev)>(pre) { (0, new Ev { Kind = 1, A = ka, V = 0.8 }), (0, new Ev { Kind = 1, A = kb, V = 0.8 }) };
                var rb = Render(fac, d, &pr, oL, oR, both, 300).rms; var ro = Render(fac, d, &pr, oL, oR, only, 300).rms; var rh = Render(fac, d, &pr, oL, oR, held, 300).rms;
                double Late(double[] r) { double s2 = 0; for (int i = 240; i < 300; i++) s2 += r[i] * r[i]; return Math.Sqrt(s2 / 60); }
                double dbBO = 20 * Math.Log10(Math.Max(Late(rb), 1e-9) / Math.Max(Late(ro), 1e-9)), dbBH = 20 * Math.Log10(Math.Max(Late(rb), 1e-9) / Math.Max(Late(rh), 1e-9));
                Console.WriteLine($"     late level: A off + B vs B alone {dbBO:F1} dB, vs both held {dbBH:F1} dB (late rms {Late(rb):E2} / {Late(ro):E2} / {Late(rh):E2})");
                bool oneShot = drums || Late(rh) < 1e-3;   // a one-shot, or a plucked sound that has decayed below -60 dB by then, has no held level to compare
                Check(oneShot || (Math.Abs(dbBO) <= 3.0 && dbBH < dbBO), "a note-off ends only its own note");
            }

            // ---- state: round trip, an older (shorter) state, a bad header
            var stext = (ClapPluginState*)Ext(p, "clap.state");
            var os = new ClapOStream { Write = &StWrite }; var ist = new ClapIStream { Read = &StRead };
            savedLen = 0; readPos = 0;
            Check(stext->Save(p, &os) == 1 && (info.HasData ? savedLen >= (table.Length + 5) * 4 + 4 : savedLen == (table.Length + 4) * 4), $"state saved ({savedLen} bytes = 4-int header + {table.Length} values)");
            var p2 = fac->Create(fac, null, d->Id); p2->Activate(p2, 48000, 1, 256);
            Check(stext->Load(p2, &ist) == 1, "state loaded into a second instance");
            var pe2 = (ClapPluginParams*)Ext(p2, "clap.params");
            double a, b; bool same = true;
            for (uint i = 0; i < pe->Count(p); i++) { pe->GetValue(p, i, &a); pe2->GetValue(p2, i, &b); same &= a == b; }
            Check(same, "all parameter values came back");
            // an older state: the first half of the values; the rest take their defaults
            int half = Math.Max(1, table.Length / 2);
            var hdr = new byte[16 + half * 4]; Array.Copy(saved, hdr, hdr.Length); BitConverter.GetBytes(half).CopyTo(hdr, 12); BitConverter.GetBytes(1).CopyTo(hdr, 4);   // (format 1: no data)
            saved = hdr; savedLen = hdr.Length; readPos = 0;
            var p3 = fac->Create(fac, null, d->Id);
            Check(stext->Load(p3, &ist) == 1, "a state with fewer parameters loads");
            var pe3 = (ClapPluginParams*)Ext(p3, "clap.params");
            pe3->GetValue(p3, (uint)(table.Length - 1), &b);
            Check(b == table[table.Length - 1].Default, "the parameters it lacks take their defaults");
            saved = new byte[8 << 20]; savedLen = 8; readPos = 0;
            Check(stext->Load(p3, &ist) == 0, "a state with a bad header is refused");

            // ---- the editor's side: an edit through the ring reaches the engine, and goes to the host as gesture, value, gesture
            var inst = System.Runtime.CompilerServices.Unsafe.As<Instance>(GCHandle.FromIntPtr((IntPtr)p->PluginData).Target);
            int target = Math.Min(1, table.Length - 1);
            long edits0 = inst.Sh->EditsApplied;
            Shared.Post(inst.Sh, Shared.EditBegin, target, 0); Shared.Post(inst.Sh, Shared.EditValue, target, table[target].Max); Shared.Post(inst.Sh, Shared.EditEnd, target, 0);
            outEv.Clear(); evCount = 0;
            p->Process(p, &pr);
            pe->GetValue(p, (uint)target, &a);
            Check(a == table[target].Max && inst.Sh->Param[target] == table[target].Max && inst.Sh->EditsApplied - edits0 == 3, "an editor edit through the ring reaches the audio side");
            Check(outEv.Count == 3 && outEv[0].Type == 7 && outEv[1].Type == 5 && outEv[1].Value == table[target].Max && outEv[2].Type == 8 && outEv[1].Id == (uint)target, "the host gets gesture begin, value, gesture end");
            // host automation reaches the shared struct for the editor
            evCount = 1; WriteEvent(evMem, new Ev { Time = 0, Kind = 0, A = target, V = table[target].Min });
            int seq = inst.Sh->ParamSeq; p->Process(p, &pr);
            Check(inst.Sh->Param[target] == table[target].Min && inst.Sh->ParamSeq != seq, "host automation reaches the editor through the shared struct");

            // ---- a preset from the editor: every value at once at the next block, nothing sent as automation, and the saved state has it before that block
            {
                var set = new int[table.Length];
                for (int i = 0; i < set.Length; i++) set[i] = i % 3 == 0 ? table[i].Max : i % 3 == 1 ? table[i].Min : table[i].Default;
                fixed (int* sp = set) ((delegate* unmanaged[Cdecl]<void*, int*, int, byte*, int, void>)inst.Sh->PresetFn)(inst.Sh->FlushCtx, sp, set.Length, null, 0);
                bool early = true, late = true;
                for (int i = 0; i < set.Length; i++) { pe->GetValue(p, (uint)i, &a); early &= a == set[i]; }
                evCount = 0; outEv.Clear(); p->Process(p, &pr);
                for (int i = 0; i < set.Length; i++) late &= inst.Values[i] == set[i] && inst.Sh->Param[i] == set[i];
                Check(early && late, $"a preset from the editor sets all {set.Length} values (the host reads them: {early}, the engine has them: {late})");
                Check(!outEv.Exists(x => x.Type is 7 or 8), "and is no gesture");
                var def = new int[table.Length]; for (int i = 0; i < def.Length; i++) def[i] = table[i].Default;
                fixed (int* sp = def) ((delegate* unmanaged[Cdecl]<void*, int*, int, byte*, int, void>)inst.Sh->PresetFn)(inst.Sh->FlushCtx, sp, def.Length, null, 0);
                p->Process(p, &pr);
                Check(((delegate* unmanaged[Cdecl]<void*, int, int, int>)inst.Sh->ResizeFn)(inst.Sh->FlushCtx, 400, 300) == 0, "a host without the gui extension refuses a new editor size");
            }

            // ---- the editor's keyboard: heard, shown, and let go; a host's note shows too
            if (info.TakesNotes)
            {
                evCount = 0;
                Shared.Post(inst.Sh, Shared.NoteOn, 60, 100); int notes0 = inst.Sh->NoteSeq;
                float heard = 0;
                for (int k = 0; k < 100; k++) { p->Process(p, &pr); if (k == 0) Check(inst.Sh->Notes[60] == 100 && inst.Sh->NoteSeq != notes0, "a key of the editor's keyboard sounds in the engine"); for (int i = 0; i < N; i++) heard = Math.Max(heard, Math.Abs(oL[i])); }
                if (info.Instrument && !info.NotesOut && info.Id != "org.neobuzz.neo-sampler" && !info.AudioIn) Check(heard > 1e-5f, $"and is heard (peak {heard:G3})");
                Shared.Post(inst.Sh, Shared.NoteOff, 60, 0); p->Process(p, &pr);
                Check(inst.Sh->Notes[60] == 0, "and ends when it is let go");
                evCount = 1; WriteEvent(evMem, new Ev { Time = 0, Kind = 1, A = 64, V = 90 / 127.0 }); p->Process(p, &pr);
                Check(inst.Sh->Notes[64] == 90, "a host's note shows on the keyboard");
                evCount = 1; WriteEvent(evMem, new Ev { Time = 0, Kind = 2, A = 64 }); p->Process(p, &pr); evCount = 0;
                Check(inst.Sh->Notes[64] == 0, "and its end");
            }

            // ---- a port that is not there is an error, not a crash (a host may pass a null buffer or none)
            {
                var badBuf = new ClapAudioBuffer { Data32 = null, ChannelCount = 2 };
                var zeroCh = new ClapAudioBuffer { Data32 = outP, ChannelCount = 0 };
                var nullCh = new ClapAudioBuffer { Data32 = (float**)NativeMemory.AllocZeroed(16), ChannelCount = 2 };
                var bad = pr; bad.AudioOutputs = &badBuf; int r1 = p->Process(p, &bad);
                bad.AudioOutputs = &zeroCh; int r2 = p->Process(p, &bad);
                bad.AudioOutputs = &nullCh; int r3 = p->Process(p, &bad);
                bad.AudioOutputs = null; int r4 = p->Process(p, &bad);
                bad.AudioOutputs = &ob; bad.AudioOutputsCount = 0; int r5 = p->Process(p, &bad);
                Check(r1 == 0 && r2 == 0 && r3 == 0 && r4 == 0 && r5 == 0, "a null, empty or missing output port gives ProcessError");
                NativeMemory.Free(nullCh.Data32);
                var rnd2 = (ClapPluginRender*)Ext(p, "clap.render");
                Check(rnd2 != null && rnd2->HasHardRealtimeRequirement(p) == 0 && rnd2->Set(p, 1) == 1 && rnd2->Set(p, 0) == 1, "clap.render is there and takes both modes");
            }

            // ---- a state loaded from another thread while blocks are processed (CLAP allows it): taken whole at a block, never a mix
            {
                var q = fac->Create(fac, null, d->Id); q->Init(q); q->Activate(q, 48000, 1, 256);
                var qinst = System.Runtime.CompilerServices.Unsafe.As<Instance>(GCHandle.FromIntPtr((IntPtr)q->PluginData).Target);
                var sw2 = System.Diagnostics.Stopwatch.StartNew(); while (qinst.Eng.Preparing && sw2.ElapsedMilliseconds < 30000) System.Threading.Thread.Sleep(10);
                var qtab = qinst.Eng.Table; int qn = qtab.Length;
                var stA = new byte[(qn + 4) * 4]; var stB = new byte[(qn + 4) * 4];
                var vA = new int[qn]; var vB = new int[qn]; var vD = new int[qn];
                foreach (var st in new[] { stA, stB })
                {
                    BitConverter.GetBytes(0x5350424E).CopyTo(st, 0); BitConverter.GetBytes(1).CopyTo(st, 4);
                    BitConverter.GetBytes(qinst.Eng.StateVersion).CopyTo(st, 8); BitConverter.GetBytes(qn).CopyTo(st, 12);
                }
                for (int i = 0; i < qn; i++)
                {
                    vD[i] = qtab[i].Default; vA[i] = qtab[i].Min; vB[i] = qtab[i].Max;
                    BitConverter.GetBytes(vA[i]).CopyTo(stA, 16 + i * 4); BitConverter.GetBytes(vB[i]).CopyTo(stB, 16 + i * 4);
                }
                var stExt = (ClapPluginState*)Ext(q, "clap.state");
                var qIn = (ClapIStream*)NativeMemory.AllocZeroed((nuint)sizeof(ClapIStream)); qIn->Read = &StRead;
                evCount = 0;
                int loads = 0, loadFails = 0; var done = new int[1]; var lastK = new int[1];
                IntPtr qp = (IntPtr)q, qs = (IntPtr)stExt, qi = (IntPtr)qIn;
                var loader = new System.Threading.Thread(() =>
                {
                    var ext = (ClapPluginState*)qs;
                    for (int k = 0; System.Threading.Volatile.Read(ref done[0]) == 0; k++)
                    {
                        saved = (k & 1) == 0 ? stA : stB; savedLen = saved.Length; readPos = 0;
                        if (ext->Load((ClapPlugin*)qp, (ClapIStream*)qi) == 1) { loads++; lastK[0] = k; } else loadFails++;
                    }
                });
                loader.Start();
                int blocks2 = 0, mixed = 0;
                while (blocks2 < 400)
                {
                    int rc = q->Process(q, &pr); blocks2++;
                    bool isA = true, isB = true, isD = true;
                    for (int i = 0; i < qn; i++) { int v = qinst.Values[i]; isA &= v == vA[i]; isB &= v == vB[i]; isD &= v == vD[i]; }
                    if (rc == 0 || !(isA || isB || isD)) mixed++;
                }
                System.Threading.Volatile.Write(ref done[0], 1);
                loader.Join();
                // the last state loaded is what the plug-in holds once the next block has run
                q->Process(q, &pr);
                bool heldBefore = true; for (int i = 0; i < qn; i++) heldBefore &= qinst.Values[i] == ((lastK[0] & 1) == 0 ? vA[i] : vB[i]);
                Check(loadFails == 0 && mixed == 0, $"a state loaded from a second thread during process: {loads} loads in {blocks2} blocks, {mixed} blocks with a mix of two states or an error");
                Check(heldBefore, "and the plug-in ends holding the last state loaded");
                q->Destroy(q);
                saved = new byte[8 << 20]; savedLen = 0; readPos = 0;
            }

            p->Destroy(p); p2->Destroy(p2); p3->Destroy(p3);
        }

        // ---------------------------------------------------------------- data in the state, several outputs, audio into an instrument
        sealed class Rig
        {
            public ClapPlugin* P; readonly ClapProcess* pr; readonly ClapEventTransport* t; readonly ClapAudioBuffer* outs, ins;
            public const int N = 480; public long Block; public bool Playing;
            public float[][] Last;
            public Rig(ClapFactory* fac, string id, int outputs = 1, int inputs = 1)
            {
                P = fac->Create(fac, null, (byte*)Marshal.StringToCoTaskMemUTF8(id)); P->Init(P); P->Activate(P, 48000, 1, N);
                Settle(P, InstOf(P).Eng);
                pr = (ClapProcess*)NativeMemory.AllocZeroed((nuint)sizeof(ClapProcess)); t = (ClapEventTransport*)NativeMemory.AllocZeroed((nuint)sizeof(ClapEventTransport));
                outs = Buffers(outputs); ins = Buffers(Math.Max(1, inputs));
                var il = (ClapInputEvents*)NativeMemory.AllocZeroed((nuint)sizeof(ClapInputEvents)); il->Size = &EvSize; il->Get = &EvGet;
                var ol = (ClapOutputEvents*)NativeMemory.AllocZeroed((nuint)sizeof(ClapOutputEvents)); ol->TryPush = &OutPush;
                *pr = new ClapProcess { FramesCount = N, AudioInputs = ins, AudioOutputs = outs, AudioInputsCount = (uint)inputs, AudioOutputsCount = (uint)outputs, InEvents = il, OutEvents = ol, Transport = t };
                t->Tempo = 120; t->TsigNum = 4; t->TsigDenom = 4;
                Last = new float[outputs * 2][]; for (int i = 0; i < Last.Length; i++) Last[i] = new float[N];
            }
            static ClapAudioBuffer* Buffers(int n)
            {
                var b = (ClapAudioBuffer*)NativeMemory.AllocZeroed((nuint)(n * sizeof(ClapAudioBuffer)));
                for (int i = 0; i < n; i++)
                {
                    b[i].Data32 = (float**)NativeMemory.AllocZeroed(16); b[i].ChannelCount = 2;
                    for (int c = 0; c < 2; c++) b[i].Data32[c] = (float*)NativeMemory.AllocZeroed(N * 4);
                }
                return b;
            }
            /// <summary>One block; returns its peak on the first output.</summary>
            public double Run(Func<int, float> input = null, params Ev[] evs)
            {
                evCount = 0; foreach (var e in evs) WriteEvent(evMem + 64 * evCount++, e);
                t->Flags = 1 | 1 << 1 | 1 << 3 | (Playing ? 1u << 4 : 0); t->SongPosBeats = (long)(Block * N / 24000.0 * 2147483648.0);
                for (int i = 0; i < N; i++) { float x = input?.Invoke((int)(Block * N + i)) ?? 0; ins[0].Data32[0][i] = x; ins[0].Data32[1][i] = 0.5f * x; }
                outNotes.Clear(); outEv.Clear();
                P->Process(P, pr); Block++;
                double pk = 0;
                for (int o = 0; o < Last.Length; o++) for (int i = 0; i < N; i++) { Last[o][i] = outs[o / 2].Data32[o % 2][i]; if (o < 2) pk = Math.Max(pk, Math.Abs(Last[o][i])); }
                evCount = 0;
                return pk;
            }
            public byte[] Save() { var ext = (ClapPluginState*)Ext(P, "clap.state"); var os = new ClapOStream { Write = &StWrite }; saved = new byte[64 << 20]; savedLen = 0; Check(ext->Save(P, &os) == 1, "state saved"); return saved[..savedLen]; }
            public bool Load(byte[] b) { var ext = (ClapPluginState*)Ext(P, "clap.state"); var os = new ClapIStream { Read = &StRead }; saved = b; savedLen = b.Length; readPos = 0; bool ok = ext->Load(P, &os) == 1; Settle(P, InstOf(P).Eng); return ok; }
            public void Give(PluginData d) { var b = d.ToBytes(); fixed (byte* p = b) ((delegate* unmanaged[Cdecl]<void*, byte*, int, void>)InstOf(P).Sh->SetDataFn)(InstOf(P).Sh->FlushCtx, p, b.Length); Settle(P, InstOf(P).Eng); }
        }

        static int Id(string plugin, string param) { foreach (var i in Registry.All) if (i.Id == plugin) return Array.FindIndex(i.Make().Table, x => x.Name == param); return -1; }

        static void TestDataAndOutputs(ClapFactory* fac)
        {
            // a loaded sample: silent before, plays after, and a second plug-in given the saved state plays the same samples
            Console.WriteLine("--- data and outputs");
            var wave = new PluginWave { Name = "Test", Rate = 48000, Left = new float[24000] };
            for (int i = 0; i < wave.Left.Length; i++) wave.Left[i] = (float)(0.8 * Math.Sin(i * 0.05) * Math.Exp(-i / 9000.0));
            var withWave = new PluginData(); withWave[PluginWave.Key(1)] = wave.ToBytes();
            var on = new Ev { Time = 0, Kind = 1, A = 60, V = 1 };
            {
                const string id = "org.neobuzz.neo-sampler";
                var a = new Rig(fac, id, 1, 0);
                double before = a.Run(null, on);
                a.Give(withWave);
                a.Run(null, new Ev { Time = 0, Kind = 2, A = 60 }); for (int i = 0; i < 50; i++) a.Run();
                double after = a.Run(null, on);
                Check(before < 1e-6 && after > 0.01, $"Neo Sampler: an empty slot is silent, a loaded sample plays ({after:F3})");
                var state = a.Save();
                var b = new Rig(fac, id, 1, 0); Check(b.Load(state), "its state, with the sample in it, loads");
                var c = new Rig(fac, id, 1, 0); c.Load(state);
                b.Run(null, on); double pb = b.Run(); c.Run(null, on); c.Run(); bool same = pb > 0.01; for (int i = 0; i < Rig.N; i++) same &= b.Last[0][i] == c.Last[0][i];
                Check(same, "and plays the sample");
                b.P->Deactivate(b.P); b.P->Activate(b.P, 48000, 1, Rig.N); b.Run(null, on);
                Check(b.Run() > 0.01, "it still does after the host restarts the audio");
                var cut = state[..(state.Length - 100)];
                Check(!new Rig(fac, id, 1, 0).Load(cut), "a state cut short is refused");
            }
            foreach (var (id, slotIsOne, source, raw) in new[] { ("org.neobuzz.neo-space", true, "Room", 9), ("org.neobuzz.neo-amp", true, "Cabinet", 7) })
            {
                float Click(int i) => i % 24000 == 0 ? 0.9f : 0;
                var a = new Rig(fac, id); var b = new Rig(fac, id); b.Give(withWave);
                var set = new Ev { Time = 0, Kind = 0, A = Id(id, source), V = raw };
                a.Run(null, set); b.Run(null, set);
                double diff = 0, level = 0;
                for (int k = 0; k < 120; k++) { a.Run(Click); b.Run(Click); System.Threading.Thread.Sleep(1); if (k > 60) for (int i = 0; i < Rig.N; i++) { diff = Math.Max(diff, Math.Abs(a.Last[0][i] - b.Last[0][i])); level = Math.Max(level, Math.Abs(b.Last[0][i])); } }
                Check(diff > 1e-3 && level > 1e-3, $"{id}: a loaded sample is what is heard (differs from the built-in by {diff:F3})");
            }
            {
                const string id = "org.neobuzz.neo-grain";
                var a = new Rig(fac, id, 1, 1); a.Give(withWave);
                a.Run(null, new Ev { Time = 0, Kind = 0, A = Id(id, "Source"), V = 3 }, new Ev { Time = 1, Kind = 0, A = Id(id, "Position"), V = 100 }, new Ev { Time = 2, Kind = 1, A = 60, V = 1 });
                double pk = 0; for (int i = 0; i < 100; i++) pk = Math.Max(pk, a.Run());
                Check(pk > 1e-3, $"Neo Grain makes its clouds from a loaded sample ({pk:F3})");
            }
            {
                // record one bar, let it loop, save; a new plug-in plays the loop back
                const string id = "org.neobuzz.neo-looper";
                int rec = Id(id, "Record"), play = Id(id, "Play");
                float Tone(int i) => (float)(0.5 * Math.Sin(i * 0.03));
                var a = new Rig(fac, id) { Playing = true };
                Ev P(int p, double v) => new Ev { Time = 0, Kind = 0, A = p, V = v };
                a.Run(Tone); a.Run(Tone, P(rec, 1)); a.Run(Tone, P(rec, 0)); while (a.Block < 210) a.Run(Tone);
                a.Run(Tone, P(rec, 1)); a.Run(Tone, P(rec, 0)); while (a.Block < 420) a.Run(Tone);
                double loop = 0; for (int i = 0; i < 100; i++) loop = Math.Max(loop, a.Run());
                Check(loop > 0.1, $"Neo Looper: a recorded loop goes on when the input stops ({loop:F3})");
                a.P->Deactivate(a.P); a.P->Activate(a.P, 48000, 1, Rig.N); a.P->Reset(a.P);
                loop = 0; for (int i = 0; i < 100; i++) loop = Math.Max(loop, a.Run());
                Check(loop > 0.1, "it outlives a restart of the host's audio");
                var state = a.Save();
                var b = new Rig(fac, id) { Playing = true }; Check(b.Load(state), $"its state loads ({state.Length / 1024} KB)");
                double idle = 0; for (int i = 0; i < 20; i++) idle = Math.Max(idle, b.Run());
                b.Run(null, P(play, 1)); b.Run(null, P(play, 0));
                loop = 0; for (int i = 0; i < 400; i++) loop = Math.Max(loop, b.Run());
                Check(idle < 1e-6 && loop > 0.1, $"the reopened loop waits, and Play plays it ({idle:F3}, {loop:F3})");
            }
            {
                const string id = "org.neobuzz.neo-wave";
                var d = new PluginData(); var x = new float[2048]; for (int i = 0; i < x.Length; i++) x[i] = i < 1024 ? 0.9f : -0.9f;
                d["table.pcm"] = MemoryMarshal.AsBytes(x.AsSpan()).ToArray(); d.SetText("table.name", "Square"); d.SetText("table.frame", "2048");
                var a = new Rig(fac, id, 1, 0); a.Give(d); var st = a.Save(); var b = new Rig(fac, id, 1, 0);
                Check(b.Load(st) && InstOf(b.P).Data.Text("table.name") == "Square", "Neo Wave: a user wavetable is in the state");
            }
            {
                // Neo FM6: operator 1 swells in over a second where the classic envelope starts at once; the state brings it back.
                const string id = "org.neobuzz.neo-fm6"; int mode = Array.FindIndex(NeoBuzz.Fm6.Params.Table, t => t.Name == "Op1 envelope");
                var d = new PluginData(); d.SetText("envelope.1", "0,-96 1,0 1.5,-96 hold:1");
                var a = new Rig(fac, id, 1, 0); var b = new Rig(fac, id, 1, 0); b.Give(d); b.Run(null, new Ev { Kind = 0, A = mode, V = 1 }); var c = new Rig(fac, id, 1, 0); bool loads = c.Load(b.Save());
                double early = 0, drawn = 0, late = 0, bc = 0;
                a.Run(null, on); b.Run(null, on); c.Run(null, on);
                for (int k = 0; k * Rig.N < 48000 * 1.1; k++)
                {
                    double pa = a.Run(), pb = b.Run(); c.Run();
                    if (k * Rig.N < 4800) { early = Math.Max(early, pa); drawn = Math.Max(drawn, pb); } else late = Math.Max(late, pb);
                    for (int i = 0; i < Rig.N; i++) bc = Math.Max(bc, Math.Abs(b.Last[0][i] - c.Last[0][i]));
                }
                Check(loads && mode >= 0 && early > 0.01 && drawn < early / 100 && late > 0.01 && bc < 1e-5, $"Neo FM6: a drawn envelope plays ({early:F3} classic, {drawn:G2} then {late:F3} drawn), and the reopened one the same ({bc:G2})");
            }
            {
                const string id = "org.neobuzz.neo-patch";
                var d = new PluginData(); d.SetText("patch", NeoBuzz.Patch.PatchText.Save(NeoBuzz.Patch.PatchPresets.Build(5)));
                var a = new Rig(fac, id, 1, 0); var b = new Rig(fac, id, 1, 0); b.Give(d); var c = new Rig(fac, id, 1, 0); c.Load(b.Save());
                double ab = 0, bc = 0, pk = 0;
                a.Run(null, on); b.Run(null, on); c.Run(null, on);
                for (int k = 0; k < 40; k++) { a.Run(); pk = Math.Max(pk, b.Run()); c.Run(); for (int i = 0; i < Rig.N; i++) { ab = Math.Max(ab, Math.Abs(a.Last[0][i] - b.Last[0][i])); bc = Math.Max(bc, Math.Abs(b.Last[0][i] - c.Last[0][i])); } }
                Check(pk > 0.01 && ab > 0.01 && bc < 1e-5, $"Neo Patch: another patch sounds different ({ab:F3}), and the reopened one the same ({bc:G2})");
            }
            {
                const string id = "org.neobuzz.neo-split";
                var a = new Rig(fac, id, 4, 1); var rnd = new Random(3); var x = new float[Rig.N * 60]; for (int i = 0; i < x.Length; i++) x[i] = (float)(0.4 * Math.Sin(i * 0.01) + 0.3 * Math.Sin(i * 0.4));
                double each = 1, sumIn = 0, sumOut = 0;
                for (int k = 0; k < 60; k++) { a.Run(i => x[i]); if (k < 20) continue; for (int i = 0; i < Rig.N; i++) { double s4 = 0; for (int o = 0; o < 4; o++) s4 += a.Last[2 * o][i]; sumOut += s4 * s4; sumIn += (double)x[k * Rig.N + i] * x[k * Rig.N + i]; } }
                for (int o = 0; o < 4; o++) { double m = 0; foreach (var v in a.Last[2 * o]) m = Math.Max(m, Math.Abs(v)); each = Math.Min(each, m); }
                Check(each > 1e-5 && Math.Abs(10 * Math.Log10(sumOut / sumIn)) < 0.1, $"Neo Split: four outputs carry sound and together have the input's level ({10 * Math.Log10(sumOut / sumIn):F3} dB)");
            }
            {
                const string id = "org.neobuzz.neo-mallet"; int src = Array.FindIndex(NeoBuzz.Mallet.Params.Table, t => t.Name == "Source");
                float Hit(int i) => i % 12000 < 40 ? 0.8f : 0;
                var a = new Rig(fac, id, 1, 1); double off = a.Run(Hit); a.Run(Hit, new Ev { Kind = 0, A = src, V = 1 }, new Ev { Time = 1, Kind = 1, A = 60, V = 0.8 });     // the bodies are tuned to the notes held
                double pk = 0; for (int i = 0; i < 60; i++) pk = Math.Max(pk, a.Run(Hit));
                Check(src >= 0 && off < 1e-6 && pk > 1e-3, $"Neo Mallet: the resonator rings from the audio input ({pk:F3})");
                var b = new Rig(fac, id, 1, 1); b.Run(null, new Ev { Kind = 0, A = src, V = 1 }, new Ev { Time = 1, Kind = 1, A = 60, V = 0.8 });
                double alone = 0; for (int i = 0; i < 20; i++) alone = Math.Max(alone, b.Run());
                Check(alone > 0.01, $"and with nothing coming in, from its built-in noise ({alone:F3})");
            }
        }

        static Instance InstOf(ClapPlugin* p) => System.Runtime.CompilerServices.Unsafe.As<Instance>(GCHandle.FromIntPtr((IntPtr)p->PluginData).Target);

        static bool Settle(ClapPlugin* p, ExportEngine r)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var e = InstOf(p).Eng;
            e.Prepare(); r.Prepare();
            while (e.Preparing || r.Preparing) { if (sw.ElapsedMilliseconds > 30000) return false; System.Threading.Thread.Sleep(5); }
            return true;
        }

        /// <summary>A machine that sends notes: with the song playing and a chord held, notes come out in time order inside the block, and after the chord is let go and the song stops every one has ended.</summary>
        static void TestNotesOut(ClapFactory* fac, ClapDescriptor* d, PluginInfo info, ClapProcess* pr0)
        {
            var pr = *pr0;
            var q = fac->Create(fac, null, d->Id); q->Init(q); q->Activate(q, 48000, 1, 480);
            if (!info.Instrument) { TestListen(q, &pr); q->Destroy(q); return; }
            var t = new ClapEventTransport { Flags = 1 | 1 << 1 | 1 << 3 | 1 << 4, Tempo = 120, TsigNum = 4, TsigDenom = 4 };
            pr.Transport = &t;
            var on = new Dictionary<int, int>(); int ons = 0, offs = 0; bool order = true, inside = true;
            int N = (int)pr.FramesCount;
            for (int b = 0; b < 900; b++)
            {
                bool play = b < 700;
                t.Flags = play ? t.Flags | 1 << 4 : t.Flags & ~(1u << 4);
                t.SongPosBeats = (long)((play ? b : 700) * N / 24000.0 * 2147483648.0);
                evCount = 0;
                if (b == 5) foreach (int k in new[] { 60, 64, 67 }) WriteEvent(evMem + 64 * evCount++, new Ev { Time = 7, Kind = 1, A = k, V = 0.8 });
                if (b == 690) foreach (int k in new[] { 60, 64, 67 }) WriteEvent(evMem + 64 * evCount++, new Ev { Time = 9, Kind = 2, A = k });
                outNotes.Clear();
                q->Process(q, &pr);
                uint last = 0;
                foreach (var (time, status, key, value) in outNotes)
                {
                    order &= time >= last; last = time; inside &= time < N;
                    int id = (status & 15) << 8 | key;
                    if ((status & 0xF0) == 0x90) { ons++; on[id] = on.GetValueOrDefault(id) + 1; }
                    else if ((status & 0xF0) == 0x80) { offs++; on[id] = 0; }
                }
            }
            int hanging = 0; foreach (var c in on.Values) hanging += c;
            Check(ons > 0, $"{ons} notes on and {offs} off come out while the song plays");
            Check(order && inside, "they are in time order and inside their block");
            Check(hanging == 0, $"no note hangs after the keys are up and the song has stopped ({hanging})");
            evCount = 0; q->Destroy(q);
        }

        /// <summary>The machines that listen: a plucked 220 Hz tone in, a note out near A3, and its end.</summary>
        static void TestListen(ClapPlugin* q, ClapProcess* pr)
        {
            int N = (int)pr->FramesCount, ons = 0, offs = 0, first = -1;
            var inL = pr->AudioInputs->Data32[0]; var inR = pr->AudioInputs->Data32[1];
            evCount = 0; outNotes.Clear();
            for (int b = 0; b < 300; b++)
            {
                for (int i = 0; i < N; i++)
                {
                    double s = (b * N + i) / 48000.0 - 0.2, x = 0;
                    if (s > 0 && s < 1.2) { double env = Math.Min(1, s * 200) * Math.Exp(-1.2 * s) * Math.Min(1, (1.2 - s) * 50); for (int h = 1; h <= 6; h++) x += Math.Sin(2 * Math.PI * 220 * h * s) / h; x *= 0.3 * env; }
                    inL[i] = inR[i] = (float)x;
                }
                q->Process(q, pr);
            }
            foreach (var (_, status, key, _) in outNotes) { if ((status & 0xF0) == 0x90) { ons++; if (first < 0) first = key; } else if ((status & 0xF0) == 0x80) offs++; }
            Check(ons >= 1 && Math.Abs(first - 57) % 12 == 0, $"a plucked A3 plays a note: {ons} on, {offs} off, the first is {first}");
            Check(offs >= ons, "and it ends");
        }

        /// <summary>Plays the events (block, event) on a fresh instance and returns each block's rms and peak over both channels.</summary>
        static (double[] rms, double[] peak) Render(ClapFactory* fac, ClapDescriptor* d, ClapProcess* pr, float* oL, float* oR, List<(int blk, Ev ev)> evs, int blocks)
        {
            var q = fac->Create(fac, null, d->Id); q->Init(q); q->Activate(q, 48000, 1, 256);
            var inst = System.Runtime.CompilerServices.Unsafe.As<Instance>(GCHandle.FromIntPtr((IntPtr)q->PluginData).Target);
            var sw = System.Diagnostics.Stopwatch.StartNew(); while (inst.Eng.Preparing && sw.ElapsedMilliseconds < 30000) System.Threading.Thread.Sleep(10);
            var rms = new double[blocks]; var peak = new double[blocks];
            for (int b = 0; b < blocks; b++)
            {
                int n = 0; foreach (var (blk, ev) in evs) if (blk == b) { WriteEvent(evMem + 64 * n, ev); n++; }
                evCount = n; q->Process(q, pr);
                double s2 = 0, pk = 0; int N = (int)pr->FramesCount;
                for (int i = 0; i < N; i++) { s2 += (double)oL[i] * oL[i] + (double)oR[i] * oR[i]; pk = Math.Max(pk, Math.Max(Math.Abs(oL[i]), Math.Abs(oR[i]))); }
                rms[b] = Math.Sqrt(s2 / (2 * N)); peak[b] = pk;
            }
            evCount = 0; q->Destroy(q);
            return (rms, peak);
        }

        static void WriteEvent(byte* m, Ev e)
        {
            new Span<byte>(m, 64).Clear();
            if (e.Kind == 0)
            {
                var pv = (ClapEventParamValue*)m;
                pv->Header = new ClapEventHeader { Size = (uint)sizeof(ClapEventParamValue), Time = (uint)e.Time, SpaceId = 0, Type = 5 };
                pv->ParamId = (uint)e.A; pv->Value = e.V; pv->NoteId = -1; pv->PortIndex = -1; pv->Channel = -1; pv->Key = -1;
            }
            else
            {
                var nv = (ClapEventNote*)m;
                nv->Header = new ClapEventHeader { Size = (uint)sizeof(ClapEventNote), Time = (uint)e.Time, SpaceId = 0, Type = (ushort)(e.Kind == 1 ? 0 : 1) };
                nv->NoteId = -1; nv->PortIndex = 0; nv->Channel = 0; nv->Key = (short)e.A; nv->Velocity = e.V;
            }
        }

        /// <summary>What the plug-in must produce: the engine driven the way the runtime drives it (chunks split at events and at MaxBlock).</summary>
        static void Reference(PluginInfo info, ExportEngine e, ParamValues v, List<Ev> evs, float* inL, float* inR, float* kL, float* kR, int n, float[] L, float[] R, float[] KL, float[] KR, float[] outL, float[] outR, bool key)
        {
            int pos = 0, ei = 0;
            while (pos < n)
            {
                while (ei < evs.Count && evs[ei].Time <= pos) { ApplyRef(e, v, evs[ei]); ei++; }
                int next = n; if (ei < evs.Count && evs[ei].Time < next) next = evs[ei].Time;
                int chunk = Math.Min(next - pos, e.MaxBlock);
                float peak = 0;
                for (int i = 0; i < chunk; i++) { L[i] = info.Inputs == 0 ? 0 : inL[pos + i]; R[i] = info.Inputs == 0 ? 0 : inR[pos + i]; peak = Math.Max(peak, Math.Max(Math.Abs(L[i]), Math.Abs(R[i]))); }
                var clock = new SongClock { Tempo = 120, BeatsPerBar = 4, SamplesPerBeat = 24000, Beat = pos / 24000.0 };
                e.SetClock(in clock);
                if (info.GateIdle && peak <= 9.2e-7f && e.Idle) { Array.Clear(L, 0, chunk); Array.Clear(R, 0, chunk); }
                else
                {
                    if (key) for (int i = 0; i < chunk; i++) { KL[i] = kL[pos + i]; KR[i] = kR[pos + i]; }
                    if (!e.Process(L, R, key ? KL : null, key ? KR : null, chunk)) { Array.Clear(L, 0, chunk); Array.Clear(R, 0, chunk); }
                }
                for (int i = 0; i < chunk; i++) { outL[pos + i] = float.IsFinite(L[i]) ? L[i] : 0; outR[pos + i] = float.IsFinite(R[i]) ? R[i] : 0; }
                e.SentCount = 0;
                pos += chunk;
            }
            while (e.TakeParam(out int wi, out int wr)) v.Set(wi, wr);
            while (ei < evs.Count) { ApplyRef(e, v, evs[ei]); ei++; }
        }

        static void ApplyRef(ExportEngine e, ParamValues v, Ev ev)
        {
            if (ev.Kind == 0) v.Set(ev.A, (int)Math.Round(ev.V));
            else if (e.TakesMidi) e.Midi(ev.Kind == 1 ? NoteKind.On : NoteKind.Off, 0, ev.A, ev.Kind == 1 ? Math.Clamp((int)Math.Round(ev.V * 127), 1, 127) : 0);
            else if (ev.Kind == 1) e.NoteOn(1000 + ev.A, ev.A, Math.Clamp((int)Math.Round(ev.V * 127), 1, 127) / 127f);
            else e.NoteOff(1000 + ev.A);
        }
    }
}
