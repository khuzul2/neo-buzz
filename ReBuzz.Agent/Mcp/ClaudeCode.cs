// Fork: the lines that connect Claude Code to the app's MCP server, one source for ReBuzz.exe's agent
// connection window (Ctrl+Shift+A), the studio's Preferences ▸ Agent and rebuzz-headless's help. The server
// is registered under the app's MCP name (Product.McpName), so its tools show as mcp__neobuzz-live__<tool>.

namespace ReBuzz.Agent.Mcp
{
    public static class ClaudeCode
    {
        /// <summary>The app's server over Streamable HTTP, with its bearer token, for every folder (studio mode).</summary>
        public static string HttpCommand(string url, string token) =>
            $"claude mcp add --scope user --transport http {Product.McpName} {url} --header \"Authorization: Bearer {token}\"";

        /// <summary>
        /// The lines the app shows to paste: an earlier entry goes first, as `add` refuses a name it has (with a new token, say).
        /// Two lines, because no one separator works in every shell.
        /// </summary>
        public static string HttpLines(string url, string token) =>
            $"claude {string.Join(" ", RemoveArguments)}\n{HttpCommand(url, token)}";

        internal static string[] RemoveArguments => new[] { "mcp", "remove", "--scope", "user", Product.McpName };

        internal static string[] HttpArguments(string url, string token) =>
            new[] { "mcp", "add", "--scope", "user", "--transport", "http", Product.McpName, url, "--header", $"Authorization: Bearer {token}" };

        /// <summary>
        /// A server Claude Code starts itself, on stdio: <c>rebuzz-headless --agent</c>.
        /// A path is quoted (it may hold spaces, and backslashes a shell would eat); a bare command name isn't.
        /// </summary>
        public static string StdioCommand(string executable) =>
            $"claude mcp add {Product.McpName} -- {Quote(executable)} --agent";

        static string Quote(string path) => path.IndexOfAny(new[] { ' ', '\t', '\\', '/' }) >= 0 ? "\"" + path + "\"" : path;
    }
}
