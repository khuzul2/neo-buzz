// Fork (docs/specs/mcp-server.md §3.6): the desktop extension, an .mcpb file (a zip with a manifest and a small Node
// script) that a desktop AI app installs with one click. The app writes it when asked, with the folder its settings are
// in; the script (bridge.js) passes MCP on to the running app and reads the port and token from those settings itself.

using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using ReBuzz.Agent.Mcp;

namespace ReBuzz.Agent.Connect
{
    public static class DesktopExtension
    {
        public const string FileName = Product.McpName + ".mcpb";

        /// <summary>What a call answers while the app can't be reached.</summary>
        public const string Closed = Product.Name + " isn't open, or agents aren't allowed in it. Ask the user to open " + Product.Name +
                                     " and check that Allow agents is on in Preferences ▸ Agent, then try again.";

        /// <summary>
        /// Writes the extension for <paramref name="server"/> to <paramref name="file"/>. <paramref name="settingsFile"/> is
        /// the settings.json whose agent section holds the port and token; neither goes into the extension.
        /// </summary>
        public static async Task WriteAsync(string file, McpServer server, string settingsFile)
        {
            async Task<JsonObject> Ask(string method, JsonObject? p = null)
            {
                var answer = await server.HandleAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = p ?? new JsonObject() },
                    new McpSession(), _ => Task.CompletedTask).ConfigureAwait(false);
                return (JsonObject)answer!["result"]!.DeepClone();
            }
            var initialize = await Ask("initialize").ConfigureAwait(false);
            var tools = (await Ask("tools/list").ConfigureAwait(false))["tools"]!.DeepClone();
            var prompts = (await Ask("prompts/list").ConfigureAwait(false))["prompts"]!.DeepClone();
            string version = ManifestVersion(server.Info.Version);

            var manifest = new JsonObject
            {
                ["manifest_version"] = "0.2",
                ["name"] = Product.McpName,
                ["display_name"] = Product.Name,
                ["version"] = version,
                ["description"] = $"Compose, design sounds, mix and master in {Product.Name} on this computer.",
                ["long_description"] = $"Works in the song that is open in {Product.Name}: you see each change as it happens and can undo it. " +
                                       $"{Product.Name} has to be open, with Allow agents on in Preferences ▸ Agent.",
                ["author"] = new JsonObject { ["name"] = Product.Name },
                ["server"] = new JsonObject
                {
                    ["type"] = "node",
                    ["entry_point"] = "bridge.js",
                    ["mcp_config"] = new JsonObject
                    {
                        ["command"] = "node",
                        ["args"] = new JsonArray("${__dirname}/bridge.js"),
                        ["env"] = new JsonObject(),
                    },
                },
                ["tools"] = new JsonArray(tools.AsArray().Select(t => (JsonNode)new JsonObject
                {
                    ["name"] = t!["name"]!.GetValue<string>(),
                    ["description"] = FirstSentence(t["description"]?.GetValue<string>() ?? ""),
                }).ToArray()),
                ["compatibility"] = new JsonObject
                {
                    ["platforms"] = new JsonArray("darwin", "win32"),
                    ["runtimes"] = new JsonObject { ["node"] = ">=18.0.0" },
                },
            };
            var config = new JsonObject
            {
                ["app"] = Product.Name,
                ["version"] = version,
                ["settings"] = Path.GetFullPath(settingsFile),
                ["closed"] = Closed,
            };
            var offline = new JsonObject
            {
                ["versions"] = new JsonArray(McpServer.SupportedVersions.Select(v => (JsonNode)v).ToArray()),
                ["initialize"] = initialize,
                ["tools"] = tools,
                ["prompts"] = prompts,
            };

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
            string temp = file + ".tmp";
            using (var stream = File.Create(temp))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                var indented = new JsonSerializerOptions { WriteIndented = true };
                Add(zip, "manifest.json", manifest.ToJsonString(indented));
                Add(zip, "config.json", config.ToJsonString(indented));
                Add(zip, "offline.json", offline.ToJsonString());
                Add(zip, "bridge.js", Script());
            }
            File.Move(temp, file, true);
        }

        /// <summary>The bridge's source (Connect/bridge.js, embedded).</summary>
        public static string Script()
        {
            using var s = typeof(DesktopExtension).Assembly.GetManifestResourceStream("ReBuzz.Agent.Connect.bridge.js")!;
            using var r = new StreamReader(s, Encoding.UTF8);
            return r.ReadToEnd();
        }

        /// <summary>The server's version as the manifest wants it, three numbers: "0.7 (A7)" is 0.7.0.</summary>
        internal static string ManifestVersion(string version)
        {
            var m = Regex.Match(version, @"^(\d+)(?:\.(\d+))?(?:\.(\d+))?");
            string Part(int i) => m.Groups[i].Success ? m.Groups[i].Value : "0";
            return m.Success ? $"{Part(1)}.{Part(2)}.{Part(3)}" : "0.0.0";
        }

        static string FirstSentence(string text)
        {
            var m = Regex.Match(text, @"^.*?[.!?](?=\s|$)", RegexOptions.Singleline);
            return m.Success ? m.Value : text;
        }

        static void Add(ZipArchive zip, string name, string text)
        {
            using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
            w.Write(text);
        }
    }
}
