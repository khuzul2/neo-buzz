#nullable disable
// neoplug's C ABI (PluginHost/neoplug/neoplug.h) for the managed side. Everything but PlugNative.Process is for the
// main thread (PlugMain); Process is the audio thread's call: pinned buffers, no allocation.

using System;
using System.Runtime.InteropServices;

namespace NeoBuzz.Plug
{
    static class PlugNative
    {
        public const int Abi = 5;
        const string Lib = "neoplug";

        static PlugNative()
        {
            NativeLibrary.SetDllImportResolver(typeof(PlugNative).Assembly, (name, assembly, path) =>
            {
                if (name != Lib) return IntPtr.Zero;
                foreach (var candidate in PlugPaths.NativeLibraryCandidates(assembly.Location))
                    if (NativeLibrary.TryLoad(candidate, out var h)) return h;
                return IntPtr.Zero;
            });
        }

        /// <summary>False when the library isn't there or is another ABI: the machines then load as "plug-in host unavailable".</summary>
        public static bool Available(out string why)
        {
            try
            {
                int abi = raw_np_abi();
                if (abi != Abi)
                {
                    why = $"neoplug is ABI {abi}, this machine needs {Abi}";
                    return false;
                }
                why = null;
                return true;
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                why = "the plug-in library (neoplug) isn't installed beside the machine";
                return false;
            }
        }

        public static string Str(byte[] b)
        {
            if (b == null) return "";
            int n = Array.IndexOf(b, (byte)0);
            return System.Text.Encoding.UTF8.GetString(b, 0, n < 0 ? b.Length : n);
        }

        public const int FormatVst3 = 1, FormatClap = 2;
        public const int ParamAutomatable = 1, ParamStepped = 2, ParamReadOnly = 4, ParamHidden = 8, ParamBypass = 16;
        public const int EvNoteOn = 1, EvNoteOff = 2, EvParam = 3, EvCc = 4, EvPitchBend = 5, EvChannelPressure = 6, EvPolyPressure = 7, EvNoteExpr = 8, EvAllNotesOff = 9;
        public const int PollLatency = 1, PollParams = 2, PollRestart = 4, PollDirty = 8, PollFlush = 16, PollNoteNames = 32;

