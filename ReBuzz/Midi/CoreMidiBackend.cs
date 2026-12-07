#nullable disable
using ReBuzz.Core.Session;
using ReBuzz.Platform;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace ReBuzz.Midi
{
    /// <summary>
    /// Fork (docs/specs/mac-engine.md M6): macOS MIDI through CoreMIDI (ReBuzz/Platform/CoreMidi.cs).
    ///  - Devices are indexed in a snapshot of CoreMIDI's sources (inputs) and destinations
    ///    (outputs), taken at start and again on each change CoreMIDI reports. So counts and names
    ///    agree between changes, as WinMM's numbering does on Windows. Names are CoreMIDI's display
    ///    names; a second device of the same name is "Name (2)".
    ///  - Hot-plug: each change reports the names that came and went.
    ///  - The MIDI 2 endpoint's place: a virtual destination "NeoBuzz Live", whose messages play as a
    ///    keyboard's do (what Windows' virtual device is for), and a virtual source "NeoBuzz Live",
    ///    offered as an output, so clock out and MIDI out machines reach other apps. They aren't
    ///    offered as an input or as an output to themselves.
    /// </summary>
    internal sealed class CoreMidiBackend : IMidiBackend
    {
        /// <summary>The virtual ports' name, as other apps list them: the app's.</summary>
        public const string VirtualName = Product.Name;

        /// <summary>
        /// Their name before the app was NeoBuzz Live. A MIDI setting saved with it (the MIDI Out List, clock out,
        /// --clock-out) still means them; the settings aren't rewritten. Their unique IDs stay as they were
        /// (CoreMidi.KeepId), so other apps that remember them by ID find them again.
        /// </summary>
        public const string FormerVirtualName = "ReBuzz";

        /// <summary>A saved output name as the ports are named now (<see cref="FormerVirtualName"/> is <see cref="VirtualName"/>).</summary>
        public static string Current(string saved) => saved == FormerVirtualName ? VirtualName : saved;

        readonly Action<int> toCore;
        readonly Action<string> log;
        readonly object scanLock = new object();
        // CR32 (ENG-21): the CoreMIDI client is made the first time the devices are asked for, not when the app starts: a
        // client starts macOS's MIDI server and its network driver, and a launch that uses no MIDI should not make macOS ask
        // to find devices on local networks. Null until then; the virtual ports are made with the client.
        volatile Devices current;
        bool wantVirtual;
        Action<MidiDeviceChange> changed;
        CoreMidi.VirtualDestination virtualIn;
        CoreMidi.VirtualSource virtualOut;

        /// <param name="toCore">Where inputs' short messages go (the core's MIDI input).</param>
        /// <param name="log">Problems, for the log.</param>
        public CoreMidiBackend(Action<int> toCore, Action<string> log)
        {
            this.toCore = toCore;
            this.log = log ?? (_ => { });
        }

        /// <summary>Whether CoreMIDI has been touched yet (the client is made on the first call that needs it).</summary>
        public bool Started => current != null;

        /// <summary>The device snapshot; the first call makes the CoreMIDI client (and the virtual ports, if they were asked for).</summary>
        Devices devices
        {
            get
            {
                var d = current;
                if (d != null) return d;
                lock (scanLock)
                {
                    if (current == null)
                    {
                        if (wantVirtual && virtualIn == null) MakeVirtualPorts();
                        current = Scan();
                    }
                    return current;
                }
            }
        }

        /// <summary>An output: a destination, or our virtual source.</summary>
        sealed record Port(string Name, uint Ref, bool Virtual);

        sealed record Devices(Port[] Inputs, Port[] Outputs);

        Devices Scan()
        {
            var inputs = Unique(CoreMidi.Sources().Where(e => !e.Own).Select(e => new Port(e.Name, e.Ref, false)));
            var outputs = CoreMidi.Destinations().Where(e => !e.Own).Select(e => new Port(e.Name, e.Ref, false)).ToList();
            var source = virtualOut;
            if (source != null && source.Ref != 0) outputs.Add(new Port(VirtualName, source.Ref, true));
            return new Devices(inputs, Unique(outputs));
        }

        static Port[] Unique(IEnumerable<Port> ports)
        {
            var seen = new Dictionary<string, int>();
            var list = new List<Port>();
            foreach (var p in ports)
            {
                seen[p.Name] = seen.TryGetValue(p.Name, out int n) ? n + 1 : 1;
                list.Add(seen[p.Name] == 1 ? p : p with { Name = $"{p.Name} ({seen[p.Name]})" });
            }
            return list.ToArray();
        }

        public int InputCount => devices.Inputs.Length;
        public string InputName(int index) => devices.Inputs[index].Name;
        public int OutputCount => devices.Outputs.Length;
        public string OutputName(int index) => devices.Outputs[index].Name;

        public IMidiInput OpenInput(int index) => OpenInput(index, null);

        public IMidiInput OpenInput(int index, Action<int> received)
        {
            var port = devices.Inputs[index];
            return Logged(port.Name, () => new Input(port.Name, new CoreMidi.Input(port.Ref, received ?? toCore)));
        }

        public IMidiOutput OpenOutput(int index)
        {
            var port = devices.Outputs[index];
            return Logged(port.Name, () => new Output(port.Name, Sender(port), owned: !port.Virtual));
        }

        /// <summary>Opens a device, saying so, or why not (the engine's own log may go nowhere).</summary>
        T Logged<T>(string name, Func<T> open)
        {
            try
            {
                var device = open();
                log($"MIDI {name}: open");
                return device;
            }
            catch (Exception e)
            {
                log($"MIDI {name} didn't open: {e.Message}");
                throw;
            }
        }

        CoreMidi.Sender Sender(Port port)
        {
            if (!port.Virtual) return new CoreMidi.Output(port.Ref);
            return virtualOut ?? throw new InvalidOperationException($"The {VirtualName} virtual source is gone.");
        }

        public IControllerPort OpenControllerPort(int inputIndex, int outputIndex)
        {
            var d = devices;
            var input = d.Inputs[inputIndex];
            var output = d.Outputs[outputIndex];
            return new ControllerPort(input.Ref, Sender(output), owned: !output.Virtual);
        }

        // ------------------------------------------------------------------ hot-plug

        public void StartWatching(Action<MidiDeviceChange> changed)
        {
            this.changed = changed;
            CoreMidi.SetupChanged -= Rescan;
            CoreMidi.SetupChanged += Rescan;
        }

        public void StopWatching()
        {
            CoreMidi.SetupChanged -= Rescan;
            changed = null;
        }

        /// <summary>A new snapshot, and the names that came and went (CoreMIDI's notification thread, or the caller's).</summary>
        void Rescan()
        {
            try
            {
                lock (scanLock)
                {
                    var before = current;
                    if (before == null) return;          // nothing was asked for yet: there is no client to rescan
                    var after = Scan();
                    current = after;
                    var report = changed;
                    if (report == null) return;
                    var was = Names(before);
                    var now = Names(after);
                    foreach (var name in now.Where(n => !was.Contains(n)))
                        Report(report, new MidiDeviceChange(name, true, after.Inputs.Length, after.Outputs.Length));
                    foreach (var name in was.Where(n => !now.Contains(n)))
                        Report(report, new MidiDeviceChange(name, false, after.Inputs.Length, after.Outputs.Length));
                }
            }
            catch (Exception e)
            {
                log("MIDI devices: " + e.Message);
            }
        }

        void Report(Action<MidiDeviceChange> report, MidiDeviceChange change)
        {
            log($"MIDI {change.Name}: {(change.Connected ? "connected" : "gone")}");
            try
            {
                report(change);
            }
            catch (Exception e)
            {
                log($"MIDI device {change.Name}: {e.Message}");
            }
        }

        static HashSet<string> Names(Devices d) => new HashSet<string>(d.Inputs.Select(p => p.Name).Concat(d.Outputs.Select(p => p.Name)));

        // ------------------------------------------------------------------ the virtual endpoints

        /// <summary>
        /// The virtual ports are wanted: they are made with the CoreMIDI client, the first time the devices are asked for
        /// (the MIDI page, a saved device or clock out, a controller), not here at launch.
        /// </summary>
        public bool CreateMidi2Endpoint()
        {
            wantVirtual = true;
            if (current == null) return true;
            lock (scanLock)
            {
                if (virtualIn == null && !MakeVirtualPorts()) return false;
            }
            Rescan();                // the virtual source is an output now
            return true;
        }

        bool MakeVirtualPorts()
        {
            try
            {
                virtualIn = new CoreMidi.VirtualDestination(VirtualName, toCore);
                virtualOut = new CoreMidi.VirtualSource(VirtualName);
                return true;
            }
            catch (Exception e)
            {
                log($"The {VirtualName} virtual MIDI ports didn't open: " + e.Message);
                DisposeVirtualPorts();
                return false;
            }
        }

        void DisposeVirtualPorts()
        {
            var source = virtualOut;
            virtualOut = null;
            source?.Dispose();
            virtualIn?.Dispose();
            virtualIn = null;
        }

        public void ReleaseMidi2()
        {
            wantVirtual = false;
            DisposeVirtualPorts();
            Rescan();                // nothing if CoreMIDI was never touched
        }

        // ------------------------------------------------------------------ the devices

        sealed class Input : IMidiInput
        {
            CoreMidi.Input port;

            public Input(string name, CoreMidi.Input port)
            {
                ProductName = name;
                this.port = port;
            }

            public string ProductName { get; }

            public void Close()
            {
                Interlocked.Exchange(ref port, null)?.Dispose();
            }
        }

        sealed class Output : IMidiOutput
        {
            CoreMidi.Sender sender;
            readonly bool owned;

            /// <param name="owned">The sender is this output's (not the shared virtual source).</param>
            public Output(string name, CoreMidi.Sender sender, bool owned)
            {
                ProductName = name;
                this.sender = sender;
                this.owned = owned;
            }

            public string ProductName { get; }

            public void Send(int message) => sender?.Send(message);
            public void Send(byte[] message) => sender?.Send(message);

            /// <summary>Notes off first, as WinMM's reset does on Windows.</summary>
            public void Dispose()
            {
                var s = Interlocked.Exchange(ref sender, null);
                if (s == null) return;
                try { s.Reset(); } catch (Exception) { }
                if (owned) s.Dispose();
            }
        }

        /// <summary>A control surface's own input and output.</summary>
        sealed class ControllerPort : IControllerPort
        {
            readonly CoreMidi.Input input;
            readonly CoreMidi.Sender output;
            readonly bool owned;

            public event Action<int> Received;

            public ControllerPort(uint source, CoreMidi.Sender output, bool owned)
            {
                this.output = output;
                this.owned = owned;
                try
                {
                    input = new CoreMidi.Input(source, m => Received?.Invoke(m));
                }
                catch
                {
                    if (owned) output.Dispose();
                    throw;
                }
            }

            public void Send(int message) => output.Send(message);
            public void Send(byte[] message) => output.Send(message);

            public void Dispose()
            {
                try { input.Dispose(); } catch (Exception) { }
                if (owned) try { output.Dispose(); } catch (Exception) { }
            }
        }
    }
}
