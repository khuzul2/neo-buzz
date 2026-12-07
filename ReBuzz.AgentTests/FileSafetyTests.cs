using System.Text;
using System.Text.Json.Nodes;
using NeoBuzz.TestSupport;
using ReBuzz.Agent.App;
using ReBuzz.Agent.Audio;
using ReBuzz.Agent.Mcp;

namespace ReBuzz.AgentTests
{
    /// <summary>CR9 (AGT-2, AGT-14, AGT-36): what the agent reads and writes on disk cannot hang, replace a foreign file or lose an old one.</summary>
    [TestFixture]
    public class FileSafetyTests
    {
        static byte[] Riff(params byte[][] chunks)
        {
            using var m = new MemoryStream();
            using var w = new BinaryWriter(m);
            w.Write(Encoding.ASCII.GetBytes("RIFF"));
            w.Write(4 + chunks.Sum(c => c.Length));
            w.Write(Encoding.ASCII.GetBytes("WAVE"));
            foreach (var c in chunks) w.Write(c);
            return m.ToArray();
        }

        static byte[] Chunk(string id, uint declaredSize, byte[] body)
        {
            using var m = new MemoryStream();
            using var w = new BinaryWriter(m);
            w.Write(Encoding.ASCII.GetBytes(id));
            w.Write(declaredSize);
            w.Write(body);
            return m.ToArray();
        }

        static byte[] Fmt16Stereo()
        {
            using var m = new MemoryStream();
            using var w = new BinaryWriter(m);
            w.Write((short)1); w.Write((short)2); w.Write(48000); w.Write(48000 * 4); w.Write((short)4); w.Write((short)16);
            return Chunk("fmt ", 16, m.ToArray());
        }

        static byte[] Frames(int n)
        {
            var b = new byte[n * 4];
            for (int i = 0; i < n; i++) { b[4 * i + 1] = 0x40; b[4 * i + 3] = 0xC0; }   // +0.5 left, -0.5 right
            return b;
        }

        [Test]
        public void AJunkChunkOfSizeMinusEightIsAToolErrorNotAHang()
        {
            using var dir = TestTemp.Dir("cr9-wav");
            string file = dir.File("junk.wav");
            File.WriteAllBytes(file, Riff(Chunk("JUNK", 0xFFFFFFF8, new byte[16]), Fmt16Stereo(), Chunk("data", 16, Frames(4))));
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var task = Task.Run(() => Wav.Read(file));
            Assert.That(((IAsyncResult)task).AsyncWaitHandle.WaitOne(1000), Is.True, "Wav.Read must return within 1 s");
            Assert.That(task.Exception!.InnerException, Is.TypeOf<ToolError>());
            TestContext.Out.WriteLine($"JUNK -8: ToolError in {sw.ElapsedMilliseconds} ms: {task.Exception.InnerException!.Message}");
        }

        [Test]
        public void ATruncatedFormatChunkIsAToolError()
        {
            using var dir = TestTemp.Dir("cr9-wav");
            string file = dir.File("short.wav");
            File.WriteAllBytes(file, Riff(Chunk("fmt ", 16, new byte[6])));
            Assert.Throws<ToolError>(() => Wav.Read(file));
        }

        [Test]
        public void ADataSizeOfFFFFFFFFReadsToTheEndOfTheFile()
        {
            using var dir = TestTemp.Dir("cr9-wav");
            string file = dir.File("streamed.wav");
            File.WriteAllBytes(file, Riff(Fmt16Stereo(), Chunk("data", 0xFFFFFFFF, Frames(100))));
            var audio = Wav.Read(file);
            Assert.That(audio.Frames, Is.EqualTo(100));
            Assert.That(audio.Rate, Is.EqualTo(48000));
            Assert.That(audio.Left[0], Is.EqualTo(0.5f).Within(1e-4));
            Assert.That(audio.Right![99], Is.EqualTo(-0.5f).Within(1e-4));
            TestContext.Out.WriteLine($"data size 0xFFFFFFFF: {audio.Frames} frames read");
        }

        [Test]
        public void TargetBuildRefusesAnExistingSettingsFileAndAnythingNotATargetFile()
        {
            using var dir = TestTemp.Dir("cr9-target");
            string settings = dir.File("settings.json");
            File.WriteAllText(settings, "{\"keep\":true}");
            var e = Assert.Throws<ToolError>(() => TargetFiles.CheckNew(settings, false));
            Assert.That(e!.Message, Does.Contain(".target.json"));
            Assert.Throws<ToolError>(() => TargetFiles.CheckNew(settings, true), "overwrite=true doesn't make other JSON files writable");
            Assert.Throws<ToolError>(() => TargetFiles.CheckNew(dir.File("noext"), false));
            Assert.That(File.ReadAllText(settings), Is.EqualTo("{\"keep\":true}"));
        }

