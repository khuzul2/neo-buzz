#nullable disable
// In-process test/mock plug-in support for "mock://..." module paths (e.g. "mock://params=100;lat=64;inst=1").
// Zero cost on real VST3/CLAP handles (sentinel pointer tag check only), and zero allocations on the audio thread,
// allowing headless Studio/Session tests on any platform to exercise >64-parameter enumeration, live editing of
// parameter #80, slot remapping (Slot 1..64), beatPos synchronization, Gate-contention dry-delay continuity, and
// full .nbl song save/load round-trips through the real NeoPlugMachine and PlugCore.

using System;
using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Threading;

namespace NeoBuzz.Plug
{
    internal sealed class PlugMockInstance
    {
        public int Format = PlugNative.FormatClap;
        public bool IsInstrument = true;
        public string Id = "mock.plugin";
        public string Name = "Mock Plug";
        public string Vendor = "Tests";
        public int ParamCount = 100;
        public int Latency;
        public int GuiSupport;
        public bool InitDiff;
        public double[] Values;
        public double[] Defaults;
        public double LastBeatPos = -1;
        public double LastTempo;
        public int LastPlaying;
        public int ProcessCalls;
        public int ActiveNotes;
        public int LastNoteChannel = -1;
        public int LastNoteKey = -1;
        public volatile bool GuiNoteActive;
        public double Phase;
    }

    internal static class PlugMock
    {
        public const long Tag = 0x7A5E_0000L;
        public const long TagMask = ~0x3FL;
        const int MaxInstances = 64;

        static readonly object gate = new();
        static readonly PlugMockInstance[] instances = new PlugMockInstance[MaxInstances];
        static volatile bool anyOpen;

        public static bool IsMockPath(string path) =>
            path != null && path.StartsWith("mock://", StringComparison.OrdinalIgnoreCase);

        public static bool IsMockHandle(IntPtr p) =>
            anyOpen && (((long)p & TagMask) == Tag);

        static PlugMockInstance Get(IntPtr p)
        {
            long idx = (long)p & 0x3FL;
            return (ulong)idx < MaxInstances ? instances[idx] : null;
        }

        public static PlugMockInstance InstanceOf(IntPtr p) => Get(p);

        public static IntPtr Open(string path, string id)
        {
            var inst = Parse(path, id);
            lock (gate)
            {
                for (int i = 1; i < MaxInstances; i++)
                {
                    if (instances[i] == null)
                    {
                        instances[i] = inst;
                        anyOpen = true;
                        return new IntPtr(Tag | i);
                    }
                }
            }
            return IntPtr.Zero;
        }

        public static void Close(IntPtr p)
        {
            long idx = (long)p & 0x3FL;
            if ((ulong)idx >= MaxInstances) return;
            lock (gate)
            {
                instances[idx] = null;
                bool live = false;
                for (int i = 1; i < MaxInstances; i++) if (instances[i] != null) { live = true; break; }
                anyOpen = live;
            }
        }

