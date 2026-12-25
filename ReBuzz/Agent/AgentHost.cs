// Agent server (docs/specs/mcp-server.md §3): ReBuzz's side. Builds the MCP server over a running
// ReBuzzCore: the engine queue on ReBuzz's dispatcher, one undo group per changing call, no
// dialogs, the agent log; then serves it on stdio (headless) or Streamable HTTP (studio).
// Tool implementations talk to the engine only (never to the UI), so they move with the engine
// when it is split out for macOS (docs/specs/cross-platform.md P1).

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BuzzGUI.Common;
using ReBuzz.Agent.App;
using ReBuzz.Agent.Guides;
using ReBuzz.Agent.Mcp;
using ReBuzz.Core;

namespace ReBuzz.Agent
{
    /// <summary>The engine thread is ReBuzz's own dispatcher (UI thread in studio mode, main thread headless).</summary>
    internal sealed class DispatcherEngineThread : IEngineThread
    {
        readonly IUiDispatcher dispatcher;

        public DispatcherEngineThread(IUiDispatcher dispatcher) => this.dispatcher = dispatcher;

        public Task<T> InvokeAsync<T>(Func<T> work)
        {
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            dispatcher.BeginInvoke(() =>
            {
                try { tcs.SetResult(work()); }
                catch (Exception e) { tcs.SetException(e); }
            });
            return tcs.Task;
        }
    }

    /// <summary>
    /// What agents leave on disk (AGT-15): renders ("renders") and plots ("plots") beside the log, old logs, and the wave backups in
    /// %TEMP%/ReBuzzAgent. Pruned when a host starts: files past their age, then the oldest renders and plots beyond a size cap.
    /// Style targets ("targets") are the user's and are never touched.
    /// </summary>
    internal static class AgentFiles
    {
        public static readonly TimeSpan RenderAge = TimeSpan.FromDays(7), LogAge = TimeSpan.FromDays(30), BackupAge = TimeSpan.FromDays(1);
        public const long RenderBytes = 2L * 1024 * 1024 * 1024;

