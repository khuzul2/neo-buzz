using System.IO.Pipelines;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using ReBuzz.Agent;
using NeoBuzz.TestSupport;
using ReBuzz.Agent.Mcp;
using static ReBuzz.Agent.Mcp.Schema;
using static ReBuzz.AgentTests.TestTools;

namespace ReBuzz.AgentTests
{
    /// <summary>CR28 (AGT-20, 21, 22, 25, 26, 29): the MCP server keeps answering when logs, messages, bodies, sessions and notifications go wrong.</summary>
    [TestFixture]
    public class McpRobustnessTests
    {
        static async Task<JsonObject?> Send(McpServer s, JsonObject m) =>
            await s.HandleAsync(m, new McpSession(), _ => Task.CompletedTask, CancellationToken.None);

        [Test]
        public async Task AReadOnlyLogStillReturnsTheResult()
        {
            string dir = TestTemp.Path("rebuzz-agent-ro-" + Guid.NewGuid().ToString("N"));
            var log = new AgentLog(dir, "ro");
            Directory.CreateDirectory(log.FilePath);   // appending to a directory fails with UnauthorizedAccessException, even for root
            var s = Server();
            s.ToolCalled += log.Write;
            var r = await Send(s, Call(1, "song_set", new JsonObject { ["tempo"] = 100 }));
            Assert.That(r!["error"], Is.Null);
            Assert.That(r["result"]!["isError"]?.GetValue<bool>() ?? false, Is.False);
            Assert.That(r["result"]!["structuredContent"]!["tempo"]!.GetValue<double>(), Is.EqualTo(100));

            var s2 = Server();
            s2.ToolCalled += _ => throw new InvalidOperationException("listener broke");
            var r2 = await Send(s2, Call(2, "song_set", new JsonObject { ["tempo"] = 90 }));
            Assert.That(r2!["error"], Is.Null, "a throwing listener never fails a finished call");
            Directory.Delete(dir, true);
        }

        [Test]
        public async Task MessagesWithWrongTypesAreInvalidRequests()
        {
            var s = Server();
            foreach (var text in new[] { "{\"jsonrpc\":2,\"method\":5}", "{\"jsonrpc\":2,\"id\":1,\"method\":5}", "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":5}", "{\"jsonrpc\":[],\"id\":1,\"method\":\"ping\"}" })
            {
                var r = await Send(s, (JsonObject)JsonNode.Parse(text)!);
                Assert.That(r!["error"]!["code"]!.GetValue<int>(), Is.EqualTo(JsonRpc.InvalidRequest), text);
            }

            using var h = new Http();
            var init = await h.Client.SendAsync(h.Post(Initialize()));
            string session = init.Headers.GetValues("Mcp-Session-Id").Single();
            foreach (var text in new[] { "{\"jsonrpc\":2,\"id\":1,\"method\":5}", "{\"jsonrpc\":2,\"method\":5}" })
            {
                var resp = await h.Client.SendAsync(h.Post(JsonNode.Parse(text)!, session));
                var body = JsonNode.Parse(await resp.Content.ReadAsStringAsync())!;
                Assert.That(body["error"]!["code"]!.GetValue<int>(), Is.EqualTo(JsonRpc.InvalidRequest), text);
            }
            // No session either: still an answer, not a closed connection.
            var noSession = await h.Client.SendAsync(h.Post(JsonNode.Parse("{\"jsonrpc\":2,\"id\":1,\"method\":5}")!));
            Assert.That(JsonNode.Parse(await noSession.Content.ReadAsStringAsync())!["error"]!["code"]!.GetValue<int>(), Is.EqualTo(JsonRpc.InvalidRequest));
            Assert.That((await h.Client.SendAsync(h.Post(Request(9, "ping"), session))).IsSuccessStatusCode, Is.True, "the server still answers");
        }