        [Test]
        public void TargetBuildRefusesAnExistingTargetUnlessOverwrite()
        {
            using var dir = TestTemp.Dir("cr9-target");
            string file = dir.File("deep.target.json");
            Assert.That(TargetFiles.CheckNew(file, false), Is.EqualTo(file), "a new target file is fine");
            File.WriteAllText(file, "old");
            Assert.Throws<ToolError>(() => TargetFiles.CheckNew(file, false));
            Assert.That(TargetFiles.CheckNew(file, true), Is.EqualTo(file));
        }

        // ---- export_audio ----

        static (ToolRegistry Tools, ToolDef Export) ExportWith(string masterWav, string? stemWav)
        {
            var tools = new ToolRegistry();
            tools.Add(new ToolDef
            {
                Name = "render",
                Title = "Render",
                Description = "A fake render.",
                Input = new JsonObject(),
                Handler = _ =>
                {
                    var r = new JsonObject { ["file"] = masterWav };
                    if (stemWav != null) r["probes"] = new JsonArray(new JsonObject { ["machine"] = "A", ["file"] = stemWav });
                    return Task.FromResult(ToolResult.Ok("rendered", r));
                },
            });
            ExportTools.Register(tools, null!);
            return (tools, tools.Find("export_audio")!);
        }

        static string Source(TempDir dir, string name)
        {
            string f = dir.File(name);
            File.WriteAllBytes(f, Riff(Fmt16Stereo(), Chunk("data", 4 * 4800, Frames(4800))));
            return f;
        }

        [Test]
        public async Task ACancelledExportLeavesTheOldFileAndNoTempFile()
        {
            using var dir = TestTemp.Dir("cr9-export");
            var (_, export) = ExportWith(Source(dir, "master-src.wav"), null);
            string target = dir.File("demo.wav");
            File.WriteAllText(target, "the old export");
            using var cts = new CancellationTokenSource();
            var args = new JsonObject { ["path"] = target, ["overwrite"] = true, ["bits"] = 16, ["dither"] = "off" };
            var ctx = new ToolContext("export_audio", args, cts.Token, (_, _, m) => { if (m == "writing the files") cts.Cancel(); });
            Assert.CatchAsync<OperationCanceledException>(async () => await export.Handler(ctx));
            Assert.That(File.ReadAllText(target), Is.EqualTo("the old export"), "the old file is intact");
            Assert.That(Directory.GetFiles(dir.Path, "*.tmp"), Is.Empty);
            await Task.CompletedTask;
        }

        [Test]
        public void AnExportThatFailsAfterTheMasterWasWrittenLeavesTheOldFilesAndNoTempFiles()
        {
            using var dir = TestTemp.Dir("cr9-export");
            var (_, export) = ExportWith(Source(dir, "master-src.wav"), dir.File("missing-stem.wav"));
            string target = dir.File("demo.wav");
            File.WriteAllText(target, "the old export");
            var args = new JsonObject { ["path"] = target, ["overwrite"] = true, ["bits"] = 16, ["dither"] = "off", ["machines"] = new JsonArray("A") };
            Assert.ThrowsAsync<ToolError>(async () => await export.Handler(new ToolContext("export_audio", args, CancellationToken.None)));
            Assert.That(File.ReadAllText(target), Is.EqualTo("the old export"));
            Assert.That(Directory.GetFiles(dir.Path, "*.tmp"), Is.Empty);
        }

        [Test]
        public async Task ASuccessfulExportReplacesTheOldFileAndLeavesNoTempFile()
        {
            using var dir = TestTemp.Dir("cr9-export");
            var (_, export) = ExportWith(Source(dir, "master-src.wav"), null);
            string target = dir.File("demo.wav");
            File.WriteAllText(target, "the old export");
            var args = new JsonObject { ["path"] = target, ["overwrite"] = true, ["bits"] = 16, ["dither"] = "off" };
            var result = await export.Handler(new ToolContext("export_audio", args, CancellationToken.None));
            Assert.That(result.IsError, Is.False);
            Assert.That(Wav.Read(target).Frames, Is.EqualTo(4800));
            Assert.That(Directory.GetFiles(dir.Path, "*.tmp"), Is.Empty);
            Assert.That(result.Structured!["files"]![0]!["path"]!.GetValue<string>(), Is.EqualTo(target));
            Assert.That(result.Structured!["files"]![0]!["bytes"]!.GetValue<long>(), Is.EqualTo(new FileInfo(target).Length));
        }
    }
}