        /// <summary>Deletes what is stale; returns how many files went. Never throws: a file in use stays for next time.</summary>
        public static int Prune(string logFolder, string backupFolder, string currentLog, DateTime? now = null, long renderBytes = RenderBytes)
        {
            var t = now ?? DateTime.UtcNow;
            int gone = 0;
            gone += Older(logFolder, "agent-*.jsonl", t - LogAge, currentLog);
            gone += Older(backupFolder, "wave-*.wav", t - BackupAge, null);
            foreach (var (sub, glob) in new[] { ("renders", "*.wav"), ("plots", "*.png") })
                gone += Older(Path.Combine(logFolder, sub), glob, t - RenderAge, null);
            // Over the cap: the oldest renders and plots go first.
            try
            {
                var files = new[] { "renders", "plots" }.Select(s => Path.Combine(logFolder, s)).Where(Directory.Exists)
                    .SelectMany(d => new DirectoryInfo(d).EnumerateFiles()).OrderByDescending(f => f.LastWriteTimeUtc).ToList();
                long total = 0;
                foreach (var f in files)
                {
                    total += f.Length;
                    if (total > renderBytes && Delete(f.FullName)) gone++;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return gone;
        }

        static int Older(string folder, string glob, DateTime before, string keep)
        {
            int gone = 0;
            try
            {
                if (!Directory.Exists(folder)) return 0;
                foreach (var f in new DirectoryInfo(folder).EnumerateFiles(glob))
                    if (f.LastWriteTimeUtc < before && !string.Equals(f.FullName, keep, StringComparison.OrdinalIgnoreCase) && Delete(f.FullName)) gone++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return gone;
        }

        static bool Delete(string file)
        {
            try { File.Delete(file); return true; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    internal sealed class AgentHost : IDisposable
    {
        public const string Version = "0.7 (A7)";

        readonly List<HttpTransport> http = new();

        public AgentHost(ReBuzzCore core, IUiDispatcher dispatcher, string mode, string logFolder, TimeSpan? timeout = null)
        {
            Core = core;
            Dispatcher = dispatcher;
            Mode = mode;
            Queue = new EngineQueue(new DispatcherEngineThread(dispatcher), timeout ?? TimeSpan.FromSeconds(120));
            Log = new AgentLog(logFolder, mode);
            AgentFiles.Prune(logFolder, Path.Combine(Path.GetTempPath(), "ReBuzzAgent"), Log.FilePath);   // AGT-15: renders, plots, backups and logs of earlier sessions
            var tools = Tools = new ToolRegistry();
            StudioTools.Register(tools, this);
            NotesTools.Register(tools, this);       // fork (machine-safety.md §3.5): Song Notes
            GuideLibrary.Register(tools, gear => Manual(core, gear), () => Described(core).Select(x => x.Dll.Name).ToList());
            MachineCatalog.Register(tools, () => Described(core).Select(x => x.Manifest).ToList());   // K0 (agent-knowledge.md): machine_find
            MachineTools.Register(tools, this);
            MachineEditTools.Register(tools, this); // K3b: machine_clone, machine_group, machine_latency, machine_attributes, machine_command
            TrackTools.Register(tools, this);       // MT1 (ux-overhaul.md §11): machine_tracks
            NoteWireTools.Register(tools, this);    // NW1 (docs/specs/note-wires.md §7): note_wires, note_wire_connect, note_wire_disconnect, note_chain
            MidiMapTools.Register(tools, this);     // MM1 (docs/specs/midi-mapping.md): controller_list, midi_map_*, track_page_*
            SwapTools.RegisterSwap(tools, this); // BR1 (docs/specs/browser.md): machine_swap
            ParamTools.Register(tools, this);
            ModulationTools.Register(tools, this);
            ClipEditingTools.Register(tools, this);
            ArrangementTools.Register(tools, this);   // K3b (agent-knowledge.md §11): arrangement_clip, arrangement_lane, arrangement_automation, arrangement_takes
            ClipEnvelopeTools.Register(tools, this);  // EV1 (daw-modes.md §8.8): clip_envelope
            ClipTools.Register(tools, this);          // CU4 (clips.md §8): clip_get
            RenderTools.Register(tools, this);
            AnalysisTools.Register(tools, this);
            MasteringTools.Register(tools, this);   // mastering-tools.md §6: target_build, eq_fit
            StateTools.Register(tools, this);
            CompositionTools.Register(tools, this);
            AudioClipTools.Register(tools, this);   // neo-audio.md (NA1): audio_import, audio_clip_get, audio_clip_set
            AudioWarpTools.Register(tools, this);   // neo-audio.md (WM1): audio_warp_markers
            DropTools.Register(tools, this);        // drag-drop.md (DD1): drop_item
            WaveTools.Register(tools, this);
            LiveTools.Register(tools, this);
            AppControl = new AppBackend(this, () => tools.All.Count);   // K3 (agent-knowledge.md §5): settings, MIDI, audio, view, export, app
            AppTools.Register(tools, AppControl);
            PatchTools.Register(tools, new PatchBackend(this));   // NP3 (neo-patch.md §4.6): patch_describe, patch_add_node, patch_connect, … on a Neo Patch machine
            // Named after the app (Product: neobuzz-live, "NeoBuzz Live"), with the instructions an agent reads first.
            Server = new McpServer(GuideLibrary.AppServer(Version), tools, GuideLibrary.Prompts(), GuideLibrary.Resources().Concat(Manuals(core))
                .Concat(new[] { MachineCatalog.Resource(() => Described(core).Select(x => x.Manifest).ToList()), ToolReference.Resource(tools) }));
            Server.ToolCalled += Log.Write;
        }

        /// <summary>The installed gear with a manifest, by name.</summary>
        static IEnumerable<(BuzzGUI.Interfaces.IMachineDLL Dll, ReBuzz.Agent.Model.MachineManifest Manifest)> Described(ReBuzzCore core) =>
            core.MachineDLLs.Values.Select(d => (Dll: d, Manifest: SongModel.Manifest(d))).Where(x => x.Manifest != null);

        /// <summary>One manual resource per gear with a manifest (A5): rebuzz://machines/&lt;slug&gt;/manual.</summary>
        static IEnumerable<ResourceDef> Manuals(ReBuzzCore core) =>
            Described(core).Select(x => MachineManual.Resource(x.Manifest, () => StateTools.PresetNames(x.Dll))).ToList();

        /// <summary>guide(machine=…): the gear's full manual, or null for gear without a manifest.</summary>
        static string Manual(ReBuzzCore core, string gear)
        {
            var dll = core.MachineDLLs.Values.FirstOrDefault(d => string.Equals(d.Name, gear, StringComparison.OrdinalIgnoreCase))
                      ?? core.MachineDLLs.Values.FirstOrDefault(d => MachineManual.Slug(d.Name) == MachineManual.Slug(gear));
            var manifest = dll == null ? null : SongModel.Manifest(dll);
            return manifest == null ? null : MachineManual.Build(manifest, StateTools.PresetNames(dll));
        }

        public ReBuzzCore Core { get; }
        /// <summary>The registered tools; a host adds its own after construction (the studio's master_record).</summary>
        public ToolRegistry Tools { get; }
        /// <summary>ReBuzz's dispatcher; work queued here runs after the engine's own deferred updates.</summary>
        public IUiDispatcher Dispatcher { get; }
        /// <summary>
        /// "studio" (ReBuzz open), "live" (rebuzz-headless playing through an audio device:
        /// mac-engine.md M5) or "headless" (renders only).
        /// </summary>
        public string Mode { get; }

        /// <summary>Whether an audio device plays, so the live tools work: studio or live mode.</summary>
        public bool Live => Mode is "studio" or "live";
        public EngineQueue Queue { get; }
        public AgentLog Log { get; }
        public McpServer Server { get; }

        /// <summary>The app-control tools' side of the host (K3): the studio adds its settings and its view control here.</summary>
        internal AppBackend AppControl { get; }

        /// <summary>The last changing agent call ("Agent: song_set") and the undo stack's size right after it.</summary>
        internal string LastAgentUndo { get; private set; }

        /// <summary>
        /// A failed call's steps were taken back and sit next on the redo stack (the stack can't
        /// drop them): redo refuses them until something else is done or undone.
        /// </summary>
        internal bool FailedCallOnRedo { get; set; }
        internal int UndosSinceFailedCall { get; set; }

        /// <summary>
        /// An automatic full snapshot before a big operation (UI thread, inside an Engine call), labelled auto
        /// (history-snapshots.md HS2). Never throws: a failed snapshot is logged and the operation goes on.
        /// </summary>
        internal void AutoSnapshot(string reason) => Core.Snapshots?.Auto(reason);

        /// <summary>This session's snapshots by name.</summary>
        internal ConcurrentDictionary<string, Snapshot> Snapshots { get; } = new();
        /// <summary>Phrases midi_play plays (A7).</summary>
        internal LivePlayer Player => player ??= new LivePlayer(Core);
        LivePlayer player;
        /// <summary>Tracks session_record armed to record a take, disarmed when it stops (machine names).</summary>
        internal HashSet<string> ArmedByAgent { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>This session's renders by id ("r1"…).</summary>
        internal ConcurrentDictionary<string, RenderInfo> Renders { get; } = new();
        /// <summary>The style targets target_build made in this session, by name (each also saved as a file).</summary>
        internal ConcurrentDictionary<string, ReBuzz.Agent.Audio.TargetHandle> Targets { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal int ActionsAfterLastAgentCall { get; private set; } = -1;

        /// <summary>Optional UI hook (AGENT-01): true while an in-flight pointer drag or modal UI gesture owns an open undo group.</summary>
        public Func<bool> IsUiGestureActive { get; set; }
        /// <summary>Optional UI hook (AGENT-01): flushes any pending wheel-coalescing or deferred field edit before an agent mutation opens its undo group.</summary>
        public Action FlushPendingUiEdits { get; set; }
        /// <summary>Optional process-wide UI hooks used when the per-host hooks are not set.</summary>
        public static Func<bool> DefaultIsUiGestureActive { get; set; }
        public static Action DefaultFlushPendingUiEdits { get; set; }
        /// <summary>Maximum time a changing agent call defers for an active user pointer drag before failing cleanly instead of nesting undo groups.</summary>
        public TimeSpan UiGestureDeferTimeout { get; set; } = TimeSpan.FromSeconds(5);
        public TimeSpan UiGesturePollInterval { get; set; } = TimeSpan.FromMilliseconds(15);

        /// <summary>
        /// Runs a call on the engine thread with dialogs captured: <paramref name="work"/> gets the
        /// messages ReBuzz raised so far (and can turn them into its error). Changing calls
        /// (<paramref name="changes"/>) are one undo group; a ToolError it throws carries the messages.
        /// </summary>
        public Task<T> Engine<T>(string what, bool changes, Func<IReadOnlyList<string>, T> work, CancellationToken ct, bool background = false) =>
            changes ? RunMutation(what, work, ct, background) : Queue.Run(what, () => RunReadOnly(work), ct, background);

        static T RunReadOnly<T>(Func<IReadOnlyList<string>, T> work)
        {
            using var messages = NonModal.Capture();
            try
            {
                return work(messages.Messages);
            }
            catch (ToolError e) when (messages.Messages.Count > 0 && !e.Message.Contains(Product.Name + " said:"))
            {
                throw new ToolError(e.Message + " " + Product.Name + " said: " + string.Join(" | ", messages.Messages));
            }
        }

        async Task<T> RunMutation<T>(string what, Func<IReadOnlyList<string>, T> work, CancellationToken ct, bool background)
        {
            var deferClock = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                var attempt = await Queue.Run(what, () =>
                {
                    var isGesture = IsUiGestureActive ?? DefaultIsUiGestureActive;
                    if (isGesture != null)
                    {
                        bool active = false;
                        try { active = isGesture(); } catch (Exception) { }
                        if (active) return (Deferred: true, Value: default(T));
                    }

                    var flush = FlushPendingUiEdits ?? DefaultFlushPendingUiEdits;
                    if (flush != null)
                    {
                        try { flush(); } catch (Exception) { }
                    }

                    if (isGesture != null)
                    {
                        bool activeAfterFlush = false;
                        try { activeAfterFlush = isGesture(); } catch (Exception) { }
                        if (activeAfterFlush) return (Deferred: true, Value: default(T));
                    }

                    using var messages = NonModal.Capture();
                    var stack = Core.SongCore.ActionStack;
                    int steps = 0;
                    void Count(IEnumerable<BuzzGUI.Interfaces.IAction> actions, bool done) { if (done) steps++; }
                    bool failed = false;
                    // history-snapshots.md HS1: the step is the agent's, named for the call.
                    var source = stack.BeginSource(BuzzGUI.Common.HistorySource.Agent, "Agent: " + what);
                    stack.BeginActionGroup();
                    stack.PostDoOrUndoGroup += Count;
                    try
                    {
                        return (Deferred: false, Value: work(messages.Messages));
                    }
                    catch (ToolError e) when (messages.Messages.Count > 0 && !e.Message.Contains(Product.Name + " said:"))
                    {
                        failed = true;
                        throw new ToolError(e.Message + " " + Product.Name + " said: " + string.Join(" | ", messages.Messages));
                    }
                    catch (Exception)
                    {
                        failed = true;
                        throw;
                    }
                    finally
                    {
                        stack.PostDoOrUndoGroup -= Count;
                        stack.EndActionGroup();
                        source?.Dispose();
                        // A call that fails changes nothing: take back the steps it made before failing.
                        if (failed && steps > 0)
                        {
                            try { stack.Undo(); } catch (Exception) { }
                            FailedCallOnRedo = true;
                            UndosSinceFailedCall = 0;
                        }
                        else if (!failed && steps > 0)
                        {
                            LastAgentUndo = "Agent: " + what;
                            ActionsAfterLastAgentCall = stack.Actions.Count();
                            FailedCallOnRedo = false;
                            // Not every engine change marks the song (parameter sets, connection gains, notes).
                            Core.SetModifiedFlag();
                        }
                    }
                }, ct, background).ConfigureAwait(false);

                if (!attempt.Deferred) return attempt.Value;

                if (deferClock.Elapsed >= UiGestureDeferTimeout)
                    throw new ToolError($"{Product.Name} has a pointer drag or UI gesture in progress; try {what} again once the gesture finishes.");

                var remaining = UiGestureDeferTimeout - deferClock.Elapsed;
                var delay = UiGesturePollInterval < remaining ? UiGesturePollInterval : remaining;
                if (delay > TimeSpan.Zero)
                    await Task.Delay(delay, ct).ConfigureAwait(false);
            }
        }

        /// <summary>Serves stdio until it closes.</summary>
        public Task RunStdio(Stream input, Stream output, CancellationToken ct = default) =>
            new StdioTransport(Server, input, output).RunAsync(ct);

        /// <summary>Serves Streamable HTTP on 127.0.0.1.</summary>
        public HttpTransport StartHttp(int port, string token)
        {
            var t = new HttpTransport(Server, port, token);
            t.Start();
            http.Add(t);
            return t;
        }

        public void StopHttp()
        {
            foreach (var t in http) t.Dispose();
            http.Clear();
        }

        public void Dispose()
        {
            player?.Dispose();
            StopHttp();
        }
    }
}
