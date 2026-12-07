// Fork (CR32, AUD2 ENG-21): a launch that uses no MIDI never asks the MIDI system for anything. On a Mac the first CoreMIDI client starts
// the MIDI server and its network driver, and macOS asked "Allow ... to find devices on local networks?" over the window. The devices,
// and the virtual ports with them, are asked for the first time something needs them: a saved device, the MIDI page, a controller.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Headless.NUnit;
using ReBuzz.Core;
using ReBuzz.Core.Session;
using ReBuzz.Midi;
using ReBuzz.Platform;

namespace ReBuzz.Studio.Tests
{
    public class MidiDeferralTests
    {
        static ReBuzzCore Core => Studio.Host.Core;

        /// <summary>A backend that counts every question about the devices.</summary>
        sealed class Counting : IMidiBackend
        {
            public int Asked, Virtual;
            public int InputCount { get { Asked++; return 1; } }
            public string InputName(int index) { Asked++; return "Keys"; }
            public int OutputCount { get { Asked++; return 1; } }
            public string OutputName(int index) { Asked++; return "Synth"; }
            public IMidiInput OpenInput(int index) { Asked++; throw new NotSupportedException(); }
            public IMidiOutput OpenOutput(int index) { Asked++; throw new NotSupportedException(); }
            public IControllerPort OpenControllerPort(int inputIndex, int outputIndex) { Asked++; throw new NotSupportedException(); }
            public void StartWatching(Action<MidiDeviceChange> changed) { }
            public void StopWatching() { }
            public bool CreateMidi2Endpoint() { Virtual++; return true; }
            public void ReleaseMidi2() { }
        }

        [AvaloniaTest]
        public void ALaunchWithNoMidiSettingsNeverAsksForTheDevices()
        {
            var registry = Studio.Host.Registry;
            var backend = new Counting();
            var saved = ReBuzzCore.DefaultMidiBackend;
            ReBuzzCore.DefaultMidiBackend = c => backend;
            var midi = new MidiEngine(Core, registry);
            ReBuzzCore.DefaultMidiBackend = saved;

            midi.SetMidiInputDevices(registry.ReadDictionary("MIDI In List").Keys.ToDictionary(k => k, k => 0));
            midi.SetMidiOutputDevices(registry.ReadDictionary("MIDI Out List").Keys.ToDictionary(k => k, k => 0));

            // What ReBuzzCore does at start (EngineHost.StartMidiAndSync's own part is covered by the Mac gallery's shots).
            midi.CreateMidi2Endpoint();
            midi.OpenMidiInDevices();
            midi.OpenMidiOutDevices();
            Assert.That(backend.Asked, Is.EqualTo(0), "no question about the devices, so no CoreMIDI client");

            // A saved device is a reason to ask.
            midi.SetMidiInputDevices(new Dictionary<string, int> { ["Keys"] = 1 });
            try { midi.OpenMidiInDevices(); } catch (NotSupportedException) { }
            Assert.That(backend.Asked, Is.GreaterThan(0), "a switched-on device is looked for");
            midi.SetMidiInputDevices(new Dictionary<string, int> { ["Keys"] = 0 });
        }

        [Test]
        public void TheCoreMidiBackendMakesNoClientUntilTheDevicesAreAskedFor()
        {
            var backend = new CoreMidiBackend(_ => { }, _ => { });
            backend.StartWatching(_ => { });
            Assert.That(backend.CreateMidi2Endpoint(), Is.True, "the virtual ports are wanted, and made with the client");
            Assert.That(backend.Started, Is.False, "nothing was asked of CoreMIDI at start");
            backend.ReleaseMidi2();
            backend.StopWatching();
            Assert.That(backend.Started, Is.False, "closing the app doesn't start it either");

            if (!CoreMidi.Available) return;        // the rest needs a Mac
            backend = new CoreMidiBackend(_ => { }, _ => { });
            backend.CreateMidi2Endpoint();
            _ = backend.InputCount;
            Assert.That(backend.Started, Is.True, "asking for the devices starts it");
            Assert.That(Enumerable.Range(0, backend.OutputCount).Select(backend.OutputName), Does.Contain(CoreMidiBackend.VirtualName), "with the virtual ports");
            backend.ReleaseMidi2();
        }
    }
}