        static PlugMockInstance Parse(string path, string id)
        {
            var inst = new PlugMockInstance { Id = string.IsNullOrEmpty(id) ? "mock.plugin" : id };
            string spec = path.Substring("mock://".Length);
            foreach (var part in spec.Split(new[] { ';', '&', '/' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                string k = part.Substring(0, eq).Trim().ToLowerInvariant();
                string v = part.Substring(eq + 1).Trim();
                switch (k)
                {
                    case "params": if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pc)) inst.ParamCount = Math.Clamp(pc, 1, 2048); break;
                    case "lat":
                    case "latency": if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int lat)) inst.Latency = Math.Max(0, lat); break;
                    case "inst": inst.IsInstrument = v != "0" && !v.Equals("false", StringComparison.OrdinalIgnoreCase); break;
                    case "gui": if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int g)) inst.GuiSupport = g; break;
                    case "initdiff": inst.InitDiff = v != "0" && !v.Equals("false", StringComparison.OrdinalIgnoreCase); break;
                    case "name": inst.Name = v.Replace('_', ' '); break;
                    case "vendor": inst.Vendor = v.Replace('_', ' '); break;
                    case "format": inst.Format = v.Equals("vst3", StringComparison.OrdinalIgnoreCase) ? PlugNative.FormatVst3 : PlugNative.FormatClap; break;
                }
            }
            inst.Values = new double[inst.ParamCount];
            inst.Defaults = new double[inst.ParamCount];
            for (int i = 0; i < inst.ParamCount; i++)
            {
                double d = Math.Round(((i % 10) + 1) * 0.05, 3);
                inst.Defaults[i] = d;
                inst.Values[i] = d;
            }
            if (inst.InitDiff && inst.ParamCount > 0)
            {
                // Simulates VST3 instruments where defaultNormalizedValue is 0.0 (muted) while the live init patch sets Output Gain = 0.8.
                inst.Defaults[0] = 0.0;
                inst.Values[0] = 0.8;
            }
            return inst;
        }

        static byte[] FixedUtf8(string s, int len)
        {
            var b = new byte[len];
            if (!string.IsNullOrEmpty(s))
            {
                var src = Encoding.UTF8.GetBytes(s);
                Array.Copy(src, b, Math.Min(src.Length, len - 1));
            }
            return b;
        }

        public static int Info(IntPtr p, out PlugNative.ClassInfo info)
        {
            var inst = Get(p);
            if (inst == null) { info = default; return -1; }
            info = new PlugNative.ClassInfo
            {
                format = inst.Format,
                is_instrument = inst.IsInstrument ? 1 : 0,
                id = FixedUtf8(inst.Id, 128),
                name = FixedUtf8(inst.Name, 128),
                vendor = FixedUtf8(inst.Vendor, 128),
                version = FixedUtf8("1.0", 64),
                category = FixedUtf8(inst.IsInstrument ? "Instrument" : "Effect", 192),
            };
            return 0;
        }

        public static int ParamCount(IntPtr p) => Get(p)?.ParamCount ?? 0;

        public static uint ParamIdOf(int index) => (uint)(1000 + index);

        public static int IndexOfId(PlugMockInstance inst, uint id)
        {
            int idx = (int)id - 1000;
            return inst != null && idx >= 0 && idx < inst.ParamCount ? idx : -1;
        }

        public static int ParamInfoAt(IntPtr p, int index, out PlugNative.ParamInfo info)
        {
            var inst = Get(p);
            if (inst == null || index < 0 || index >= inst.ParamCount) { info = default; return -1; }
            string group = index < 32 ? "Oscillator" : index < 64 ? "Filter" : "Modulation";
            string pName = $"Param {index + 1}";
            info = new PlugNative.ParamInfo
            {
                id = ParamIdOf(index),
                flags = PlugNative.ParamAutomatable,
                steps = 0,
                min = 0.0,
                max = 1.0,
                def = inst.Defaults[index],
                name = FixedUtf8(pName, 128),
                units = FixedUtf8("%", 32),
                module = FixedUtf8(group, 128),
            };
            return 0;
        }

        public static double ParamGet(IntPtr p, uint id)
        {
            var inst = Get(p);
            int idx = IndexOfId(inst, id);
            return idx >= 0 ? Volatile.Read(ref inst.Values[idx]) : 0.0;
        }

        public static int ParamSet(IntPtr p, uint id, double value)
        {
            var inst = Get(p);
            int idx = IndexOfId(inst, id);
            if (idx < 0) return -1;
            Volatile.Write(ref inst.Values[idx], Math.Clamp(value, 0.0, 1.0));
            return 0;
        }

        public static int ParamText(IntPtr p, uint id, double value, byte[] buf, int len)
        {
            var inst = Get(p);
            if (IndexOfId(inst, id) < 0 || buf == null || len <= 1) return -1;
            string s = (Math.Clamp(value, 0.0, 1.0) * 100.0).ToString("0.0", CultureInfo.InvariantCulture) + "%";
            int n = Encoding.UTF8.GetBytes(s, 0, s.Length, buf, 0);
            buf[Math.Min(n, len - 1)] = 0;
            return n;
        }

        public static int ParamFromText(IntPtr p, uint id, string text, out double value)
        {
            value = 0;
            var inst = Get(p);
            if (IndexOfId(inst, id) < 0 || string.IsNullOrWhiteSpace(text)) return -1;
            string t = text.Trim().TrimEnd('%').Trim();
            if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) return -1;
            value = Math.Clamp(v > 1.0 ? v / 100.0 : v, 0.0, 1.0);
            return 0;
        }

        public static int StateSave(IntPtr p, byte[] buf, int cap)
        {
            var inst = Get(p);
            if (inst == null) return -1;
            int need = 8 + inst.ParamCount * 8;
            if (buf == null || cap == 0) return need;
            if (cap < need) return -1;
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0, 4), 0x4D4F434B); // 'MOCK'
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(4, 4), inst.ParamCount);
            for (int i = 0; i < inst.ParamCount; i++)
                BinaryPrimitives.WriteDoubleLittleEndian(buf.AsSpan(8 + i * 8, 8), Volatile.Read(ref inst.Values[i]));
            return need;
        }

        public static int StateLoad(IntPtr p, byte[] buf, int size)
        {
            var inst = Get(p);
            if (inst == null || buf == null || size < 8) return -1;
            if (BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(0, 4)) != 0x4D4F434B) return -1;
            int count = BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(4, 4));
            int n = Math.Min(inst.ParamCount, Math.Min(count, (size - 8) / 8));
            for (int i = 0; i < n; i++)
                Volatile.Write(ref inst.Values[i], Math.Clamp(BinaryPrimitives.ReadDoubleLittleEndian(buf.AsSpan(8 + i * 8, 8)), 0.0, 1.0));
            return 0;
        }

        public static int Latency(IntPtr p) => Get(p)?.Latency ?? 0;

        public static int GuiSupport(IntPtr p) => Get(p)?.GuiSupport ?? 0;

        public static double LastBeatPosOf(IntPtr p) => Get(p)?.LastBeatPos ?? double.NaN;

        public static int Process(IntPtr p, float[] inL, float[] inR, float[] outL, float[] outR, int frames,
                                  PlugNative.Event[] events, int nevents, out int outCount, double tempo, int playing, double beatPos)
        {
            outCount = 0;
            var inst = Get(p);
            if (inst == null) return -1;
            inst.LastTempo = tempo;
            inst.LastPlaying = playing;
            inst.LastBeatPos = beatPos;
            inst.ProcessCalls++;
            for (int i = 0; i < nevents; i++)
            {
                switch (events[i].type)
                {
                    case PlugNative.EvParam:
                    {
                        int idx = IndexOfId(inst, events[i].param_id);
                        if (idx >= 0) Volatile.Write(ref inst.Values[idx], Math.Clamp(events[i].value, 0.0, 1.0));
                        break;
                    }
                    case PlugNative.EvNoteOn:
                        inst.ActiveNotes++;
                        inst.LastNoteChannel = events[i].channel;
                        inst.LastNoteKey = events[i].key;
                        break;
                    case PlugNative.EvNoteOff:
                        if (inst.ActiveNotes > 0) inst.ActiveNotes--;
                        break;
                    case PlugNative.EvAllNotesOff:
                        inst.ActiveNotes = 0;
                        break;
                }
            }
            float gain = inst.ParamCount > 0 ? (float)Volatile.Read(ref inst.Values[0]) : 1f;
            if (inL != null && inR != null)
            {
                for (int i = 0; i < frames; i++)
                {
                    outL[i] = inL[i] * gain;
                    outR[i] = inR[i] * gain;
                }
                return gain > 0f ? 1 : 0;
            }
            if (inst.IsInstrument && (inst.ActiveNotes > 0 || inst.GuiNoteActive) && gain > 0f)
            {
                const double step = 2.0 * Math.PI * 220.0 / 48000.0;
                double ph = inst.Phase;
                for (int i = 0; i < frames; i++)
                {
                    float s = (float)Math.Sin(ph) * 0.25f * gain;
                    outL[i] = s;
                    outR[i] = s;
                    ph += step;
                }
                inst.Phase = ph;
                return 1;
            }
            Array.Clear(outL, 0, frames);
            Array.Clear(outR, 0, frames);
            return 0;
        }
    }
}
