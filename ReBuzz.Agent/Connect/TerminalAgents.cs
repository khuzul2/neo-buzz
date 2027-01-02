// Fork (docs/specs/mcp-server.md §3.6): registers the app's server with the command-line agents installed on this
// computer, by running each one's own `mcp add`. An app opened from the Mac's Finder doesn't have the terminal's PATH, so
// the usual install folders and the login shell are asked too.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ReBuzz.Agent.Mcp;

namespace ReBuzz.Agent.Connect
{
    /// <summary>A command-line agent: its command, and the runs that register the server (the last one decides).</summary>
    public sealed record TerminalAgent(string Command, Func<string, string, IReadOnlyList<string[]>> Runs);

    /// <summary>What happened with one agent; <paramref name="Problem"/> is null when it is connected.</summary>
    public sealed record TerminalAgentResult(string Command, string? Problem);

    public static class TerminalAgents
    {
        public static readonly IReadOnlyList<TerminalAgent> Known = new[]
        {
            new TerminalAgent("claude", (url, token) => new[] { ClaudeCode.RemoveArguments, ClaudeCode.HttpArguments(url, token) }),
            // `add` replaces an entry of the same name here, and always registers for every folder.
            new TerminalAgent("agy", (url, token) => new[]
            {
                new[] { "mcp", "add", "--type", "http", "--header", $"Authorization: Bearer {token}", Product.McpName, url },
            }),
        };

        /// <summary>Registers the server with every known agent found; an empty list when none is.</summary>
        public static async Task<IReadOnlyList<TerminalAgentResult>> ConnectAsync(string url, string token, Func<string, string?>? find = null)
        {
            var results = new List<TerminalAgentResult>();
            foreach (var agent in Known)
            {
                string? exe = find != null ? find(agent.Command) : await FindAsync(agent.Command).ConfigureAwait(false);
                if (exe == null) continue;
                string? problem = null;
                foreach (var arguments in agent.Runs(url, token))
                    problem = await RunAsync(exe, arguments, token).ConfigureAwait(false);
                results.Add(new TerminalAgentResult(agent.Command, problem));
            }
            return results;
        }

        static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        /// <summary>The folders searched: PATH, then where the agents' installers put them.</summary>
        static IEnumerable<string> Folders()
        {
            foreach (string folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                yield return folder;
            yield return Path.Combine(Home, ".local", "bin");
            if (OperatingSystem.IsWindows())
            {
                yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm");
                yield break;
            }
            yield return "/opt/homebrew/bin";
            yield return "/usr/local/bin";
            yield return Path.Combine(Home, ".claude", "local");
            yield return Path.Combine(Home, ".npm-global", "bin");
            yield return Path.Combine(Home, ".bun", "bin");
        }

        static async Task<string?> FindAsync(string command)
        {
            string[] names = OperatingSystem.IsWindows() ? new[] { command + ".exe", command + ".cmd" } : new[] { command };
            foreach (string folder in Folders())
                foreach (string name in names)
                {
                    string file;
                    try { file = Path.Combine(folder, name); } catch (ArgumentException) { continue; }
                    if (File.Exists(file)) return file;
                }
            if (!OperatingSystem.IsMacOS()) return null;
            // A version manager's folder is known only to the user's shell.
            var (code, output) = await Start("/bin/zsh", new[] { "-lic", "command -v " + command }, TimeSpan.FromSeconds(8)).ConfigureAwait(false);
            string line = output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith('/')) ?? "";
            return code == 0 && File.Exists(line) ? line : null;
        }

        /// <summary>Runs the agent's command; null when it worked, else its last line (never with the token in it).</summary>
        static async Task<string?> RunAsync(string exe, string[] arguments, string token)
        {
            var (code, output) = await Start(exe, arguments, TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            if (code == 0) return null;
            if (code == null) return "it didn't answer in time";
            string line = output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? $"exit code {code}";
            return line.Replace(token, "…");
        }

        static async Task<(int? Code, string Output)> Start(string exe, string[] arguments, TimeSpan limit)
        {
            var info = new ProcessStartInfo(exe)
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Home,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            foreach (string a in arguments) info.ArgumentList.Add(a);
            // An agent that is a script finds its runtime beside itself or in the folders searched.
            info.Environment["PATH"] = string.Join(Path.PathSeparator, Folders().Prepend(Path.GetDirectoryName(exe) ?? "").Distinct());
            try
            {
                using var process = Process.Start(info)!;
                process.StandardInput.Close();
                var output = process.StandardOutput.ReadToEndAsync();
                var error = process.StandardError.ReadToEndAsync();
                using var timeout = new CancellationTokenSource(limit);
                try
                {
                    await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    try { process.Kill(true); } catch (Exception) { }
                    return (null, "");
                }
                return (process.ExitCode, await output.ConfigureAwait(false) + "\n" + await error.ConfigureAwait(false));
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
            {
                return (-1, e.Message);
            }
        }
    }
}
