// Fork (docs/specs/studio-mvp.md S8): Preferences ▸ Agent, ReBuzz.exe's Settings ▸ Agent and its
// connection window (Ctrl+Shift+A) in one page: allow agents, the port, a button that connects a
// desktop AI app (its extension), one that connects the terminal's agents, and the same as
// ready-to-paste lines with the token, a copy button and a new-token button.

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;

namespace ReBuzz.Studio.Shell.Preferences
{
    internal sealed class AgentPage : PrefsPage
    {
        readonly AgentServer agent;
        readonly CheckBox allow = new CheckBox { Content = "Allow agents" };
        readonly TextBox port = new TextBox { Width = 90 };
        readonly TextBlock state = new TextBlock { TextWrapping = TextWrapping.Wrap };
        readonly TextBox command = new TextBox
        {
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Menlo, Consolas, DejaVu Sans Mono, monospace"),
            FontSize = 12,
        };
        readonly Button copy = new Button { Content = "Copy" };
        readonly Button renew = new Button { Content = "New token" };
        readonly Button desktop = new Button { Content = "Connect Desktop App" };
        readonly Button terminal = new Button { Content = "Connect Terminal Agents" };
        readonly TextBlock desktopResult = Result();
        readonly TextBlock terminalResult = Result();
        readonly TextBlock log = new TextBlock { Foreground = Dim, FontSize = 12, TextWrapping = TextWrapping.Wrap };

        public AgentPage(AgentServer agent, PrefsModel model) : base(model)
        {
            this.agent = agent;
            Heading("Connection");
            Row("", allow, $"AI agents can then work in this {Product.Name} over a local connection: 127.0.0.1 only, with a token. " +
                           "They see and change the open song as you do, and hear it through your audio output; each change is one undo step.");
            Row("Port", port, $"The local port agents connect to (default {AgentServer.DefaultPort}).");
            Row("Now", state);

            Heading("Connect an Agent");
            Row("Desktop app", desktop, $"Opens the {Product.Name} extension in your AI desktop app; confirm the install there. It keeps working after a new token or port.", desktopResult);
            Row("Terminal", terminal, $"Adds {Product.Name} to each AI agent found for the terminal, in every folder. Connect again after a new token or port.", terminalResult);
            Note("Or run these lines in a terminal. The first removes an earlier connection; it's fine if there is none.");
            Body.Children.Add(command);
            Body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { copy, renew } });
            Note($"The token is a password for this {Product.Name}: anyone with it can change your song while {Product.Name} runs. A new token makes the old one stop working.");
            Body.Children.Add(log);

