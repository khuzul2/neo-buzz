// Fork (docs/specs/ui-gallery.md): the UI gallery, Preferences, every page. A part of GalleryTests: the harness and the test methods that call
// these shots, in their order, are in GalleryTests.cs.

using System.IO;
using System.Linq;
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
        /// <summary>A shot of a window: mac-<paramref name="id"/>.png.</summary>
        /// <summary>Preferences ▸ Plug-ins over a plug-in library written for the picture (a data folder of its own; nothing is scanned).</summary>
        static void PluginsGallery(PreferencesWindow prefs, string id, bool withBlocked, string what, string how)
        {
            string data = TestTemp.Path("gallery-plugin-data-" + Environment.ProcessId);
            string vst3 = Path.Combine(TestTemp.Path("gallery-plugins-" + Environment.ProcessId), "VST3");
            string clap = Path.Combine(TestTemp.Path("gallery-plugins-" + Environment.ProcessId), "CLAP");
            Directory.CreateDirectory(data);
            Directory.CreateDirectory(vst3);
            Directory.CreateDirectory(clap);
            string[] keep = { "NEOBUZZ_PLUGIN_DIR", "NEOBUZZ_PLUGIN_STANDARD", "NEOBUZZ_PLUGIN_PATH" };
            var old = keep.Select(Environment.GetEnvironmentVariable).ToArray();
            try
            {
                Environment.SetEnvironmentVariable("NEOBUZZ_PLUGIN_DIR", data);
                Environment.SetEnvironmentVariable("NEOBUZZ_PLUGIN_STANDARD", "0");
                Environment.SetEnvironmentVariable("NEOBUZZ_PLUGIN_PATH", vst3);
                File.WriteAllLines(Path.Combine(data, "folders.txt"), new[] { clap });
                string Entry(string format, string name, string vendor, bool instrument, string module) =>
                    $"{{\"Format\":\"{format}\",\"Path\":{System.Text.Json.JsonSerializer.Serialize(module)},\"Id\":\"{name}\",\"Name\":\"{name}\",\"Vendor\":\"{vendor}\",\"Instrument\":{(instrument ? "true" : "false")},\"Display\":\"{vendor}/{name} ({format.ToUpperInvariant()})\",\"Problem\":\"\"}}";
                string m1 = Path.Combine(vst3, "Wavetable Synth.vst3"), m2 = Path.Combine(vst3, "Plate Reverb.vst3"), m3 = Path.Combine(clap, "Tape Delay.clap");
                string modules = string.Join(",", new[]
                {
                    $"{{\"Path\":{System.Text.Json.JsonSerializer.Serialize(m1)},\"Size\":1,\"Modified\":1,\"Classes\":[{Entry("vst3", "Wavetable Synth", "Example Audio", true, m1)}]}}",
                    $"{{\"Path\":{System.Text.Json.JsonSerializer.Serialize(m2)},\"Size\":1,\"Modified\":1,\"Classes\":[{Entry("vst3", "Plate Reverb", "Example Audio", false, m2)}]}}",
                    $"{{\"Path\":{System.Text.Json.JsonSerializer.Serialize(m3)},\"Size\":1,\"Modified\":1,\"Classes\":[{Entry("clap", "Tape Delay", "Example Audio", false, m3)}]}}",
                });
                string blocked = withBlocked
                    ? $"{{\"Path\":{System.Text.Json.JsonSerializer.Serialize(Path.Combine(vst3, "Unstable Chorus.vst3"))},\"Size\":1,\"Modified\":1,\"Reason\":\"crashed while scanning (exit code 139)\",\"When\":\"\"}}," +
                      $"{{\"Path\":{System.Text.Json.JsonSerializer.Serialize(Path.Combine(clap, "Needs A Licence.clap"))},\"Size\":1,\"Modified\":1,\"Reason\":\"does not load: the licence file is missing\",\"When\":\"\"}}"
                    : "";
                File.WriteAllText(Path.Combine(data, "library.json"), $"{{\"Format\":1,\"Modules\":[{modules}],\"Blocked\":[{blocked}]}}");
                NeoBuzz.Plug.PlugLibrary.Reload();
                prefs.ShowPage("Plug-ins");
                prefs.Page<PluginsPage>().Show();
                Settle();
                Shot(prefs, id, what, how, notes: "The library and its folders are written for the picture; the plug-ins are not real ones.");
            }
            finally
            {
                for (int i = 0; i < keep.Length; i++) Environment.SetEnvironmentVariable(keep[i], old[i]);
                NeoBuzz.Plug.PlugLibrary.Reload();
                prefs.Page<PluginsPage>().Show();
            }
        }

        static void PreferencesShots()
        {
            // Preferences, every page.
            AudioPage.OutputSource = () => new[] { "PortAudio: MacBook Pro Speakers (Core Audio)", "PortAudio: External Headphones (Core Audio)", "PortAudio: Studio Display Speakers (Core Audio)" };
            AudioPage.InputSource = () => new[] { "PortAudio: MacBook Pro Microphone (Core Audio)" };
            AudioPage.ReopenHook = _ => { };
            const string Devices = "Device lists injected (headless has no audio devices; on a Mac PortAudio lists CoreAudio's).";
            // MM2: the Controllers page lists the MIDI inputs: three scripted ones (the clip-grid controller and the keyboard are matched by their port names), a few messages heard.
            ReBuzz.Midi.MidiEngine.SimulatedInputs = new[] { "APC40 mkII", "MPK225 Port 1", "Faders" };
            var controllersMm = Core.MidiMapping;
            controllersMm.OnMidiThread(new ReBuzz.Midi.MidiDevice(1, "APC40 mkII"), 0xB0 | (7 << 8) | (96 << 16));
            controllersMm.OnMidiThread(new ReBuzz.Midi.MidiDevice(2, "MPK225 Port 1"), 0x90 | (60 << 8) | (88 << 16));
            controllersMm.OnMidiThread(new ReBuzz.Midi.MidiDevice(3, "Faders"), 0xB0 | (21 << 8) | (40 << 16));
            controllersMm.SetControllerTakeover("Faders", ReBuzz.Midi.Mapping.Takeover.Jump);
            controllersMm.SetControllerProfile("Faders", "none");
            var prefs = PreferencesWindow.Open(Studio.Host, PreferencesWindow.AudioPageName);
            Settle();
            string[] pages = prefs.Pages.Select(p => p.Title).ToArray();
            int n = 0;
            foreach (var page in pages)
            {
                string id = $"{300 + n * 2:000}-prefs-{page.ToLowerInvariant()}";
                int k = n++;
                Try(id, () =>
                {
                    prefs.ShowPage(page);
                    Settle();
                    Shot(prefs, id, $"Preferences ▸ {page} (a window of its own; changes apply as they are made).",
                        page == "Agent" ? $"{Product.Name} ▸ Preferences… (⌘,) ▸ Agent; or Window ▸ Agent connection… (⇧⌘A)." : $"{Product.Name} ▸ Preferences… (⌘,) ▸ {page}.",
                        notes: page == "Audio" ? Devices : null);
                    var scroll = prefs.Selected as ScrollViewer;
                    if (scroll != null && scroll.Extent.Height > scroll.Viewport.Height + 4)
                    {
                        scroll.Offset = new Vector(0, scroll.Extent.Height);
                        Settle();
                        string more = $"{300 + k * 2 + 1:000}-prefs-{page.ToLowerInvariant()}-scrolled";
                        Shot(prefs, more, $"Preferences ▸ {page}, scrolled to its end.", $"{Product.Name} ▸ Preferences… ▸ {page}, scrolled.", notes: page == "Audio" ? Devices : null);
                        scroll.Offset = default;
                    }
                });
            }
            ReBuzz.Midi.MidiEngine.SimulatedInputs = null;
            controllersMm.Edit((c, sg) => c.Devices.Clear());
            Try("304-prefs-autowarp", () =>
            {
                prefs.ShowPage("Audio");
                Settle();
                var audio = prefs.Page<AudioPage>();
                if (prefs.Selected is ScrollViewer sv && sv.Content is Visual content)
                {
                    var at = audio.AutoWarpButtons[0].TranslatePoint(new Point(0, 0), content);
                    if (at != null) sv.Offset = new Vector(0, System.Math.Max(0, at.Value.Y - 260));
                }
                Settle();
                Shot(prefs, "304-prefs-autowarp", "Preferences ▸ Audio ▸ Warping (AW5): what a long file gets on import (Off, Follow the beat, To grid) and the defaults To grid starts from; any clip can be auto-warped later from its right-click menu.", $"{Product.Name} ▸ Preferences… (⌘,) ▸ Audio ▸ Warping.", notes: Devices);
            });
            Try("320-prefs-agent-on", () =>
            {
                prefs.ShowPage("Agent");
                var agent = prefs.Page<AgentPage>();
                agent.AllowBox.IsChecked = true;
                Wait(300);
                Shot(prefs, "320-prefs-agent-on", "Preferences ▸ Agent with agents allowed: the listening state, Connect Desktop App and Connect Terminal Agents, and the same as lines to paste with the token, Copy and New token.",
                    "Window ▸ Agent connection… (⇧⌘A), then Allow agents.", notes: "The token is this test run's throwaway one.");
                agent.AllowBox.IsChecked = false;
                Settle();
            });
            Try("321-prefs-safety-question", () =>
            {
                prefs.ShowPage("Safety");
                var audio = prefs.Page<SafetyPage>();
                DialogOnOpen(prefs, () => audio.LimiterBox.IsChecked = false, "321-prefs-safety-question", "The safety question before the limiter goes off (Preferences ▸ Safety): Turn Off or Keep On, Keep On on Return and Escape.",
                    "Preferences ▸ Safety: untick Safety limiter.", notes: Devices);
                Settle();
            });
            Try("322-prefs-restart-note", () =>
            {
                // An agent sets the render threads (a restart-required setting): the open window shows it at once, with the notice bar above the pages.
                prefs.ShowPage("Audio");
                var threads = prefs.Model.Entry("audio.AudioThreads");
                string was = ReBuzz.Agent.App.SettingsService.Get(threads);
                ReBuzz.Agent.App.SettingsService.Apply(prefs.Model.App, threads, was == "2" ? "3" : "2", ReBuzz.Agent.App.SettingsService.AgentSource);
                Settle();
                Shot(prefs, "322-prefs-restart-note", "Preferences ▸ Audio after an agent changed the render threads (P3f): the page shows the new value at once, and a bar above the pages says that the change waits for a restart, with Restart Now and Later. The change is in settings_history as Agent.",
                    "Ask the agent to change a setting (settings_set) while Preferences is open.", notes: Devices);
                ReBuzz.Agent.App.SettingsService.Apply(prefs.Model.App, threads, was, ReBuzz.Agent.App.SettingsService.AgentSource);
                Settle();
            });
            Try("326-prefs-audio-streaming", () =>
            {
                // NA1b: the Disk streaming section (the last on the Audio page), with a cache of two files made for the picture in a folder of its own.
                string folder = AudioCache.DataFolder;
                string temp = Path.Combine(Path.GetTempPath(), "neobuzz-gallery-cache-" + Environment.ProcessId);
                try
                {
                    Directory.CreateDirectory(temp);
                    AudioCache.DataFolder = temp;
                    File.WriteAllBytes(Path.Combine(temp, "0123456789abcdef.nbdc"), new byte[5 * 1024 * 1024]);
                    File.WriteAllBytes(Path.Combine(temp, "fedcba9876543210.nbdc"), new byte[3 * 1024 * 1024]);
                    prefs.ShowPage("Audio");
                    prefs.Page<AudioPage>().ShowCache();
                    Settle();
                    if (prefs.Selected is ScrollViewer scroll)
                    {
                        scroll.Offset = new Vector(0, scroll.Extent.Height);
                        Settle();
                    }
                    Shot(prefs, "326-prefs-audio-streaming", "Preferences ▸ Audio ▸ Disk streaming (NA1b): the audio cache's size and files with Clear, the length from which audio streams, and the cache size limit.",
                        $"{Product.Name} ▸ Preferences… ▸ Audio, scrolled to Disk streaming.", notes: "The two cache files are made for the picture (8 MB of nothing) in a folder of their own; the device lists are as in the other Audio shots. " + Devices);
                }
                finally
                {
                    AudioCache.DataFolder = folder;
                    try { Directory.Delete(temp, true); } catch (IOException) { }
                    prefs.Page<AudioPage>().ShowCache();
                    Settle();
                }
            });
            Try("323-prefs-restore-question", () =>
            {
                prefs.ShowPage("Advanced");
                DialogOnOpen(prefs, () => _ = prefs.RestoreDefaults(), "323-prefs-restore-question", "Restore Defaults on the Advanced page (P3f): it asks first, since the engine flags change how audio is made; Cancel on Return and Escape.",
                    "Preferences ▸ Advanced ▸ Restore Defaults.");
                Settle();
            });
            // H1b (plugin-host.md): Preferences ▸ Plug-ins, with a library written for the picture: no plug-in of anyone's is scanned.
            Try("324-prefs-plugins", () => PluginsGallery(prefs, "324-prefs-plugins", withBlocked: false,
                "Preferences ▸ Plug-ins (H1b): the folders the plug-in host scans (standard ones, and the ones added here with Remove), Rescan and Rescan everything, and what was found.",
                "Preferences ▸ Plug-ins."));
            Try("325-prefs-plugins-blocked", () => PluginsGallery(prefs, "325-prefs-plugins-blocked", withBlocked: true,
                "Preferences ▸ Plug-ins with two blocked plug-ins: each with the reason the scan gave (a crash, a missing dependency) and its Unblock button; Unblock all below.",
                "Preferences ▸ Plug-ins, after a scan met plug-ins that crashed or would not load."));
            prefs.Close();
            Settle();
        }
    }
}
