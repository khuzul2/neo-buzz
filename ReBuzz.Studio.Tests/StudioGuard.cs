// Fork (AUD2 CR12, AGT-19 and ENG-14): after every test, the shared engine is as a new song leaves it. A test that replaced the song
// (the gallery song, a loaded file), turned looping on, changed the tempo or the master volume, or left a work manager listening, starts
// the next test from that, and the failure shows in a test that did nothing wrong. The guard names the leaker.
//
// It is not an NUnit test action: Avalonia.Headless.NUnit (12.1.4) builds an [AvaloniaTest]'s commands in a way that skips them. It runs
// when the next test first asks for the engine (Studio.Host), for the test before it, and at the end of the run (StudioGuardEnd), for
// the last one. It puts the state back (so one leak is one finding), stops the work managers the tests made (Studio.Own), and the run
// fails at the end with every leaking test's name and what it left.

using System.Collections.Generic;
using ReBuzz.Core;

namespace ReBuzz.Studio.Tests
{
    internal static class StudioGuard
    {
        /// <summary>What <paramref name="test"/> left changed in the engine, as findings; the engine put back and the tests' work managers stopped.</summary>
        public static List<string> Check(ReBuzzCore core, string test)
        {
            var left = new List<string>();
            int owned = Studio.ReleaseManagers();
            int listeners = Studio.Listeners(core);
            if (listeners != Studio.BaselineListeners)
                left.Add($"{listeners - Studio.BaselineListeners} work manager(s) still listening to PrebuildWorkOrder ({listeners} instead of {Studio.BaselineListeners}; {owned} of the test's own stopped)");
            if (core.MasterVolume != 1) { left.Add($"master volume {core.MasterVolume:0.###} (default 1)"); core.MasterVolume = 1; }
            if (core.BPM != 126) { left.Add($"tempo {core.BPM} BPM (default 126)"); core.SetBPMFromEngine(126); }
            if (core.TPB != 4) { left.Add($"{core.TPB} ticks per beat (default 4)"); core.TPB = 4; }
            if (core.Looping) { left.Add("looping on (default off)"); core.Looping = false; }
            var name = core.SongCore.SongName;
            if (!string.IsNullOrEmpty(name)) { left.Add($"song name '{name}' (default none)"); core.SongCore.SongName = null; }
            return left.ConvertAll(x => test + " left " + x);
        }
    }

    /// <summary>The end of the run: the last test is checked, and the run fails with what the tests left (see <see cref="StudioGuard"/>).</summary>
    [NUnit.Framework.SetUpFixture]
    public sealed class StudioGuardEnd
    {
        [NUnit.Framework.OneTimeTearDown]
        public void End()
        {
            var leaks = Studio.FinishRun();
            if (leaks.Count > 0)
                NUnit.Framework.Assert.Fail("Tests left the shared engine changed (put it back in a finally or Studio.AfterTest, or start from File > New):\n" + string.Join("\n", leaks));
        }
    }
}