            allow.IsCheckedChanged += (s, e) =>
            {
                if (Filling) return;
                string before = agent.Allowed ? "True" : "False";
                agent.Set(allow.IsChecked == true, port.Text);
                Model?.Record("agent.AllowAgents", before, agent.Settings.AllowAgents ? "True" : "False");
                Refresh();
            };
            port.LostFocus += (s, e) => CommitPort();
            port.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter) CommitPort();
            };
            copy.Click += async (s, e) =>
            {
                var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
                if (clipboard != null) await clipboard.SetTextAsync(agent.ConnectCommand);
            };
            desktop.Click += async (s, e) => await ConnectDesktop();
            terminal.Click += async (s, e) => await ConnectTerminal();
            renew.Click += (s, e) =>
            {
                agent.NewToken();
                Refresh();
            };
            agent.Changed += Refresh;
        }

        public override string Title => "Agent";

        internal CheckBox AllowBox => allow;
        internal TextBox PortBox => port;
        internal TextBox CommandBox => command;
        internal Button CopyButton => copy;
        internal Button NewTokenButton => renew;
        internal Button DesktopButton => desktop;
        internal Button TerminalButton => terminal;
        internal string DesktopResult => desktopResult.Text;
        internal string TerminalResult => terminalResult.Text;
        internal string StateText => state.Text;

        /// <summary>Opens the extension in the app that installs it; false when no app on this computer does. Tests put their own here.</summary>
        internal static Func<string, Task<bool>> OpenExtension { get; set; } = OpenFile;

        /// <summary>Shows a file in the file manager. Tests put their own here.</summary>
        internal static Action<string> ShowFile { get; set; } = Reveal;

        static TextBlock Result() => new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, IsVisible = false };

        static void Say(TextBlock line, string text, bool problem)
        {
            line.Text = text;
            line.IsVisible = true;
            if (problem) line.Foreground = Problem;
            else line.ClearValue(TextBlock.ForegroundProperty);
        }

        /// <summary>Connecting an agent allows agents; false, with the reason shown, when the server can't listen.</summary>
        bool Allow(TextBlock line)
        {
            if (!agent.Allowed) allow.IsChecked = true;     // as the user's own click: saved and logged
            if (agent.Listening) return true;
            Say(line, agent.Status.Replace("Agent: ", ""), true);
            return false;
        }

        async Task ConnectDesktop()
        {
            if (!Allow(desktopResult)) return;
            desktop.IsEnabled = false;
            try
            {
                string file = await agent.WriteDesktopExtension();
                if (await OpenExtension(file))
                    Say(desktopResult, "Opened. Confirm the install in your AI desktop app.", false);
                else
                {
                    ShowFile(file);
                    Say(desktopResult, $"No app here opens the extension by itself. Drag {Path.GetFileName(file)} onto your AI desktop app's Extensions settings: {file}", true);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Say(desktopResult, $"The extension couldn't be written: {e.Message}", true);
            }
            finally
            {
                desktop.IsEnabled = true;
            }
        }

        async Task ConnectTerminal()
        {
            if (!Allow(terminalResult)) return;
            terminal.IsEnabled = false;
            Say(terminalResult, "Connecting…", false);
            try
            {
                var results = await agent.ConnectTerminalAgents();
                if (results.Count == 0) Say(terminalResult, "No AI agent was found for the terminal. If you have one, use the lines below.", true);
                else
                    Say(terminalResult, string.Join("\n", results.Select(r => r.Problem == null
                        ? $"{r.Command}: connected. Start a new session to use it."
                        : $"{r.Command}: not connected ({r.Problem}).")), results.Any(r => r.Problem != null));
            }
            finally
            {
                terminal.IsEnabled = true;
            }
        }

        static async Task<bool> OpenFile(string file)
        {
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    using var started = Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
                    return true;
                }
                using var open = Process.Start(new ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : "xdg-open", new[] { file }) { UseShellExecute = false });
                await open.WaitForExitAsync();
                return open.ExitCode == 0;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return false;       // no app for the file type
            }
        }

        static void Reveal(string file)
        {
            try
            {
                if (OperatingSystem.IsMacOS()) Process.Start(new ProcessStartInfo("open", new[] { "-R", file }) { UseShellExecute = false })?.Dispose();
                else if (OperatingSystem.IsWindows()) Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + file + "\"") { UseShellExecute = true })?.Dispose();
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // No file manager: the page's line says where the file is.
            }
        }

        void CommitPort()
        {
            if (Filling || port.Text?.Trim() == agent.PortNumber.ToString()) return;
            string before = agent.Settings.Port;
            agent.Set(agent.Allowed, port.Text);
            Model?.Record("agent.Port", before, agent.Settings.Port);
            Refresh();
        }

        public override void Closed() => agent.Changed -= Refresh;

        /// <summary>Restore Defaults leaves the switch and the port alone: changing them ends the connection the agent works through.</summary>
        public override void RestoreOwn() { }

        public override void Refresh()
        {
            Filling = true;
            try
            {
                allow.IsChecked = agent.Allowed;
                if (!port.IsFocused) port.Text = agent.PortNumber.ToString();
                state.Text = agent.Listening ? $"Listening on {agent.Url}" : agent.Allowed ? agent.Status.Replace("Agent: ", "") : "Off: agents can't connect.";
                if (agent.Allowed && !agent.Listening) state.Foreground = Problem;
                else state.ClearValue(TextBlock.ForegroundProperty);
                command.Text = agent.ConnectCommand;
                command.Opacity = agent.Listening ? 1 : 0.5;
                log.Text = $"Agent log: {agent.LogFolder}";
            }
            finally
            {
                Filling = false;
            }
        }
    }
}
