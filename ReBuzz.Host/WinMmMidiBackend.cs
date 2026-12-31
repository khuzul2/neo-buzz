#nullable disable
// Fork (docs/specs/ux-overhaul.md P6, the studio's Windows preview): MIDI for a host without WPF on
// Windows, through WinMM with NAudio, as the WPF app's WindowsMidiBackend (ReBuzz/Midi) opens its
// devices: the same MidiIn and MidiOut calls, in and out ports, short messages and SysEx buffers, and a
// control surface's own port pair for the Session View's MIDI mapping. What the WPF backend adds stays
// there: the MIDI 2 endpoint (Windows MIDI Services) and the WinRT device watcher need Windows 10
// targeting. Hot-plug here is a poll of the device lists every two seconds; no MIDI 2 endpoint.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NAudio.Midi;
using IMidiInput = ReBuzz.Midi.IMidiInput;
using IMidiOutput = ReBuzz.Midi.IMidiOutput;
using ReBuzz.Core.Session;
using ReBuzz.Midi;

namespace ReBuzz.Host
{
    internal sealed class WinMmMidiBackend : IMidiBackend
    {
        readonly Action<int> toCore;
        readonly Action<string> log;
        readonly Func<int> getInputCount;
        readonly Func<int, string> getInputName;
        readonly Func<int> getOutputCount;
        readonly Func<int, string> getOutputName;
        readonly int pollMs;
        readonly object watchLock = new object();
        Timer poll;
        Action<MidiDeviceChange> changed;
        string[] knownInputs = Array.Empty<string>();
        string[] knownOutputs = Array.Empty<string>();
        int scanning;

        /// <param name="toCore">Where inputs' short messages go (the core's MIDI input).</param>
        public WinMmMidiBackend(Action<int> toCore, Action<string> log)
            : this(toCore, log,
                  () => MidiIn.NumberOfDevices, i => MidiIn.DeviceInfo(i).ProductName,
                  () => MidiOut.NumberOfDevices, i => MidiOut.DeviceInfo(i).ProductName,
                  2000)
        {
        }

        internal WinMmMidiBackend(Action<int> toCore, Action<string> log,
            Func<int> inputCount, Func<int, string> inputName,
            Func<int> outputCount, Func<int, string> outputName,
            int pollMs = 2000)
        {
            this.toCore = toCore;
            this.log = log ?? (_ => { });
            getInputCount = inputCount ?? (() => 0);
            getInputName = inputName ?? (_ => null);
            getOutputCount = outputCount ?? (() => 0);
            getOutputName = outputName ?? (_ => null);
            this.pollMs = pollMs;
        }

        /// <summary>Whether WinMM answers (it does on every Windows; false elsewhere).</summary>
        public static bool Available => OperatingSystem.IsWindows();

        public int InputCount => Safe(getInputCount);
        public string InputName(int index) => getInputName(index);
        public int OutputCount => Safe(getOutputCount);
        public string OutputName(int index) => getOutputName(index);

        static int Safe(Func<int> count)
        {
            try { return Math.Max(0, count()); }
            catch (Exception) { return 0; }
        }

        public IMidiInput OpenInput(int index) => OpenInput(index, null);

        public IMidiInput OpenInput(int index, Action<int> received) => new Input(index, received ?? toCore, log);

        public IMidiOutput OpenOutput(int index) => new Output(index);

        public IControllerPort OpenControllerPort(int inputIndex, int outputIndex) => new Port(inputIndex, outputIndex);

        public bool CreateMidi2Endpoint() => false;

        public void ReleaseMidi2() { }

        // ------------------------------------------------------------------ hot-plug

        static string[] ReadSlotNames(int count, Func<int, string> readName)
        {
            if (count <= 0) return Array.Empty<string>();
            var names = new string[count];
            for (int i = 0; i < count; i++) names[i] = Try(() => readName(i));
            return names;
        }