        [StructLayout(LayoutKind.Sequential)]
        public struct ClassInfo
        {
            public int format, is_instrument;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)] public byte[] id;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)] public byte[] name;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)] public byte[] vendor;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public byte[] version;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 192)] public byte[] category;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct ParamInfo
        {
            public uint id;
            public int flags, steps;
            public double min, max, def;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)] public byte[] name;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] units;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)] public byte[] module;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct Event
        {
            public uint frame;
            public int type, channel, key, note_id;
            public uint param_id;
            public double value;
        }

        [StructLayout(LayoutKind.Sequential)]
        unsafe struct ProcessIo
        {
            public float** inp; public int in_ch;
            public float** aux; public int aux_ch;
            public float** outp; public int out_ch;
            public int frames;
            public Event* events; public int nevents;
            public Event* out_events; public int out_cap; public int out_count;
            public double tempo; public int playing;
            public double beat_pos;
            public int tsig_num, tsig_den;
        }

        public const int InProcess = 0, SandboxPlugin = 1, SandboxInstance = 2, SandboxShared = 3;
        public const int NoteNameSize = 72;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void ResizeCb(IntPtr user, int width, int height);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void ClosedCb(IntPtr user);

        [DllImport(Lib, EntryPoint = "np_abi")] static extern int raw_np_abi();
        [DllImport(Lib, EntryPoint = "np_open")] static extern IntPtr raw_np_open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, [MarshalAs(UnmanagedType.LPUTF8Str)] string id, byte[] err, int errlen);
        [DllImport(Lib, EntryPoint = "np_close")] static extern void raw_np_close(IntPtr p);
        [DllImport(Lib, EntryPoint = "np_open_ex")] static extern IntPtr raw_np_open_ex([MarshalAs(UnmanagedType.LPUTF8Str)] string path, [MarshalAs(UnmanagedType.LPUTF8Str)] string id, int placement, byte[] err, int errlen);
        [DllImport(Lib, EntryPoint = "np_server_available")] static extern int raw_np_server_available();
        [DllImport(Lib, EntryPoint = "np_placement")] static extern int raw_np_placement(IntPtr p);
        [DllImport(Lib, EntryPoint = "np_status")] static extern int raw_np_status(IntPtr p);
        [DllImport(Lib, EntryPoint = "np_server_pid")] static extern int raw_np_server_pid(IntPtr p);
        [DllImport(Lib, EntryPoint = "np_status_text")] static extern int raw_np_status_text(IntPtr p, byte[] buf, int len);
        [DllImport(Lib)] public static extern int np_gui_open_window(IntPtr p, [MarshalAs(UnmanagedType.LPUTF8Str)] string title, out int w, out int h, byte[] err, int errlen);
        [DllImport(Lib)] public static extern void np_gui_close_window(IntPtr p);
        [DllImport(Lib)] public static extern void np_set_workgroup(IntPtr workgroup, double periodSeconds);
        [DllImport(Lib, EntryPoint = "np_info")] static extern int raw_np_info(IntPtr p, out ClassInfo info);
        [DllImport(Lib, EntryPoint = "np_activate")] static extern int raw_np_activate(IntPtr p, double rate, int maxFrames, int offline, byte[] err, int errlen);
        [DllImport(Lib, EntryPoint = "np_deactivate")] static extern void raw_np_deactivate(IntPtr p);
        [DllImport(Lib, EntryPoint = "np_channels")] static extern int raw_np_channels(IntPtr p, int input);
        [DllImport(Lib, EntryPoint = "np_aux_channels")] static extern int raw_np_aux_channels(IntPtr p);
        [DllImport(Lib, EntryPoint = "np_param_count")] static extern int raw_np_param_count(IntPtr p);
        [DllImport(Lib, EntryPoint = "np_param_info_at")] static extern int raw_np_param_info_at(IntPtr p, int index, out ParamInfo info);
        [DllImport(Lib, EntryPoint = "np_param_get")] static extern double raw_np_param_get(IntPtr p, uint id);
        [DllImport(Lib, EntryPoint = "np_param_plain")] static extern double raw_np_param_plain(IntPtr p, uint id, double value);
        [DllImport(Lib, EntryPoint = "np_param_text")] static extern int raw_np_param_text(IntPtr p, uint id, double value, byte[] buf, int len);
        [DllImport(Lib, EntryPoint = "np_param_from_text")] static extern int raw_np_param_from_text(IntPtr p, uint id, [MarshalAs(UnmanagedType.LPUTF8Str)] string text, out double value);
        [DllImport(Lib, EntryPoint = "np_param_set")] static extern int raw_np_param_set(IntPtr p, uint id, double value);
        [DllImport(Lib, EntryPoint = "np_state_save")] static extern int raw_np_state_save(IntPtr p, byte[] buf, int cap);
        [DllImport(Lib, EntryPoint = "np_state_load")] static extern int raw_np_state_load(IntPtr p, byte[] buf, int size, byte[] err, int errlen);
        [DllImport(Lib, EntryPoint = "np_latency")] static extern int raw_np_latency(IntPtr p);
        [DllImport(Lib, EntryPoint = "np_tail")] static extern int raw_np_tail(IntPtr p);
        [DllImport(Lib, EntryPoint = "np_idle")] static extern void raw_np_idle(IntPtr p);
        [DllImport(Lib, EntryPoint = "np_poll")] static extern int raw_np_poll(IntPtr p);
        [DllImport(Lib, EntryPoint = "np_note_names")] static extern int raw_np_note_names(IntPtr p, byte[] buf, int cap);
        [DllImport(Lib, EntryPoint = "np_flush")] static extern void raw_np_flush(IntPtr p);
        [DllImport(Lib, EntryPoint = "np_reset")] static extern void raw_np_reset(IntPtr p);
        [DllImport(Lib, EntryPoint = "np_gui_support")] static extern int raw_np_gui_support(IntPtr p, [MarshalAs(UnmanagedType.LPUTF8Str)] string api);
        [DllImport(Lib)] public static extern int np_gui_attach(IntPtr p, IntPtr parent, [MarshalAs(UnmanagedType.LPUTF8Str)] string api, out int w, out int h, byte[] err, int errlen);
        [DllImport(Lib)] public static extern void np_gui_detach(IntPtr p);
        [DllImport(Lib)] public static extern void np_gui_set_callbacks(IntPtr p, ResizeCb resize, ClosedCb closed, IntPtr user);
        [DllImport(Lib)] public static extern int np_gui_size(IntPtr p, out int w, out int h);
        [DllImport(Lib)] public static extern int np_gui_can_resize(IntPtr p);
        [DllImport(Lib)] public static extern int np_gui_set_size(IntPtr p, ref int w, ref int h);
        [DllImport(Lib)] public static extern int np_gui_set_scale(IntPtr p, double scale);
        [DllImport(Lib)] public static extern IntPtr np_platform_container(IntPtr parent, int w, int h);
        [DllImport(Lib)] public static extern void np_platform_resize(IntPtr view, int w, int h);
        [DllImport(Lib)] public static extern IntPtr np_platform_window([MarshalAs(UnmanagedType.LPUTF8Str)] string title, int w, int h);
        [DllImport(Lib)] public static extern void np_platform_window_size(IntPtr content, int w, int h);
        [DllImport(Lib)] public static extern void np_platform_on_close(IntPtr content, ClosedCb cb, IntPtr user);
        [DllImport(Lib)] public static extern void np_platform_release(IntPtr handle);
        [DllImport(Lib)] public static extern int np_platform_snapshot(IntPtr view, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int rgb, byte[] stats, int len);
        [DllImport(Lib, EntryPoint = "np_out_count")] static extern int raw_np_out_count(IntPtr p);
        [DllImport(Lib, EntryPoint = "np_out_info")] static extern int raw_np_out_info(IntPtr p, int index, byte[] name, int len, out int channels);
        [DllImport(Lib, EntryPoint = "np_out_select")] static extern void raw_np_out_select(IntPtr p, int index);
        [DllImport(Lib)] static extern unsafe int np_process_ex(IntPtr p, ProcessIo* io);

        public static int np_abi() => raw_np_abi();
        public static IntPtr np_open(string path, string id, byte[] err, int errlen) => PlugMock.IsMockPath(path) ? PlugMock.Open(path, id) : raw_np_open(path, id, err, errlen);
        public static IntPtr np_open_ex(string path, string id, int placement, byte[] err, int errlen) => PlugMock.IsMockPath(path) ? PlugMock.Open(path, id) : raw_np_open_ex(path, id, placement, err, errlen);
        public static void np_close(IntPtr p) { if (PlugMock.IsMockHandle(p)) PlugMock.Close(p); else raw_np_close(p); }
        public static int np_server_available() { try { return raw_np_server_available(); } catch { return 0; } }
        public static int np_placement(IntPtr p) => PlugMock.IsMockHandle(p) ? InProcess : raw_np_placement(p);
        public static int np_status(IntPtr p) => PlugMock.IsMockHandle(p) ? 0 : raw_np_status(p);
        public static int np_server_pid(IntPtr p) => PlugMock.IsMockHandle(p) ? 0 : raw_np_server_pid(p);
        public static int np_status_text(IntPtr p, byte[] buf, int len) => PlugMock.IsMockHandle(p) ? 0 : raw_np_status_text(p, buf, len);
        public static int np_info(IntPtr p, out ClassInfo info) => PlugMock.IsMockHandle(p) ? PlugMock.Info(p, out info) : raw_np_info(p, out info);
        public static int np_activate(IntPtr p, double rate, int maxFrames, int offline, byte[] err, int errlen) => PlugMock.IsMockHandle(p) ? 0 : raw_np_activate(p, rate, maxFrames, offline, err, errlen);
        public static void np_deactivate(IntPtr p) { if (!PlugMock.IsMockHandle(p)) raw_np_deactivate(p); }
        public static int np_channels(IntPtr p, int input) => PlugMock.IsMockHandle(p) ? 2 : raw_np_channels(p, input);
        public static int np_aux_channels(IntPtr p) => PlugMock.IsMockHandle(p) ? 0 : raw_np_aux_channels(p);
        public static int np_param_count(IntPtr p) => PlugMock.IsMockHandle(p) ? PlugMock.ParamCount(p) : raw_np_param_count(p);
        public static int np_param_info_at(IntPtr p, int index, out ParamInfo info) => PlugMock.IsMockHandle(p) ? PlugMock.ParamInfoAt(p, index, out info) : raw_np_param_info_at(p, index, out info);
        public static double np_param_get(IntPtr p, uint id) => PlugMock.IsMockHandle(p) ? PlugMock.ParamGet(p, id) : raw_np_param_get(p, id);
        public static double np_param_plain(IntPtr p, uint id, double value) => PlugMock.IsMockHandle(p) ? value : raw_np_param_plain(p, id, value);
        public static int np_param_text(IntPtr p, uint id, double value, byte[] buf, int len) => PlugMock.IsMockHandle(p) ? PlugMock.ParamText(p, id, value, buf, len) : raw_np_param_text(p, id, value, buf, len);
        public static int np_param_from_text(IntPtr p, uint id, string text, out double value) => PlugMock.IsMockHandle(p) ? PlugMock.ParamFromText(p, id, text, out value) : raw_np_param_from_text(p, id, text, out value);
        public static int np_param_set(IntPtr p, uint id, double value) => PlugMock.IsMockHandle(p) ? PlugMock.ParamSet(p, id, value) : raw_np_param_set(p, id, value);
        public static int np_state_save(IntPtr p, byte[] buf, int cap) => PlugMock.IsMockHandle(p) ? PlugMock.StateSave(p, buf, cap) : raw_np_state_save(p, buf, cap);
        public static int np_state_load(IntPtr p, byte[] buf, int size, byte[] err, int errlen) => PlugMock.IsMockHandle(p) ? PlugMock.StateLoad(p, buf, size) : raw_np_state_load(p, buf, size, err, errlen);
        public static int np_latency(IntPtr p) => PlugMock.IsMockHandle(p) ? PlugMock.Latency(p) : raw_np_latency(p);
        public static int np_tail(IntPtr p) => PlugMock.IsMockHandle(p) ? 0 : raw_np_tail(p);
        public static void np_idle(IntPtr p) { if (!PlugMock.IsMockHandle(p)) raw_np_idle(p); }
        public static int np_poll(IntPtr p) => PlugMock.IsMockHandle(p) ? 0 : raw_np_poll(p);
        public static int np_note_names(IntPtr p, byte[] buf, int cap) => PlugMock.IsMockHandle(p) ? 0 : raw_np_note_names(p, buf, cap);
        public static void np_flush(IntPtr p) { if (!PlugMock.IsMockHandle(p)) raw_np_flush(p); }
        public static void np_reset(IntPtr p) { if (!PlugMock.IsMockHandle(p)) raw_np_reset(p); }
        public static int np_gui_support(IntPtr p, string api) => PlugMock.IsMockHandle(p) ? PlugMock.GuiSupport(p) : raw_np_gui_support(p, api);
        public static int np_out_count(IntPtr p) => PlugMock.IsMockHandle(p) ? 1 : raw_np_out_count(p);
        public static int np_out_info(IntPtr p, int index, byte[] name, int len, out int channels)
        {
            if (PlugMock.IsMockHandle(p)) { channels = 2; if (name != null && len > 0) name[0] = 0; return 0; }
            return raw_np_out_info(p, index, name, len, out channels);
        }
        public static void np_out_select(IntPtr p, int index) { if (!PlugMock.IsMockHandle(p)) raw_np_out_select(p, index); }

        /// <summary>One block. The planar channel arrays are the caller's, already filled (inL/inR: the main input or null, auxL/auxR: the sidechain or null).</summary>
        public static unsafe int Process(IntPtr p, float[] inL, float[] inR, float[] auxL, float[] auxR, float[] outL, float[] outR, int frames,
                                         Event[] events, int nevents, Event[] outEvents, int outCap, out int outCount, double tempo, int playing, double beatPos)
        {
            if (PlugMock.IsMockHandle(p))
                return PlugMock.Process(p, inL, inR, outL, outR, frames, events, nevents, out outCount, tempo, playing, beatPos);
            fixed (float* il = inL, ir = inR, al = auxL, ar = auxR, ol = outL, or = outR)
            fixed (Event* ev = events, oe = outEvents)
            {
                float** ins = stackalloc float*[2];
                float** auxs = stackalloc float*[2];
                float** outs = stackalloc float*[2];
                ins[0] = il; ins[1] = ir;
                auxs[0] = al; auxs[1] = ar;
                outs[0] = ol; outs[1] = or;
                var io = new ProcessIo
                {
                    inp = inL != null ? ins : null, in_ch = inL != null ? 2 : 0,
                    aux = auxL != null ? auxs : null, aux_ch = auxL != null ? 2 : 0,
                    outp = outs, out_ch = 2, frames = frames,
                    events = ev, nevents = nevents,
                    out_events = oe, out_cap = outCap,
                    tempo = tempo, playing = playing, beat_pos = beatPos, tsig_num = 4, tsig_den = 4,
                };
                int rc = np_process_ex(p, &io);
                outCount = io.out_count;
                return rc;
            }
        }
    }
}
