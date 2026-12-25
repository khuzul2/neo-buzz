using System.Diagnostics;
using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using ReBuzz.Agent.Mcp;
using static ReBuzz.Agent.Mcp.Schema;
using static ReBuzz.AgentTests.TestTools;

namespace ReBuzz.AgentTests
{
    /// <summary>
    /// AUD3-02 gates for HttpTransport &amp; McpServer: Dispose() closes open SSE/keep-alive sockets promptly,
    /// MaxBody (4 MB) rejects oversized POSTs with HTTP 413 without multi-hundred-MB allocation while streaming
    /// valid payloads directly via JsonNode.ParseAsync, and tools/call before initialize is rejected.
    /// </summary>
    [TestFixture]
    public class Aud3McpTransportTests
    {
        [Test]
        public async Task DisposeTerminatesOpenStreamingMcpSocketPromptly()
        {
            var server = Server();
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            server.Tools.Add(new ToolDef
            {
                Name = "long_stream",
                Title = "Long stream",
                Description = "Streams progress and waits until canceled.",
                Input = Object(null),
                Annotations = ToolAnnotations.Read,
                Handler = async c =>
                {
                    c.Progress(1, 10, "streaming");
                    started.TrySetResult();
                    await Task.Delay(TimeSpan.FromSeconds(30), c.Cancellation);
                    return ToolResult.Ok("Done.");
                },
            });

            string token = HttpTransport.NewToken();
            var transport = new HttpTransport(server, 0, token);
            transport.Start();

            using var initClient = new HttpClient();
            var initReq = new HttpRequestMessage(HttpMethod.Post, transport.Url)
            {
                Content = new StringContent(JsonRpc.Serialize(Initialize()), Encoding.UTF8, "application/json"),
            };
            initReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var initResp = await initClient.SendAsync(initReq);
            string sessionId = initResp.Headers.GetValues("Mcp-Session-Id").Single();
            initClient.Dispose();

            using var raw = new TcpClient();
            await raw.ConnectAsync("127.0.0.1", transport.Port);
            var net = raw.GetStream();
            string body = JsonRpc.Serialize(Call(42, "long_stream", null, "prog-1"));
            string requestText =
                $"POST /mcp HTTP/1.1\r\n" +
                $"Host: 127.0.0.1:{transport.Port}\r\n" +
                $"Authorization: Bearer {token}\r\n" +
                $"Mcp-Session-Id: {sessionId}\r\n" +
                $"Accept: text/event-stream\r\n" +
                $"Content-Type: application/json\r\n" +
                $"Content-Length: {Encoding.UTF8.GetByteCount(body)}\r\n\r\n" +
                body;
            await net.WriteAsync(Encoding.UTF8.GetBytes(requestText));
            await net.FlushAsync();

            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Read initial SSE header/chunk so we know the SSE stream is open on the wire.
            var firstBuf = new byte[1024];
            int firstRead = await net.ReadAsync(firstBuf).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(Encoding.UTF8.GetString(firstBuf, 0, firstRead), Does.Contain("text/event-stream"));

            // Now dispose HttpTransport while the 30 s tool call is still streaming; the open socket must close promptly.
            var sw = Stopwatch.StartNew();
            transport.Dispose();

            var drainBuf = new byte[1024];
            try
            {
                while (true)
                {
                    int n = await net.ReadAsync(drainBuf).AsTask().WaitAsync(TimeSpan.FromSeconds(2));
                    if (n == 0) break;
                }
            }
            catch (IOException)
            {
                // Socket reset/closed promptly by Dispose().
            }
            catch (SocketException)
            {
            }
            sw.Stop();
            Assert.That(sw.Elapsed, Is.LessThan(TimeSpan.FromSeconds(1.5)), "Dispose() terminated the open streaming /mcp socket promptly");
        }

