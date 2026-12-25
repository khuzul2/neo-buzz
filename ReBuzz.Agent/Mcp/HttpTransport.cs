// MCP server core (docs/specs/mcp-server.md §3.1, studio mode): Streamable HTTP on 127.0.0.1.
// A small HTTP/1.1 server over TcpListener (no http.sys URL reservations on Windows, no ASP.NET
// runtime, works on macOS): POST carries one JSON-RPC message; the answer comes back as JSON, or
// as a short SSE stream when the call reports progress. Every request needs the bearer token;
// Host and Origin must be local (no DNS rebinding); sessions are named by Mcp-Session-Id.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace ReBuzz.Agent.Mcp
{
    public sealed class HttpTransport : IDisposable
    {
        const int MaxHead = 64 * 1024;
        public const int MaxBody = 4 * 1024 * 1024;
        /// <summary>Open connections at once (AGT-22): more are closed at once.</summary>
        public const int MaxConnections = 16;
        /// <summary>Sessions kept (AGT-25): the least recently used goes first; any idle over a day goes too.</summary>
        public const int MaxSessions = 64;
        static readonly TimeSpan SessionIdle = TimeSpan.FromHours(24);
        int connections;

        readonly McpServer server;
        readonly string token;
        readonly string path;
        readonly int requestedPort;
        readonly ConcurrentDictionary<string, McpSession> sessions = new();
        readonly ConcurrentDictionary<TcpClient, byte> clients = new();
        readonly SemaphoreSlim gate = new(MaxConnections, MaxConnections);
        readonly object stateLock = new();
        TcpListener? listener;
        CancellationTokenSource? stopping;
        bool disposed;

        public HttpTransport(McpServer server, int port, string token, string path = "/mcp")
        {
            this.server = server;
            this.token = token;
            this.path = path;
            requestedPort = port;
        }

        /// <summary>The port in use (the requested one, or the one the OS chose for 0).</summary>
        public int Port { get; private set; }
        public string Url => $"http://127.0.0.1:{Port}{path}";
        public int SessionCount => sessions.Count;

        /// <summary>A new random bearer token (URL-safe).</summary>
        public static string NewToken() =>
            Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        public void Start()
        {
            lock (stateLock)
            {
                if (disposed) throw new ObjectDisposedException(nameof(HttpTransport));
                listener = new TcpListener(IPAddress.Loopback, requestedPort);
                listener.Start();
                Port = ((IPEndPoint)listener.LocalEndpoint).Port;
                stopping = new CancellationTokenSource();
                _ = AcceptLoop(stopping.Token);
            }
        }

        public void Dispose()
        {
            TcpListener? l;
            CancellationTokenSource? cts;
            lock (stateLock)
            {
                if (disposed) return;
                disposed = true;
                l = listener;
                listener = null;
                cts = stopping;
                stopping = null;
            }
            try { cts?.Cancel(); } catch (ObjectDisposedException) { }
            try { l?.Stop(); } catch (SocketException) { }
            foreach (var client in clients.Keys)
            {
                if (clients.TryRemove(client, out _))
                    CloseClient(client);
            }
            sessions.Clear();
            try { cts?.Dispose(); } catch (Exception) { }
            try { gate.Dispose(); } catch (Exception) { }
        }

        static void CloseClient(TcpClient client)
        {
            try { client.Client?.Shutdown(SocketShutdown.Both); } catch (Exception) { }
            try { client.Close(); } catch (Exception) { }
            try { client.Dispose(); } catch (Exception) { }
        }

        async Task AcceptLoop(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    var l = listener;
                    if (l == null) return;
                    client = await l.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                }
                catch (Exception) when (disposed || ct.IsCancellationRequested || listener == null)
                {
                    return;
                }
                catch (SocketException)
                {
                    continue;
                }

                bool acquiredGate = false;
                try
                {
                    acquiredGate = gate.Wait(0);
                }
                catch (ObjectDisposedException)
                {
                    CloseClient(client);
                    return;
                }

                if (!acquiredGate || Interlocked.Increment(ref connections) > MaxConnections)
                {
                    if (acquiredGate)
                    {
                        Interlocked.Decrement(ref connections);
                        try { gate.Release(); } catch (ObjectDisposedException) { }
                    }
                    CloseClient(client);
                    continue;
                }

                bool tracked = false;
                lock (stateLock)
                {
                    if (!disposed)
                    {
                        clients[client] = 0;
                        tracked = true;
                    }
                }
                if (!tracked)
                {
                    Interlocked.Decrement(ref connections);
                    try { gate.Release(); } catch (ObjectDisposedException) { }
                    CloseClient(client);
                    return;
                }
                _ = ServeAndCount(client, ct);
            }
        }

        async Task ServeAndCount(TcpClient client, CancellationToken ct)
        {
            try { await Serve(client, ct).ConfigureAwait(false); }
            finally
            {
                clients.TryRemove(client, out _);
                Interlocked.Decrement(ref connections);
                try { gate.Release(); } catch (ObjectDisposedException) { }
                CloseClient(client);
            }
        }

        sealed class Request
        {
            public string Method = "", Target = "", Version = "";
            public readonly Dictionary<string, string> Headers = new(StringComparer.OrdinalIgnoreCase);
            public string? Header(string name) => Headers.TryGetValue(name, out var v) ? v : null;
        }

        async Task Serve(TcpClient client, CancellationToken ct)
        {
            using (client)
            {
                client.NoDelay = true;
                var stream = client.GetStream();
                var reader = new BufferedReader(stream);
                try
                {
                    while (!ct.IsCancellationRequested)
                    {
                        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        idle.CancelAfter(TimeSpan.FromMinutes(5));
                        var request = await ReadHead(reader, idle.Token).ConfigureAwait(false);
                        if (request == null) return;
                        bool keepAlive = await Respond(request, reader, stream, ct, idle.Token).ConfigureAwait(false);
                        if (!keepAlive || string.Equals(request.Header("Connection"), "close", StringComparison.OrdinalIgnoreCase)) return;
                    }
                }
                catch (Exception e) when (e is IOException or OperationCanceledException or SocketException or ObjectDisposedException)
                {
                    // Client went away, idled out, or server was disposed.
                }
                catch (HttpError e)
                {
                    try { await WriteText(stream, e.Status, e.Message, close: true).ConfigureAwait(false); } catch (Exception) { }
                }
                catch (Exception)
                {
                    // Anything else a request can throw (a malformed message): answer 400 and close, never leave it unobserved.
                    try { await WriteText(stream, 400, "Bad request.", close: true).ConfigureAwait(false); } catch (Exception) { }
                }
            }
        }

        sealed class HttpError : Exception
        {
            public HttpError(int status, string message) : base(message) => Status = status;
            public int Status { get; }
        }

        /// <summary>The request line and headers only: the body is streamed after Host, Origin and the token are checked.</summary>
        static async Task<Request?> ReadHead(BufferedReader reader, CancellationToken ct)
        {
            string? line = await reader.ReadLine(MaxHead, ct).ConfigureAwait(false);
            if (line == null) return null;
            while (line.Length == 0)   // tolerate stray CRLFs between requests
            {
                line = await reader.ReadLine(MaxHead, ct).ConfigureAwait(false);
                if (line == null) return null;
            }
            var parts = line.Split(' ');
            if (parts.Length != 3) throw new HttpError(400, "Bad request line");
            var r = new Request { Method = parts[0], Target = parts[1], Version = parts[2] };
            int headBytes = line.Length;
            while (true)
            {
                string? h = await reader.ReadLine(MaxHead, ct).ConfigureAwait(false);
                if (h == null) return null;
                if (h.Length == 0) break;
                headBytes += h.Length;
                if (headBytes > MaxHead) throw new HttpError(431, "Headers too large");
                int colon = h.IndexOf(':');
                if (colon <= 0) throw new HttpError(400, "Bad header");
                string name = h.Substring(0, colon).Trim(), value = h.Substring(colon + 1).Trim();
                r.Headers[name] = r.Headers.TryGetValue(name, out var prev) ? prev + ", " + value : value;
            }
            return r;
        }

        static BodyStream OpenBodyStream(Request r, BufferedReader reader)
        {
            if (string.Equals(r.Header("Transfer-Encoding"), "chunked", StringComparison.OrdinalIgnoreCase))
                return new ChunkedBodyStream(reader, MaxBody);
            if (r.Header("Content-Length") is string cl)
            {
                if (!long.TryParse(cl, out long length) || length < 0) throw new HttpError(400, "Bad Content-Length");
                if (length > MaxBody) throw new HttpError(413, "Body too large");
                return length == 0 ? EmptyBodyStream.Instance : new ContentLengthBodyStream(reader, (int)length);
            }
            return EmptyBodyStream.Instance;
        }

        bool LocalHost(string? host)
        {
            if (host == null) return false;
            string h = host.ToLowerInvariant();
            foreach (var name in new[] { "127.0.0.1", "localhost", "[::1]" })
                if (h == name || h == $"{name}:{Port}") return true;
            return false;
        }

        static bool LocalOrigin(string? origin)
        {
            if (origin == null || origin == "null") return origin == null;
            if (!Uri.TryCreate(origin, UriKind.Absolute, out var u)) return false;
            return u.Host == "127.0.0.1" || u.Host == "localhost" || u.Host == "[::1]" || u.Host == "::1";
        }

        bool Authorized(string? authorization)
        {
            if (authorization == null || !authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return false;
            var given = Encoding.UTF8.GetBytes(authorization.Substring(7).Trim());
            var expected = Encoding.UTF8.GetBytes(token);
            return given.Length == expected.Length && CryptographicOperations.FixedTimeEquals(given, expected);
        }

        /// <summary>Answers one request; false when the connection must close afterwards.</summary>
        async Task<bool> Respond(Request r, BufferedReader reader, NetworkStream stream, CancellationToken ct, CancellationToken readToken)
        {
            string target = r.Target;
            int q = target.IndexOf('?');
            if (q >= 0) target = target.Substring(0, q);
            if (!LocalHost(r.Header("Host"))) return await WriteText(stream, 403, "Forbidden: this server only answers to localhost.", close: true).ConfigureAwait(false);
            if (!LocalOrigin(r.Header("Origin"))) return await WriteText(stream, 403, "Forbidden: requests from web pages are not allowed.", close: true).ConfigureAwait(false);
            // The body has not been read yet, so every refusal before this point closes the connection.
            if (target != path) return await WriteText(stream, 404, $"Not found. The MCP endpoint is {path}.", close: true).ConfigureAwait(false);
            if (!Authorized(r.Header("Authorization")))
                return await Write(stream, 401, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes($"Unauthorized: send the token shown in {Product.Name} (Settings → Agent, Preferences ▸ Agent) as a bearer token."),
                    new[] { ("WWW-Authenticate", $"Bearer realm=\"{Product.Name}\""), ("Connection", "close") }).ConfigureAwait(false);

            using var body = OpenBodyStream(r, reader);

            switch (r.Method)
            {
                case "POST":
                    return await Post(r, body, stream, ct, readToken).ConfigureAwait(false);
                case "DELETE":
                    await body.DrainAsync(readToken).ConfigureAwait(false);
                    if (r.Header("Mcp-Session-Id") is string sid && sessions.TryRemove(sid, out _))
                        return await Write(stream, 200, null, Array.Empty<byte>()).ConfigureAwait(false);
                    return await WriteText(stream, 404, "Unknown session.").ConfigureAwait(false);
                case "GET":
                    await body.DrainAsync(readToken).ConfigureAwait(false);
                    // No server-initiated stream (yet): the spec lets a server answer 405 here.
                    return await Write(stream, 405, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("This server sends no standalone event stream."), new[] { ("Allow", "POST, DELETE") }).ConfigureAwait(false);
                default:
                    await body.DrainAsync(readToken).ConfigureAwait(false);
                    return await Write(stream, 405, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Method not allowed."), new[] { ("Allow", "POST, DELETE") }).ConfigureAwait(false);
            }
        }

        async Task<bool> Post(Request r, BodyStream body, NetworkStream stream, CancellationToken ct, CancellationToken readToken)
        {
            var (node, parseError) = await JsonRpc.TryParseAsync(body, readToken).ConfigureAwait(false);
            if (node == null)
            {
                if (body.CanDrainSmallRemainder)
                {
                    await body.DrainAsync(readToken).ConfigureAwait(false);
                    return await WriteJson(stream, 400, parseError!).ConfigureAwait(false);
                }
                return await WriteJson(stream, 400, parseError!, new[] { ("Connection", "close") }).ConfigureAwait(false);
            }
            await body.DrainAsync(readToken).ConfigureAwait(false);

            var messages = node is JsonArray arr ? arr.OfType<JsonObject>().ToList() : node is JsonObject o ? new List<JsonObject> { o } : new List<JsonObject>();
            if (messages.Count == 0) return await WriteJson(stream, 400, JsonRpc.Error(null, JsonRpc.InvalidRequest, "Invalid request: expected a JSON-RPC message.")).ConfigureAwait(false);

            McpSession session;
            var extraHeaders = new List<(string, string)>();
            bool initialize = messages.Count == 1 && messages[0]["method"] is JsonValue mv && mv.TryGetValue(out string? methodName) && methodName == "initialize";
            if (initialize)
            {
                session = McpSession.ForTransport();
                AddSession(session);
                extraHeaders.Add(("Mcp-Session-Id", session.Id));
            }
            else
            {
                string? sid = r.Header("Mcp-Session-Id");
                if (sid == null) return await WriteJson(stream, 400, JsonRpc.Error(null, JsonRpc.InvalidRequest, "Missing Mcp-Session-Id header: send initialize first.")).ConfigureAwait(false);
                if (!sessions.TryGetValue(sid, out session!)) return await WriteJson(stream, 404, JsonRpc.Error(null, JsonRpc.InvalidRequest, "Unknown or expired session: initialize again.")).ConfigureAwait(false);
                session.Touch();
            }

            var requests = messages.Where(JsonRpc.IsRequest).ToList();
            if (requests.Count == 0)
            {
                // Notifications and responses: 202, unless one was malformed (then its InvalidRequest answer).
                JsonObject? refused = null;
                foreach (var m in messages) refused ??= await server.HandleAsync(m, session, _ => Task.CompletedTask, ct).ConfigureAwait(false);
                if (refused != null) return await WriteJson(stream, 400, refused).ConfigureAwait(false);
                return await Write(stream, 202, null, Array.Empty<byte>()).ConfigureAwait(false);
            }

            bool sse = (r.Header("Accept") ?? "").Contains("text/event-stream", StringComparison.OrdinalIgnoreCase)
                       && requests.Any(m => m["params"]?["_meta"]?["progressToken"] != null);
            if (!sse)
            {
                var responses = new List<JsonObject>();
                foreach (var m in messages)
                {
                    var resp = await server.HandleAsync(m, session, _ => Task.CompletedTask, ct).ConfigureAwait(false);
                    if (resp != null) responses.Add(resp);
                }
                JsonNode respBody = node is JsonArray ? new JsonArray(responses.Select(x => (JsonNode)x).ToArray()) : responses[0];
                return await WriteJson(stream, 200, respBody, extraHeaders).ConfigureAwait(false);
            }

            // SSE: progress notifications as they come, then the response; then the stream ends.
            var head = new StringBuilder();
            head.Append("HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nCache-Control: no-cache\r\nConnection: close\r\n");
            foreach (var (k, v) in extraHeaders) head.Append(k).Append(": ").Append(v).Append("\r\n");
            head.Append("\r\n");
            var writeLock = new SemaphoreSlim(1, 1);
            async Task Event(JsonNode message)
            {
                byte[] bytes = Encoding.UTF8.GetBytes("event: message\ndata: " + JsonRpc.Serialize(message) + "\n\n");
                bool held = false;
                try
                {
                    await writeLock.WaitAsync().ConfigureAwait(false);
                    held = true;
                    await stream.WriteAsync(bytes).ConfigureAwait(false);
                    await stream.FlushAsync().ConfigureAwait(false);
                }
                catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException)
                {
                    // The client went away: a late progress event has nowhere to go.
                }
                finally
                {
                    if (held) writeLock.Release();
                }
            }
            try
            {
                await stream.WriteAsync(Encoding.ASCII.GetBytes(head.ToString()), ct).ConfigureAwait(false);
                foreach (var m in messages)
                {
                    // HandleAsync waits for the notifications of its call, so none is left when the response goes out.
                    var resp = await server.HandleAsync(m, session, n => Event(n), ct).ConfigureAwait(false);
                    if (resp != null) await Event(resp).ConfigureAwait(false);
                }
            }
            finally
            {
                writeLock.Dispose();
            }
            return false;
        }

        /// <summary>Keeps at most <see cref="MaxSessions"/>: sessions idle for over a day go first, then the least recently used.</summary>
        void AddSession(McpSession session)
        {
            foreach (var old in sessions.Values)
                if (System.Diagnostics.Stopwatch.GetElapsedTime(old.LastUsed) > SessionIdle) sessions.TryRemove(old.Id, out _);
            while (sessions.Count >= MaxSessions)
            {
                var oldest = sessions.Values.OrderBy(s => s.LastUsed).FirstOrDefault();
                if (oldest == null || !sessions.TryRemove(oldest.Id, out _)) break;
            }
            sessions[session.Id] = session;
        }

        static Task<bool> WriteJson(NetworkStream stream, int status, JsonNode body, IEnumerable<(string, string)>? headers = null) =>
            Write(stream, status, "application/json", Encoding.UTF8.GetBytes(JsonRpc.Serialize(body)), headers);

        static Task<bool> WriteText(NetworkStream stream, int status, string text, bool close = false) =>
            Write(stream, status, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(text), close ? new[] { ("Connection", "close") } : null);

        static async Task<bool> Write(NetworkStream stream, int status, string? contentType, byte[] body, IEnumerable<(string, string)>? headers = null)
        {
            var sb = new StringBuilder();
            sb.Append("HTTP/1.1 ").Append(status).Append(' ').Append(Reason(status)).Append("\r\n");
            if (contentType != null) sb.Append("Content-Type: ").Append(contentType).Append("\r\n");
            sb.Append("Content-Length: ").Append(body.Length).Append("\r\n");
            bool close = false;
            if (headers != null)
                foreach (var (k, v) in headers)
                {
                    sb.Append(k).Append(": ").Append(v).Append("\r\n");
                    if (k == "Connection" && v == "close") close = true;
                }
            sb.Append("\r\n");
            await stream.WriteAsync(Encoding.ASCII.GetBytes(sb.ToString())).ConfigureAwait(false);
            if (body.Length > 0) await stream.WriteAsync(body).ConfigureAwait(false);
            await stream.FlushAsync().ConfigureAwait(false);
            return !close;
        }

        static string Reason(int status) => status switch
        {
            200 => "OK",
            202 => "Accepted",
            400 => "Bad Request",
            401 => "Unauthorized",
            403 => "Forbidden",
            404 => "Not Found",
            405 => "Method Not Allowed",
            413 => "Payload Too Large",
            431 => "Request Header Fields Too Large",
            _ => "Error",
        };

        /// <summary>Reads lines and bounded slices from a stream with its own 16 KB buffer.</summary>
        sealed class BufferedReader
        {
            readonly Stream stream;
            readonly byte[] buffer = new byte[16 * 1024];
            int start, end;

            public BufferedReader(Stream stream) => this.stream = stream;

            async Task<bool> Fill(CancellationToken ct)
            {
                if (start > 0 && start == end) start = end = 0;
                if (end == buffer.Length)
                {
                    Array.Copy(buffer, start, buffer, 0, end - start);
                    end -= start;
                    start = 0;
                }
                int n = await stream.ReadAsync(buffer.AsMemory(end, buffer.Length - end), ct).ConfigureAwait(false);
                if (n <= 0) return false;
                end += n;
                return true;
            }

            /// <summary>A line without its CRLF; null at end of stream.</summary>
            public async Task<string?> ReadLine(int limit, CancellationToken ct)
            {
                var line = new MemoryStream();
                while (true)
                {
                    for (int i = start; i < end; i++)
                    {
                        if (buffer[i] != (byte)'\n') continue;
                        line.Write(buffer, start, i - start);
                        start = i + 1;
                        var bytes = line.ToArray();
                        int len = bytes.Length > 0 && bytes[^1] == (byte)'\r' ? bytes.Length - 1 : bytes.Length;
                        return Encoding.ASCII.GetString(bytes, 0, len);
                    }
                    line.Write(buffer, start, end - start);
                    start = end;
                    if (line.Length > limit) throw new HttpError(431, "Line too long");
                    if (!await Fill(ct).ConfigureAwait(false)) return line.Length == 0 ? null : Encoding.ASCII.GetString(line.ToArray());
                }
            }

            public async ValueTask<int> ReadUpToAsync(Memory<byte> destination, int maxBytes, CancellationToken ct)
            {
                int cap = Math.Min(destination.Length, maxBytes);
                if (cap <= 0) return 0;
                if (start < end)
                {
                    int take = Math.Min(cap, end - start);
                    buffer.AsMemory(start, take).CopyTo(destination);
                    start += take;
                    return take;
                }
                start = end = 0;
                return await stream.ReadAsync(destination.Slice(0, cap), ct).ConfigureAwait(false);
            }
        }

        abstract class BodyStream : Stream
        {
            public abstract bool CanDrainSmallRemainder { get; }
            public async Task DrainAsync(CancellationToken ct)
            {
                byte[]? scratch = null;
                while (true)
                {
                    scratch ??= new byte[4096];
                    int n = await ReadAsync(scratch.AsMemory(), ct).ConfigureAwait(false);
                    if (n == 0) break;
                }
            }
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        sealed class EmptyBodyStream : BodyStream
        {
            public static readonly EmptyBodyStream Instance = new();
            public override bool CanDrainSmallRemainder => true;
            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => new(0);
        }

        sealed class ContentLengthBodyStream : BodyStream
        {
            readonly BufferedReader reader;
            int remaining;

            public ContentLengthBodyStream(BufferedReader reader, int length)
            {
                this.reader = reader;
                remaining = length;
            }

            public override bool CanDrainSmallRemainder => remaining <= 64 * 1024;

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                if (remaining == 0 || buffer.Length == 0) return 0;
                int n = await reader.ReadUpToAsync(buffer, remaining, cancellationToken).ConfigureAwait(false);
                if (n <= 0) throw new IOException("Connection closed mid-body");
                remaining -= n;
                return n;
            }
        }

        sealed class ChunkedBodyStream : BodyStream
        {
            readonly BufferedReader reader;
            readonly int maxBytes;
            long totalRead;
            int chunkRemaining;
            bool eof;

            public ChunkedBodyStream(BufferedReader reader, int maxBytes)
            {
                this.reader = reader;
                this.maxBytes = maxBytes;
            }

            public override bool CanDrainSmallRemainder => eof;

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                if (eof || buffer.Length == 0) return 0;
                while (chunkRemaining == 0)
                {
                    string sizeLine = await reader.ReadLine(1024, cancellationToken).ConfigureAwait(false) ?? throw new HttpError(400, "Truncated chunk");
                    int semi = sizeLine.IndexOf(';');
                    if (!int.TryParse((semi >= 0 ? sizeLine.Substring(0, semi) : sizeLine).Trim(), System.Globalization.NumberStyles.AllowHexSpecifier, System.Globalization.CultureInfo.InvariantCulture, out int size) || size < 0)
                        throw new HttpError(400, "Bad chunk size");
                    if (size == 0)
                    {
                        while ((await reader.ReadLine(MaxHead, cancellationToken).ConfigureAwait(false))?.Length > 0) { }
                        eof = true;
                        return 0;
                    }
                    if (totalRead + size > maxBytes) throw new HttpError(413, "Body too large");
                    totalRead += size;
                    chunkRemaining = size;
                }
                int n = await reader.ReadUpToAsync(buffer, chunkRemaining, cancellationToken).ConfigureAwait(false);
                if (n <= 0) throw new IOException("Connection closed mid-chunk");
                chunkRemaining -= n;
                if (chunkRemaining == 0)
                    await reader.ReadLine(16, cancellationToken).ConfigureAwait(false);
                return n;
            }
        }
    }
}