        static Dictionary<string, int> CountByName(string[] names)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var n in names)
            {
                if (string.IsNullOrEmpty(n)) continue;
                counts.TryGetValue(n, out int c);
                counts[n] = c + 1;
            }
            return counts;
        }

        internal static List<MidiDeviceChange> Diff(string[] prevInputs, string[] prevOutputs, string[] nowInputs, string[] nowOutputs)
        {
            var prevInCounts = CountByName(prevInputs);
            var prevOutCounts = CountByName(prevOutputs);
            var nowInCounts = CountByName(nowInputs);
            var nowOutCounts = CountByName(nowOutputs);

            var allNames = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var n in prevInputs.Concat(prevOutputs).Concat(nowInputs).Concat(nowOutputs))
                if (!string.IsNullOrEmpty(n) && seen.Add(n)) allNames.Add(n);

            int ins = nowInputs.Length, outs = nowOutputs.Length;
            var disconnects = new List<MidiDeviceChange>();
            var connects = new List<MidiDeviceChange>();
            foreach (var name in allNames)
            {
                prevInCounts.TryGetValue(name, out int oldIn);
                nowInCounts.TryGetValue(name, out int newIn);
                prevOutCounts.TryGetValue(name, out int oldOut);
                nowOutCounts.TryGetValue(name, out int newOut);

                int removed = Math.Max(Math.Max(0, oldIn - newIn), Math.Max(0, oldOut - newOut));
                int added = Math.Max(Math.Max(0, newIn - oldIn), Math.Max(0, newOut - oldOut));

                for (int i = 0; i < removed; i++)
                    disconnects.Add(new MidiDeviceChange(name, false, ins, outs));
                for (int i = 0; i < added; i++)
                    connects.Add(new MidiDeviceChange(name, true, ins, outs));
            }
            disconnects.AddRange(connects);
            return disconnects;
        }

        static string Try(Func<string> f)
        {
            try { return f(); }
            catch (Exception) { return null; }
        }

        public void StartWatching(Action<MidiDeviceChange> changed)
        {
            Timer old;
            lock (watchLock)
            {
                old = poll;
                this.changed = changed;
                knownInputs = ReadSlotNames(InputCount, InputName);
                knownOutputs = ReadSlotNames(OutputCount, OutputName);
                poll = pollMs > 0 ? new Timer(_ => Rescan(), null, pollMs, pollMs) : null;
            }
            old?.Dispose();
        }

        public void StopWatching()
        {
            Timer old;
            lock (watchLock)
            {
                old = poll;
                poll = null;
                changed = null;
            }
            old?.Dispose();
        }

        internal void Rescan()
        {
            if (Interlocked.CompareExchange(ref scanning, 1, 0) != 0) return;
            try
            {
                Action<MidiDeviceChange> report;
                string[] prevIn, prevOut;
                lock (watchLock)
                {
                    report = changed;
                    if (report == null) return;
                    prevIn = knownInputs;
                    prevOut = knownOutputs;
                }
                var nowIn = ReadSlotNames(InputCount, InputName);
                var nowOut = ReadSlotNames(OutputCount, OutputName);
                var events = Diff(prevIn, prevOut, nowIn, nowOut);
                lock (watchLock)
                {
                    if (changed == null) return;
                    knownInputs = nowIn;
                    knownOutputs = nowOut;
                }
                foreach (var change in events)
                    Report(report, change);
            }
            catch (Exception e)
            {
                log("MIDI devices: " + e.Message);
            }
            finally
            {
                Interlocked.Exchange(ref scanning, 0);
            }
        }

        void Report(Action<MidiDeviceChange> report, MidiDeviceChange change)
        {
            log($"MIDI {change.Name}: {(change.Connected ? "connected" : "gone")}");
            try { report(change); }
            catch (Exception e) { log($"MIDI device {change.Name}: {e.Message}"); }
        }

        // ------------------------------------------------------------------ devices

        sealed class Input : IMidiInput
        {
            readonly Action<string> log;
            MidiIn midiIn;
            readonly Action<int> toCore;

            public string ProductName { get; }

            public Input(int index, Action<int> toCore, Action<string> log)
            {
                this.toCore = toCore;
                this.log = log;
                ProductName = MidiIn.DeviceInfo(index).ProductName;
                try
                {
                    midiIn = new MidiIn(index);
                    midiIn.MessageReceived += OnMessage;
                    midiIn.ErrorReceived += OnError;
                    midiIn.Start();
                }
                catch (Exception e)
                {
                    log($"MIDI in {ProductName}: {e.Message}");
                    Close();
                }
            }

            void OnMessage(object sender, MidiInMessageEventArgs e) => toCore(e.RawMessage);

            void OnError(object sender, MidiInMessageEventArgs e) => log($"MIDI in {ProductName}: bad message 0x{e.RawMessage:X8}");

            public void Close()
            {
                var input = midiIn;
                midiIn = null;
                if (input == null) return;
                try
                {
                    input.Stop();
                    input.MessageReceived -= OnMessage;
                    input.ErrorReceived -= OnError;
                    input.Dispose();
                }
                catch (Exception) { }
            }
        }

        internal sealed class Output : IMidiOutput
        {
            readonly object sendLock = new object();
            readonly Action<int> sendShort;
            readonly Action<byte[]> sendBuffer;
            readonly Action resetAndDispose;
            MidiOut midiOut;
            bool closed;

            public string ProductName { get; }

            public Output(int index)
            {
                ProductName = MidiOut.DeviceInfo(index).ProductName;
                midiOut = new MidiOut(index);
                sendShort = m => midiOut.Send(m);
                sendBuffer = b => midiOut.SendBuffer(b);
                resetAndDispose = () =>
                {
                    var output = midiOut;
                    midiOut = null;
                    if (output == null) return;
                    try { output.Reset(); } catch (Exception) { }
                    output.Dispose();
                };
            }

            internal Output(string productName, Action<int> sendShort, Action<byte[]> sendBuffer, Action dispose)
            {
                ProductName = productName;
                this.sendShort = sendShort ?? (_ => { });
                this.sendBuffer = sendBuffer ?? (_ => { });
                resetAndDispose = dispose ?? (() => { });
            }

            public void Send(int message)
            {
                lock (sendLock)
                {
                    if (closed) return;
                    sendShort(message);
                }
            }

            public void Send(byte[] message)
            {
                if (message == null) return;
                lock (sendLock)
                {
                    if (closed) return;
                    sendBuffer(message);
                }
            }

            public void Dispose()
            {
                lock (sendLock)
                {
                    if (closed) return;
                    closed = true;
                    resetAndDispose();
                }
            }
        }

        /// <summary>A controller's ports, opened for the controller alone.</summary>
        sealed class Port : IControllerPort
        {
            readonly MidiIn input;
            readonly MidiOut output;
            readonly object sendLock = new object();
            bool closed;

            public event Action<int> Received;

            public Port(int inputIndex, int outputIndex)
            {
                output = new MidiOut(outputIndex);
                try
                {
                    input = new MidiIn(inputIndex);
                    input.MessageReceived += (s, e) => Received?.Invoke(e.RawMessage);
                    input.Start();
                }
                catch
                {
                    output.Dispose();
                    input?.Dispose();
                    throw;
                }
            }

            public void Send(int message)
            {
                lock (sendLock)
                {
                    if (!closed) output.Send(message);
                }
            }

            public void Send(byte[] message)
            {
                if (message == null) return;
                lock (sendLock)
                {
                    if (!closed) output.SendBuffer(message);
                }
            }

            public void Dispose()
            {
                lock (sendLock)
                {
                    if (closed) return;
                    closed = true;
                }
                try { input.Stop(); } catch (Exception) { }
                try { input.Dispose(); } catch (Exception) { }
                lock (sendLock)
                {
                    try { output.Dispose(); } catch (Exception) { }
                }
            }
        }
    }
}
