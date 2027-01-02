// Fork (docs/specs/mcp-server.md §3.6): connecting an agent with one click. The desktop extension's file and its bridge,
// run by Node against the real HTTP server, and the terminal agents' commands, run by a stand-in script.

using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json.Nodes;
using ReBuzz.Agent.Connect;
using ReBuzz.Agent.Mcp;
using ReBuzz.Core.Settings;
using static ReBuzz.Agent.Mcp.Schema;
using static ReBuzz.AgentTests.TestTools;

namespace ReBuzz.AgentTests
{
    [TestFixture]
    public class ConnectTests
    {
        string dir = "";

        [SetUp]
        public void Folder() => dir = Directory.CreateTempSubdirectory("neobuzz-connect").FullName;

        [TearDown]
        public void Clean()
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }

        string Settings => Path.Combine(dir, "settings.json");

        void Save(int port, string token)
        {
            var store = new JsonSettingsStore(Settings);
            store.Set("agent", "port", port.ToString());
            store.Set("agent", "token", token);
        }

        async Task<string> Unpacked(McpServer server)
        {
            string file = Path.Combine(dir, "out", DesktopExtension.FileName), folder = Path.Combine(dir, "unpacked");
            await DesktopExtension.WriteAsync(file, server, Settings);
            ZipFile.ExtractToDirectory(file, folder);
            return folder;
        }

