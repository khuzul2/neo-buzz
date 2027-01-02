# ReBuzz MCP server — Specification

| | |
|---|---|
| Status | A0–A7 built, with Neo Analyzer (2026-11-02); U1 of the machine upgrades (2026-11-03). As built: §3.5, §10.1 (A6), §12.8 (U1) |
| Date | 2026-10-31, updated 2026-11-03 |
| Scope | An MCP server that lets an AI agent (Claude Code or any MCP client) compose, design sounds, mix and master in this ReBuzz fork, with tools clear enough to use without guessing, guides for the craft, and the analysis needed to check its own work |
| Protocol | MCP 2026-07-28, also negotiates 2025-11-25, 2025-06-18 and 2025-03-26 (stdio and Streamable HTTP; structured tool output; progress). Own protocol layer, no SDK (§3.5) |
| Related | docs/specs/machines.md (Neo machines), docs/specs/session-view.md |

---

## 1. Summary

An agent connected to ReBuzz should be able to take "make a 2-minute melancholic synthwave track at 92 BPM, mixed and mastered for streaming" and deliver it. It should work the way a good producer does: build, listen, measure, adjust.

Three things make that possible:

1. **Hands.** Tools that create and change everything in a song: machines and connections, parameters in real units, presets, patterns, notes, automation, the arrangement and the session grid, samples.
2. **Ears.** Faster-than-real-time rendering of any part of the song, plus measurements an agent can reason with: loudness, true peak, spectrum, dynamics, stereo, masking between tracks, pitch and tempo. Plots come back as images the agent can look at.
3. **Craft.** Guides the agent reads before it acts: the studio's concepts, composition, sound design per machine, mixing and mastering, with concrete numbers and checks.

The server runs **inside ReBuzz**. It works with the window open, where the user watches and can undo every agent edit, or headless with no window and no audio device, for autonomous work and CI.

## 2. What exists today

From a code inventory (file references in §13):

| Area | Today | Consequence |
|---|---|---|
| Remote control | None: no pipes, sockets, HTTP or scripting. A command-line file argument; MIDI in; controller scripts loaded from `Controllers/` | The server is new code; nothing to wrap |
| Public API | `IBuzz`, `ISong`, `IMachineGraph` (undoable create/connect/delete), `IMachine`, `IParameter`, `IPattern`/`IPatternColumn`, `ISequence`, `IWavetable`, `ISession` | Most hands-on operations exist |
| Pattern notes | Core patterns have no note columns: notes live in the Modern Pattern Editor. Ways in: `PatternEditorMachineMIDIEvents` and Export/ImportClipNotes (used by the Session View). The engine plays MIDI columns and parameter columns tagged `SessionAutomation` | Notes go through the clip-notes path; automation through tagged parameter columns |
| Rendering | `WorkManager.MainAudioFillBuffer` renders any amount of audio, faster than real time, with no device (the test Driver uses it). `IBuzz.RenderAudio` needs an open driver; the HD recorder is window code | Offline render uses the WorkManager path; internal, so the server lives in the ReBuzz assembly's trust boundary |
| Headless | `ReBuzzCore` runs without a window, with injected dispatcher, registry, file choices and user messages (the test Driver does it). Windows only | A headless mode is a small step, not a rewrite |
| Threading | One audio lock per render buffer; a per-machine lock for parameter sets; property changes on the UI dispatcher | All tool calls go through one engine queue |
| Undo | Graph actions are undoable (`SongCore.ActionStack`, action groups); the Session View's edits are on the same stack ([`history-snapshots.md`](history-snapshots.md) HS1) | Each mutating tool call becomes one undo group, a step with source Agent |
| Modal dialogs | Open, save and preset failures call `MessageBox` | The server injects non-modal user messages and turns them into tool errors |
| Analysis | Onsets, tempo and slices (`Core/Clips/AudioAnalysis.cs`), an FFT. No loudness or true peak | A real analysis library is needed (§7) |

## 3. Architecture

```
Claude Code ──(stdio)──────────► NeoBuzzLive.exe --agent       headless: no window, no audio device
Claude Code ──(Streamable HTTP)─► NeoBuzzLive.exe (window open) http://127.0.0.1:<port>/mcp, token

NeoBuzz Live process (ReBuzz.dll; rebuzz-headless and the studio host the same engine)
  ReBuzz.Agent (new assembly, pure C#: builds and tests on Linux)
    Mcp              JSON-RPC 2.0, schemas and validation, tools, resources, prompts, progress; stdio and HTTP
    EngineQueue      every call runs on the engine/UI thread, one at a time, with a timeout
    Model            stable names, units, time in beats, notes as MIDI numbers
    Render           offline renders (WorkManager), probes on any machine's output
    Analysis         NeoBuzz.Analysis: loudness, spectrum, dynamics, stereo, masking, pitch, key
    Guides           markdown guides and generated machine manuals
```

### 3.1 Two modes, one tool set

The server announces itself as `neobuzz-live`, titled "NeoBuzz Live" (`GuideLibrary.AppServer`, from `ReBuzz.Product`), so Claude Code lists its tools as `mcp__neobuzz-live__<tool>`; the tools' own names don't carry the app's name.

- **Studio (window open).** `Settings → Agent → Allow agents` starts Streamable HTTP on `127.0.0.1`.
  - The port and a bearer token are shown with two ready-to-paste lines (`ClaudeCode.HttpLines`): `claude mcp remove --scope user neobuzz-live`, then `claude mcp add --scope user --transport http neobuzz-live …`. User scope registers it for every folder; the first line makes them work again after a new token, as `add` refuses a name it has. Two buttons do it without a terminal (§3.6).
  - A start-up run (`--agent-port <port>`) takes its token from `--agent-token`, else from the `NEOBUZZ_AGENT_TOKEN` environment variable, else from the saved one. The variable keeps the token out of the process list.
  - The `Origin` header is validated and only localhost is served.
  - The user sees every change as it happens; an "Agent" badge shows when a call is running.
  - Every agent edit is one undo step labelled `Agent: <what>`.
  - The Avalonia studio (macOS; studio-mvp.md S8) serves the same: Preferences ▸ Agent (Command+Shift+A) with the port, the token and the `claude mcp add` line; "studio" mode, so the live tools play through its audio device.
- **Headless.** `rebuzz-headless --agent [song.nbl]` serves MCP on stdio (`claude mcp add neobuzz-live -- rebuzz-headless --agent`). The app itself (`NeoBuzzLive.exe`) has no `--agent` mode, and the packages don't include rebuzz-headless.
  - No window and no audio device; playback tools render instead.
  - For autonomous sessions and for CI evaluations (§10).
  - Song files written are ordinary songs the user can open later.

### 3.2 Execution model

- **One engine queue.** Tools run one at a time on the engine thread (the WPF dispatcher in studio mode, a dedicated thread in headless mode). Reads are cheap; writes take the locks ReBuzz already uses. A call never blocks the audio callback for longer than a parameter set does today.
- **Long work** (renders over ~2 s, analyses of long ranges, bounces) reports progress notifications. With the tasks extension it runs as a task the client can poll or cancel.
- **No modal dialogs.** The server injects `IUserMessages`/file-choice implementations that fail fast with a message instead of opening a dialog. Those messages become tool errors that say what to do next.
- **Undo.** Each mutating call opens an action group and closes it at the end, so `undo` reverts a whole call. Session View edits are steps of the same stack (`history-snapshots.md` HS1), so they are in the same group.

### 3.3 Addressing and units (the agent never guesses)