        [Test]
        public async Task OversizedPostAbove4MbReturns413WithoutLargeAllocation()
        {
            Assert.That(HttpTransport.MaxBody, Is.EqualTo(4 * 1024 * 1024));

            string token = HttpTransport.NewToken();
            using var transport = new HttpTransport(Server(), 0, token);
            transport.Start();

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            long memBefore = GC.GetTotalMemory(false);

            // 1. Content-Length > 4 MB (e.g. 50 MB declared): rejected immediately with HTTP 413 before reading/allocating body.
            using (var tcp = new TcpClient())
            {
                await tcp.ConnectAsync("127.0.0.1", transport.Port);
                var stream = tcp.GetStream();
                string headers =
                    $"POST /mcp HTTP/1.1\r\n" +
                    $"Host: 127.0.0.1:{transport.Port}\r\n" +
                    $"Authorization: Bearer {token}\r\n" +
                    $"Content-Type: application/json\r\n" +
                    $"Content-Length: {50 * 1024 * 1024}\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(headers));
                var replyBuf = new byte[1024];
                int n = await stream.ReadAsync(replyBuf).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
                string reply = Encoding.ASCII.GetString(replyBuf, 0, n);
                Assert.That(reply, Does.StartWith("HTTP/1.1 413"));
            }

            // 2. Chunked POST exceeding 4 MB across chunks: rejected cleanly with HTTP 413 without multi-hundred-MB allocation.
            using (var tcp = new TcpClient())
            {
                await tcp.ConnectAsync("127.0.0.1", transport.Port);
                var stream = tcp.GetStream();
                string headers =
                    $"POST /mcp HTTP/1.1\r\n" +
                    $"Host: 127.0.0.1:{transport.Port}\r\n" +
                    $"Authorization: Bearer {token}\r\n" +
                    $"Content-Type: application/json\r\n" +
                    $"Transfer-Encoding: chunked\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(headers));

                // First chunk: valid JSON prefix; next chunks push total > 4 MB.
                byte[] chunk = Encoding.ASCII.GetBytes(new string('a', 1024 * 1024));
                byte[] prefix = Encoding.ASCII.GetBytes("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\",\"pad\":\"");
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"{prefix.Length:X}\r\n"));
                await stream.WriteAsync(prefix);
                await stream.WriteAsync(Encoding.ASCII.GetBytes("\r\n"));

                try
                {
                    for (int i = 0; i < 5; i++)
                    {
                        await stream.WriteAsync(Encoding.ASCII.GetBytes($"{chunk.Length:X}\r\n"));
                        await stream.WriteAsync(chunk);
                        await stream.WriteAsync(Encoding.ASCII.GetBytes("\r\n"));
                    }
                }
                catch (IOException)
                {
                    // Server may close as soon as the 5th chunk header crosses 4 MB.
                }

                var replyBuf = new byte[1024];
                int n = await stream.ReadAsync(replyBuf).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
                string reply = Encoding.ASCII.GetString(replyBuf, 0, n);
                Assert.That(reply, Does.StartWith("HTTP/1.1 413"));
            }

            long memDelta = Math.Max(0, GC.GetTotalMemory(false) - memBefore);
            Assert.That(memDelta, Is.LessThan(32L * 1024 * 1024), $"oversized POSTs stayed bounded (delta {memDelta / (1024.0 * 1024.0):F1} MB)");

