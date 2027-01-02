// Fork (docs/specs/studio-mvp.md S8): the MCP server in studio mode, as ReBuzz.exe's StudioAgent
// (ReBuzz/Agent/StudioAgent.cs, docs/specs/mcp-server.md §3.1): Preferences ▸ Agent ▸ Allow agents
// serves Streamable HTTP on 127.0.0.1 with a bearer token; the page connects agents to it
// (Command/Ctrl+Shift+A opens it); the status line shows the agent's current call. The tools
// run on the UI thread (the engine's dispatcher) in "studio" mode, so the live tools play through
// the studio's audio device, and the views follow the engine's events as they do for the user.
// S9: a start-up option allows agents for one run without touching the saved settings (CI, scripts).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Threading.Tasks;
using BuzzGUI.Common.Settings;
using ReBuzz.Agent;
using ReBuzz.Agent.Connect;
using ReBuzz.Agent.Mcp;
using ReBuzz.Core.Settings;

namespace ReBuzz.Studio.Shell
{
    /// <summary>
    /// The agent settings, as ReBuzz.exe's (same class name, so the same place in the settings:
    /// BuzzGUI\AgentSettings).
    /// </summary>
    public class AgentSettings : BuzzGUI.Common.Settings.Settings
    {
        [BuzzSetting(false, Description = "Let AI agents (Claude Code or any MCP client) work in this " + Product.Name + " over a local connection (127.0.0.1 only, with a token).")]
        public bool AllowAgents { get; set; }

        [BuzzSetting("7481", Description = "The local port agents connect to.")]
        public string Port { get; set; }
    }

    internal sealed class AgentServer : IDisposable
    {
        public const int DefaultPort = 7481;

        readonly StudioHost studio;
        readonly JsonSettingsStore store;
        HttpTransport transport;
        string listening = "";
        string current;