| Thing | How the agent names it | Notes |
|---|---|---|
| Machine | its name in the song (`"Bass"`) | Names are unique in Buzz; renames return the new name |
| Gear (a machine type) | its gear name (`"Neo Poly"`) | From `gear_list` |
| Parameter | its name (`"F1 cutoff"`), or `#index` when a machine repeats names | Track parameters take `track` |
| Pattern | machine + pattern name | |
| Time | **beats** (float) from the song start; bars accepted as `"17.1"` (bar.beat) | Ticks, TPB and Buzz's 240-per-tick time base stay inside the server |
| Pitch | MIDI number or scientific name: `60` = `"C4"`, `69` = `"A4"` = 440 Hz | The apps name notes as Preferences ▸ General ▸ Note names says (ux-overhaul.md §3.5): C3 = 60 by default (the pattern editor's `C-3`), scientific, or Buzz's (`C-5`, `A-5`); tools always say which they mean |
| Levels | dB everywhere (connection gain, faders, meters); pan −1 … +1 | Raw Buzz amp/pan values are converted |
| Parameter values | in the parameter's own unit: `"800 Hz"`, `"-6 dB"`, `"35%"`, `"Saw"`, `"1/8"`, or relative `"+3 dB"`, `"x2"`; `raw:512` as the escape hatch | Neo machines publish exact units and mappings (§8.3). A whole-number parameter whose unit is a note (Neo Sampler's keys, roots and kit base) takes and prints a pitch name (`"C2"`, `"F#3"`) as well as its number, and one whose unit is a wave takes its own text (`"Built-in Kick"`, a slot's name, `"Off"`); its own value texts come first (`"Wave"` for a root that follows the wavetable) |

### 3.4 Safety

- Destructive calls carry the MCP `destructiveHint` annotation and use elicitation to confirm in studio mode: deleting machines, a new song over unsaved changes, overwriting files.
- File access is limited to the song's folder, the user's configured sample and project folders, and the server's render folder.
- An agent log (call, arguments, result, duration) is kept per session. The user can open it from the Agent badge.

### 3.5 As built (A0, A1)

**Two projects.**

| Project | What | Tests |
|---|---|---|
| `ReBuzz.Agent` | Pure C#, no ReBuzz reference: the protocol (`Mcp/`), stdio and HTTP transports, the engine queue, the agent log, the model (pitches, beats, values in units) and, linked in, `NeoBuzz.Analysis` | `ReBuzz.AgentTests` on Linux, in Fork CI |
| `ReBuzz/Agent` | The glue inside ReBuzz: `AgentHost` (engine calls on ReBuzz's dispatcher, one undo group per changing call, dialogs captured), the tools, headless `--agent`, studio mode (settings page, token, connection window, Ctrl+Shift+A) | `ReBuzzTests/AgentServerTests` on Windows, in the package workflow |

**Own protocol layer instead of the C# SDK.** Decided while building A0:

- NuGet is unreachable from the build sandbox, so an SDK dependency could only be compiled in CI. The protocol layer is the part that most needs fast local tests.
- What the server uses of MCP is small: JSON-RPC, tools with schemas and structured output, resources, prompts, progress, cancellation, logging. About 1,500 lines with tests.
- Error quality is the product. The layer validates arguments against each tool's schema and answers in the agent's terms: `tempo: unknown argument (known: tempo_bpm, …)`, `notes[1].start: missing (required)`, and unknown tools with "Did you mean".
- The SDK can replace the layer later behind the same `ToolDef`s if the protocol moves faster than we can follow. The tasks extension (long renders) is the first candidate for that.

**HTTP.** A `TcpListener` on 127.0.0.1 (no HttpListener URL ACLs, no admin rights):

- bearer token, `Host`/`Origin` checks, `Mcp-Session-Id`;
- 202 for notifications, 405 for GET; DELETE ends a session;
- server-sent events when the client sends a `progressToken` and accepts `text/event-stream`.
- Host, Origin and the token are checked from the headers before any body is read, so an unauthenticated request of any size gets 401 and the connection closes with the body unread. A bad chunk size is a 400. Anything else that goes wrong in a request is answered 400, never a dropped connection;
- at most 16 connections at once (more are closed at once) and 64 sessions: a new `initialize` over the cap evicts the least recently used, and a session idle for over 24 hours goes too;
- progress notifications of a call are all written (or fail quietly if the client left) before its response is sent;
- a message whose `jsonrpc` or `method` is not a string is an `InvalidRequest` (-32600) error; a log that cannot be written never fails a call;
- a whole-number argument outside the 32-bit range (`track=1e18`) is a tool error that names the argument.

**The token.** It is a loopback tool's secret, kept in plain text in `settings.json` (`agent.token`). The start-up option `--agent-token <token>` shows in the process list to other users on the same computer, so prefer the saved token (Preferences ▸ Agent) on a shared computer. Anyone who can read your settings folder or your process list can call the server while it runs.

**Values in units** (`Model/Values.cs`). `param_set` changes take one of three forms:

- `value`: `"800 Hz"`, `"-6 dB"`, `"35%"`, `"4:1"`, `"Saw"`, `min`/`max`/`default`, `raw:512`;
- `by`: `"+3 dB"`, `"-2 st"`;
- `times`: `2`, `0.5`.

Neo machines resolve through their exact mappings. A wrong unit or choice is an error that lists examples.

**Manifests (A1).** `tools/gen-machine-params.py` writes `<Name>.machine.json` from each Neo machine's Params.def, next to its generated code. The build copies it next to the DLL. It holds:

- a summary line (`summary` in Params.def);
- each parameter's kind, mapping, unit, choices and group.

`NeoBuzz.MachineTests` fails if a manifest drifts from its parameter table. The server ignores a manifest entry whose range doesn't match the machine's, and falls back to the machine's value texts.

**Undo (A1).**
- Each changing call is one undo group. Steps ReBuzz has no action for get their own `IAction`s (`AgentActions`): parameter sets, connection gain and pan, mute, solo and bypass, notes, pattern renames, tempo and ticks per beat. These find machines and patterns by name when they run, as BuzzGUI's actions do.
- Pattern creation, deletion, arrangement places and markers reuse BuzzGUI's actions.
- A call that fails part-way undoes its own group, so it changes nothing.

**Notes (A1)** go into each pattern's *engine MIDI column*, the one the Session View records takes into (session-view.md 0.7):
- The engine plays it to the machine as MIDI. Songs save it, and undo keeps it.
- The Session View's piano roll edits it.
- The Pattern View doesn't show it. The slot menu's "Move notes to the Pattern View" moves the notes onto the Modern Pattern Editor's note lanes.
- Writing into the pattern editor's own store instead is a later option. It would need the editor created per machine, and its undo is separate.

**Render (A1)** runs a second `WorkManager`, as `ReBuzzTests`' Driver does, on the engine thread and under the audio lock:
- It temporarily sets the loop to the range, aligns to the next tick, plays, then stops for the tail.
- Afterwards it puts back the play position, loop, markers, mutes (solo and mute lists are applied as temporary mutes) and the unsaved-changes flag.
- In studio mode the user's audio output pauses for the duration.
- Output is a 32-bit float WAV under the agent log folder's `renders/`, plus the loudness and peak report.

**A2–A3 as built.**
- **Probes** subscribe to the first output connection's tap (it runs on the engine thread, in order), scale by that connection's gain and pad or trim to the master's length. Each gets its own id (`r3:Bass`).
- **Renders wait for machines that are still preparing.** A managed machine can expose `public bool Busy`, and renders wait up to 30 s while any reports it (with a warning if one still does). The wait runs no audio, so how long it takes changes nothing in the render: `Busy` must be current without a block being processed. Neo Wave reports it until all its built-in tables are built in the background (not just the ones chosen: the engine applies parameter changes, a preset's table, at its next tick, after the wait).
- **Presets** are the gear's factory presets (`.prs.xml`/`.prs` beside its DLL, read-only) and the user's own (`<settings folder>/Presets/<Gear>.prs.xml`, where `preset_save` writes; machines.md §3.4), listed together, without ReBuzz's dialogs. Loading one is an undo step that captures the whole machine state, data included.
- **Snapshots** live for the session in the host. A restore is one undo step made of parameter, flag and connection actions.
- **Song markers** are a new `SongMarkerStore` in the engine, saved in a "SongMarkers" subsection that upstream ignores.
- **Automation** goes into the pattern's engine-played parameter columns (`SessionAutomation`), the same columns the Session View records into. Linear ramps are written as events every quarter tick.
- **Session grid edits** go through `SessionLayout`, and the agent's undo step restores layout snapshots. The Session View's own undo also sees them.
- **Machine data imports** follow a convention. The manifest lists `imports` (Params.def `import` lines), and the managed machine has `public string ImportData(string kind, string path, int item, Action<int,int> setParameter)`. The machine's data before and after, plus any parameters it sets, make up one undo step. Neo Wave takes `wavetable`; Neo FM6 takes `fm6_sysex_bank`.
- **Machine readings** (A4, for `machine_readings`) follow a convention too. The manifest lists `readings` (Params.def `reading` lines: key, unit, meaning), and the managed machine has `public IReadOnlyDictionary<string, double> Readings { get; }`, read by reflection from any thread: each get returns a new read-only dictionary copied from the machine's newest snapshot (published by the audio thread through a lock-free triple buffer), which nothing changes afterwards. Keys are snake_case with their unit; silence is −∞. Neo Analyzer has 48: `momentary_lufs`, `short_term_lufs`, `integrated_lufs`, `range_lu`, `true_peak_dbtp`, `momentary_max_lufs`, `short_term_max_lufs`, `seconds`, `correlation`, `width`, the named bands `sub_db` … `air_db` and the third octaves `band_20hz_db` … `band_31_5hz_db` … `band_20000hz_db` (windows: 400 ms, 3 s, or since the reset; machines.md §5). The values stay after the transport stops or a render ends; `public void ResetReadings()` (or the Reset parameter) starts the integrated ones again.
- **Theory and transforms** are pure (`ReBuzz.Agent/Model/Theory.cs`, `Transforms.cs`, 98 chord symbols tested). `notes_transform` replaces a pattern's notes in one undo step.

**Guides (A5)** live in `ReBuzz.Agent/Guides/`, embedded:
- Seven guides (§6). Each ends with a checklist whose items name the call that checks them.
- A curated page per Neo machine (`Guides/machines/<Gear>.md`). `MachineManual.Build(manifest, curated, presets)` merges it with tables generated from the manifest (unit, range, default and meaning of every parameter; numbered groups that repeat, such as the FM6 operators, shown once) and the presets. `MachineManual.Resource(manifest, presets)` serves it as `rebuzz://machines/<slug>/manual` (`neo-poly`), and `guide(machine=…)` returns it when the ReBuzz side passes a provider to `GuideLibrary.Register`.
- Prompts from `GuideLibrary.Prompts()`: a step plan with the brief worked out (bars from a length, a loudness target from a platform), then the guides in full.
- Neo EQ, Limiter and Utility are named by their parameters (A4).
- `GuideTests` keep them true: tool names and arguments against a table of the built tools, Neo parameter names and values against the manifests, preset names against the factory presets.

**A7 as built (live, studio mode).**
- **Headless answers with the way to hear instead.** `transport`, `session_launch`, `session_record`, `midi_play` and `meters_read` play live for the user. Headless ReBuzz has no audio output, so they answer there with the way to hear instead: render, `arrangement_place`, `notes_write`.
- **Not undo steps.** These calls change what plays, not the song. A take goes on the Session View's own undo history, and `pattern_delete` removes one.
- **Launching** goes through the Session View's own entry points (`SessionLayout.LaunchScene` and `LaunchClip`, `SessionCore.Stop`, `StopAll`, `BackToArrangement`). So a launch waits for the clip's or the session's quantization exactly as a pad press does, and it starts a stopped transport. The state returned names, per track, the clip playing and the clip waiting.
- **Takes.** `session_record` can:
  - arm a track;
  - start a take in its first empty slot (bars given for that take only; the Session View's setting is put back);
  - stop a take, disarming a track it armed;
  - capture what armed tracks were played lately (`SessionLayout.CaptureMidi`).
- **`midi_play`** runs phrases on a thread of its own (`LivePlayer`).
  - **Timing.** Phrases are timed by the session's clock as heard, the clock a take stamps. A phrase started on the bar lands on the bar in a take and follows tempo changes. The thread waits on each OS's own precise timer (`PreciseWaiter`: a high-resolution waitable timer on Windows, `mach_wait_until` on macOS, `clock_nanosleep` on Linux), as the MIDI clock output does. With the transport stopped, the wall clock times it from the tempo.
  - **Routing.** An armed machine gets the notes through the session's keyboard input (`SessionCore.OnMidiInput`), so it plays and records them. Any other machine gets them directly.
- **`meters_read`** fills `LiveMeter` windows (pure, in `ReBuzz.Agent/Audio`):
  - from the master's tap, on the UI thread;
  - from machines' first output connection, on the audio thread, through arrays allocated up front, so the audio thread neither allocates nor waits.

  It then measures each window with the analysis library, so live numbers mean what `analyze`'s do: momentary loudness now, short-term from a 3 s window, integrated over the window, true peak, RMS and clipped samples. The window is counted in audio frames, with a wall-clock limit for an output that isn't running.
- **Subscriptions are not built.** §5.8's subscribable meters resource was dropped for now: clients surface tools, not resource updates, to the model, and Streamable HTTP would need a GET stream for server-sent updates. A windowed `meters_read` covers "react to live levels".
- **`machine_readings`** reads a managed machine's `public IReadOnlyDictionary<string, double> Readings`, a snapshot it swaps in from the audio thread. Neo Analyzer is the first machine to have one; Neo Multiband the second (each band's gain change now and over the last 3 s, its level, the latency: machines.md, Neo Multiband); Neo Scope the third (peak, RMS and correlation over 3 s, and whether its trigger locks: machines.md, Neo Scope). In headless mode the values are what the last render played through it.
- **Tests** pump the audio as the device would, and freeze the session's timestamp for exact take stamps: `AgentA7Tests` in the package run, `LiveMeterTests` on Linux.

### 3.6 Connecting with one click

Preferences ▸ Agent has a button for each kind of agent. Both allow agents first, as the Allow agents box does.

**Connect Desktop App** (`ReBuzz.Agent/Connect/DesktopExtension.cs`, `bridge.js`) writes `agent-extension/neobuzz-live.mcpb` into the settings folder and opens it; the desktop app asks to confirm. With no app for `.mcpb` files, the file is shown in the file manager with what to do.
- The extension is a stdio bridge in plain Node, which desktop apps that take `.mcpb` files include. It passes each message on to the running app over HTTP, progress included.
- It reads `agent.port` and `agent.token` from `settings.json` for each request. The file holds the path of the settings, never the token, so a new token or port needs no new install. The app writes `agent.port` when it starts to listen; a start-up option (`--agent-port`) saves nothing, so the extension doesn't follow one.
- A 404 (the app was restarted) or a 401 (a new token) means the message wasn't carried out: it goes once more in a new session. Nothing else is sent twice.
- While the app is closed, the lists come from the copies written with the extension and a call answers that NeoBuzz Live should be opened. Once it is, the next call connects, and the client is told that the tool list may have changed.

**Connect Terminal Agents** (`TerminalAgents.cs`) looks for the supported command-line agents on the PATH, in their installers' folders and, on a Mac, through the login shell (an app opened from Finder has no terminal PATH). It runs each one's own `mcp add` for every folder and shows the result. The token is in that command's arguments while it runs, as with the pasted line. These agents keep the token, so they are connected again after a new one.

Tests: `ConnectTests` (the extension's contents; the bridge, run by Node against the real HTTP server, through a new token, a new port, the app closed and open again; the commands), `AgentServerTests.AgentsConnectWithOneClick` (the page).

## 4. Tool design rules

These rules are what makes the server "extremely clear":

1. **Names are `area_verb`** (`machine_add`, `notes_write`, `render`, `analyze_mix`). There are about 45 tools, grouped so a client's tool search finds them.
2. **Every description answers four questions in two or three sentences:** what it does, when to use it, what it returns, and one example call. Units are stated in the parameter schemas.
3. **Structured output.** Every tool declares an `outputSchema` and returns `structuredContent`, plus a one-paragraph text summary for clients that only read text. Big results (audio, long note lists, spectra) come back as resource links, not inline blobs.
4. **Errors say the next step.** For example: `Unknown parameter "Cutoff" on "Bass" (Neo Poly). Did you mean "F1 cutoff"? Call machine_describe("Bass") for the list.` Errors set `isError` so the agent can recover.
5. **Batch by default.** Calls that change values accept lists (`param_set` with many changes, `notes_write` with many notes) and apply them as one undo step.
6. **Annotations.** `readOnlyHint` on every read, `idempotentHint` where repeating is harmless, `destructiveHint` on deletions, `openWorldHint: false` throughout.
7. **No hidden state.** Tools never depend on a "selected" machine or pattern; everything is named in the call. The only state is the song, plus named snapshots and renders, which are listable.
8. **Everything the agent writes, it can read back** in the same shape. For example, `notes_read` returns exactly what `notes_write` takes.

## 5. Tools

Phases (§9) are marked A1 … A7.

### 5.1 Orientation

| Tool | Phase | Purpose |
|---|---|---|
| `studio_status` | A1 | Song name and path, tempo, beats per bar, length, loop, sample rate, mode (studio/headless), transport, counts, unsaved changes, what undo would undo. The first call of every session. `safety` ([machine-safety.md](machine-safety.md) §3.6): whether the machine guard is on, the diverged machines (reason, time, song position), the safety limiter (on, ceiling, whether it acted since the clip indicator was cleared) and the clip indicator (threshold, latched over) |
| `guide` | A1 | Returns a guide by topic (`workflow`, `concepts`, `composition`, `sound-design/neo-poly`, `mixing`, `mastering`, …). Same content as the resources and prompts (§6), for clients that only use tools |
| `undo`, `redo` | A1 | One agent call at a time; returns what was undone or redone |
| `history_list` | HS1b | The shared undo history, newest first: id, name, source (manual, agent, midi), time, done or on the redo side, and the current step. `limit` (default 20). Read-only |
| `history_jump` | HS1b | Undoes or redoes to the state right after a step (`step`, an id from `history_list`; 0: before the oldest kept). Destructive: it can undo many steps, the person's too. Refuses a dropped or unknown id |

### 5.2 Song and transport

| Tool | Phase | Purpose |
|---|---|---|
| `song_new` | A1 | Empty song with a master; tempo and beats per bar optional. Destructive when there are unsaved changes |
| `song_open`, `song_save` | A1 | `.bmx`/`.bmxml`; save as when given a path |
| `song_export` | NF2 | A separate lossy `.bmx` for upstream Buzz/ReBuzz; returns the loss report; refuses `.nbl` and the open song's file; changes nothing in the song (native-format.md NF2) |
| `song_set` | A1 | Tempo, ticks per beat, beats per bar, loop range, song end |
| `song_notes_read` | H3 | The song's notes, the studio's Song Notes tab ([machine-safety.md](machine-safety.md) §3.7): Markdown (**bold**, *italic*, `<u>`, headings, lists, links; a line break is a line break), or `format: "text"` for plain text. `imported` lists where text in them came from (Info machines, the song's info text), `imported_on_open` what opening this song brought in |
| `song_notes_write` | H3 | Writes them in Markdown: `mode: replace` (default) or `append` (below the notes, after an empty line). One undo step; saved with the song (the `SongNotes` subsection). At most 200 000 characters. The workflow guide says to append under a heading of the agent's own and to leave the person's notes alone |
| `transport` | A7 | Play, stop, seek, loop: studio mode only (live listening for the user). Headless mode answers with a pointer to `render` |

### 5.3 Machines and routing

| Tool | Phase | Purpose |
|---|---|---|
| `machine_find` | K0 | Ranks the installed machines for an intent ("warm bass synth", "tame harsh vocals", "glue the mix", "tempo-synced delay"), a category, a tag or a parameter role, each with the reason (matching tags, category, name, a role it has); read-only. Curated machines with a page rank first among equals |
| `gear_list` | A1, U1, U2 | Available machines: name, generator/effect, type, category and a one-line description (from the manifest), manifest quality (generated, curated, profiled draft), health, preset count. Filter by kind or text. U2 (machine-safety.md §3.1): health says diverging (`diverging: true`), hot (a warning naming the setting) or `needs_window` ("works in ReBuzz on Windows with its window"); each parameter's `safe_ranges`. Order: exact units, drafts, the rest, machines that need a window, unhealthy last |
| `machine_list` | A1 | The song's machines: gear, inputs and outputs with gain dB and pan, mute/solo/bypass, tracks, latency; `diverged`, `diverged_at` and `diverged_reason` when the guard tripped (machine-safety.md §3.2) |
| `machine_add` | A1, U2 | Adds a machine from the gear list; optional name, track count, preset, and where to connect it (`"Master"`, or between two machines). Returns its name and its parameter summary. U2: a warning only for diverging gear, naming its safe ranges (not for hot machines, nor for other problems in a profile); gear that needs a window says so when it can't be built |
| `machine_remove` | A1 | Deletes machines; reconnects the chain around effects when asked |
| `machine_set` | A1 | Rename, mute, solo, bypass, track count. `reset: true` is Reset and unmute for a diverged machine (machine-safety.md §3.2); `mute: false` does the same |
| `connect`, `disconnect` | A1 | Audio connections with gain dB and pan; `input: "sidechain"` for machines with a second input (Neo Comp) |
| `connection_set` | A1 | Gain and pan of existing connections, in a batch |

### 5.4 Sound design

| Tool | Phase | Purpose |
|---|---|---|
| `machine_describe` | A1, U1 | Everything about one machine:<br>• parameters by group, each with name, current value (text, number and unit), range, default and description<br>• track parameters<br>• the manual link (Neo)<br>• presets and commands<br>• `gear_info` (U1): its DLL under Gear, track range, Note track parameter, whether it takes MIDI (managed machines), the manifest's note input and pitch offset<br>• `value_table=true` (U1): each parameter's value texts across its range, every value up to 256 values, else `table_points` (default 1025) evenly spaced, with its raw range and default. What the profiler infers units from; agents can read an unlabelled machine with it<br>• `safe_range` (U2, machine-safety.md §3.4): where a parameter was found to diverge, the range `param_set` keeps to (the machine's texts, raw values and why); the health with `diverging`, `hot` and `needs_window`<br>• `machine.diverged`, `diverged_at`, `diverged_reason` when its guard tripped (machine-safety.md §3.2) |
| `param_set` | A1, U2 | Many changes in one call, global or per track. Each change is `value` (in units, §3.3), `by` (relative, in units) or `times` (a factor). Returns the values as the machine now describes them; with a draft manifest (U1) it says so, and marks values whose unit came from a description as approximate. U2 (machine-safety.md §3.4): a value outside the parameter's `safe_range` refuses the whole call with the reason, unless `allow_unsafe: true`, which sets it and marks the change `unsafe` with why. People keep the full range in every UI |
| `param_get` | A1 | Current values (a subset, or all) |
| `preset_list`, `preset_load`, `preset_save` | A2 | ReBuzz presets (the factory `.prs.xml` files and the user's own) |
| `snapshot_save`, `snapshot_restore`, `snapshot_diff`, `snapshot_list`, `snapshot_delete` | A2, HS2, HS3 | Named whole-song snapshots (history-snapshots.md; `kind="parameters"` is the old parameter-only one) for A/B comparison of mixes and sounds. `snapshot_restore` is one undo step; while the song plays it applies live at the next `quantize` boundary (`now`, `beat`, `bar`; default bar) and the result's `mode` says `applied`, `live` (`waiting`, `applies_in_ms`) or `deferred` (with the `reason`: it applies when the transport stops) |
| `machine_data_import` | A3 | Machine-specific data: a wavetable WAV for Neo Wave, a six-operator FM bank for Neo FM6, a sample for a sampler. Typed per machine through the Neo manifest; never through dialog commands |
| `patch_describe`, `patch_add_node`, `patch_connect`, `patch_disconnect`, `patch_set`, `patch_remove`, `patch_macro_map`, `patch_load_template`, `patch_save_preset` | NP3 | Build and edit the patch inside a Neo Patch machine (neo-patch.md §4.6). Nodes are addressed by id (from `patch_describe`), kinds, ports and controls by name or number, values in real units (`"1.5 kHz"`, `"250 ms"`, a choice's name); out-of-range values and unknown names are refused with the range or the closest names. A refused cycle names the cycle and suggests a Feedback node. Each editing call validates first (a refusal changes nothing) and is one undo step on the song's stack, the same stack and the same model as the canvas editor. `patch_load_template` takes `start`, `subtractive`, `fm-2op`, `fm-4op`, `am-ring`, `wavefolder`, `sync-lead`, `plucked-string`, `vector-crossfade` or `sample-loop`; `patch_save_preset` stores the patch as a factory-style user preset (`Group — Name`). Guide: `build-a-synth` |

### 5.5 Composition

| Tool | Phase | Purpose |
|---|---|---|
| `pattern_list` | A1 | Patterns per machine: name, length in beats, note count, where it is used (arrangement, session) |
| `pattern_create`, `pattern_delete`, `pattern_rename`, `pattern_duplicate` | A1 | Length in beats |
| `notes_write` | A1, U1 | Notes into a pattern:<br>• each note is pitch, start beat, length in beats, velocity 1–127<br>• `mode: add \| replace \| replace_range`<br>• chords are notes with the same start<br>• returns a short summary and clashes (overlaps on a monophonic track, notes outside the pattern)<br>• U1: the written pitch is the pitch heard. A machine's manifest can say it takes notes in its tracks (`input: tracks`, a voice per track) and give a pitch offset; `input` and `apply_pitch_offset=false` override both |
| `notes_read` | A1, U1 | The same shape back, optionally for a range; the same `input` and `apply_pitch_offset`; for MIDI input each note's Tracker `column` and the clip's `note_columns` (`notes_write(columns=n)` sets the pairs shown, notes.md section 9) |
| `notes_transform` | A3 | Transpose (semitones or in-scale steps), quantize (grid, strength, swing), humanize, velocity curve, shift, stretch, reverse, invert, legato. Each runs on a selection by range or pitch |
| `automation_write`, `automation_read` | A3, U2 | A parameter's curve in a pattern: points at beats, step or linear, values in units. Written as engine-played automation columns. U2: points outside the parameter's `safe_range` are refused with the reason unless `allow_unsafe: true`, as `param_set` does |
| `arrangement_get` | A1, AR0 | The timeline: one lane per machine with its pattern placements in bars and beats, mutes, markers, loop, song end. AR0 (daw-modes.md S1, S2):<br>• a placement that plays part of its pattern gives the part (`part_beats`) and its volume (`gain`), as the Session View records them<br>• placements joined into a clip carry its id (`clip`); each lane lists its `clips`: id, pattern, start and end, where it starts in the pattern, how many placements, and its loop (start, end, on)<br>• `meter`: the song's bars (`from_beats`, `bar_beats`), as the sequence editor sets them |
| `arrangement_place` | A1 | Puts patterns at bars (one, a list, or repeated every N bars); `arrangement_clear` removes a range |
| `arrangement_markers` | A3 | Named sections (intro, verse…), used by renders and guides |
| `session_get`, `session_clip_set`, `session_scene_set`, `session_launch` | A3/A7 | The Session View grid: clips, scenes, follow actions, launching (live in studio mode) |
| `session_record` | A7 | Takes in the Session View: arm a track, record a take of what is played on its keyboard (bars long or until stopped), stop it, capture what armed tracks were played lately (studio mode) |
| `midi_play` | A7 | Plays a phrase into a machine live, on the next beat or bar, as a keyboard player would; an armed track's take records it (studio mode) |
| `theory` | A3 | Music theory without arithmetic slips:<br>• chord symbols → pitches (`"Am9/E"`), voicings and inversions, scale degrees<br>• key and scale notes; roman-numeral progressions → chords in a key<br>• a melody's fit to a key<br>Read-only; nothing in the song changes |

### 5.6 Samples

| Tool | Phase | Purpose |
|---|---|---|
| `wave_list` | A2 | The wavetable: slots, names, lengths, root notes, loops; a slot with several layers, each one's root (`layer_roots`) |
| `wave_import` | A2 | A file into a slot (WAV/AIFF/FLAC…), at a `root_note`; with `layer`, as another layer of a filled slot, with its own root (Neo Sampler splits a zone's keys by its layers' roots and alternates layers of one root); one undo step either way |
| `wave_from_render` | A3 | A render (or part of one) into a slot: resampling, bouncing a synth to audio |

### 5.7 Ears: render and analysis

| Tool | Phase | Purpose |
|---|---|---|
| `render` | A1 | Renders faster than real time (the true signal: the safety limiter is on the audio device only; a machine whose guard trips stays muted, listed under `diverged` with a warning):<br>• **range:** beats/bars, a marker, the loop, a pattern played alone, or seconds<br>• **mix overrides:** solo, mute and bypass lists that do not touch the song<br>• **probes:** any machines' outputs, captured alongside the master<br>Returns a render id, WAV resource links, duration, and a loudness and peak summary. A task when long |
| `analyze` | A1/A2 | Measures a render, a probe or a file, by metric:<br>• `loudness`: integrated, short-term max, momentary max LUFS, loudness range<br>• `peaks`: true peak dBTP, sample peak, clipping count<br>• `dynamics`: crest factor, PLR, RMS over time<br>• `spectrum`: per third-octave and per band (sub, low, low-mid, mid, high-mid, presence, air), centroid, tilt<br>• `stereo`: correlation, width per band, mono compatibility<br>• `pitch`: fundamental and cents over time (monophonic)<br>• `key`; `tempo` and onsets<br>• `microdynamics`, `tonal`, `platform` and `stereo`'s `ms_bands` (M1, mastering-tools.md §6): LDR and the side/mid ratio in four bands, the 1/6-octave long-term curve, what each streaming service does to the level<br>• `target` (M1): a style target (`target_build`) or a reference render or WAV; each measure also reads against it<br>Numbers come with plain-language reads ("tilt −4.2 dB/oct: dark") |
| `analyze_mix` | A2 | One render with a probe on every machine feeding the mix:<br>• per track: loudness, peak, spectrum bands, crest<br>• a masking table: which pairs fight in which bands, how much<br>• headroom and the master's measures<br>• a short list of the biggest problems |
| `compare` | A2 | Two sources (two renders, a render and a reference file, before/after snapshots): differences per band, loudness, dynamics and stereo |
| `plot` | A2 | An image the agent looks at: spectrum, spectrogram, waveform, loudness over time, stereo field (goniometer), or per-track bands. Returned as image content |
| `target_build` | M1 | Averages the user's own reference recordings (1–20 WAVs or renders) into a style target: the tonal curve, loudness, loudness range, PLR, side/mid and LDR in four bands, each with the references' spread. Saved as `targets/<name>.target.json` beside the agent's log (or a file given), so every song can use it |
| `eq_fit` | M1 | A tonal difference (a source against a target, level-matched, smoothed to 1/3 octave, clipped to ±3 dB) or a curve given, fitted with up to 6 Neo EQ bands on its own response; returns the bands, the residual and their `param_set` changes, and with `machine` writes them into a Neo EQ's B2–B7 as one undo step (mastering-tools.md §8, M1) |

### 5.8 Live readings (studio mode)

| Tool | Phase | Purpose |
|---|---|---|
| `meters_read` | A7 | Live peak and loudness of the master and chosen machines while the user plays the song, over a window (§3.5: subscriptions not built). Measured before the safety limiter; `safety` gives the master's latched over and whether the limiter acted during the window, and `clear_clip` clears the indicator first (machine-safety.md §3.3) |
| `machine_readings` | A7 | Values an analysis machine shows (Neo Analyzer: spectrum, LUFS, correlation; Neo Multiband: its bands' gain changes; Neo Scope: peak, RMS, correlation, its trigger's lock), from wherever the user put it |

## 6. Guides: prompts, resources and the `guide` tool

The craft goes to the agent three ways, with one source:

- **Resources** `rebuzz://guides/<topic>` (markdown), `rebuzz://machines/<gear>/manual`, `rebuzz://catalog` (every installed machine by category, with what to use it for and how far its manifest is trusted) and `rebuzz://reference/tools` (every tool by area with its inputs, units and annotations, generated from the registered tool definitions). The catalog's companion tool is `machine_find` (agent-knowledge.md K0).
- **Prompts** (slash commands in Claude Code), with arguments:
  - `/compose` (genre, mood, tempo, length)
  - `/design-sound` (machine, description)
  - `/mix` (goals)
  - `/master` (target platform)
  - `/critique` (scope)
  Each expands to the relevant guides plus a step plan built from the tools.
- **The `guide` tool**, for clients that only use tools.

| Guide | Contents |
|---|---|
| `workflow` | The loop: plan → build → render → measure → adjust. Which tools for what. Naming. Undo. Always check with `analyze` before claiming a result |
| `concepts` | Buzz in five minutes: generators, effects, the machine graph, tracks, patterns vs the arrangement vs the session grid, ticks and beats, note naming (C4 vs Buzz's C-5) |
| `composition` | Forms and section lengths by genre. Harmony (functional progressions, voice leading, tension). Melody (range, contour, motif development). Rhythm and groove (drum archetypes per genre, swing, humanizing). Arrangement energy (adding and removing layers per section). Templates with tempo, key habits and structure per genre |
| `sound-design` | How to read a sound (envelope, spectrum, movement, space). Recipes per Neo machine with exact parameter values (pads, basses, leads, plucks, keys, bells, textures). Effects for sound design (drive, reverb, shimmer) |
| `mixing` | Gain staging targets (track peaks around −10 to −6 dBFS, master headroom ≥ 6 dB before mastering). Balance by reference. Frequency slotting with per-instrument starting ranges. EQ and compression starting points by source, with numbers. Sidechain. Space (sends, pre-delay vs tempo). Stereo (mono lows below ~120 Hz). The checks to run with `analyze_mix` |
| `mastering` | Targets: streaming −14 LUFS integrated and true peak ≤ −1 dBTP; club and loud genres −9 to −7 LUFS. The chain (corrective EQ → glue compression → saturation → limiter). Measure after every change. What not to do |
| `troubleshooting` | Silence, clipping, phase, latency, CPU, missing machines |
| K0 splits | Each guide is held to 4,000 tokens (agent-knowledge.md §7), so the craft guides above come in parts, with every fact kept: `genres` (forms by genre, moods, templates; from composition), `synth-recipes` (Neo Poly and Neo Wave) and `fm-recipes` (Neo FM6; both from sound-design), `mixing-dynamics` (compression and sidechain; from mixing), `mastering-chain` (the chain stage by stage; from mastering), and the machine deep dives `dye-essence-in-depth` and `neo-eq-in-depth`. The `guide` tool and `rebuzz://guides/<topic>` list them all |
| Machine manuals | Generated from each machine's manifest: the Neo machines' Params.def (every parameter with unit, range and meaning) plus a curated "how it sounds" section and its presets; since U3 every other machine's curated or draft manifest too (plain names, roles, quirks, how it takes notes, health and safe ranges, §12.9) |

Guide numbers are starting points the agent verifies with measurements, never rules it applies blindly. Every guide ends with a checklist.

## 7. Analysis library

`Machines/NeoBuzz.Analysis` is pure C#, tested on Linux like the DSP library. The server and the analysis machines (§8) share it. All of it is built (loudness and true peak in A1, the rest in A2); the last column is what `ReBuzz.AgentTests` measures, with the tolerance it asserts in brackets.

| Measure | Method | Verified against | Built: measured (asserted) |
|---|---|---|---|
| Loudness | ITU-R BS.1770-5: K-weighting, 400 ms momentary, 3 s short-term, gated integrated, EBU R128 loudness range | EBU Tech 3341/3342 test signals, generated in the tests | A1. Integrated, momentary, short-term (±0.1 LU); loudness range (±1 LU) |
| True peak | 4× oversampled peak (BS.1770 Annex 2) | Tech 3341 true-peak cases | A1. Inter-sample peak of a quarter-rate sine at 45° (±0.2 dB); a 1 kHz sine (±0.05 dB) |
| Spectrum | Welch-averaged FFT (Hann, 50% overlap, 32768 points at 44.1/48 kHz), scaled so the bins sum to the mean square. Levels are plain RMS dB: a full-scale sine reads −3 dB, and bands add up to the total. ISO third octaves 20 Hz – 20 kHz and the named bands (sub 20–60, low 60–250, low-mid 250–500, mid 500–2k, high-mid 2–4k, presence 4–6k, air 6–20k Hz). Centroid and 85% roll-off are amplitude-weighted; flatness is on power. Tilt is the least-squares slope of the third octaves, 50 Hz – 16 kHz, in dB per octave (pink 0, white +3) | Pink noise reads flat in third-octave bands within ±0.5 dB; sine bins | A2. Periodic pink noise reads flat in all 31 third octaves within ±0.013 dB (±0.5); tilt 0.000 (±0.05); white noise +3.010 dB/oct (±0.05). Random pink noise (4 s) reads flat 100 Hz – 10 kHz within ±0.45 dB (±1.0). Sines at 97 Hz, 1 kHz and 12.3 kHz: right peak bin, own band within 0.001 dB (±0.05), bands two away > 40 dB down, centroid within 0.1 Hz |
| Dynamics | Crest factor (louder channel), PLR (true peak − integrated), RMS envelope (50 ms), transient density (onsets per second) | Known signals | A2. Sine crest 3.010 dB (±0.02); square 0 (±0.01); PLR of a 1 kHz stereo sine −0.007 (±0.2); a 20 dB level step spreads the envelope 20 dB (±0.5); 16 of 16 clicks counted |
| Stereo | Correlation (overall and per 200 ms), width as side/mid energy (overall and per named band, from the Welch cross spectrum), mono fold-down loss of (L+R)/2 | Mono, anti-phase and decorrelated noise | A2. Mono, level-offset and anti-phase cases exact (1e-6). Unrelated noise: correlation 0.005 (±0.02), width 0.99 (±0.05), mono loss −2.99 dB (±0.1), per band width 0.95–1.02 (±0.3). An inverted sub under centred mids: sub correlation < −0.99, mid width < 0.001 |
| Masking | Bark bands, 85 ms frames. A band fights in a frame when both tracks are at −50 dB or above, within 24 dB of their own loudest band, and within 6 dB of each other. Severity is the sum over fighting frames of 1 − (Δ/6 dB)², divided by the frames where the less active track plays in that band. Pairs → bands → severity, for N tracks (`Masking.Table`) | Constructed overlaps | A2. A kick and a 55 Hz bass fight at 20–100 Hz, severity 0.43 (> 0.35), and nothing else does. 20 dB apart, or one after the other: none. Half the overlap gives half the severity (±0.15) |
| Pitch | YIN on audio decimated to about 6× the highest pitch, a Hann-weighted difference function, threshold 0.15, the dip refined by Newton steps on its band-limited Fourier form. Confidence 1 − d′, cents from equal temperament, notes split at gaps, at pitch jumps over 0.6 semitones and at onsets | Synth notes from Neo Poly | A2. Band-limited sawtooth notes A1–A6 (55–1760 Hz), detuned −7 to +21 cents: each note's cents exact to 0.01 (±1), worst frame 2.0 cents (< 5). A melody with a repeated note splits into its notes. Neo Poly renders themselves are left to the ReBuzz-side tests |
| Key | Chroma from the Welch spectrum's peaks, 55 Hz – 5 kHz, leaving out overtones (peaks at a whole multiple of a stronger, lower peak); Krumhansl–Kessler profiles in all 24 keys; best key, correlation, runner-up | Rendered scales and progressions | A2. C major scale (r 0.71), A natural minor scale and triad (0.89), F# I–IV–V–I (0.89), E minor i–iv–V–i (0.85), Bb I–vi–ii–V–I (0.84), a lone C triad (0.83): all found |
| Tempo and onsets | The Session View's spectral flux (`Core/Clips/AudioAnalysis.cs`), ported to sample arrays (that file is unchanged): onsets as flux peaks over a running median. Tempo from the flux autocorrelation over 60–200 BPM (beat to bar multiples, a mild prior around 120), then a least-squares beat grid fitted to the onsets on it | Its existing tests | A2. Click tracks at 90, 120 and 128 BPM within 0.001 BPM (±0.05), every onset within 5 ms; 124 BPM with off-beat hats within 0.001 (±0.1) |

M1 (mastering-tools.md §6 and §8) adds, in the same library:

| Measure | Method | Built: measured (asserted) |
|---|---|---|
| Microdynamics | Per band (Linkwitz–Riley 24 dB/oct split at 120 Hz, 2 kHz, 10 kHz) and whole: 20 ms frames' level over the mean of the 1 s around them, dB; LDR is its 95th percentile (and the median), where the band is within 30 dB of its loudest second | Noise bursts 40 ms in 250 ms, 20 dB over a bed: 7.37 dB (7.7 ±0.5); steady noise 0.31 (0–1), per band 3.2, 1.2, 0.5, 0.4 (±0.3: the measure's floor); a level change moves nothing (1e-9); a fast leveller lowers it 3.8 dB (> 3) |
| Side/mid in four bands | `stereo`'s `ms_bands`: the Welch cross spectrum's side over mid in the same four bands | Mono lows −154 dB (< −30), uncorrelated highs −0.1 dB (0 ±0.5), correlation 0.00 (±0.05); a mono signal −∞ |
| Tonal curve | 1/6 octave, 20 Hz – 20 kHz, each point the power in a sixth of an octave; against a target, target − source after matching the mean level from 100 Hz to 10 kHz, its RMS from 50 Hz to 16 kHz and the same smoothed to 1/3 octave | Pink noise flat within 0.3 dB 40 Hz – 10 kHz; itself 0 (1e-9); a 12 dB level change only an offset; an f^0.2 tilt recovered at 2 dB a decade (±0.1) |
| Platform preview | By integrated loudness and true peak: Streaming, normal −14, Streaming, loud −11 (raised into its limiter from −1 dBFS), Streaming, quiet −19 (raised only to −1 dBTP), from the published rules; Streaming with sound check −16, Video streaming and Streaming, turn-down only −14 (the retired Lossless streaming id still resolves to it), Streaming, turn-down only −15, observed, turning down only | The published example (−20 LUFS, −5 dBTP → −16 LUFS) exact |

Plots (spectrum, spectrogram, waveform, loudness, goniometer, per-track bands) are drawn to PNG by the server with the same code in headless and studio mode (`ReBuzz.Agent/Audio/Plot*.cs`). They use a small rasterizer, a built-in 5×7 font and a PNG encoder on `ZLibStream`, with no System.Drawing. The tests decode every plot: the signature, each chunk's CRC, and IDAT inflating to height × (1 + 3 × width) bytes.

## 8. Machines for agentic work

### 8.1 Analysis: probes first, machines second

An agent's ears should not need machines in the song. Probes capture any machine's output during a render, without changing the graph, and the analysis library measures them. This is non-invasive and exact, and it works headless.

Analysis machines still earn their place:

- for the user watching in studio mode;
- for live sessions, where the agent reads what the machine measures;
- because building them on the same library keeps the numbers identical.

| Machine | What | Priority |
|---|---|---|
| **Neo Analyzer** | Spectrum (third-octave and FFT with peak hold), LUFS momentary/short-term/integrated, loudness range, true peak, correlation and width. Readings exposed to `machine_readings` | High |
| **Neo Scope** | Oscilloscope (tempo-synced) and goniometer/vectorscope. Mostly for people; the agent's equivalent is `plot` | Medium. **Built** 2026-11-04 (machines.md, Neo Scope): left, right, mid, side or both overlaid; synced from 1/16 to 4 bars, each sweep starting on the song's beats and bars so a loop draws the same frame every pass, or free in time per division with an edge trigger and holdoff; a goniometer or polar vectorscope with the correlation meter; auto scale or gain, a trail, freeze; audio untouched, snapshots at the display's rate. `machine_readings` gives its peak, RMS, correlation and the trigger's lock; its guide sends agents to `render`, `plot` and `analyze` |

### 8.2 Machines the agent needs to mix and master

Today an agent could compress and saturate with Neo Comp and Neo Drive, but it has no precise EQ, no true-peak limiter and no simple utility stage. Those are the moves every mix and master is built from:

| Machine | What | Why the agent needs it | Priority |
|---|---|---|---|
| **Neo EQ** | 8-band parametric: bell, shelves, cuts at 12–48 dB/oct, Q. Optional dynamic bands. Minimum or linear phase. Spectrum overlay | Precise, labelled moves ("−3 dB at 320 Hz, Q 1.4"). The existing EQs have coarse or unlabelled controls | High |
| **Neo Limiter** | True-peak lookahead limiter: ceiling in dBTP, release (auto), gain into it. Optional target-LUFS mode that sets the gain from a measurement | Mastering to a loudness target without clipping | High |
| **Neo Utility** | Gain dB, pan, width, mono below a frequency, phase invert, channel swap, DC removal | Gain staging and stereo fixes as one-parameter moves | High |
| **Neo Delay** | Tempo-synced stereo/ping-pong delay with filters, saturation and ducking | Space and depth in mixes; sound design | Medium. **Built** 2026-11-04 (machines.md, Neo Delay): stereo, ping-pong and cross; a note value straight, dotted or triplet, or ms; low cut, high cut and tape saturation in the loop, wow, ducking, width; feedback to ±99 %, bounded at every setting |
| **Neo Multiband** | 3–4 band compressor/expander with linear-phase crossovers | Mastering and bus control | Medium. **Built** 2026-11-04 (machines.md, Neo Multiband): 3 or 4 bands on linear-phase crossovers that sum back to the input exactly (4607 samples of latency at 44.1 and 48 kHz, reported to ReBuzz) or zero-latency minimum-phase Linkwitz–Riley ones with the same band shapes; per band Neo Comp's detector and gain computer (above 1:1 compression, below it upward expansion), range, makeup, solo, bypass; stereo or mid/side; each band's gain change in `machine_readings` |
| **Neo Sampler** | Plays waves: multi-sample zones, velocity layers, ADSR, filter, choke groups; drum-kit mode | Drums and sampled sounds with clear units, driven by `wave_import` | Medium. **Built** 2026-11-04 (machines.md, Neo Sampler): the song's waves (saved with the song) and 26 built-in samples in 16 zones by key and velocity; a slot's layers split by root, round robin, velocity crossfades; loops (the wave's own, seamless at any pitch, or a zone's, crossfaded), one-shot or gate, reverse, choke groups; amp and filter envelopes; Kit mode on the General MIDI drum keys from C2; a 32-tap windowed sinc with octave-down copies (aliases under −90 dB from −12 to +48 st). Note names and wave names as values (§3.3), `wave_import(layer)` (§5.6); the successor of Pedal M1 (§12.10) |
| **Neo Drums** | Synthesised drum kit: kick, snare, clap, rim, hats, toms, cowbell, cymbals in real units | Drum parts with clear units and no files | Medium. **Built** 2026-11-05 (machines.md, Neo Drums): twelve voices in the classic analog manner, voiced against a reference set of drum samples, each with its tune (Hz or semitones), decay (to −60 dB), tone or snap, level and pan; the closed hat chokes the open one; band-limited metallic oscillators (aliases under −115 dB); the General MIDI drum keys from C2 and per-track hit columns (BD … RC, a velocity each) with an Accent column, which `automation_write` writes as played parameters; one stereo output (per-voice outputs: machines.md, Neo Drums); the successor of Rout drum machine and classic KickXP (§12.10) |
| **Neo Filter** | Filter effect: Neo Poly's ladder and state-variable filter, drive, an envelope follower and an LFO on the cutoff | Sweeps, auto-wah and dub filter moves in units (Hz, Q, octaves, note values) | Medium. **Built** 2026-11-05 (machines.md, Neo Filter): Ladder 24 and 12, SVF low-pass, band-pass, high-pass, notch and peak at 12 or 24 dB/oct, four times oversampled (its response is the design the editor draws, within 0.012 dB); resonance as Q up to a bounded self-oscillation; drive with anti-aliasing (aliases under −137 dB at a mix's level); the envelope (±6 octaves) and the LFO (free, or 1/32 to 16 bars locked to the song) in octaves; zero latency, Mix 0 % bit for bit |

### 8.3 Machine manifests

Every Neo machine already declares its parameters once (Params.def) with units, mappings and descriptions. The build writes them out as a **manifest**, a sidecar file next to the DLL: `Neo Poly.machine.json`. It holds:

- every parameter: id, name, group, unit, kind (linear, exponential, dB, time, frequency, enum…), range and mapping, choices, description;
- the machine's data imports (a wavetable WAV, a six-operator FM bank);
- its readings (Neo Analyzer).

With it, `param_set("Bass", [{"F1 cutoff": "800 Hz"}])` lands on the exact raw value. `machine_describe` speaks in units, and the manual is generated.

Every manifest also carries three catalogue fields (agent-knowledge.md K0): `category` (one of the studio browser's ten: Synths, Drums, Samplers, Dynamics, EQ & Filter, Delay & Reverb, Modulation, Distortion, Utility, Control), `tags` (a handful from a controlled vocabulary of about 75 words, listed in `Machines/Manifests/machine-catalog.json` and in `rebuzz://catalog`) and `use_for` (one line, in our own words, of what to use it for). The catalogue file is the one source for all 126 machines; every manifest generator writes the three fields (`tools/machine_catalog.py` is the shared helper), so they survive regeneration, and `CatalogTests` checks them on every manifest.

The same sidecar format describes **every other machine** too, profiled and curated rather than compiled (§12). The server never needs a machine's code to understand it.

## 9. Phases

| Phase | Delivers | Done when |
|---|---|---|
| **A0 Foundation** | `ReBuzz.Agent` assembly; studio mode (Streamable HTTP, token, settings page) and headless mode (`--agent`, stdio); the engine queue; undo groups; non-modal errors; `studio_status`; the agent log | Claude Code connects in both modes; a call that fails in the engine returns an error instead of a dialog |
| **A1 Make and hear** | Song, machines, routing, parameters with units (manifest for Neo, description search for others), patterns, `notes_write`/`read`, arrangement, `render`, loudness and peak `analyze`, guides `workflow` and `concepts` | Scripted: build a 4-bar beat with bass and chords from nothing, render it, read back notes and loudness; every step undoable in studio mode |
| **A2 Real ears** | The analysis library (§7); `analyze` with every metric; `analyze_mix`, `compare`, `plot`, probes; snapshots; presets; waves | Analysis passes its reference tests; `analyze_mix` finds a planted kick/bass masking problem and a planted phase problem |
| **A3 Full composition** | Automation, note transforms, markers, session grid, `theory`, machine data imports, `wave_from_render`; the composition and sound-design guides | Scripted: a verse/chorus song with automation and a session view; `theory` checked against a chord dictionary |
| **A4 Mix and master machines** | Neo EQ, Neo Limiter, Neo Utility, Neo Analyzer (each to the machines spec's standard: measured tests, editor, presets); the mixing and mastering guides | A master hits −14 LUFS ±0.5 and ≤ −1 dBTP from a scripted mix; the analyzer's readings match the library's |
| **A5 Guides complete** | Every guide and manual written and checked, prompts, critique flow | Every guide's checklist maps to tools that exist |
| **A6 Evaluation** | The task suite (§10) in CI with a scripted MCP client against headless ReBuzz, plus periodic runs with a real agent | Scores tracked per change; regressions block |
| **A7 Live** | Transport, live meters (subscriptions), session launching, MIDI, recording takes | An agent can jam: launch scenes in time and react to live levels |

## 10. Evaluation

The server is only as good as what agents achieve with it. There are two layers.

**Scripted (CI, every change).** A client written in C# against headless ReBuzz runs fixed tool sequences and asserts results:

- notes round-trip exactly;
- `param_set "800 Hz"` reads back `800 Hz`;
- renders are bit-identical across runs;
- `analyze` meets reference values;
- undo restores the song exactly.

**Agent tasks (periodic, scored).** Real agents get briefs and we score the outcome with the analysis library, plus a human listen for a sample:

- *Beat:* "4 bars of 124 BPM house: kick, clap, hats, bass" → it renders; there are onsets on the beats; the bass is in key; no clipping.
- *Sound match:* "make a sound like this" (a rendered reference) → spectral and envelope distance under a threshold.
- *Fix the mix:* a song with planted problems (masking, a harsh resonance, a too-loud hi-hat, phase) → each one measurably fixed, nothing else made worse.
- *Master:* "master for streaming" → −14 ±1 LUFS, ≤ −1 dBTP, crest factor within the genre's range.
- *Song:* "2-minute synthwave at 92 BPM" → structure with sections, key consistency, loudness target, no silence gaps; then a human rating.

Scores per task and tool-call counts (fewer wrong calls means clearer tools) are tracked over time. Tools whose errors agents hit often get rewritten.

### 10.1 A6 as built

**What runs where.**

| Layer | Where | When | Takes |
|---|---|---|---|
| Self-test | Fork CI, Linux (`ReBuzz.AgentEval selftest`) | every PR and push to main | seconds |
| Scripted suite | `fork-package.yml`, step "Agent evaluation", after the tests, on the built `ReBuzz.exe` (quick and full builds) | every package run | about 2 minutes, its build included |
| Real agent | `agent-eval.yml` | weekly (Monday 03:17 UTC) and by hand | per task, up to the turn and budget caps |

**`ReBuzz.AgentEval`** is a net10.0 console app with no packages and no WPF. It references `ReBuzz.Agent` for its WAV reader and `NeoBuzz.Analysis`, so every score comes from our own meters on the files `render` wrote, never from a tool's report of itself.

- **The client** (`McpClient.cs`) is the one from `AgentHeadlessTests`, made reusable. It starts `NeoBuzzLive.exe --agent [song]` (or `rebuzz-headless --agent`) and does `initialize`, `tools/list` and `tools/call`, with structured results, `isError` and timeouts. It counts calls and error calls. On failure it reports ReBuzz's stderr and, on Windows, the process's visible windows.
- **The self-test** runs without ReBuzz:
  - the client against our protocol layer, in process;
  - the meters on signals with known answers: spectral and envelope distance, masking, resonance prominence, correlation of a widened noise, silent gaps;
  - the scoring rules, and the gate's rules.

**Scripted checks.** Each runs through the real protocol and asserts exact results:

| Check | Asserts |
|---|---|
| `protocol` | The handshake and instructions. Every tool is named `area_verb` and has an example, an object input schema, an output schema and `openWorldHint: false` (§4). An unknown tool says "Did you mean". An unknown argument names the right one. stdout carries only JSON-RPC |
| `notes_roundtrip` | Names, sharps and flats, MIDI numbers, chords, 16ths, triplets and velocities 1–127 read back exactly. What `notes_read` returns, `notes_write` takes back unchanged. Ranges, `pattern_duplicate` and save/open keep the notes |
| `param_units` | `"800 Hz"` reads back `800 Hz`. Units, `by`, `times`, choices, `min`/`max`/`default` and `raw:` each land within one step of the parameter's resolution. A misspelt parameter or a wrong unit is an error that says what next, and a call with one bad change changes nothing |
| `render_bit_identical` | A song (LFOs, drift, reverb, saturation, compression) renders to the same bits, probes included, each time it is opened afresh, and in a second ReBuzz process |
| `analyze_reference` | EBU Tech 3341's 1 kHz sine at −23 dBFS reads −23 LUFS and −23 dBTP, crest 3.01 dB. Anti-phase noise reads correlation −1. 120 BPM clicks read 120 BPM. A sawtooth on A3 reads A3 at 0 cents. A C major scale reads C major. On a render, the tool's loudness, true peak, tilt and correlation equal our meters' |
| `undo_exact` | 24 changing calls of every kind (song, machines, routing, parameters, presets, patterns, notes, transforms, automation, markers, the session grid, waves, snapshots), undone one by one, give back the full tool-read state exactly; redone, the state after them. A call that fails changes nothing and leaves undo where it was |

**Agent tasks.** Each task (`Tasks/*.cs`) has four parts:

- a brief, the exact prompt with where to save the song;
- a setup that builds the starting song;
- a scorer: named criteria, 0–1 each;
- a scripted reference solution.

A task passes with a total (the mean) of at least 0.85 and no criterion under 0.5. In the suite, each reference solution must pass, and its starting song, scored the same way, must not.

| Task | Setup | Criteria (1 at, falling to 0 at) |
|---|---|---|
| Beat | an empty song | renders (16 beats, audible); tempo 124; four parts audible (Kick, Clap, Hats, Bass); an onset within 35 ms of ≥ 90 % of the beats on the kick (0 at 40 %); claps on ≥ 85 % of beats 2 and 4; the bass's note time in one scale ≥ 95 % (0 at 70 %) and heard on its written pitches; true peak < 0 dBTP, no clipped sample |
| Sound match | renders a Neo Poly pluck to `reference.wav`, then leaves a default Neo Poly on the same notes | level-matched third-octave distance ≤ 1.5 dB (0 at 6); 10 ms envelope distance ≤ 2 dB (0 at 8); loudness within 1 LU (0 at 6); notes kept |
| Fix the mix | kick and bass both on 55 Hz; a lead at 88 % ladder resonance fixed at 3.15 kHz; hats at +4 dB; a pad only through a 100 % wet reverb at 150 % width | kick/bass masking (summed severity, each part probed where it reaches Master) at most half the start's; the resonance ≤ 3 dB above its neighbours; hats 9–30 LU under the master; the pad's correlation ≥ +0.1; nothing worse: every part audible within 12 LU of its start, the master not clipping or 8 LU quieter |
| Master | an 8-bar mix at about −31 LUFS | −14 ±1 LUFS (0 at ±3); true peak ≤ −1 dBTP (0 at +0.5); crest factor 6–14 dB (0 at 3 dB outside); no clipping; every part's loudness against the others' mean within 3 LU of the start's |
| Master to a reference (M1) | the Master mix, and `reference.wav`: the same mix through a known EQ (−3 dB at 250 Hz, +1.5 dB at 2.5 kHz, a +3 dB shelf at 7 kHz) limited to −12 LUFS | the third-octave tonal difference after level matching ≤ 1.5 dB RMS, 50 Hz – 16 kHz (0 at 3); side/mid width per band within 0.1 (0 at 0.3); PLR within 1.5 dB (0 at 4); loudness within 1 LU of the reference's (0 at 3); true peak ≤ −1 dBTP; no clipping; balance kept |
| Master for Streaming, loud (M1) | the Master mix | −11 ±1 LUFS (0 at ±3); true peak ≤ −2 dBTP (0 at −1); Streaming, loud neither raises (±1 dB, 0 at 3) nor limits it (0.1 dB, 0 at 1); crest ≥ 5 dB (0 at 3); no clipping; balance kept |
| Fix harshness (M1) | the Master mix with +12 dB at 3.5 kHz (Q 0.9) on the lead, in its own Neo EQ | the 2–6 kHz excess over 1–2 and 6–12 kHz at least 3 dB less (0 at 1), and not under −2 dB; 8–14 kHz against 100 Hz – 1 kHz within 1 dB (0 at 2.5); loudness within 2 LU (0 at 4); no clipping; balance kept (the lead may fall by up to 6 dB) |
| Song | an empty song | 105–140 s long (0 at 40 s outside); tempo 92; at least 4 markers; sections ≥ 2 LU apart in loudness (0 at 0.3); every section's key the song's or its relative; −14 ±1.5 LUFS (0 at ±4); true peak ≤ −1 dBTP; no stretch under −60 dBFS longer than 0.5 s (0 at 2 s); 4 or more audible generators. The human rating is recorded by hand |

The reference solutions use the tools as an agent would:

- presets and parameters in units;
- `theory` for the song's chords and to check the hook;
- `analyze_mix`, `plot` and `compare` before and after;
- Neo EQ for the mix moves: a high cut on the kick, a low cut on the bass, a bell on the resonance;
- A mastering chain on a bus (Neo EQ 30 Hz low cut, Neo Comp glue under the measured peaks, Neo Limiter at −1.2 dBTP), with the loudness reached by raising the limiter's `Input gain` and measuring again;
- (M1) `target_build` from the reference, `analyze` against it, `eq_fit` writing the chain's Neo EQ (it finds the reference's −2.7 dB at 257 Hz Q 1.03, +1.5 dB at 2.4 kHz Q 1.34 and a +3.2 dB bell at 12 kHz for the shelf, 1.42 dB RMS wanted, 0.11 left; the master ends 0.23 dB RMS from the reference); `analyze`'s `platform` for Streaming, loud; `eq_fit` from a curve for the harshness (a −9 dB cut at 3.5 kHz in a Neo EQ after the lead's).

**Results.** Per check: pass, failures, notes, tool calls, error calls and seconds. Per task, the same for the reference solution, plus:

- each criterion with what was measured, and the total;
- the starting song's total;
- everything measured, for both songs (`facts`, `start_facts`).

These go to `eval-out/eval-results.json` and `eval-summary.md`, the step summary (`$GITHUB_STEP_SUMMARY`), annotations (readable through the API) and the `eval-results` artifact, with the songs and briefs.

**Regressions block.** `eval/baseline.json` holds each check's pass and each task's total and criteria. The run exits 1 when:

- a check that passed fails;
- a task that passed fails, or its total drops more than the tolerance (0.05);
- a check or task without a baseline entry fails;
- a starting song passes.

Known failures (failing in the baseline too) are reported but don't block. `run --update-baseline`, or `rebaseline --results eval-out/eval-results.json`, rewrites the baseline.

**Found by the suite and fixed.**
- **Renders weren't reproducible.** Each started wherever the previous render left the engine's tick phase, so renders of the same song differed by up to 0.12 in sample value. `render` now starts on a tick boundary.
- **Undo lost a connection's pan.** Undoing a disconnect, or a machine deletion, re-created the connection without its pan (`DisconnectMachinesAction`), so `connection_set(pan=…)` then failed.
- `undo` and `redo` had no output schema.

**Found and recorded (notes in the results, not failures):**
- A bare number out of a parameter's range is clamped without a warning. A bare `20` for Neo Verb's Pre-delay is read in seconds and lands at 250 ms.
- A second render in one session differs from the first, because voices, random phases and envelopes carry over. A freshly opened song renders identically.
- Undo puts a restored machine or connection at the end of its list. The content is exact.
- The Session View's grid fills itself from the song on its first edit, and stays when that edit is undone (as in A3). The check makes it exist before it starts.

**Running it locally** (Windows, after `build.ps1`):

```
dotnet build ReBuzz.AgentEval -c Release
dotnet ReBuzz.AgentEval/bin/Release/net10.0/ReBuzz.AgentEval.dll run --exe bin/Release/x64/net10.0-windows10.0.26100.0/ReBuzz.exe [--only beat,undo_exact] [--verbose]
dotnet run --project ReBuzz.AgentEval -- selftest          # any OS, no ReBuzz
```

**Real-agent runs** (`agent-eval.yml`).
- **The secret.** It needs the repository secret `ANTHROPIC_API_KEY`: Settings → Secrets and variables → Actions → New repository secret. Without it, the run posts a notice and skips the Windows job; the workflow stays green.
- **Each task:**
  1. `prepare` builds the starting song, `brief.md` and an `mcp.json` that runs `NeoBuzzLive.exe --agent start.bmxml` as the server `neobuzz-live`.
  2. Claude Code runs headless from an empty folder (no repository context): `claude -p "<brief>" --bare --mcp-config mcp.json --strict-mcp-config --tools "" --allowedTools "mcp__neobuzz-live__*" --permission-mode dontAsk --max-turns 80 --max-budget-usd 5 --output-format stream-json --verbose --no-session-persistence`. Flags were checked against the CLI's own help, 2.1.316: only the rebuzz tools are available and allowed, everything else is denied without a prompt. `MCP_TIMEOUT` is raised to 240 s, since the CLI waits 30 s by default for a server to answer and ReBuzz's start-up can take longer.
  3. `score` opens the starting song and the saved one in a fresh headless NeoBuzz Live, scores them, and reads the transcript: the app's tool calls, error calls with their texts, turns, cost, how it stopped.
- **Inputs:** tasks, model, turn cap, budget, CLI version.
- **Uploads:** transcripts, songs and scores. The step summary has the table, and the tools whose errors the agent hit, worst first.

## 11. Example

A shortened session as the agent would run it:

```
studio_status                          → empty song, 120 BPM, 4/4, headless
guide("workflow")
song_set(tempo=92)
machine_add("Neo Poly", name="Pad", preset="Pad — Warm Strings", connect_to="Master")
machine_add("Neo Verb", name="Space", between=["Pad","Master"], preset="Hall — Concert")
theory(progression="i VI III VII", key="A minor", voicing="close", octave=3)
                                       → Am: [57,60,64] F: [53,57,60] C: [55,60,64] G: [55,59,62]
pattern_create("Pad", "Verse", length_beats=16)
notes_write("Pad", "Verse", notes=[{pitch:57,start:0,length:4,velocity:90}, …], mode="replace")
arrangement_place("Pad", "Verse", bars=[1,5,9,13])
render(range={bars:[1,17]})            → render r1, −19.8 LUFS, −7.1 dBTP
analyze(r1, metrics=["spectrum","stereo"])
                                       → tilt −5.1 dB/oct (dark); width 0.92; build-up 250–400 Hz
param_set("Pad", [{"F1 cutoff":"+40%"}, {"F2 type":"HP"}, {"F2 cutoff":"180 Hz"}])
render(range={bars:[1,17]}) … compare(r1, r2)
```

## 12. Upgrading the existing machines

This section planned and recorded the work on the classic Buzz machines (manifests, fixes, Neo successors, `machine_replace`). The clean break (wave 60, 2026-11-23) removed those machines and their tools; what is left is the part that applies to every machine: the profiler (12.2) and the manifest editor (12.3). The other parts are one-line stubs that keep their numbers, because other docs cite them; git history before wave 60 holds the old text.

### 12.1 What we can touch

Removed: this part worked on the classic Buzz machines, which the clean break took out of the product in wave 60 (2026-11-23). Git history before that wave holds the old text.

### 12.2 Tier 1: describe every machine (no code changes)

A **profiler** loads each machine headlessly, then measures it. It produces a draft manifest, which a person curates and commits to the repo. The package ships it beside the DLL.

The profiler, per machine:

- **Parameters.** Lists every parameter and reads `DescribeValue` across its range: every value for byte parameters, a dense grid for word parameters. From that it infers:
  - the unit (Hz, dB, ms, %, semitones, note, choice) from the text;
  - the mapping (linear, exponential, dB, table) by fitting the parsed numbers;
  - whether the parameter is a switch or a choice list.
- **Audio, effects.** Renders impulse, sine sweep, noise and level-step tests. Reads off:
  - what kind of effect it is (filter, EQ, delay, reverb, distortion, dynamics, modulation, utility);
  - its latency, tail length, gain at default, and whether it is linear;
  - for each parameter, what moving it changes (cutoff moves the response's corner; time moves the echo), which suggests roles.
- **Audio, generators.** Plays notes on several tracks and reads off:
  - the pitch convention (which note plays 440 Hz: the manifest records a pitch offset);
  - whether it is pitched, polyphonic or drum-like;
  - velocity response, envelope length, and level at default.
- **Health.** Crashes, NaN or infinite output, denormal slowdowns, CPU per voice or instance, silence handling (does `Work` report silence), behaviour at parameter extremes.

**Curated manifests** add a summary ("what it's for"), plain-English parameter names and descriptions, roles (`filter.cutoff`, `env.release`, `mix.wet`, `drive`), safe ranges, and quirks ("track 0 only", "needs a wave", "stereo in, mono out").

The `machine-health.md` report sits next to the inventory. Machines that crash or emit NaN go on a list the server won't offer to agents unless asked.

Result: every machine becomes usable in real units through `param_set`. `notes_write` plays the written pitch on every generator, because the server applies each machine's pitch offset. `gear_list` can say what everything is for. Curation starts with the 25 most useful machines; the rest ship with their profiled draft.

### 12.3 Tier 2: a better face for every machine (host-side)

- **Manifest editor.** A Neo-style editor generated from any machine's manifest (§8.3): groups, knobs with units, choice buttons, ADSR pictures for envelope roles, a response plot for filters and EQs. It is built with the editor kit. Machines without their own GUI can open it instead of the parameter list (a per-machine setting, on by default for curated manifests). Their design improves without touching their code.
- **Presets for everything.** Curated factory presets for the top machines in `.prs.xml` beside them, with names that say what they do. The agent can start from a sound, not from zero.
- **Song-safe.** None of this changes a machine's DLL, parameters or saved data, so every existing song plays exactly as before.

### 12.4 Tier 3: fix and modernise machines we have the source of

Removed: this part worked on the classic Buzz machines, which the clean break took out of the product in wave 60 (2026-11-23). Git history before that wave holds the old text.

### 12.5 Tier 4: successors, with migration

Removed: this part worked on the classic Buzz machines, which the clean break took out of the product in wave 60 (2026-11-23). Git history before that wave holds the old text.

### 12.6 How the tiers fit the phases

Removed: this part worked on the classic Buzz machines, which the clean break took out of the product in wave 60 (2026-11-23). Git history before that wave holds the old text.

### 12.7 Build plan

Removed: this part worked on the classic Buzz machines, which the clean break took out of the product in wave 60 (2026-11-23). Git history before that wave holds the old text.

### 12.8 U1 as built

Removed: this part worked on the classic Buzz machines, which the clean break took out of the product in wave 60 (2026-11-23). Git history before that wave holds the old text.

### 12.9 U3 as built

Removed: this part worked on the classic Buzz machines, which the clean break took out of the product in wave 60 (2026-11-23). Git history before that wave holds the old text.

### 12.10 U5 as built

Removed: this part worked on the classic Buzz machines, which the clean break took out of the product in wave 60 (2026-11-23). Git history before that wave holds the old text.

### 12.11 U4 as built

Removed: this part worked on the classic Buzz machines, which the clean break took out of the product in wave 60 (2026-11-23). Git history before that wave holds the old text.

### 12.12 U2 in depth as built

Removed: this part worked on the classic Buzz machines, which the clean break took out of the product in wave 60 (2026-11-23). Git history before that wave holds the old text.

### 12.13 U6 as built

Removed: this part worked on the classic Buzz machines, which the clean break took out of the product in wave 60 (2026-11-23). Git history before that wave holds the old text.

### 12.14 U7 as built

Removed: this part worked on the classic Buzz machines, which the clean break took out of the product in wave 60 (2026-11-23). Git history before that wave holds the old text.

### 12.15 U6 for the synths, as built

Removed: this part worked on the classic Buzz machines, which the clean break took out of the product in wave 60 (2026-11-23). Git history before that wave holds the old text.

## 13. Inventory notes (for implementers)

- **Undoable graph operations:** `IMachineGraph` (`I/IMachineGraph.cs`). Connection gain is unity at 0x4000; pan runs 0…0x8000 with 0x4000 the centre (`Core/Session/SessionMixer.cs`). `SetConnectionParameter` is not undoable today.
- **Parameters:** `IParameter.SetValue(track | 1<<16, v)` sets a value without recording it into patterns (`Core/ParameterCore.cs:303`).
- **Notes:** Modern Pattern Editor data:
  - `IPattern.PatternEditorMachineMIDIEvents` rewrites the note lanes;
  - `MachineManager.Export/ImportClipNotes` exchanges (time, message, duration) triples;
  - the Session View's `ClipNotes` covers drawing, quantizing and moving.
- **Automation the engine plays:** parameter columns tagged `SessionAutomation` (`Audio/WorkManager.cs:691`).
- **Undoable pattern and sequence actions:** `BuzzGUI.Common/Actions` (`SetOrClearEventsAction`, `CreatePatternAction`, `SetEventAction`, `SetMarkerAction`…), applied through `song.Do`.
- **Offline render:** `WorkManager.MainAudioFillBuffer` under `ReBuzzCore.AudioLock` gives interleaved stereo at ±32768. The test Driver shows the headless setup (`ReBuzzTests/Automation/Driver.cs`). `MasterTap` is raised on the UI thread via the dispatcher, and the multi-channel tap needs an audio provider, so renders capture inside the render loop instead.
- **Headless start:** `ReBuzzCore` is constructed with injected dispatcher, registry, file choices and user messages (`AppViews/ReBuzzCoreInitialization.cs`, steps 1–6); internals are visible to `ReBuzzTests`, and would be to `ReBuzz.Agent`.
- **Presets:** `MachineExtensions.GetPresetNames`/`GetPreset`/`SetPreset` and `Preset.Apply` (they show a `MessageBox` on errors today).