            // 3. Valid ~1.5 MB JSON POST under the 4 MB cap still parses cleanly via streaming JsonNode.ParseAsync.
            using var client = new HttpClient();
            var init = new HttpRequestMessage(HttpMethod.Post, transport.Url)
            {
                Content = new StringContent(JsonRpc.Serialize(Initialize()), Encoding.UTF8, "application/json"),
            };
            init.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var initResp = await client.SendAsync(init);
            Assert.That(initResp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            string sid = initResp.Headers.GetValues("Mcp-Session-Id").Single();

            string bigName = new string('x', 1500 * 1024);
            var setCall = Call(2, "song_set", new JsonObject { ["tempo"] = 128, ["name"] = bigName });
            var post = new HttpRequestMessage(HttpMethod.Post, transport.Url)
            {
                Content = new StringContent(JsonRpc.Serialize(setCall), Encoding.UTF8, "application/json"),
            };
            post.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            post.Headers.Add("Mcp-Session-Id", sid);
            var postResp = await client.SendAsync(post);
            Assert.That(postResp.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            var json = JsonNode.Parse(await postResp.Content.ReadAsStringAsync())!;
            Assert.That(json["result"]!["structuredContent"]!["tempo"]!.GetValue<double>(), Is.EqualTo(128));
        }

        [Test]
        public async Task ToolsCallBeforeInitializeIsRejectedAcrossServerStdioAndHttp()
        {
            var server = Server();

            // 1. Direct McpServer with uninitialized wire session.
            var uninit = McpSession.ForTransport();
            Assert.That(uninit.Initialized, Is.False);
            var preCall = await server.HandleAsync(Call(1, "song_set", new JsonObject { ["tempo"] = 110 }), uninit, _ => Task.CompletedTask);
            Assert.That(preCall!["error"]!["code"]!.GetValue<int>(), Is.EqualTo(JsonRpc.InvalidRequest));
            Assert.That(preCall["error"]!["message"]!.GetValue<string>(), Does.Contain("initialize"));

            var prePrompt = await server.HandleAsync(Request(2, "prompts/get", new JsonObject { ["name"] = "compose", ["arguments"] = new JsonObject { ["genre"] = "ambient" } }), uninit, _ => Task.CompletedTask);
            Assert.That(prePrompt!["error"]!["code"]!.GetValue<int>(), Is.EqualTo(JsonRpc.InvalidRequest));

            var preRes = await server.HandleAsync(Request(3, "resources/read", new JsonObject { ["uri"] = "rebuzz://guides/workflow" }), uninit, _ => Task.CompletedTask);
            Assert.That(preRes!["error"]!["code"]!.GetValue<int>(), Is.EqualTo(JsonRpc.InvalidRequest));

            var initReply = await server.HandleAsync(Initialize(4), uninit, _ => Task.CompletedTask);
            Assert.That(initReply!["result"], Is.Not.Null);
            Assert.That(uninit.Initialized, Is.True);

            var postCall = await server.HandleAsync(Call(5, "song_set", new JsonObject { ["tempo"] = 110 }), uninit, _ => Task.CompletedTask);
            Assert.That(postCall!["error"], Is.Null);
            Assert.That(postCall["result"]!["structuredContent"]!["tempo"]!.GetValue<double>(), Is.EqualTo(110));

            // 2. StdioTransport: tools/call before initialize is rejected; after initialize it succeeds.
            var toServer = new Pipe();
            var fromServer = new Pipe();
            var stdio = new StdioTransport(server, toServer.Reader.AsStream(), fromServer.Writer.AsStream());
            var run = stdio.RunAsync();
            var writer = toServer.Writer.AsStream();
            var reader = new StreamReader(fromServer.Reader.AsStream(), Encoding.UTF8);

            await writer.WriteAsync(Encoding.UTF8.GetBytes(JsonRpc.Serialize(Call(1, "song_set", new JsonObject { ["tempo"] = 100 })) + "\n"));
            await writer.FlushAsync();
            var stdioRejected = JsonNode.Parse((await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)))!)!;
            Assert.That(stdioRejected["error"]!["code"]!.GetValue<int>(), Is.EqualTo(JsonRpc.InvalidRequest));

            await writer.WriteAsync(Encoding.UTF8.GetBytes(JsonRpc.Serialize(Initialize(2)) + "\n"));
            await writer.FlushAsync();
            var stdioInit = JsonNode.Parse((await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)))!)!;
            Assert.That(stdioInit["result"], Is.Not.Null);

            await writer.WriteAsync(Encoding.UTF8.GetBytes(JsonRpc.Serialize(Call(3, "song_set", new JsonObject { ["tempo"] = 105 })) + "\n"));
            await writer.FlushAsync();
            var stdioOk = JsonNode.Parse((await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)))!)!;
            Assert.That(stdioOk["result"]!["structuredContent"]!["tempo"]!.GetValue<double>(), Is.EqualTo(105));

            toServer.Writer.Complete();
            await run.WaitAsync(TimeSpan.FromSeconds(5));

            // 3. HttpTransport: tools/call without initialize (or with unknown session id) is rejected.
            string token = HttpTransport.NewToken();
            using var http = new HttpTransport(server, 0, token);
            http.Start();
            using var client = new HttpClient();

            var noInitReq = new HttpRequestMessage(HttpMethod.Post, http.Url)
            {
                Content = new StringContent(JsonRpc.Serialize(Call(1, "song_set", new JsonObject { ["tempo"] = 95 })), Encoding.UTF8, "application/json"),
            };
            noInitReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var noInitResp = await client.SendAsync(noInitReq);
            Assert.That(noInitResp.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            var noInitJson = JsonNode.Parse(await noInitResp.Content.ReadAsStringAsync())!;
            Assert.That(noInitJson["error"]!["code"]!.GetValue<int>(), Is.EqualTo(JsonRpc.InvalidRequest));
        }
    }
}