        public AgentServer(StudioHost studio)
        {
            this.studio = studio;
            store = new JsonSettingsStore(Path.Combine(studio.SettingsFolder, "settings.json"));
            Host = new AgentHost(studio.Core, studio.Services.Dispatcher, "studio", Path.Combine(studio.SettingsFolder, "agent-logs"));
            // K3 (agent-knowledge.md §5): the studio's own settings and its window, for settings_get and the view tools.
            Host.AppControl.AddSettings("appearance", Design.StudioTheme.Settings);
            Host.AppControl.AddSettings("agent", Settings);
            Host.AppControl.View = new StudioViewControl(studio);
            Host.AppControl.Browser = new StudioBrowserControl(studio);
            Tools.RecorderTools.Register(Host);   // K3b: master_record, the Hard Disk Recorder
            Host.Queue.CurrentChanged += name => studio.Services.Dispatcher.BeginInvoke(() =>
            {
                current = name;
                Changed?.Invoke();
            });
            Settings.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName is nameof(AgentSettings.AllowAgents) or nameof(AgentSettings.Port)) Apply();
            };
            Apply();
        }

        public AgentHost Host { get; }

        public AgentSettings Settings { get; } = new AgentSettings();

        /// <summary>
        /// The start-up option (ReBuzz.Studio --agent-port &lt;port&gt; [--agent-token &lt;token&gt;]), set
        /// before the engine starts: agents are allowed on that port, with that token (else the saved
        /// one), for this run only, whatever Preferences ▸ Agent says. Nothing is saved. A change made
        /// on the page ends it: the saved settings rule from then on.
        /// </summary>
        public static (int Port, string Token)? StartupOption { get; set; }

        (int Port, string Token)? option = StartupOption;

        /// <summary>Agents may connect: the saved setting, or the start-up option.</summary>
        public bool Allowed => Settings.AllowAgents || option != null;

        /// <summary>The listening state or the call running changed (UI thread).</summary>
        public event Action Changed;

        public bool Listening => transport != null;

        /// <summary>For the status line: the call running, else where it listens (or why it can't); "" when off.</summary>
        public string Status => current != null ? $"Agent: {current}…" : listening;

        public int PortNumber => option?.Port ?? (int.TryParse(Settings.Port, out int p) && p > 0 && p < 65536 ? p : DefaultPort);

        public string Url => transport?.Url ?? $"http://127.0.0.1:{PortNumber}/mcp";

        /// <summary>
        /// The environment variable that gives the start-up option's token, so that <c>--agent-token</c> need not show in the process list
        /// (a command line is readable by other users' <c>ps</c>, an environment is not). The command-line token wins when both are given.
        /// </summary>
        public const string TokenVariable = "NEOBUZZ_AGENT_TOKEN";

        /// <summary>The bearer token, made on first use and kept in the settings folder's settings.json.</summary>
        public string Token
        {
            get
            {
                if (option?.Token is string given) return given;
                if (option != null && Environment.GetEnvironmentVariable(TokenVariable) is { Length: > 0 } fromEnvironment) return fromEnvironment;
                string t = store.Get("agent", "token");
                if (string.IsNullOrEmpty(t))
                {
                    t = HttpTransport.NewToken();
                    store.Set("agent", "token", t);
                }
                return t;
            }
        }

        /// <summary>The lines to paste into a terminal.</summary>
        public string ConnectCommand => ClaudeCode.HttpLines(Url, Token);

        /// <summary>
        /// Writes the desktop extension (docs/specs/mcp-server.md §3.6) into the settings folder and returns its path. It
        /// finds the port and the token in settings.json whenever it is used, so it stays good when they change.
        /// </summary>
        public async Task<string> WriteDesktopExtension()
        {
            string file = Path.Combine(studio.SettingsFolder, "agent-extension", DesktopExtension.FileName);
            await DesktopExtension.WriteAsync(file, Host.Server, store.FilePath);
            return file;
        }

        /// <summary>Registers this server with the command-line agents installed here (their own `mcp add`).</summary>
        public Task<IReadOnlyList<TerminalAgentResult>> ConnectTerminalAgents()
        {
            string url = Url, token = Token;
            return Task.Run(() => TerminalAgents.ConnectAsync(url, token, FindAgent));
        }

        /// <summary>Tests: where a command-line agent is, instead of the search.</summary>
        internal static Func<string, string> FindAgent { get; set; }

        public string LogFolder => Path.GetDirectoryName(Host.Log.FilePath);

        /// <summary>Listens or stops as the settings say.</summary>
        void Apply()
        {
            Host.StopHttp();
            transport = null;
            listening = "";
            if (Allowed)
            {
                try
                {
                    transport = Host.StartHttp(PortNumber, Token);
                    listening = $"Agent: listening on 127.0.0.1:{transport.Port}";
                    // The desktop extension finds the port beside the token. A start-up option is for one run and saves nothing.
                    string port = transport.Port.ToString(CultureInfo.InvariantCulture);
                    if (option == null && store.Get("agent", "port") != port) store.Set("agent", "port", port);
                }
                catch (SocketException e)
                {
                    listening = $"Agent: port {PortNumber} is in use ({e.SocketErrorCode}); choose another in Preferences ▸ Agent";
                }
            }
            studio.Log(listening.Length > 0 ? listening : "Agent: off");
            Changed?.Invoke();
        }

        /// <summary>A new token: clients with the old one are refused from now on.</summary>
        public void NewToken()
        {
            if (option is { Token: not null } o) option = (o.Port, HttpTransport.NewToken());     // in memory, as the option's was
            else store.Set("agent", "token", HttpTransport.NewToken());
            Apply();
        }

        /// <summary>Allow agents on or off, and the port, saved as the settings page saves them.</summary>
        public void Set(bool allow, string port = null)
        {
            bool applied = option == null;
            option = null;
            if (port != null) Settings.Set(nameof(AgentSettings.Port), port.Trim());
            Settings.Set(nameof(AgentSettings.AllowAgents), allow);
            Settings.Save();
            if (!applied) Apply();      // the settings may not have changed, but the option is gone
        }

        public void Dispose() => Host.Dispose();
    }
}
