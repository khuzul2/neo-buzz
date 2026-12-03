// Fork (UX53, AUD1 A-088): the app opens nothing beyond loopback until the user turns on a feature that needs it. A first launch with
// default preferences starts no Sync (Link) helper and no agent server, so macOS shows no local-network prompt; turning Sync on
// starts the helper at once, turning it off stops it; a saved "on" starts it at launch; the agent listens on 127.0.0.1 only, and
// only once it is allowed.

using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Avalonia.Headless.NUnit;
using ReBuzz.Core;
using ReBuzz.Core.Session;
using ReBuzz.Studio.Shell;

namespace ReBuzz.Studio.Tests
{
    public class NetworkStartupTests
    {
        static StudioHost Host => Studio.Host;
        static ReBuzzCore Core => Studio.Host.Core;

        /// <summary>A stand-in for the Link helper: runs until its input closes, opens no socket.</summary>
        static string FakeHelper(string folder)
        {
            string path = Path.Combine(folder, OperatingSystem.IsWindows() ? "fake-link.cmd" : "fake-link.sh");
            if (OperatingSystem.IsWindows())
                File.WriteAllText(path, "@echo off\r\nmore >nul\r\n");
            else
            {
                File.WriteAllText(path, "#!/bin/sh\nwhile read x; do :; done\n");
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            return path;
        }

        static string TempFolder()
        {
            string f = Path.Combine(Path.GetTempPath(), "nbl-ux53-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(f);
            return f;
        }

        [AvaloniaTest]
        public void WithDefaultPreferencesNoSyncHelperAndNoAgentServerStart()
        {
            Assert.That(Host.Registry.Read("LinkEnabled", 0, "Session"), Is.EqualTo(0), "Sync is off in the default preferences");
            Assert.That(Host.Agent.Allowed, Is.False);
            Assert.That(Host.Agent.Listening, Is.False, "no agent server until it is allowed");

            int asked = 0;
            using var launched = new SessionSync(Core, Host.Registry, () => { asked++; return "never-started"; });
            Assert.That(asked, Is.EqualTo(0), "the Sync helper's path isn't even looked up");
            Assert.That(launched.LinkEnabled, Is.False);
            Assert.That(launched.Link, Is.Null, "no Sync client, so no helper process and no discovery socket");
            Assert.That(Core.SyncClock.Source, Is.Null);
        }

        [AvaloniaTest]
        public void TurningSyncOnStartsTheHelperAndTurningItOffStopsIt()
        {
            string folder = TempFolder();
            using var sync = new SessionSync(Core, Host.Registry, () => FakeHelper(folder));
            try
            {
                sync.SetLink(true);
                Assert.That(sync.Problem, Is.Null);
                Assert.That(sync.LinkEnabled, Is.True, "on at once");
                var client = sync.Link;
                Assert.That(client.IsRunning, Is.True, "the helper runs");
                Assert.That(Core.SyncClock.Source, Is.SameAs(client));
                Assert.That(Host.Registry.Read("LinkEnabled", 0, "Session"), Is.EqualTo(1), "kept in the preferences");

                sync.SetLink(false);
                Assert.That(sync.LinkEnabled, Is.False);
                Assert.That(sync.Link, Is.Null);
                Assert.That(client.IsRunning, Is.False, "the helper is stopped");
                Assert.That(Core.SyncClock.Source, Is.Null);
                Assert.That(Host.Registry.Read("LinkEnabled", 0, "Session"), Is.EqualTo(0));
            }
            finally
            {
                sync.SetLink(false);
                Directory.Delete(folder, true);
            }
        }

        [AvaloniaTest]
        public void SyncThatWasOnStartsAtLaunch()
        {
            string folder = TempFolder();
            Host.Registry.Write("LinkEnabled", 1, "Session");
            SessionSync launched = null;
            try
            {
                launched = new SessionSync(Core, Host.Registry, () => FakeHelper(folder));
                Assert.That(launched.LinkEnabled, Is.True, "a preference that had Sync on starts it at launch");
                Assert.That(launched.Link.IsRunning, Is.True);
            }
            finally
            {
                launched?.SetLink(false);
                launched?.Dispose();
                Host.Registry.Write("LinkEnabled", 0, "Session");
                Directory.Delete(folder, true);
            }
        }

        [AvaloniaTest]
        public void TheAgentListensOnLoopbackOnlyAndOnlyWhenAllowed()
        {
            var agent = Host.Agent;
            Assert.That(agent.Listening, Is.False);
            int port;
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            try
            {
                agent.Set(true, port.ToString());
                Assert.That(agent.Listening, Is.True, "on when allowed");
                var onPort = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Where(e => e.Port == port).ToList();
                Assert.That(onPort, Is.Not.Empty);
                Assert.That(onPort.All(e => IPAddress.IsLoopback(e.Address)), Is.True, "127.0.0.1 only, never the network");
                Assert.That(agent.Url, Does.StartWith("http://127.0.0.1:"));

                agent.Set(false);
                Assert.That(agent.Listening, Is.False, "off again");
                Assert.That(IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == port && e.Address.Equals(IPAddress.Loopback)), Is.False);
            }
            finally
            {
                agent.Set(false);
            }
        }
    }
}