        [Test]
        public async Task StdioSurvivesMessagesWithWrongTypes()
        {
            var toServer = new Pipe();
            var fromServer = new Pipe();
            var transport = new StdioTransport(Server(), toServer.Reader.AsStream(), fromServer.Writer.AsStream());
            var run = transport.RunAsync();
            var input = toServer.Writer.AsStream();
            var output = new StreamReader(fromServer.Reader.AsStream(), Encoding.UTF8);
            await input.WriteAsync(Encoding.UTF8.GetBytes("{\"jsonrpc\":2,\"id\":1,\"method\":5}\n{\"jsonrpc\":\"2.0\",\"method\":5,\"id\":2}\n"));
            await input.FlushAsync();
            for (int i = 0; i < 2; i++)
            {
                var reply = JsonNode.Parse((await output.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)))!)!;
                Assert.That(reply["error"]!["code"]!.GetValue<int>(), Is.EqualTo(JsonRpc.InvalidRequest));
            }
            toServer.Writer.Complete();
            await run.WaitAsync(TimeSpan.FromSeconds(5));   // no faulted task rethrown at shutdown
        }

        static async Task<string> RawExchange(int port, string request, TimeSpan wait)
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync("127.0.0.1", port);
            var stream = tcp.GetStream();
            await stream.WriteAsync(Encoding.ASCII.GetBytes(request));
            var buf = new byte[4096];
            int n = await stream.ReadAsync(buf).AsTask().WaitAsync(wait);
            return Encoding.ASCII.GetString(buf, 0, n);
        }

        [Test]
        public async Task AnUnauthenticatedBigPostIsRefusedWithoutReadingTheBody()
        {
            using var h = new Http();
            // The headers promise 30 MB and no byte of body follows: only a server that checks the token first answers.
            string head = $"POST /mcp HTTP/1.1\r\nHost: 127.0.0.1:{h.Transport.Port}\r\nContent-Type: application/json\r\nContent-Length: 30000000\r\n\r\n";
            string answer = await RawExchange(h.Transport.Port, head, TimeSpan.FromSeconds(5));
            Assert.That(answer, Does.StartWith("HTTP/1.1 401"));

            string chunked = $"POST /mcp HTTP/1.1\r\nHost: 127.0.0.1:{h.Transport.Port}\r\nTransfer-Encoding: chunked\r\n\r\nFFFFFFFF\r\n";
            Assert.That(await RawExchange(h.Transport.Port, chunked, TimeSpan.FromSeconds(5)), Does.StartWith("HTTP/1.1 401"), "no token: refused before the chunks");

            string withToken = $"POST /mcp HTTP/1.1\r\nHost: 127.0.0.1:{h.Transport.Port}\r\nAuthorization: Bearer {h.Token}\r\nTransfer-Encoding: chunked\r\n\r\nFFFFFFFF\r\n";
            Assert.That(await RawExchange(h.Transport.Port, withToken, TimeSpan.FromSeconds(5)), Does.StartWith("HTTP/1.1 400"), "a negative chunk size is a bad request, not an unobserved exception");
            Assert.That((await h.Client.SendAsync(h.Post(Initialize()))).IsSuccessStatusCode, Is.True);
        }

        [Test]
        public async Task ConnectionsAreCapped()
        {
            using var h = new Http();
            var idle = new List<TcpClient>();
            try
            {
                for (int i = 0; i < HttpTransport.MaxConnections; i++)
                {
                    var c = new TcpClient();
                    await c.ConnectAsync("127.0.0.1", h.Transport.Port);
                    idle.Add(c);
                }
                await Task.Delay(300);   // let the server accept them
                using var extra = new TcpClient();
                await extra.ConnectAsync("127.0.0.1", h.Transport.Port);
                var buf = new byte[16];
                int n;
                try { n = await extra.GetStream().ReadAsync(buf).AsTask().WaitAsync(TimeSpan.FromSeconds(5)); }
                catch (IOException) { n = 0; }
                Assert.That(n, Is.EqualTo(0), "the connection over the cap is closed at once");
            }
            finally
            {
                foreach (var c in idle) c.Dispose();
            }
            await Task.Delay(300);
            Assert.That((await h.Client.SendAsync(h.Post(Initialize()))).IsSuccessStatusCode, Is.True, "slots free up again");
        }

        [Test]
        public async Task ManyInitializesStayUnderTheSessionCap()
        {
            using var h = new Http();
            string? first = null, last = null;
            for (int i = 0; i < 1000; i++)
            {
                var resp = await h.Client.SendAsync(h.Post(Initialize()));
                string id = resp.Headers.GetValues("Mcp-Session-Id").Single();
                first ??= id;
                last = id;
            }
            Assert.That(h.Transport.SessionCount, Is.LessThanOrEqualTo(HttpTransport.MaxSessions), $"SessionCount {h.Transport.SessionCount}");
            Assert.That((await h.Client.SendAsync(h.Post(Request(2, "ping"), last))).IsSuccessStatusCode, Is.True, "the newest session lives");
            Assert.That((await h.Client.SendAsync(h.Post(Request(3, "ping"), first))).StatusCode, Is.EqualTo(System.Net.HttpStatusCode.NotFound), "the oldest was evicted");
        }

        [Test]
        public async Task ProgressBurstsLeaveNoUnobservedException()
        {
            var unobserved = new List<Exception>();
            void OnUnobserved(object? s, UnobservedTaskExceptionEventArgs e) { lock (unobserved) unobserved.Add(e.Exception); }
            TaskScheduler.UnobservedTaskException += OnUnobserved;
            try
            {
                var server = Server();
                server.Tools.Add(new ToolDef
                {
                    Name = "burst",
                    Title = "Burst",
                    Description = "Reports progress 1000 times, then returns.",
                    Input = Object(null),
                    Annotations = ToolAnnotations.Read,
                    Handler = c =>
                    {
                        for (int i = 0; i < 1000; i++) c.Progress(i, 1000);
                        return Task.FromResult(ToolResult.Ok("Done."));
                    },
                });
                using var h = new Http(server);
                var init = await h.Client.SendAsync(h.Post(Initialize()));
                string session = init.Headers.GetValues("Mcp-Session-Id").Single();
                for (int round = 0; round < 3; round++)
                {
                    var r = await h.Client.SendAsync(h.Post(Call(10 + round, "burst", null, 5), session));
                    var events = (await r.Content.ReadAsStringAsync()).Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
                    Assert.That(events.Length, Is.EqualTo(1001), "1000 progress events, then the response");
                    Assert.That(events[^1], Does.Contain("\"result\""));
                }
                // A client that leaves mid-stream: the late events fail quietly.
                using (var tcp = new TcpClient())
                {
                    await tcp.ConnectAsync("127.0.0.1", h.Transport.Port);
                    string body = JsonRpc.Serialize(Call(99, "burst", null, 6));
                    string req = $"POST /mcp HTTP/1.1\r\nHost: 127.0.0.1:{h.Transport.Port}\r\nAuthorization: Bearer {h.Token}\r\nMcp-Session-Id: {session}\r\nAccept: text/event-stream\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\n\r\n{body}";
                    await tcp.GetStream().WriteAsync(Encoding.UTF8.GetBytes(req));
                }
                await Task.Delay(500);
                for (int i = 0; i < 3; i++)
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                }
                lock (unobserved) Assert.That(unobserved, Is.Empty, string.Join("; ", unobserved.Select(e => e.Message)));
            }
            finally
            {
                TaskScheduler.UnobservedTaskException -= OnUnobserved;
            }
        }

        [Test]
        public void AHugeIntegerArgumentGivesAClearError()
        {
            var server = Server();
            server.Tools.Add(new ToolDef
            {
                Name = "param_get",
                Title = "Read a parameter",
                Description = "Reads a parameter.",
                Input = Object(null, Opt("track", Integer("Track"))),
                Annotations = ToolAnnotations.Read,
                Handler = c => Task.FromResult(ToolResult.Ok($"Track {c.Int("track") ?? 0}.")),
            });
            var (error, text, _) = CallTool(server, "param_get", new JsonObject { ["track"] = 1e18 });
            Assert.That(error, Is.True);
            Assert.That(text, Does.Contain("\"track\"").And.Contain("whole number between").And.Contain("1E+18"));
            Assert.That(CallTool(server, "param_get", new JsonObject { ["track"] = 3 }).Text, Is.EqualTo("Track 3."));
        }

        sealed class Http : IDisposable
        {
            public readonly HttpTransport Transport;
            public readonly HttpClient Client = new();
            public readonly string Token = HttpTransport.NewToken();

            public Http(McpServer? server = null)
            {
                Transport = new HttpTransport(server ?? Server(), 0, Token);
                Transport.Start();
            }

            public HttpRequestMessage Post(JsonNode body, string? session = null)
            {
                var r = new HttpRequestMessage(HttpMethod.Post, Transport.Url) { Content = new StringContent(JsonRpc.Serialize(body), Encoding.UTF8, "application/json") };
                r.Headers.Accept.ParseAdd("application/json, text/event-stream");
                r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
                if (session != null) r.Headers.Add("Mcp-Session-Id", session);
                return r;
            }

            public void Dispose()
            {
                Client.Dispose();
                Transport.Dispose();
            }
        }
    }
}