        [Test]
        public async Task TheExtensionHoldsItsManifestAndToolsButNotTheToken()
        {
            Save(7481, "s3cret-token");
            var server = Server();
            string folder = await Unpacked(server);
            var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "manifest.json")))!;
            Assert.That(manifest["name"]!.GetValue<string>(), Is.EqualTo("neobuzz-live"));
            Assert.That(manifest["display_name"]!.GetValue<string>(), Is.EqualTo("NeoBuzz Live"));
            Assert.That(manifest["server"]!["type"]!.GetValue<string>(), Is.EqualTo("node"));
            Assert.That(manifest["tools"]!.AsArray().Count, Is.EqualTo(server.Tools.All.Count));
            var config = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "config.json")))!;
            Assert.That(config["settings"]!.GetValue<string>(), Is.EqualTo(Path.GetFullPath(Settings)));
            foreach (string f in Directory.GetFiles(folder)) Assert.That(File.ReadAllText(f), Does.Not.Contain("s3cret-token"), f);
            Assert.That(Directory.GetFiles(folder).Select(Path.GetFileName), Is.EquivalentTo(new[] { "manifest.json", "config.json", "offline.json", "bridge.js" }));
        }

        [TestCase("0.7 (A7)", "0.7.0")]
        [TestCase("1.2.3", "1.2.3")]
        [TestCase("test", "0.0.0")]
        public void TheManifestsVersionHasThreeNumbers(string version, string expected) =>
            Assert.That(DesktopExtension.ManifestVersion(version), Is.EqualTo(expected));

        /// <summary>The bridge as a desktop app runs it: a Node process on stdio.</summary>
        sealed class Bridge : IDisposable
        {
            readonly Process process;
            public readonly List<JsonObject> Notifications = new();

            public Bridge(string folder)
            {
                var info = new ProcessStartInfo("node") { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false };
                info.ArgumentList.Add(Path.Combine(folder, "bridge.js"));
                try { process = Process.Start(info)!; }
                catch (System.ComponentModel.Win32Exception) { Assert.Ignore("Node isn't installed here."); throw; }
            }

            public async Task<JsonObject> Ask(JsonObject request)
            {
                await process.StandardInput.WriteLineAsync(JsonRpc.Serialize(request));
                await process.StandardInput.FlushAsync();
                while (true)
                {
                    string? line = await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20));
                    Assert.That(line, Is.Not.Null, "the bridge ended");
                    var message = JsonNode.Parse(line!)!.AsObject();
                    if (message["id"] != null) return message;
                    Notifications.Add(message);
                }
            }

            /// <summary>Closes its input, as the desktop app does when it quits; true when the bridge ends.</summary>
            public bool End()
            {
                process.StandardInput.Close();
                return process.WaitForExit(5000);
            }

            public void Dispose()
            {
                if (!process.HasExited) process.Kill();
                process.Dispose();
            }
        }

        static McpServer WithSteps()
        {
            var server = Server();
            server.Tools.Add(new ToolDef
            {
                Name = "steps",
                Title = "Steps",
                Description = "Reports two steps.",
                Input = Object(null),
                Annotations = ToolAnnotations.Read,
                Handler = c =>
                {
                    c.Progress(1, 2, "first");
                    c.Progress(2, 2, "second");
                    return Task.FromResult(ToolResult.Ok("Stepped."));
                },
            });
            return server;
        }

        static string Text(JsonObject answer) => answer["result"]!["content"]![0]!["text"]!.GetValue<string>();

        [Test]
        public async Task TheBridgeFollowsTheAppThroughNewTokensPortsAndRestarts()
        {
            var server = WithSteps();
            Save(1, "old");
            string folder = await Unpacked(server);
            var first = new HttpTransport(server, 0, "first");
            first.Start();
            Save(first.Port, "first");
            using var bridge = new Bridge(folder);

            var init = await bridge.Ask(Initialize());
            Assert.That(init["result"]!["serverInfo"]!["name"]!.GetValue<string>(), Is.EqualTo("neobuzz-live"));
            Assert.That(init["result"]!["protocolVersion"]!.GetValue<string>(), Is.EqualTo("2025-06-18"));
            var tools = await bridge.Ask(Request(2, "tools/list"));
            Assert.That(tools["result"]!["tools"]!.AsArray().Count, Is.EqualTo(server.Tools.All.Count));

            // Progress comes through, before the answer.
            Assert.That(Text(await bridge.Ask(Call(3, "steps", null, "p"))), Does.Contain("Stepped."));
            Assert.That(bridge.Notifications.Select(n => n["params"]!["message"]!.GetValue<string>()), Is.EqualTo(new[] { "first", "second" }));
            bridge.Notifications.Clear();

            // A new token and another port: the next call just works.
            first.Dispose();
            var second = new HttpTransport(server, 0, "second");
            second.Start();
            Save(second.Port, "second");
            Assert.That(Text(await bridge.Ask(Call(4, "steps"))), Does.Contain("Stepped."));

            // Closed: the tools are still listed, and a call says what to do.
            second.Dispose();
            var closed = await bridge.Ask(Call(5, "steps"));
            Assert.That(closed["result"]!["isError"]!.GetValue<bool>(), Is.True);
            Assert.That(Text(closed), Is.EqualTo(DesktopExtension.Closed));
            Assert.That((await bridge.Ask(Request(6, "tools/list")))["result"]!["tools"]!.AsArray().Count, Is.EqualTo(server.Tools.All.Count));

            // Open again: it connects by itself and says that the list may have changed.
            using var third = new HttpTransport(server, 0, "third");
            third.Start();
            Save(third.Port, "third");
            Assert.That(Text(await bridge.Ask(Call(7, "steps"))), Does.Contain("Stepped."));
            Assert.That(bridge.Notifications.Select(n => n["method"]!.GetValue<string>()), Is.EqualTo(new[] { "notifications/tools/list_changed" }));
            Assert.That(bridge.End(), Is.True, "ends with the desktop app");
        }

        [Test]
        public async Task TheBridgeStartsWhileTheAppIsClosed()
        {
            var server = WithSteps();
            string folder = await Unpacked(server);      // no settings file at all
            using var bridge = new Bridge(folder);
            var init = await bridge.Ask(Initialize());
            Assert.That(init["result"]!["serverInfo"]!["title"]!.GetValue<string>(), Is.EqualTo("NeoBuzz Live"));
            Assert.That(init["result"]!["protocolVersion"]!.GetValue<string>(), Is.EqualTo("2025-06-18"));
            Assert.That(Text(await bridge.Ask(Call(2, "steps"))), Is.EqualTo(DesktopExtension.Closed));
            using var transport = new HttpTransport(server, 0, "t");
            transport.Start();
            Save(transport.Port, "t");
            Assert.That(Text(await bridge.Ask(Call(3, "steps"))), Does.Contain("Stepped."));
        }

        /// <summary>A script that notes its arguments and fails as told.</summary>
        string Script(string name, string body)
        {
            string file = Path.Combine(dir, name);
            File.WriteAllText(file, "#!/bin/sh\nfor a in \"$@\"; do printf '%s|' \"$a\" >> \"" + dir + "/log\"; done; echo >> \"" + dir + "/log\"\n" + body + "\n");
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return file;
        }

        [Test]
        [Platform(Exclude = "Win")]
        public async Task TerminalAgentsAreConnectedByTheirOwnCommands()
        {
            const string url = "http://127.0.0.1:7481/mcp";
            // remove fails (there was no entry) and that is no problem; agy's add fails and is reported without the token.
            string claude = Script("claude", "[ \"$2\" = add ]"), agy = Script("agy", "echo \"can't write: $6\" >&2; exit 3");
            var results = await TerminalAgents.ConnectAsync(url, "s3cret", c => c == "claude" ? claude : agy);
            Assert.That(results, Is.EqualTo(new[] { new TerminalAgentResult("claude", null), new TerminalAgentResult("agy", "can't write: Authorization: Bearer …") }));
            Assert.That(File.ReadAllLines(Path.Combine(dir, "log")), Is.EqualTo(new[]
            {
                "mcp|remove|--scope|user|neobuzz-live|",
                $"mcp|add|--scope|user|--transport|http|neobuzz-live|{url}|--header|Authorization: Bearer s3cret|",
                $"mcp|add|--type|http|--header|Authorization: Bearer s3cret|neobuzz-live|{url}|",
            }));
            Assert.That(await TerminalAgents.ConnectAsync(url, "s3cret", _ => null), Is.Empty);
        }
    }
}
