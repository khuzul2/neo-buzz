# DAW modes: tracker, arrangement and session over one song — Proposal (decided)

| | |
|---|---|
| Status | Decided 2026-11-03: D1 A1 (§3.1), D2 B, D3 A, D4 B, D5 A, all as recommended. **AR0 built** (2026-11-03, §8.1): the song meter, clip ids, automation ramps and note sources. **AR1 built** (2026-11-14, §8.2): the Arrangement mode of the studio's Sequence tab. **AR2 built** (2026-11-14, §8.3): the piano roll in the arrangement and the Pattern tab, with velocity and CC lanes, scale and fold, step input and ghosts. **AR3 built** (2026-11-14, §8.4): the tracker shows the engine MIDI column as Notes lanes and edits it note by note. **AR4 built** (2026-11-14, §8.5): automation lanes in the arrangement. **AR5 built** (2026-11-14, §8.6): MIDI recording, take lanes, comping and links between session and arrangement. **AR6 built** (2026-11-14, §8.7): the tracker's vertical orientation. |
| Date | 2026-11-03 |
| Scope | One song and one machine graph, seen and edited in three modes that stay in sync: **tracker** (patterns with columns), **arrangement** (a horizontal timeline with clips, a piano roll and automation lanes) and **session** (clip launching). The model, the views, compatibility, engine seams and a phased plan |
| Code baseline | fork `90b0850` (main, 2026-11-03). Branches `platform/p3-s4-sequence-editor` and `platform/p3-s6-pattern-editor` (not merged) read the same day |
| Related | session-view.md (0.3, 0.4.1, 0.5.1, 0.7, 0.7.1), studio-mvp.md (§3.5, §3.6, S4–S6), cross-platform.md (P3, P4), mcp-server.md (§5.5), plugin-host.md (H1–H3 timing) |

---

## 1. Summary

**Verdict: no new song model.** The three modes can share Buzz's own model: machines and wires, patterns, sequences. What's missing is in notes, automation and time, not in clips.

- **Clips mostly exist already.** Patterns hold content, sequences place them in time, and the Session View's layout places them in a grid. Session clips are patterns, shared rather than copied (session-view.md §4.2). Recording a performance into the sequences works (0.3). Since 0.5.1 the recording is exact: a `SequenceEvent` can play part of its pattern at a volume (`Offset`, `End`, `Gain`).
- **An arrangement clip is a placed pattern:** a run of sequence events of one pattern.
  - Trim uses `Offset` and `End`, which exist.
  - A loop is written as repeated events, as *Insert into arrangement* already does, so upstream ReBuzz plays it too.
- **The real gaps:**
  - *Notes live in two stores.* One is the pattern's engine MIDI column, used by the piano roll, session takes and the agent. The other is the pattern editor's own data (the tracker). The tracker doesn't show the first, and the piano roll edits only the first. Today's bridge is a manual "Move notes to/from the Pattern View".
  - *Automation has no song-level home.* Patterns hold automation, but a 16-bar sweep over a looped 1-bar clip has nowhere to live.
  - *Two bar grids.* The sequence editors have their bar list (`TimeSignatureList`); the session has its own beats per bar.
- **Recommendation:**
  1. Clips are placed patterns, shared as session clips are, with *Make unique*. A copy-drag (Ctrl/Cmd) makes an independent copy, an Alt/Option-drag a linked one (D1 A1).
  2. **One note store:** the engine MIDI column. The tracker shows it as note lanes computed when drawn, so a note drawn in the piano roll or recorded in the session shows in the tracker without a move (D2 B).
  3. A classic Buzz machine's own Note columns stay tracker data. The piano roll edits them with tracker rules (D3 A).
  4. Song-level automation as **automation clips**: automation-only patterns on an extra sequence of the machine, an old Buzz trick, drawn as curves with ramps (D4 B).
  5. One `PianoRoll` control, taken out of the Session View, hosted in the session, the arrangement and the Pattern tab.
  6. Views in the studio only. WPF plays and keeps everything until P4 (D5).
- **Seams:** six small ones in the engine, and one large one in MPE (§8). Only automation ramps touch the audio path.
- **Effort:** 12–18 pw in seven phases (§9). AR0 (the seams) can start now; the views follow S4 and S6.

### 1.1 Decisions

| # | Decision | Options | Recommended | Decided |
|---|---|---|---|---|
| D1 | What a clip is | **A** a placed pattern, shared (Buzz, a pattern-based DAW, a tracker DAW aliases, today's session), with Make unique · **B** arrangement-owned note clips (Live, a second clip-launcher DAW) · **C** each placement gets its own pattern, made automatically | **A** | **A1** |
| D2 | Where piano-roll notes live, and how the tracker sees them | **A** two stores, moved by hand (today) · **B** the MIDI column is the store, and the tracker shows it as computed note lanes · **C** the tracker's note lanes are the store, and the piano roll writes them on each edit | **B** | **B** |
| D3 | Notes for machines that don't take MIDI (classic Buzz generators) | **A** the piano roll edits their Note columns with tracker rules (voices ≤ tracks) · **B** the engine plays MIDI-column notes onto their Note and velocity parameters (one store for every machine) · **C** no piano roll for them | **A**; B only if the song census shows heavy use | **A** |
| D4 | Song-level automation | **A** per pattern only (a tracker DAW) · **B** automation clips on an automation lane of the machine (a pattern-based DAW; Buzz's second sequence) · **C** a new song-level curve store (Live, a second clip-launcher DAW) | **B** | **B** |
| D5 | When, and on which UI | **A** AR0 now; views in the studio only: AR1–AR2 after P3's exit, beside plugin-host H1; AR3–AR5 before P4 · **B** everything after P4 · **C** also build the views on WPF | **A** | **A** |

## 2. What exists

### 2.1 The song model

| Thing | Type | Where its data lives | Who plays it |
|---|---|---|---|
| Pattern | `IPattern` / `ReBuzz/Core/PatternCore.cs` | Name, length in ticks, engine columns | – |
| Tracker data | the machine's pattern editor (default: Modern Pattern Editor, MPE) | The editor's own store (`MPEPatternDatabase`), keyed by pattern name, saved as one blob per machine (`IMachine.PatternEditorData`, PXP format, `PatternEditorUtils.CreatePatternXPPatternData`) | The editor: MPE's `PlayRecordManager`; PatternXP through `MachineWrapper.cpp`'s `PlayPattern` |
| Engine MIDI column | `PatternColumnCore`, `PatternColumnType.MIDI` | `PatternEvent`s: time in 1/240 tick, a MIDI message, a duration. Saved in TAP2 (.bmx) and .bmxml | `WorkManager.UpdatePatternColumnEvents` |
| Engine automation column | parameter column tagged `SessionAutomation` (`PatternColumnCore.EnginePlays`) | Values as steps | Same, through `IParameter.SetValue` |
| Sequence | `ISequence` / `SequenceCore` | One machine. Events at ticks: PlayPattern, Break, Mute, Thru, Off, plus `Offset`/`End`/`Gain` (fork, `ArrangementEventStore` → "ArrangementEvents" subsection) | `WorkManager.UpdatePatternPositions` |
| Session grid | `SessionDocument` | "SessionView" subsection. Tracks are sequences; slots name patterns; clip settings per pattern | `SessionCore` |
| Bar list | `TimeSignatureList` (ticks per bar from a tick on) | `SequenceEditor` subsection: the classic editor's, and the studio's `SequenceSongState` (S4) | – |
| Session bar | `SessionSettings.BeatsPerBar` | SessionView subsection | `SessionCore` |
| Markers | `SongMarkerStore` | "SongMarkers" subsection | – |

### 2.2 How it plays

- Each block, `WorkManager` runs:
  1. engine columns (`UpdatePatternColumnEvents`);
  2. `CallTick`;
  3. `ReadWork`, editor machines first;
  4. then `UpdatePatternPositions`.
- `UpdatePatternPositions` positions session clips first. Then, for each sequence, it finds the event at the song position by binary search (`SequenceCore.Arranged.IndexAtOrBefore`, 0.4.1).
- A pattern has one play position (0.4.1): it plays in one place at a time.
- An event plays its pattern **once**, from `Offset` to `End`, cut at the next event. Nothing loops inside an event.
- Engine MIDI events go out at the start of the block they fall in. Automation events set values as steps.

### 2.3 What the Session View already gives an arrangement

- *Arrangement record* (0.3): launches and stops written into the sequences.
- *Faithful arrangement* (0.5.1): partial patterns, loop regions, legato and velocity, written as `Offset`/`End`/`Gain` events. Copy, paste and undo in the sequence editors keep these fields.
- *Insert into arrangement* (`SceneToArrangement`, `SessionArrangement.cs`): from the start marker, then the loop region repeated, with the last repeat cut. This is the clip loop this proposal reuses.
- *Back to Arrangement* and the per-track override (`ISession.IsArrangementOverridden`). Overridden tracks are greyed in the sequence editors (`SessionOverrideIndicator`).
- *Notes with lengths:* `ClipNote`/`ClipNotes` (pure edits), `SessionLayout.EditNotes`, and the piano roll on WPF and the studio (S5).
- *Tracker conversion:* `TrackerNotes` and `RowGrid` (BuzzGUI.Common, pure). They lay notes on tracker rows and read them back, keeping times to 1/95 of a row (0.7.1, 0.7.2).
- *Takes, overdub, Capture and automation recording* (0.7): `SessionCore.Recording.cs`, `TakeWriter`, `SessionLayout.Takes.cs`.
- *Mixer on connections, with no DSP* (`SessionMixer`), and audio clips as patterns of the Session Clip Player (1.0), which the arrangement already plays.

### 2.4 Views today

| View | WPF (Windows) | Studio (Avalonia) |
|---|---|---|
| Sequence | Classic (`BuzzGUI.SequenceEditorExtended Rebuzz`), ModernSequenceEditor (vertical, the default), ModernSequenceEditorHorizontal: two near-copies, about 10.6k LOC with their interfaces | S4 (branch, about 3k LOC plus tests): the horizontal editor, with blocks that preview notes, edge resize that sets the pattern's length, the bar list, markers and the play cursor; undo on the song's history |
| Pattern | MPE; PatternXP (native); Modern Pianoroll (upstream prototype, 2025-02) | S6 (branch): MPE's machine side portable, with an Avalonia view |
| Piano roll | Session View, 0.7.1 | S5 (merged): a port |
| Session | 0.1–1.0 | S5 (merged), without audio clips |

### 2.5 Found in the code (worth knowing)

- **A piano-roll pattern editor is already in the tree.** `Machines/ModernPianoroll` (upstream commit `7c20794`, "for development purposes only") is a pattern editor machine. It reuses a copy of MPE's structures and writes each note into a machine track's Note column, as a note followed by an Off (`Pianoroll.GUI/Pattern.cs`, `AddNote`). It's incomplete: `ExportMidiEvents` returns null, and it's WPF only. It isn't a base, because as a pattern editor it would replace the tracker for that machine (§5.1).
- **MPE assumes 4 ticks per beat** (`BUZZ_TICKS_PER_BEAT = 4`, in `MPEPatternColumn` and `PatternControl`; `RowGrid.BeatLength = 4 × 240` in `TrackerNotes`). The session uses the song's `TPB`.
- **MPE's `ExportMidiEvents`**, the source of the sequence editors' note previews, uses velocity 70 and ignores delay and cut ("Todo").
- **Managed machines show whether they take MIDI** (`ManagedMachineHost.MidiNoteFunction` is null if not). Native machines don't: the native interface's `MidiNote` has an empty default.
- **Buzz flags state parameters** (`ParameterFlags.State`), which tells a level (a curve) from a trigger (an event).
- **Agent automation is dense steps:** linear ramps become events every quarter tick (mcp-server.md, A2–A3).

### 2.6 Other DAWs, where they inform the design

| DAW | Model | What we take |
|---|---|---|
| A pattern-based DAW | Patterns hold notes and automation; pattern clips in the playlist; a piano roll per channel per pattern; automation clips | The closest analogue: shared patterns placed as clips; automation clips |
| A tracker DAW | Pattern sequence and matrix; aliases are linked copies; automation is per pattern, as envelopes | Tracker first; per-pattern automation; aliases ≈ Buzz's shared patterns |
| A clip-launcher DAW | Session and arrangement over one device chain per track; arrangement clips are independent; Back to Arrangement; take lanes and comping | Back to Arrangement (have it); take lanes |
| A second clip-launcher DAW | Arranger and launcher on the same tracks, with "completely separate data"; one is active per track; clips copy between them | The per-track override (have it) |
| Classic Buzz, ReBuzz | Patterns per machine; sequence tracks per machine (several allowed); pattern editor machines (PatternXP, classic Pianoroll) | Several sequences per machine become lanes |

## 3. The model

> **Superseded in part (2026-11-23, proposal).** The user decided that patterns and clips are one thing, called Clip, with one store for tracker, piano roll, arrangement and agent. D2 B (the MIDI column as the note store) and D3 A stay as the first two steps; the tracker's own data, its two players and the word "pattern" are covered by [clips.md](clips.md), which this section's tables (§3.1–§3.4) should be read with.

### 3.1 What a clip is

| Option | For | Against |
|---|---|---|
| **A Placed pattern** (a run of sequence events); the piano roll is one more editor of the pattern | No new model. Upstream plays it; the session, tracker and MCP see it | Shared: editing one placement changes all. One play position per pattern |
| B Note clips owned by the arrangement, beside patterns | Independent clips, as in Live | A second model to sync with the session and tracker; upstream can't play it; MCP needs a second path |
| C Each placement its own pattern, made automatically | Live's independence on Buzz data | Patterns multiply in the tracker and session; breaks the Buzz habit of one pattern used many times |

**Recommended: A.** B's best part is already in A: a pattern's engine MIDI column *is* a note list with lengths (§3.2).

**Decided: A1** (2026-11-03). A, with the copy gesture most DAWs use:
- A copy-drag (Ctrl on Windows and Linux, Cmd on macOS) makes an **independent copy**: a new pattern (*Make unique* at the drop), named after the original ("Bass 2").
- An Alt/Option-drag makes a **linked copy**: another placement of the same pattern, as Buzz and a pattern-based DAW do.
- The repeats of a looped clip are always the same pattern. Paste follows the copy-drag (independent); *Paste linked* is beside it.
- Both are the same data: the default can become a preference later (A2 was the linked default).

**The clip, precisely:**
- A clip is one or more consecutive PlayPattern events of one pattern on one sequence, joined by a **clip id**, a new fork field (§8 S2):
  - the first event plays from the start offset;
  - the following ones play the loop region;
  - the last one is cut at the clip's end.
- Trim uses `Offset` and `End`; volume uses `Gain`. All three exist.
- A loop is more events, so upstream ReBuzz plays it. Upstream doesn't know the clip id; it plays each event, cut at the next.
- An event without a clip id (old songs, edits in upstream) is a clip of its own. Nothing is lost, and a *Join* can group events later.
- The pattern's length is the clip's content. Resizing a clip trims or loops it; changing the pattern's length is a separate gesture (§4.2).

**One source of truth:**

| Mode | Edits | Stored in |
|---|---|---|
| Tracker | Pattern contents, sequence events | The pattern editor, engine columns, sequences |
| Arrangement | Clips, notes, automation | Sequences (+ clip ids), engine columns, the editor (Note columns), automation clips |
| Session | Slots, clip launch settings, launches | `SessionDocument`, engine |

All three modes use the same patterns and sequences. A pattern's session clip settings (markers, loop) seed a clip's region when it's dragged or recorded into the arrangement, as scene insert does today.

### 3.2 Notes: one store

| Option | How | Against |
|---|---|---|
| A Two stores (today) | MIDI column for the piano roll; the editor's lanes for the tracker; moved by hand | Not seamless: a piano-roll note isn't in the tracker |
| **B MIDI column is the store** | The tracker draws the MIDI column as note lanes | MPE work (§8 S7) |
| C Tracker lanes are the store | Each piano roll edit rewrites the editor's lanes (`ImportClipNotes`) | Rounds every note to rows; voices capped by tracks; only for MPE machines; the agent and session takes use the MIDI column |

**Recommended: B.**
- For machines that take MIDI, the pattern's engine MIDI column is the note store. The piano roll, session takes, the agent and the arrangement all write it.
- MPE draws the column as note lanes, computed with `TrackerNotes`: rows, velocity, delay, cut. They go in a column set of their own ("Notes"), one virtual voice per overlapping note, not in the machine's tracks. This is display only: the engine plays the column, and MPE doesn't play these lanes.
- Typing in those lanes turns the edited lane back into notes (`TrackerNotes.FromRows`), and only notes that changed are written. Untouched notes keep their exact time and length.
- MPE's own MIDI lanes in old songs stay as they are. *Move notes from the Pattern View* (0.7.1) turns them into MIDI-column notes.
- Upstream ReBuzz plays MIDI-column notes too: its engine plays the MIDI columns of arranged patterns (session-view.md G5).

### 3.3 Where tracker and piano roll don't map one to one

| Case | Tracker | Piano roll | Rule |
|---|---|---|---|
| Polyphony vs tracks | Voices are the machine's tracks (`MaxTracks`) | Any number of overlapping notes | MIDI-column notes: no limit, since the projection adds virtual voices. Note-column notes: a note that needs more tracks than the machine has is refused, with the reason (as 0.7.1's move does) |
| Length vs note-off | A note rings until the track's next note, an off or a cut | An explicit length | *To rows:* an off on the end row; a cut if the note ends in its own row; nothing if the track's next note starts then (`TrackerNotes`, 0.7.2). *From rows:* the length runs to the off, cut or next note. A note with none rings to the pattern's end and is drawn open-ended; editing its length writes an off |
| Timing | Rows (rows per beat, subdivided beats), plus a delay in 1/95 row | 1/240 tick | The store keeps exact times. Edits in the tracker round to 1/95 row, and only for the notes edited there |
| Velocity | MIDI lanes: a velocity column. Note columns: the machine's own volume or velocity parameter, if any | 1–127 per note | Note columns: velocity maps to a parameter chosen per machine (from the manifest for Neo machines, by name otherwise; the user can change it). With none, velocity is hidden |
| Same-track legato | A note on a track with no off before it: legato or slide on mono machines | Separate notes | Note-column notes keep their track as a note attribute, and moves keep it. The roll colours notes by track |
| Track effect columns | Per-row commands (slide, retrigger, cutoff) | – | Not notes: shown as markers under the roll, edited in the tracker |
| Editor-specific data | MPE: rows per beat, subdivisions, column sets, chords, PXP. Native editors: opaque | – | Never converted. Read through the bridges (`PatternEditorMachineMIDIEvents`, `ExportClipNotes`); written only where the editor has an import call (MPE). Other editors give a read-only preview |
| Parameter columns vs curves | A value at a row holds; "no value" means no change | Points with ramps | §3.4 |
| No note columns | Effects, control machines, Master | – | No piano roll; automation lanes only. Master's lane is tempo (BPM and TPB are its parameters) |
| Beat length | MPE: 4 ticks a beat | The song's TPB | At TPB 4 they agree. Otherwise the projection follows MPE's rows. *To check:* how many songs use TPB ≠ 4 |

### 3.4 Automation

Today automation lives in two places:
- tracker parameter columns, in the editor: step values at rows;
- engine automation columns, from session recording and the agent: steps, with ramps as dense events.

| Option | How | Against |
|---|---|---|
| A Per pattern only (a tracker DAW) | Lanes show the patterns' columns | A sweep longer than a looped clip can't be written |
| **B Automation clips** (a pattern-based DAW; Buzz's second sequence) | Automation-only patterns on an *automation lane*: a sequence of the machine with an automation role | Two patterns can write one parameter |
| C A song-level curve store (Live, a second clip-launcher DAW) | New data, saved in a subsection | Upstream drops it; a second playback path; the session can't launch it |

**Recommended: B, with A's view.**
- Lanes draw state parameters (`ParameterFlags.State`) as curves, and triggers as markers.
- Along the timeline, a lane shows the clip automation of the patterns under it. That is read-only for editor columns and editable for engine columns. The lane also shows the automation clips on its automation lane.
- **Ramps** (new, §8 S3): an engine automation event with `Duration` > 0 ramps linearly to the next event, evaluated at each subtick. This is exact, and the agent's quarter-tick steps become single ramps.
- Tracker columns → lane: exact (steps). Lane → tracker column: only by an explicit move, sampled at rows, so ramps lose their shape.
- *Two writers in one tick* (a tracker column and a lane): as read in `WorkManager`, the pattern editor's value lands last. It sets parameters in its `Work`, after the engine's column events. *Unverified.* Overlaps are marked in the lane.

### 3.5 Time

- **One bar list per song, in the engine** (`SongMeter`, §8 S1). The arrangement, the session (its bar where the clock starts) and MCP all read it.
  - It's stored as today, in the `SequenceEditor` subsection (`TimeSignatureList` format), so old songs and upstream's editor keep it.
- Scene time signatures (0.5) stay in session time, as a performance; they reach the meter only when recorded.
- **Grid:** bars and beats from the meter and TPB; rows from the pattern editor; ticks; and 1/240 tick for notes off the grid. At TPB 4, triplets fit notes (320 units) but not ticks.
- **Tempo:** the Master's BPM in its patterns, as in Buzz. A tempo lane shows it.

## 4. The arrangement view

### 4.1 Timeline and tracks

| Option | For | Against |
|---|---|---|
| One track per sequence (today) | Buzz as is | A machine with three sequences is three unrelated rows; nowhere for automation |
| **One track per machine, with lanes** | Machine-centred, as Buzz's graph is; room for takes and automation | A header layer to build |
| Lanes per pattern | Shows reuse | Doesn't scale; not how Buzz plays |

**Recommended: a track per machine, with lanes.**
- **A track is a machine.** Its header has the name, mute, solo, arm and the machine's mixer strip (`SessionMixer`, the same connections as the Machine View).
- **Its lanes are its sequences.** Lane 1 is the main one; more lanes hold layers, takes (§4.4) and automation clips (§3.4).
  - A lane's role (main, take, automation) is fork data (§8 S5).
  - The Session View hides take and automation lanes.
- Automation lanes for chosen parameters go under the track.
- **Master is on top,** with the tempo lane, markers (`SongMarkerStore`), loop and song end.
- Machines without a sequence (most effects) appear once a lane is added (`ISong.AddSequence`), or with *Show all machines*.
- Order and folding follow the Machine View's groups (`IMachineGroup`), as the Session View's columns do.

### 4.2 Clips

- **Draw:** a double-click on a lane makes a pattern and its clip. The default length is the session's clip length setting.
- **Move, copy, delete:** move by drag. Ctrl/Cmd-drag copies independently (a new pattern), Alt/Option-drag copies linked (the same pattern; D1 A1). *Split* at the cursor makes two events with offsets set. *Join* merges contiguous events of one pattern.
- **Edges:**
  - The left edge trims the start (`Offset`).
  - The right edge adds repeats when the clip loops, and trims the end (`End`) when it doesn't.
  - The pattern's length changes with a modifier, or in the clip panel (the Buzz habit). In tracker mode, an edge sets the length, as in S4 today.
- **Loop region per clip** (start, loop start, loop end), seeded from the pattern's session clip settings.
- **Shared badge:** how many places use the pattern, in the arrangement and the session. *Make unique* clones the pattern and points this clip at the copy, as the session's Duplicate does (`ClonePattern` plus `EngineColumns`).
- **Preview:** notes as S4 draws them (from the MIDI column, or the editor's export); automation as a line.
- Break, Mute, Thru and Off stay as markers, as in S4.
- Snap to the grid (§3.5); Shift turns it off.

### 4.3 Automation lanes

- Add a lane from the track header (a parameter picker), or by moving a knob while the track is armed for automation.
- Draw points and lines, select and move them. Values are in units through manifests (Neo machines), raw otherwise.
- Drawing where there's no clip makes an automation clip on the machine's automation lane.
- **Recording:** knob moves while recording go into the automation clip under the play position. This is the session's automation recording (0.7, `SessionCore.OnParameterChange`) with another target.
  - **A move replaces what the pass sweeps over**, here and in the session (SA1, issue 173): from a parameter's first move in a pass the points the pass passes over are cleared, then the move is written; points less than a quarter tick apart are one point. The rule is one helper, `AutomationSweep` (`ReBuzz/Core/AutomationSweep.cs`), used by `ArrangementAutomationRecorder` and by the session's takes (`SessionLayout.Takes.cs`). The two differ in where a pass ends: here at the last move, until the transport stops; in the session at the clip's loop end or where the recording stops, so the rest of the clip after the last move is replaced too (session-view.md 0.7, Automation).

### 4.4 Recording and comping

- **Session → arrangement:** exists (0.3, 0.5.1).
- **MIDI into the arrangement:** an armed track records at the play position.
  - Over a clip, with overdub on: into its pattern, at pattern time. A shared pattern gets a warning.
  - Otherwise: a new pattern, placed as a clip from where recording started. It grows as it records (0.7.1) and ends where recording stops.
- **Loop recording:** each pass is a new take, its own pattern, on a take lane.
- **Comping:** select a range on a take lane, and *Comp* puts a trimmed event of that take's pattern on the main lane (`Offset`/`End`). No notes are copied. It's late in the plan (AR5), and worth it because it costs little here.
- **Audio:** audio clips are patterns of Neo Audio (the Session Clip Player, renamed; [neo-audio.md](neo-audio.md)), which the arrangement already plays (1.0). The studio hasn't ported the player yet (S5, "not ported"), so arrangement audio waits for that port.
- **Reuse:** the session's recorder (`SessionCore.Recording.cs`: MIDI-thread stamps and record windows; `TakeWriter`; `SessionLayout.Takes.cs`). It counts in session time; arrangement takes count in song ticks, so the writer gets a target (a pattern and an origin) instead of a slot (§8 S6).

### 4.5 Extend the horizontal sequence editor, or a new view?

**Extend it.** Build on the studio's S4 view: `ReBuzz.Studio/Views/Sequence` (`SequenceCanvas`, `SequenceGeometry`, `SequenceEdits`, `SequenceSongState`).
- It already has tracks, blocks with previews, the bar list, markers, the play cursor and undo on the song's history.
- Add a mode switch:
  - **Tracker** keeps Buzz's rules: one row per sequence, edges set the pattern's length, vertical in P4.
  - **Arrangement** adds clips, lanes, automation and the piano roll panel.
- Use one canvas with an orientation, not WPF's two near-copies. The vertical orientation is P4's (studio-mvp.md §3.5). As built (AR1, AR6): the Arrangement is its own control (always horizontal); the tracker canvas (`SequenceCanvas`) has the orientation (§8.7).
- **WPF gets no arrangement view.** Its editors keep the new fork fields on copy and paste, as 0.5.1 did for `Offset`/`End`/`Gain`.

## 5. The piano roll

### 5.1 Where it lives

| Option | For | Against |
|---|---|---|
| A panel in the arrangement | Edits in context, as in Live and a second clip-launcher DAW | – |
| A toggle in the Pattern tab, beside the tracker | The same pattern, two editors, as in a pattern-based DAW | – |
| A pattern editor machine (Modern Pianoroll's way) | Buzz's mechanism | A machine has one pattern editor (`IMachine.PatternEditorDLL`), so choosing it takes the tracker away from that machine |

**Recommended:** one control in three hosts: the Session View (as now), the arrangement's panel and the Pattern tab's toggle. Not a pattern editor machine. Modern Pianoroll stays a legacy item for P4 parity (cross-platform.md).

### 5.2 What it reuses

- `ClipNotes` and `ClipNote` as they are: pure draw, move, resize, velocity, quantize, hit test and box select.
- `PianoRoll`: WPF `ReBuzz/AppViews/Session/PianoRoll.cs` (700 LOC) and studio `ReBuzz.Studio/Views/Session/PianoRoll.cs` (725 LOC).
  - Both depend on `SessionLayout` for `NotesOf`, `EditNotes`, `PreviewNote`, `Current`, `IsRecordingClip` and undo.
  - These go behind a small interface, `INoteSource` (§8 S4). The session passes its layout; the arrangement and the Pattern tab pass a source on the song's history.
- `TrackerNotes` and `RowGrid` for the tracker side.
- `ReBuzz.Agent/Model/Theory.cs` (pure: scales, chords) for scale highlighting and chord tools.

### 5.3 Features

- **Editing:** as 0.7.1, plus split, glue, duplicate (Ctrl+D), legato and a chord stamp.
- **Context:** the clip's loop region and its repeats; other clips on the track as ghosts; other tracks' notes optionally.
- **Per note:** a velocity lane under the roll, and a channel per note.
- **Controllers:** pitch bend and CCs in the MIDI column get lanes. Today they're kept but not shown.
- **Per-note expressions** (MIDI MPE, CLAP and VST3 note expressions, plugin-host.md §3.5): later. The MIDI column has no note IDs.
- **Scale:** key and scale highlighting, snap to scale, fold to the notes used, to the scale, or to the keys the machine plays (Fold: playable). Key names on the rows when the machine says them (NM1, §8.9: Neo machines, manifests, hosted plug-ins).
- **MIDI:** step input (each key writes at the cursor and steps by the grid; held keys make chords), real-time recording into the clip (§4.4), and key previews (`PreviewNote`).
- **Note-column notes** (D3 A): drawn by track; edits follow tracker rules (§3.3).

## 6. Session ↔ arrangement

- **Recording the session into the arrangement** exists (0.3, faithful since 0.5.1). With S2, the recorder also writes clip ids.
- **Scene into the arrangement** exists (*Insert into arrangement*). With S2, it writes clip ids too.
- **Back to Arrangement** exists. The arrangement greys taken-over lanes, as the sequence editors do.
- **Launch from the arrangement:**
  - A clip's menu has *Launch in Session*: `ISession.Launch` on its sequence, with its region as `LaunchOptions`.
  - Dragging a clip onto a slot gives the slot the pattern (shared).
- **Slot → arrangement:** dragging a slot onto a lane makes a clip, with the pattern's clip settings as its region (as scene insert does).
- **One clip in both modes:** the same pattern. A pattern has one play position (0.4.1), and the session clip keeps it, as today. Both views show the shared badge and offer *Make unique*.
- **Per-track toggle** (a second clip-launcher DAW's): the existing override. The arrangement's track header shows it.

## 7. Compatibility

### 7.1 Songs (.bmx, .bmxml)

- **No change to the core sections** (MACH, PATT, SEQU, PXP data, TAP2). New data goes in optional subsections.
- **Old songs open as they are:**
  - every event is a clip;
  - the bar list comes from the `SequenceEditor` subsection;
  - notes stay where they are (MPE lanes or Note columns).
- **Upstream ReBuzz plays:** loops (they are events), MIDI-column notes, and automation clips' patterns.
  - Upstream doesn't play engine automation columns, so it doesn't play automation. It keeps them, since TAP2 writes every column with its events, durations and metadata.
- **Upstream loses:**
  - trims: it plays from the pattern's start (0.5.1's known limit);
  - `Gain`, clip ids and lane roles (so upstream plays every take lane of a song with loop recordings, doubling the notes; §8.7 lists the options);
  - the meaning of ramps;
  - subsections, when upstream saves (session-view.md 0.6.1).
- **Tests:** as in 0.5.1 and S6. Every phase round-trips songs in .bmx and .bmxml with their core sections byte-equal (`tools/song-roundtrip.py`, `SessionArrangementTests`).

### 7.2 The WPF app (until P4)

- The seams are engine code, so WPF plays everything.
- Its sequence editors keep clip ids and lane roles on copy and paste, and show a clip's events separately.
- Its Session View hides take and automation lanes; the layout does this, and is shared.
- WPF's `PianoRoll` moves onto `INoteSource`, as the studio's does. No behaviour changes.
- WPF's MPE doesn't draw the computed note lanes (D5 A). The 0.7.1 moves stay there.

### 7.3 rebuzz-headless and MCP

The seams are portable, since `ReBuzz.Engine` links `ReBuzz/Core`. After S6, MPE's machine side runs headless, so the tracker bridges work headless too. Tool names below are to settle in each phase:

| Tool | Change |
|---|---|
| `arrangement_get` | Tracks per machine with their lanes and roles. Clips: pattern, start, length, offset, loop region, gain, shared count. The meter and the tempo lane |
| `arrangement_place` | `lane`, `length_beats` (loops to fill), `offset_beats`, a loop region; writes a clip id |
| `arrangement_clip` (new) | Trim, loop, gain, split, join, make unique |
| `automation_write` | `shape: step \| linear` (exact ramps); `where: pattern \| song` (song makes an automation clip) |
| `notes_read` | `source: midi \| tracker` (MPE lanes and Note columns) |
| `notes_write` | `target: tracker` for machines without MIDI (D3 A) |
| `meter_get`, `meter_set` (new) | The bar list |

## 8. Engine seams

| # | Seam | Files and types | Size |
|---|---|---|---|
| S1 | **Song meter.** The bar list in the engine, as `PatternColours.Source` is for colours (`ReBuzz/Core/ViewState.cs`). The sequence editors still write it into their `SequenceEditor` subsection; the session, arrangement and MCP read it. *To check:* the WPF classic editor owns its list today and must mirror the engine's | new `ReBuzz/Core/SongMeter.cs`; `SessionCore` (default bar); studio `SequenceSongState`; `BuzzGUI.SequenceEditorExtended Rebuzz` | S |
| S2 | **Clip ids on events.** `SequenceEvent.Clip` (int, 0 for none) in the copy constructor; a clip's loop region in the "ArrangementEvents" subsection; recorders and editors keep it | `ReBuzzGUI/BuzzGUI.Interfaces/ISequence.cs`, `ReBuzz/Core/ArrangementEventStore.cs`, `SessionArrangement.cs` (`SessionRecorder`, `SceneToArrangement`), BuzzGUI.Common sequence actions, S4 `SequenceEdits` | S |
| S3 | **Automation ramps.** In engine automation columns, an event with `Duration` > 0 ramps to the next event at each subtick. Zero allocation, with the 0.4.1 allocation test | `ReBuzz/Audio/WorkManager.cs` (`PlayPatternColumnEvents`), `PatternColumnCore` | S |
| S4 | **Note source.** `INoteSource`: notes, edit (removed, added), preview, length, whether and why it's editable, changed. Implementations: `SessionLayout` (its own undo), `MidiColumnNotes` (the song's undo), `TrackerColumnNotes` (Note columns, D3 A), `EditorPreviewNotes` (read-only, `PatternEditorMachineMIDIEvents`) | new `ReBuzz/Core/Notes/`; both `PianoRoll.cs` | S–M |
| S5 | **Lane roles and arrangement view state.** Per sequence: main, take or automation. Per track: automation lanes shown, heights, folds. The session's auto-fill and track list skip take and automation lanes | new `ReBuzz/Core/ArrangementStore.cs` ("Arrangement" subsection); `SessionLayout.Identity.cs` | S |
| S6 | **Arrangement takes.** A take target (pattern, origin in song ticks) instead of a slot; `ArrangementRecorder` beside `SessionRecorder` | `SessionCore.Recording.cs` (`RecordWindow`), `SessionTake.cs` (`TakeWriter`), `SessionLayout.Takes.cs` | M |
| S7 | **MPE (editor side, not the engine).** Computed note lanes over the engine MIDI column: read through `IPattern.Columns`, edited through `IPatternColumn.SetEvents` with a song undo action, never played by MPE. The Note-column bridge `ExportTrackerNotes`/`ImportTrackerNotes`, beside `ExportClipNotes`/`ImportClipNotes`, reached through `MachineManager` | `ModernPatternEditorMachine.cs`, `PatternEditorUtils.cs`, `PatternEditor.Core.cs` (S6), the Avalonia `PatternGrid` | L |

Sizes as in session-view.md: S < 500 LOC, M 500–2,000, L 2,000–5,000.

### 8.1 As built (AR0)

**S1 Song meter** (`ReBuzz/Core/SongMeter.cs`).
- The engine owns the bar list: `ReBuzzCore.SongMeter`, the rules and file format of `TimeSignatureList`. As `PatternColours` gives the engine the editor's colours, this gives it the bars; but here the editors use the engine's list, not the other way round.
- `SongMeterStore` reads the bars from the `SequenceEditor` subsection when a song opens, and resets them for a new song.
- It also writes that subsection when the song is saved. A sequence editor that writes its own (WPF's, the studio's) subscribed later, so its copy replaces this one. Where there is none (rebuzz-headless), the song keeps its bars, the editor's zoom and the pattern colours. Headless saves now have this subsection, as upstream's do.
- The studio's sequence editor edits `SongMeter` itself. Its port of `TimeSignatureList` moved into the engine.
- The WPF editors keep their list (`ViewSettings.TimeSignatureList`; the modern editors use the classic one's). `ReBuzz/AppViews/SequenceEditorMeter.cs` mirrors it both ways and follows the list when the editor replaces it (a song opened, a new song).
- The Session View: until the song saves a layout of its own, its bar is the meter's first bar, in beats (12 ticks at TPB 4: 3 beats). A bar that isn't whole beats, and Buzz's untouched default (16 ticks), keep 4 beats, as before at any TPB. A saved layout keeps the bar it was given.
- MCP reads it (`arrangement_get`'s `meter`). Bar.beat positions still use the session's beats per bar.

**S2 Clip ids** (`SequenceEvent.Clip`, `ReBuzz/Core/ArrangementClips.cs`).
- `Clip` is an int on `SequenceEvent`, 0 for none, kept by the copy constructor, the four `EventRef`s (BuzzGUI.Common's and the three WPF editors'), `SequenceEventRef` (machine delete and undo) and machine replace.
- `ArrangementClips` (`ReBuzzCore.Clips`) gives new ids and keeps each clip's loop: `ClipLoop(Start, End, On)`, in ticks into the pattern, End 0 for its end. The clip's start is its first event's `Offset`. Ids are never reused while a song is open, so an undo that brings events back never finds their id taken.
- **Reading clips** (`ArrangementClips.Of`): consecutive PlayPattern events of one pattern with the same id, each playing on to where the next starts, are one clip. Any other event (a Break at the end, say) or a gap ends it. An event without an id is a clip of its own.
- The "ArrangementEvents" subsection is version 2: a `clip` attribute on events, and a `Clip` element (id, loop start, loop end, on) per clip in the song. Version 1 readers skip both.
- The recorder writes a launch and its loop wraps as one clip, with the session clip's loop; a relaunch, or recording that starts mid-clip, begins a new one. *Insert into arrangement* writes each track's clip with its loop.
- Copy and paste in the sequence editors keep the id, so a pasted clip shares it (and its loop). AR1's copy gestures will give copies their own.

**S3 Automation ramps** (`PatternColumnCore`, `WorkManager.PlayPatternColumnEvents`).
- In an engine-played automation column, an event whose `Duration` is above 0 ramps in a straight line to the next event in the column. The Duration's value doesn't matter; writers can set the gap to the next event.
- The value is worked out at the start of each tick, and of each subtick when subtick timing is on: where machines take parameter values. It is rounded to the nearest whole value, and set only where it changed, so a machine isn't told the same value again. On an event's own position the event plays, as before; after the column's last event the value holds.
- Columns without a Duration above 0 (`HasRamps`, kept as events change) skip all of this, so every song before ramps plays exactly as before.
- Ramps allocate nothing of their own. *Found:* any parameter change on the audio thread allocated, for steps as for ramps: it reached the machine through `MachineCore.parametersChanged`, a `ConcurrentDictionary` whose entries (after each tick's `Clear`) and enumerators were new objects. Measured on Windows CI with four machines automating a parameter: about 3.6 KB per 256-frame buffer, steps and ramps alike. The 0.4.1 test played no automation, so it stayed at 0 bytes. **Fixed** (engine hardening): changes are bits made once (`MachineCore.ParameterChanges`, `ReBuzz/Core/ParameterChanges.cs`: one a track on each parameter, as its pvals, and one a group and track on the machine), set atomically by `SetValue` and taken by the machine's tick, which sends them in Buzz's order (globals by index, then tracks; the dictionary's was by hash), one call for each parameter and track with the last value, as before. Pattern editors' path (`machine.ParameterGroups[g].Parameters[i]`, which built new collections on every call) and an input's amp and pan (`Inputs`) allocate nothing either. `ReBuzzTests/EngineHardeningTests.cs` asserts 0 bytes a buffer for four machines playing steps or ramps on a global and four tracks, values set as the Modern Pattern Editor sets them, and a mapped MIDI controller. Before the fix it measured 0.4 KB a buffer for the steps, 7.8 KB for the ramps (set on every subtick), 14.7 KB for the pattern editor's way and 2.5 KB for the controller; 40 bytes of every value sent were a closure in `ParameterCore.InvokeEvents`, made on each call. Most of the 3.6 KB first measured here was something else: the first audio a process plays runs tier-0 code, which boxes `Enum.HasFlag` in the work loop. The ramps test now reads past that before it measures, as the 0.4.1 test does.
- Upstream keeps the durations (TAP2 writes them) and plays the events as steps.

**S4 Note sources** (`ReBuzz/Core/Notes/`).
- `INoteSource`: `Pattern` (as it stands now), `IsLive`, `Notes()`, `Length`, `WhyNotEditable` (null, or why not in words), `Edit(removed, added)` (null when made, else why not), `Preview`, `Undo`, `Redo`, and `Changed`. `Changed` is raised after the source's own edits, undos and redos; hosts poll for changes made elsewhere, as the piano roll windows already do.
- `SessionClipNotes`: SessionLayout's calls, on the session's own undo.
- `MidiColumnNotes`: the engine MIDI column, each edit one `ColumnEventsAction` on the song's history (it finds the pattern by name, so undo works after a machine is made again).
- `TrackerColumnNotes` (D3 A): the pattern's engine-played Note columns, a voice per track, as the agent writes them for machines that take notes in their tracks (`TrackNotes`). A note that would need more tracks than the machine has is refused, with the reason. A moved note keeps its track; a new one takes the lowest free track. Velocity goes to a track parameter named "vel…". *Deviation:* the Modern Pattern Editor's own Note columns aren't reachable before S7, so this source covers the engine's Note columns now; S7 adds the editor's through `ExportTrackerNotes`/`ImportTrackerNotes`.
- `EditorPreviewNotes`: the pattern editor's `PatternEditorMachineMIDIEvents`, read only.
- Both `PianoRoll`s (WPF and the studio) take a source; their old constructor passes `SessionClipNotes`, so the Session View behaves as before.

**MCP:** `arrangement_get` gives each place's clip id, the part of the pattern it plays (`part_beats`) and its volume (`gain`); each lane's `clips` (id, pattern, start, end, start in the pattern, places, loop); and the song's `meter` (mcp-server.md §5.5).

**Found on the way:**
- BMX songs loaded a pattern's engine columns out of order: the TAP2 loader put the second column first (upstream's out-of-range fix clamped to Count − 1). A pattern with a MIDI column and an automation column, as session takes with automation have, swapped them on every open, so a song never saved back the same. Fixed in `BMXFile.LoadTAP2`.
- `tools/song-roundtrip.py --compare` flagged parameter names that BMX can't hold ("Vel → amp" is "Vel ? amp" in Latin-1). It now compares names as BMX writes them.

**Audio thread hygiene** (after AR0; `ReBuzz/Audio/RenderJobs.cs`, `AudioWarmUp.cs`, `ReBuzz/Core/UiEventQueue.cs`).
- Nothing is allocated per buffer on the audio or render threads, idle or playing (was about 1.3 KB a 256-frame buffer with an empty song and 2.6–4 KB with one synth, in the studio). The work algorithms' Tasks, `Task.WaitAll` and LINQ sorts became reused jobs on the engine's own render threads, and `HasFlag` bit tests.
- UI events raised on the audio thread (parameter values and descriptions, the play position, machine activity) set a pending flag and go on one preallocated queue per engine, drained on the UI thread: a cached post, or in the studio and WPF a 60 Hz poll, as their posts allocate. Listeners see every final value; changes between drains coalesce.
- A warm-up thread compiles the engine, BuzzGUI and each machine's assembly ahead (`PrepareMethod` after `GetFunctionPointer`, which .NET 9 and later need for interface methods), and the audio and render threads' loops are optimized at once (no OSR), as are the machines' long DSP loops and the engine's other audio-path loops (the sync clock's line fit, a wave layer's copy: `AggressiveOptimization`, compiled by the warm-up; their tier-0 code was replaced on the stack on the audio thread, as Neo Multiband's on CI's first play, studio-mvp.md §7). First play and first stop compile nothing on the audio thread (were 23 methods in 5.6 ms, and 29). The device's first buffers still compile about 20 BCL generics in 4 ms (were 111 in 46 ms).
- The Modern Pattern Editor plays without allocating, in its shared sources (WPF and portable).
- **Quick JIT for loops is off** in every app and test host the audio thread runs in (`tools/msbuild/AudioThreadRuntime.props`, imported by ReBuzz.csproj (NeoBuzzLive.exe), the studio (NeoBuzz Live.app), rebuzz-headless, NativeMachineFramework (its runtimeconfig ships beside the exe), ReBuzzTests, ReBuzz.Studio.Tests and ReBuzz.SessionTests; NeoBuzz.MachineTests and PedalTests turn tiering off altogether): a method with a loop is compiled fully optimised the first time, never at tier 0, so nothing is ever replaced on the stack, ours or a machine's, marked or not. The `AggressiveOptimization` marks stay. CI checks every runtimeconfig.json beside NeoBuzzLive.exe in the package, rebuzz-headless's and the studio's, and the installed app's. Measured on one build in one job each, `DOTNET_TC_QuickJitForLoops` (which overrides the runtimeconfig) alternating on (1, .NET's default, as before) and off, run by run (Linux: AMD EPYC 9V74, 4 cores; macOS: Apple M1 (virtual), 3 cores; Windows: AMD Zen 5, 4 cores; two rounds, runs 42184901107/42184903866/42184906850 and 42193169588/42193224571/42193173261; start-ups the median of 10 each way, machines and CPU of 3–5; the second Windows runner was slower all round):

  | | Linux | macOS | Windows |
  |---|---|---|---|
  | first play of every Neo machine (17, all created just before, after the warm-up), compiled on the audio and render threads, play + stop | 1 + 1–2 → 0 + 0, every run (12 of 12 over the two rounds) | 1 + 1–2 → 0 + 0 (8 of 8) | — (the Studio tests run on Linux and macOS) |
  | the same with the runtime's call-counting delay at 0 | 1 + 0–1 → 0 + 0 (12 of 12) | 1 + 0–1 → 0 + 0 (8 of 8) | |
  | on-stack replacements in the process meanwhile | 1–3 → 0 | 1–3 → 0 | |
  | on-stack replacements over the null-test renders (`DOTNET_JitDisasmSummary`) | 616 in 91 renders → 0 | 160 in 23 → 0 | 622 in 91 → 0 |
  | methods compiled fully optimised at once there | 9,409 → 182,688 | 2,958 → 48,272 | 30,892 → 234,866 |
  | start-up, rebuzz-headless --agent to its initialize answer | 0.462 → 0.632 s; 0.467 → 0.639 | 0.525 → 0.692 s; 0.543 → 0.737 | NeoBuzzLive.exe --agent: 0.968 → 1.169 s; 1.575 → 1.820 |
  | start-up, the studio's window drawn (--smoke) / the WPF window up (its title set) | 1.600 → 2.038 s; 1.582 → 1.996 (Xvfb) | 1.897 → 2.746 s; 2.193 → 2.391 (spread 1.4–5.7 both ways) | 0.81 → 0.89 s; 2.90 → 3.24 |
  | the 17 Neo machines added, each the first of its kind | 1.59 → 2.50 s; 1.63 → 2.51 | 1.54 → 2.24 s; 1.51 → 2.38 | 1.75 → 3.19 s; 3.49 → 5.23 |
  | their first render, 2.5 s of audio | 0.267 → 0.114 s; 0.272 → 0.118 | 0.285 → 0.127 s; 0.394 → 0.163 | 0.19 → 0.094 s; 0.42 → 0.177 |
  | the warm-up's own compile time (AudioWarmUp) | 2.7–3.1 → 4.7–5.0 s | 2.6–3.7 → 4.8–5.4 s | |
  | steady state, ms of a machine's work per second of audio (`render` with `cpu`, the third of three renders a second apart in one process, so that tiering has finished): Neo Poly (`long-poly`) | 30.4 → 31.5 (+3.8 %) | 31.1 → 40.1 (+29 %; runs 30.0–35.0 and 34.7–42.7) | 40.7 → 42.3 (+4.0 %) |
  | Neo FM6, Neo Sampler | 64.4 → 65.9 (+2.3 %), 15.2 → 15.4 (+1.6 %) | 48.9 → 49.3 (+0.8 %), 12.0 → 11.8 (−1.4 %) | 76.0 → 77.1 (+1.5 %), 20.4 → 20.7 (+1.6 %) |
  | Neo Verb, Neo Ensemble (after Neo FM6) | 30.9 → 30.5 (−1.4 %), 2.38 → 2.58 (+8.2 %) | 28.6 → 32.0 (+12 %), 2.13 → 2.39 (+12 %) | 31.6 → 33.2 (+5.1 %), 3.07 → 3.40 (+11 %) |
  | Neo Filter, Neo Multiband (mid/side), Neo EQ graphic | 16.4 → 16.4 (+0.1 %), 12.7 → 12.2 (−4.5 %), 8.49 → 8.64 (+1.8 %) | 22.8 → 22.3 (−2.3 %), 16.0 → 15.0 (−6.2 %), 12.7 → 12.8 (+0.9 %) | 19.2 → 19.5 (+1.8 %), 15.7 → 15.9 (+1.3 %), 10.4 → 10.0 (−3.5 %) |

  The one method the audio thread compiled at first play was Neo Analyzer's `LoudnessHistogram.Gated` (its integrated loudness), replaced on the stack (tier 5) as its loop ran long, then `Range` and `AtRank` in the stop: the audio path's long loops not marked. With the setting nothing can be. In steady state code with a loop is compiled once, fully optimised but without the profile (PGO) tier 1 would have used: most machines are within a few per cent either way, Neo Ensemble's loops 8–12 % slower and Neo Poly's on Apple silicon 29 % (4 % on x64), still 3–4 % of a core for 16 voices. The bigger cost is at start: every method with a loop costs a full compile, which the engine's warm-up and each machine's assembly (compiled on the thread making the machine) pay, so a start takes 0.08–0.85 s longer (10–45 %) and the first machine of each kind 30–90 ms more; the first renders are faster (no tier-0 code). Not added, as options: ReadyToRun images of our assemblies (start-up compiled ahead; tiering and PGO stay for hot code, which goes to tier 1 on the runtime's own thread, and R2R code has no on-stack replacement), compiling a machine's assembly but its audio path on the warm-up thread instead of the one making it, or the setting left on with the analysis library's loops marked too.
- First play allocated on the audio thread too, the same with the setting either way: 340 KB with every Neo machine, Neo Wave 221 KB of it and Neo Comp 127 KB (each alone, a Release build; the others 640 bytes together). Fixed 2026-11-06 (fix/followups-1), 0 bytes now: Neo Wave's voices asked for the sub oscillator's table every block through a method whose lambda captured its parameter, and C# makes such a closure as the method starts (24 bytes a call); Neo Comp, the Neo machine with several inputs, read its channel sets with `Count()` and `ElementAt()`, boxing an enumerator each time (about 320 bytes a buffer: `MachineConnectionCore`'s channels are arrays for the audio thread now); Neo FM6's six-operator tables and its voices' carrier gains, and Neo Drums' tables, are static, made by the first note (their constructors run them now); the engine's pattern lists grew on the first play (sized ahead); and the transport's Playing event was posted as a closure at every start (216 bytes; it goes through the UI event queue now). Each machine's first Work after it is made still sets it up for the rate on the audio thread (about 3 MB with all of them: Neo Verb 1.5 MB, Analyzer 950 KB, the others 30–100 KB): left, since moving that changes when their state starts. Tests: `AudioHygieneTests.TheFirstPlayOfEveryNeoMachineAllocatesNothing` (every Neo machine made, then the first play and stop: 0 bytes; 488 were left once Neo Wave and Neo Comp were fixed) and `NeoBuzz.MachineTests/FirstNotesTests.cs` (each synth engine's first 400 blocks from its construction, notes coming and going: 0 bytes; Neo Wave 737,640 and Neo FM6 1,144 before).
- Idle, the studio allocates 120–180 KB/s (was 250–700 KB/s), all UI-side. Under Xvfb most GCs are gen2 background GCs that Avalonia's software framebuffer induces (memory pressure), 1–2 a second idle. `SustainedLowLatency` was already on while the device is open.
- *Left:* a UI or MIDI write between a tick reading its pval and clearing it is lost, as upstream (`ParameterChanges.Release`). Closing it means holding `workLock` across the tick, which `SendGUIMessage` holds across a native machine's UI round trip. *Upstream, left:* an MPE MIDI-lane note-off on the pattern's last tick never fires.
- Tests: `ReBuzz.Studio.Tests/AudioHygieneTests.cs`. 0 bytes a buffer for an empty song (each work algorithm, multithreaded or not) and an MPE pattern playing notes and automation; automation with listeners allocates 0 and they see the final values; after the warm-up the first play and stop compile nothing.

**Exit check:**
- `ReBuzz.Studio.Tests/DawModesSeamTests.cs` (Linux CI): the meter, clip ids through edits, undo and both formats, the recorder and scene insert, ramp values against steps, each note source, both rolls on a source. And the song: clips, loops, a ramp and a meter. It round-trips in .bmx (A and B the same bytes) and .bmxml (the same but for the stamps), and `song-roundtrip.py --compare` passes for both. Its core sections are byte-equal to those of the same song without clip ids and meter; only the subsections differ.
- `ReBuzzTests/DawModesSeamTests.cs` (Windows, release build): computing and setting ramps allocates 0 bytes (playing them whole is reported; `EngineHardeningTests.ParameterChangesAllocateNothing` asserts 0 bytes for it); ramps move on subticks; the WPF editors' bars mirror the engine's; without a sequence editor the engine keeps the bars in both formats; the WPF roll on a source. The piano rolls' own tests (`PianoRollTests`, the studio's `SessionViewTests`) pass unchanged.

### 8.2 As built (AR1)

**The view** (`ReBuzz.Studio/Views/Sequence/Arrangement*.cs`, studio only).
- The Sequence tab has a mode switch beside the pattern list: *Tracker* (as before) and *Arrange*. Tracker is the default; the mode isn't saved.
- `ArrangementCanvas` is a canvas of its own beside the tracker's `SequenceCanvas` (not one canvas with an orientation, §4.5: the two share the geometry, theme look, zoom, meter and preview code, not the rows). Rows (`ArrangementLayout`): the Master's tempo row (BPM changes read from the Master patterns' BPM column) and markers row (song markers, loop, song end), then a track for each machine, its lanes under it; a folded track is one row.
- `ArrangementHeaders` are real controls (fold, mute, solo, add lane, each with an `AutomationProperties.Name`), in the `SequenceLook` colours, so Light (Classic) and Dark follow the theme. Lanes the Session View has taken over are greyed (canvas and header).
- The grid is the song meter: a line at each bar, a fainter one at each beat when a beat is 14 px wide. Clips snap to the beat; Shift snaps to the tick.
- Gestures: double click on an empty lane draws a clip (a new pattern of the session's clip length, shorter where the next clip starts); double click on a clip edits its pattern. Drag moves it, within the machine's lanes. Ctrl (Cmd on macOS) while dropping makes an independent copy (a new pattern, "Bass 2"), Alt a linked one (the same pattern); each copy has its own clip id. Edges: left trims the start (what plays then plays on); right trims the end, or with the loop on repeats the region. Keys and menu: S split at the cursor (the clicked beat), J join with the next clip, L loop on/off, U make unique, Ctrl+D duplicate, Ctrl+C/V/X, Delete. The shared badge counts the clips and session slots using the pattern.
- Edits are one `ClipEditAction` each on the song's history, with the song end extended to cover the clip (a group for the edits that also make a pattern).

**The model** (`ReBuzz/Core/ArrangementEditing.cs`, engine, so the agent can use it later).
- `ClipSpec` (start, length, start in the pattern, loop region, loop on, gain) writes the events (`Segments`, `Events`): first from the start, repeats from the loop start, the last cut with `End`. `ClipEditor` reads a lane's clips (a run that isn't exactly what a spec would write is read event by event, so it is never rewritten wrongly), plans each edit on copies of the events and commits it.
- A clip that doesn't loop plays its region once: its right edge can't pass it. New clips take the loop from the pattern's session clip settings (loop on by default).
- Whenever a clip's loop record changes it gets a new id, so undo needs no loop history.
- *S5* (`ArrangementStore`, "Arrangement" subsection, written only when something differs): the role of each lane (main, take, automation, by sequence index) and the folded tracks. Roles are data only for now: nothing makes take or automation lanes yet (AR4, AR5), and the Session View still lists every sequence.

**Exit test** (`ReBuzz.Studio.Tests/ArrangementViewTests.cs`): an 8-bar song of two Neo Poly tracks built with mouse (double clicks through `MachineViewTests.DoubleClick`, drags, a copy-drag, keys): looped, copied and trimmed clips. It renders bit-identical to the same events written plain, and Lead (no trims) bit-identical to upstream's playback (no `Offset`/`End`); Bass, with trims, differs.

**Not in AR1:** (MCP tools: `arrangement_clip`, `arrangement_lane` and lane numbers and roles in `arrangement_get`, `song_meter`, built later: agent-knowledge.md §11), Launch in Session and slot drag (AR5), clips with several selected at once, left-trim past a pattern's start (looping backwards), clip settings (session) copied to an independent copy.

### 8.3 As built (AR2)

**One control, three hosts** (studio only: `ReBuzz.Studio/Views/Detail/TrackerRoll.cs`, `Views/Sequence/ArrangementRollPanel.cs`, `Views/Session/PianoRoll.cs`).
- The Session View's roll (`PianoRoll`, on `SessionClipNotes`) is unchanged and is the one piece of drawing and editing code. The detail panel's roll (`TrackerRoll`, P3b: ruler, loop brace, playhead, velocity lane) wraps it for the other two hosts; there is no second piano roll.
- **Arrangement:** a double click on a clip (or P, or *Piano Roll* in the clip menu) opens `ArrangementRollPanel` under the timeline: a `TrackerRoll` in its song-only form. The open roll follows the selected clip; closing it, or leaving the Arrangement mode, lets go of the pattern and its source. Return and *Edit Pattern* still go to the Pattern tab (so does the panel's *Pattern tab* button). The keys typed in the panel are the panel's: `SequenceView` no longer reads them as clip keys (S, J, Delete…).
- **Pattern tab:** the Tracker | Piano roll toggle (P3b) is the host. Its roll got a third store beside the Tracker's Note column and MIDI lanes: *Song* (`TrackerLane.SongNotes`). Auto picks it when the Tracker holds no notes and the song does, so a bass line drawn in the arrangement is what the Pattern tab's roll shows; it can be picked from the lane box. An edit there is a step of the song's history, and the shell's Undo and Redo reach it (the page says no, so the song's history takes the command).

**Where the notes go** (`ReBuzz/Core/Notes/SongNotes.cs`). `SongNotes.For(buzz, pattern)` gives the source the machine plays, by the keyboard's rule (`KeyboardRoute`: a managed machine with `MidiNote` takes MIDI whatever an older manifest says; a machine with a Note track parameter and no MIDI plays its tracks):
- MIDI: `MidiColumnNotes`, the engine MIDI column, which is what the pattern's session clip plays;
- tracks: `TrackerColumnNotes` (D3 A), the engine-played Note columns, a voice per track, refused with the reason when a chord needs more tracks than the machine has.
- *Found:* the Pedal synths do take MIDI since §12.15 (U6), so they get the MIDI column; the machines that need the Note column are the native trackers and synths (and the test machine Keys Test, which the test uses).

**Velocity and CC lanes.** The lane under the roll is a box: *Velocity* (as before) or one controller of the MIDI column: the mod wheel, volume, pan, expression, sustain, pitch bend and every other CC the column holds (`ControllerLane`, `MidiControllers`, `ControllerPoint`). A point is one event (control change, or pitch bend with 14 bits, 8192 the centre); a click adds one, a drag moves its value and time (on the grid), a double click deletes it, each one step of the song's history. A machine whose notes are in its tracks has no controller lanes.

**Scale and fold** (`NoteScale`, pure). Key and scale (the agent's `Theory` scales) tint the rows, the root stronger; *Snap to scale* puts new notes and moved ones on the scale (the lower of two equally near); *Fold* shows all rows, only the pitches used, or the scale's and those used (`PianoRoll.Rows`, so a folded roll's keys, hit tests, box select and drag all work on the rows shown).

**Step input** (`PianoRoll.StepInput`). The Toggle *Step*: the machine keyboard's piano keys (Z S X D C… as the parameter window plays them, `PianoKeyIndex`) write a note of one grid step at the cursor (velocity of the last note) and step on when released; keys held together are a chord at one time; Right (or Space) rests, Left (or Backspace) steps back, * and / change the octave. Each note is one undo step. A key preview plays while it is down.

**Context ghosts** (`SongNotes.Ghosts`). Other clips' notes that overlap the pattern's length, placed where they lie in the song (the placement's offset, so a trimmed clip's notes land where they play) and cut to the pattern, drawn faintly behind the notes: *this track* (the machine's other lanes; the default in the arrangement's panel), *all tracks*, or off (the default in the Pattern tab). They are never edited.

**Undo** is the song's history everywhere: `MidiColumnNotes` and `TrackerColumnNotes` do one `ColumnEventsAction` or tracker action an edit; the roll's own Ctrl+Z and the shell's reach the same stack.

**Exit tests** (`ReBuzz.Studio.Tests/PianoRollEverywhereTests.cs`, headless; double clicks through `MachineViewTests.DoubleClick`):
- A bass line drawn in the arrangement's roll with the mouse is the pattern's MIDI column; launched as a session clip it renders the same bits as the same notes written by the session (`EditNotes`), and not those of other notes.
- A machine that takes notes in its tracks gets Buzz notes on its Note column, nothing in the MIDI column, and sounds.
- The Pattern tab's roll shows and edits the same notes; undo and redo (Ctrl+Z, Ctrl+Y, ⇧⌘Z on macOS) are the song's; the keys in the roll leave the clips alone.
- CC and pitch bend lanes, key/scale/fold/snap, step input with a chord, ghosts, the panel closing and letting go, the kit's button style and names, Light and Dark.
- An old song's pattern and render are unchanged after the rolls were opened and closed without an edit. No engine audio code changed in AR2 (the studio's views and the note sources only), so the null tests and the 0 bytes a buffer of the audio path stand as they were.

**Not in AR2:** per-note channel editing, split/glue/legato and the chord stamp (§5.3), real-time recording into the clip (AR5), (drum names and Fold: playable: NM1, §8.9), the Tracker's own Note columns as the store (AR3: until then the Tracker's data and the song's notes are two stores that the Pattern tab's roll offers separately), a draggable height for the panel, remembering the roll's key, scale and fold between sessions.

### 8.4 As built (AR3)

**The Notes lanes** (the editor's shared sources, `ModernPatternEditor.NET/NoteLaneColumns.cs`, built for the studio and `rebuzz-headless`, not for WPF; the pure part is `BuzzGUI.Common/NoteLanes.cs`, linked by `ReBuzz.SessionTests`).
- When a pattern's engine MIDI column holds notes, or the toolbar's *Notes* button is on, the Pattern tab's editor shows column sets in front of the machine's own: *Notes / Voice 1*, *Voice 2*… each with Note, Vel, Dly and Cut, and one free voice after the last. A take recorded in the session, a roll's note, the agent's and an undo show in them at once (the editor follows the column's `EventsChanged`, on its own thread). The sets appear and go by themselves; the button only asks for them on an empty column (not saved).
- *Computed, display only.* `NoteLanes` lays the column's notes out with `TrackerNotes.ToRows` (one voice for each overlapping note; delay and cut in 1/95 of a row; the rows are the pattern's rows per beat). The lanes are not `MPEPatternColumn`s: the editor doesn't save them, play them or hand them to `PatternEditorMachineEvents`, and the actions that count columns by index never see them. Notes above B-7 (Buzz's range) or past the pattern's end are not shown and are never touched. The editor's own MIDI lanes (old songs) stay as they are, beside these; the Tracker's data is byte for byte what it was.
- *Edits change the notes they name, nothing else.* The decision that matters: `TrackerNotes.FromRows` rounds every note to 1/95 of a row, so turning the edited lanes back into notes would move all of them. Instead each key becomes the edit of one note (`NoteLaneEdit`: events removed, events added) and the column is written with just that. A note keeps its channel, and an untouched note keeps its time and length to the tick. `ToRowsIndexed` (the same code as `ToRows`) says which note each row came from.

| In a cell | Does |
|---|---|
| a note key, on an empty cell | a note from the row to the voice's next note (or the pattern's end), velocity 100; a note of that voice still ringing is cut where this one starts, as a tracker's next note does |
| a note key, on a note | the same note with another pitch (time, length, velocity and channel kept); octave digit: as the Note column's |
| an off, on an empty cell | ends the voice's ringing note at the row; on a note: removes it |
| `.` on a note / on an off | removes the note / lets the note before it ring on to the voice's next note |
| velocity | that note's velocity (clearing: 100) |
| delay | the note starts later and ends where it did (an off: the end of the note before it moves) |
| cut | the note ends there (cleared: at the voice's next note) |
| Shift/Ctrl+Shift + and − | transposes the notes in the selection (one step) |
| anything the cell already shows | nothing (a typed 24 over a delay of 24 doesn't re-round the note) |

- *Undo is the song's.* A key in a lane is not an action of the editor's own stack: `NoteLaneAction` writes a `NotesEditAction` on the song's history (`IMachine.Graph.Do`, as the piano rolls do), so Ctrl+Z (Cmd on macOS; redo Ctrl+Y, ⇧⌘Z on macOS) is the song's, the page passes it on when the editor has nothing of its own to undo, and the history shows "Edit notes". Each key is a step (a velocity of two digits is two).
- *Not in the lanes yet* (the status bar says so; nothing changes): cut, copy, paste, interpolate, randomize, rotate, write state, insert and delete rows, beat subdivisions: they work on the editor's own columns. A selection that reaches over a lane is refused for them. Use the piano roll (the same notes) for those.
- *The Pattern tab's roll* (`TrackerNoteSources`): for a machine that plays the MIDI column, *Auto* now picks *Song* (the MIDI column) whenever the editor's own stores hold no notes, not only when the song has some, so what is drawn in the roll is a row in the tracker. The editor's MIDI lanes win only when an old song put notes in them. Both rolls and the lanes are one store.
- A voice is where `ToRows` puts a note: the first with no note ringing. So a note typed in voice 2 where voice 1 is free moves to voice 1 when the lanes are drawn again (the cursor stays on the cell). Up to 32 voices are shown.

**Exit tests.**
- `ReBuzz.SessionTests/NoteLanesTests.cs` (pure): every edit's removed and added events; typing what a cell shows changes nothing; hidden notes and controller events stay; and the seeded round trip: 1,000 off-grid, overlapping notes with controllers, 300 random edits (three seeds), each takes away at most one event and adds at most two, every untouched event is in the column exactly at the end.
- `ReBuzz.Studio.Tests/TrackerNotesViewTests.cs` (headless): a take written to the MIDI column as a session ends it shows in the lanes without asking (voices, notes, velocity, delay), and more notes after it too; typing in a row changes only that note, one history step, undo and redo from the keys; the editor's data (`GetMachineData`) and `PatternEditorMachineEvents` are unchanged by lanes and edits, and a song with lanes saved and opened as .bmx and .bmxml keeps the editor data byte for byte and the MIDI column's events exactly; the same 1,000 notes through 45 seeded keyboard edits; Transpose; the Notes button in the kit's style with its name, Light and Dark; a deleted machine's column keeps no handler of the editor. Gallery: `054-pattern-notes-lanes`.
- No engine audio code changed (the editor, the note sources and a pure helper only), so the null tests and the 0 bytes a buffer stand as they were.

**Not in AR3:** the Note-column bridge of S7 (`ExportTrackerNotes`/`ImportTrackerNotes`): the Note columns of native trackers are the editor's own data, which the roll reads and edits as in AR2 (`EditorTrackerNotes`), and the lanes are for the machines that play MIDI. Also: copy and paste of lane rows, per-lane subdivisions, a lane's channel, chord stamping, remembering the *Notes* button, and the song-history merge of the digits of one value.
### 8.5 As built (AR4)

**Lanes** (studio: `ReBuzz.Studio/Views/Sequence/ArrangementCanvas.Automation.cs`, `ParameterPicker.cs`; model: `ReBuzz/Core/ArrangementAutomation.cs`, `ArrangementAutomationRecorder.cs`).
- A parameter lane is one state parameter of a machine (`ParameterFlags.State`; a track parameter once for each track), shown as a row under the track's lanes. The track's **A** button opens a list of the machine's state parameters with a filter box (`ParameterPicker`); a double click, Enter or *Add lane* picks one. The lane's header has the name, a record switch and **×** (takes the lane away; the automation stays). The chosen lanes are view data: the `Arrangement` subsection (`ArrangementStore`) gets `<Param machine group index track/>` elements, written only when there is one, so songs without lanes save byte for byte as before.
- **What a lane shows** (`AutomationReader`, one `AutoSegment` for each writer along the timeline, each with its points in pattern time):
  - *Automation clips*: patterns on a lane of the machine whose role is Automation, with the engine automation column (the one `SessionAutomation` marks, S3) of the parameter;
  - *clip automation*: the same columns in the patterns of the machine's other lanes, stitched along the timeline: each repeat of a looped clip shows again, cut where the placement is cut (a ramp is drawn to the cut with the value the engine reaches there);
  - *tracker columns*: the pattern editor's parameter columns, as steps (`PatternEditorMachineEvents`; the nth column of a track parameter is track n), read only.
- **Points and ramp types.** A point is a column event; a Duration above 0 makes it a *ramp* (a straight line to the next point, the only curve S3 plays), any other is a *step* (holds). Values are drawn between the parameter's minimum and maximum; the tooltip says them in the parameter's own words (`DescribeValue`).
- **Mouse and keys.** Click on a clip's curve: add a point (a drag places it; the beat grid, Shift turns it off). Drag a point: move it between its neighbours. Double click it, or Delete: remove it. R: the line after the selected point is a ramp or a step. Click on an empty place: an automation clip of the session's clip length with a point. Drag on an empty place: an automation clip from beat to beat with a ramp from the value where the drag began to where it ended (right to left too). The clip is drawn on a free automation lane of the machine; if none is free in that span, a lane is added, in the same undo step (`AddAutomationLaneAction`). Automation clips are ordinary clips: the AR1 gestures (move, trim, loop, split, copy) work on their lane, and a looped one repeats its shape.
- **Edits** are `ColumnEventsAction` (AR2's) on the song's history, one step each: undo and redo are the song's (Ctrl+Z, Ctrl+Y; ⇧⌘Z on macOS). Only the events that change are taken out and put in.

**Overlaps.** Two writers set one parameter in one place when their writes meet: a step writes for a tick, a ramp over its run (`AutoSegment.Writes`). Such places are filled and marked *overlap* in the lane (`AutomationReader.OverlapsOf`), with the writers named in the tooltip. They are never hidden or resolved. *Precedence, read in `WorkManager` (the open point of §3.4):* engine columns play in `UpdatePatternColumnEvents`, patterns in sequence order, so of two engine writers the one on the later lane wins (an automation lane is added after the main lane); the pattern editor's values are set in its `Work`, after `CallTick`, so a tracker column lands after the engine's in a block. Not measured on a native tracker.

**Recording** (the spec names no write, touch or latch modes, so one simple mode, *write*). A lane armed with its record switch takes every move of its parameter while the song plays (`ReBuzzCore.RecordControlChange`, the moves the Session View records too: the UI thread and native machine windows, not a machine's own moves). Each move is a point at the play position, a ramp to the next, in the automation clip under it; with no clip there, one is drawn from the bar the move is in to the song end. A move replaces what the pass sweeps over; moves less than a quarter tick apart are one point. One pass, from the first move until the transport stops (or the lane is disarmed), is one step of the history (an action group). Arming is not saved.

**Automation and the canvas modulators** (neo-patch.md §3). The spec's rule stands: the modulated value is the base plus depth times the modulator, and whatever else writes the parameter is the base. Automation writes the parameter as a hand does (`SetValue`), a modulator that finds another value than the one it wrote takes it as the new base (`ModTargets.Update`), so *automation sets the base value and the modulators move around it*. No code was needed; the test plays a ramp under a Neo LFO.

**Exit tests** (`ReBuzz.Studio.Tests/AutomationLaneTests.cs`, headless; double clicks through `MachineViewTests.DoubleClick`):
- A 16-bar filter sweep (Neo Poly's F1 cutoff), drawn by mouse over a one-bar clip looped to 16 bars (a lane from the **A** button, a drag over 16 bars, a click for a point in the middle), renders **bit for bit** as the same points written as plain engine events in one 16-bar pattern (no clip id, no lane role). Written as a step on every tick instead, the parameter takes the same value in every tick, and the sound is the same to within the engine's block geometry: an event on a tick's first sample goes out with the next block when the tick's first block is under 22 samples (its window is whole 1/240 ticks), so a step lands a few samples after the ramp's value. Measured: 7.5 % of the samples differ, the largest by 5.4 % of the peak.
- Tracker columns show as steps; overlaps are found and drawn (a tracker step against an automation clip; two automation clips); a looped clip's own column shows on each repeat.
- Points are added, moved, made steps and deleted by mouse and keys; undo and redo (the macOS key too) restore clips, lanes and roles; the whole recorded pass is one undo step; lanes are saved and loaded in .bmx and .bmxml; the headers are on the kit's button style, named, drawn in Light and Dark (gallery: `ar4-automation-lanes`, `ar4-automation-Light`, `ar4-automation-Dark`, `ar4-automation-overlap`), and let go of the recorder when the window closes.
- An old song (no lanes) has no subsection, loads and renders unchanged; a lane that holds nothing changes no sound.
- No audio-path code changed in AR4 (the ramps are S3's): `WorkManager` and the machines are as they were, so the null tests and the 0 bytes a buffer stand. The recorder runs on the UI thread.

**Not in AR4:** (MCP tools for lanes and automation clips: `arrangement_automation`, built later: agent-knowledge.md §11), hiding automation and take lanes from the Session View (a lane's sequence is a session track as any, §4.1), curves other than ramps and steps (S3 plays only these), several selected points, a draggable lane height, touch and latch modes, writing a lane back to a tracker column.

### 8.6 As built (AR5)

**Recording** (engine: `ReBuzz/Core/Session/SessionCore.ArrangementRecording.cs`, `ReBuzz/Core/ArrangementRecorder.cs`; studio: the record row of the Sequence tab in Arrangement mode, an **R** arm button in each track header). S6 as designed: the take target is a pattern and an origin in song ticks, not a slot; `ArrangementRecorder` sits beside `SessionRecorder` and reuses the record windows, `TakeWriter` and `SessionLayout.Takes.cs`.
- **Time is the MIDI thread's.** `Stamp()` maps each message's heard time (latency-compensated, session clock) to a pass and a song time through an `ArrangementWindow` while it holds the gate; the UI clock is never read. The session clock and the song position part by one loop length at each song-loop wrap, so `OnTick` publishes their difference. Inputs go to the shared ring tagged with their window and pass, and the session's drain and the arrangement's drain each take only their own. A note released in a later pass is written to the pass it began in (`TakeWriter.Holds`).
- **One pass.** Arm a track, press *Record arrangement*, play, press it again (or stop the transport). At stop the pass becomes one undo step: a new pattern with a MIDI column, its notes, and a clip on the machine's main lane where recording began, ending where it stopped. The clip appears at stop; while recording a red band shows the span.
- **Overdub.** With *Overdub* on and a main-lane clip under the start, the notes go into that clip's pattern at pattern time. If the pattern is also used by another clip, the status line says so ("... 2 places").
- **Loop recording.** *Loop recording* turns the song loop on; each pass of the loop is a take: a pattern on a take lane (a new lane with `LaneRole.Take` under the machine's main lane, made by `AddTakeLaneAction` in the same undo step). Nothing is written to the main lane.
- **Take lanes are not played in this fork.** `SequenceCore.TakeLane` is set from the role, and `WorkManager` skips such a lane, so a take is heard only once it is comped. Upstream ReBuzz would play every lane of a machine and so double it; that is a limit of opening the song there.

**Comping.** `ClipEditor.Comp(take, from, to, main)` puts an event of the take's pattern on the main lane with `Offset`/`End`, `Loop` off and a new clip id; no notes are copied; whatever the main lane held there is overwritten (and comes back with undo). Gestures: Shift-drag over a take clip (beat snap), Shift-click (the bar), the key **C** (the bar at the cursor of the selected take), and the menu item *Comp to Main Lane*.

**Links** (`ReBuzz/Core/ArrangementLinks.cs`).
- *Launch in Session* (menu, on a selected clip) starts the clip's pattern on its machine's session track with the clip's region, using the clip's own settings; *Back to arrangement* (button and menu) gives the tracks back (`ISession.BackToArrangement`), taking effect on the next tick.
- *Send to Session Slot* (arrangement clip menu) and *Send to Arrangement* (slot menu): the slot and the clip share the pattern. Each clip placed on a lane gets its own clip id (ids are never reused, §8.1). A slot sent to an empty lane lands at time 0, otherwise after the lane's last clip.

**Exit tests** (`ReBuzz.Studio.Tests/ArrangementRecordingTests.cs`, 11 tests, headless, scripted MIDI through `Core.SendMIDIInput`, double clicks through `MachineViewTests.DoubleClick`):
- Three loop passes recorded as three takes and one bar comped from each: the render is **bit for bit** that of the same notes written plain; the take lanes are silent; undo and redo restore it all.
- A pass from the middle of the song; overdub; stamps use the heard time when the output has latency; overdub over a shared pattern says so; a recording of nothing changes nothing (no undo step, no arrangement subsection).
- Comping by Shift-drag, menu and key, with undo; launching a clip in the session and returning; slot to arrangement and back keep the notes and give each place its own clip id.
- Take lanes survive .bmx and .bmxml and stay unplayed; a song without any renders as before (null tests unchanged).
- 0 bytes a buffer on the audio thread while recording, and the MIDI thread's stamping allocates nothing.
- The record row is on the kit's button style, named, drawn in Light and Dark, with no leaked subscriptions (gallery shots `ar5-takes-comp`, `ar5-launched`).

**Decisions taken from the spec's recommendations or open in it:** no count-in; loop recording does not fill the main lane by itself; dragging between the views is a pair of commands on the model API and in menus, because the Session and Arrangement views are never on screen together; the role of a take lane deleted and then restored by undo was lost (the lane came back as a main lane): fixed in AR6 (§8.7).

**Not in AR5:** (MCP tools for takes: `arrangement_takes`, built later: agent-knowledge.md §11), hiding take lanes from the Session View (a lane's sequence is a session track as any), a count-in, auto-filling the main lane from the last take, pointer drags across the two views.

### 8.7 As built (AR6)

**The vertical tracker** (`ReBuzz.Studio/Views/Sequence/`: `SequenceGeometry`, `SequenceCanvas`, `SequenceView`). One canvas with an orientation, as §4.5 asked for the tracker: `SequenceGeometry.Vertical` turns time down the page and the tracks into columns (ruler on the left, headers on top); the cursor, selection, edits (`SequenceEdits`) and drags are in ticks and track rows either way, so no edit logic is duplicated. The geometry answers in either orientation (`TimePos`, `RowPos`, `TimeAtPoint`, `RawRowAtPoint`, `BlockRect`, `SpanRect`, `PartAtBlock`); the horizontal's `XOf`/`YOf` are as they were, so the horizontal draws and hit-tests exactly as before. A tick is drawn twice as tall as it is wide (`VerticalScale`), a track column is 104 px (WPF: a setting, not ported). The **Arrangement** mode stays horizontal; the toggle is offered only in the tracker.
- **Toggle:** *Vertical* in the Sequence tab's right panel (tracker mode), named "Vertical tracks", on the kit's button style. The choice is a user preference (`Studio/SequenceVertical` in the settings registry; default off), not song data. In the vertical, the corner's add-track, bar length and Follow controls move to a row of the right panel (there is no room over a 44 px ruler).

**Parity checklist** (from the WPF vertical editor, `ModernSequenceEditor`, against its horizontal twin: everything but the orientation is the same code). Each item is a step of `VerticalSequenceTests`:

| # | WPF vertical editor | Studio | Test |
|---|---|---|---|
| 1 | Time runs down, tracks are columns, headers on top, bar numbers on the left | yes | toggle |
| 2 | Blocks: name, pattern preview (notes across, time down), colours, break/mute/thru/stop blocks | yes (the name of the other kinds reads across the top, not upright) | toggle |
| 3 | Header: name, M, S, D; a click chooses the track; double click opens the machine | yes (the double click is the horizontal's code, not asserted here) | toggle |
| 4 | Click on the ruler sets the play position (to its bar) | yes | toggle |
| 5 | Click selects a block; empty space: cursor, drag selects a rectangle of bars and tracks | yes | arrange |
| 6 | Double click on a pattern chooses it for editing; on an empty cell makes a pattern | yes | arrange |
| 7 | A pattern's key places it and the cursor moves down; the pattern list's double click places it | yes | arrange |
| 8 | Drag moves a block down or across; Alt (Ctrl/Shift by setting in WPF) copies | yes; the clone key is Alt/Ctrl, as the horizontal's here | arrange |
| 9 | Resize at the top and bottom edges (snap 16) | yes | arrange |
| 10 | Cut, copy, paste, delete, undo, redo | yes | arrange |
| 11 | Down, Up: one bar of time; Right, Left: one track; Page Down, Page Up: 16 bars; Shift extends the selection | yes | keys |
| 12 | Home: the top, then the first track; End: the last cell of the song, then the last track | yes | keys |
| 13 | Insert, Delete, Back (the bar above the cursor); Shift+, (stop) | yes | keys |
| 14 | Ctrl+Left, Ctrl+Right move the track; the menu says Move Track Left/Right | yes | keys |
| 15 | Ctrl+B, Ctrl+E set the loop; the markers and the song end are lines across the columns, flagged in the ruler | yes | playback |
| 16 | The play position is a line across the columns; Follow scrolls down the page | yes | playback |
| 17 | The wheel scrolls time, Shift+wheel sideways, Ctrl+wheel zooms around the pointer; scroll bars; zoom slider | yes | playback |
| 18 | Quick Create Patterns, Rename Machine, Color, Insert/Delete (All Tracks) from the context menu | yes (the same menu) | keys |
| 19 | Not ported (as in the horizontal): VU meters in headers and their target menu, MIDI export, the settings window (track width), click-to-play patterns | | |

**Exit tests** (`ReBuzz.Studio.Tests/VerticalSequenceTests.cs`, 5 tests, headless, double clicks through `MachineViewTests.DoubleClick`): the toggle and its remembered choice across windows; the arrangement exercise of the horizontal's test (keys, list, double clicks, move, copy, both edge resizes, delete, rubber band, copy, cut, paste, 8 undo steps and a redo) with identical results; the keys; loop, playback, follow, wheel and zoom; the kit (button style, names, Light and Dark, the arrangement unaffected, no leaked subscriptions). The existing horizontal tests (`SequenceEditorTests`, `UxP2bTests`, the arrangement tests) pass unchanged. No engine or song-format code changed for the vertical: old songs load and render as before, and the null tests stand. Gallery shots `ar6-vertical-tracks`, `-headers`, `-arranged`, `-selecting`, `-keys`, `-loop`, `-playing`, `-Light`, `-Dark`.

**Two AR5 follow-ups.**
- *A take lane's role survives undo.* `ArrangementStore` listens to the restoration bus (`Restorations.Restored`, session-view.md 0.6.2), which `DeleteSequenceAction` (and the deleted-machine undo) already report on: the restored sequence takes the old one's role, and the engine skips it again. Test: `ATakeLaneDeletedAndRestoredByUndo...` in `ArrangementRecordingTests`. The WPF editors' own `DeleteSequenceAction` reports the same way (WPF-only code, not built here).
- *Take lanes in upstream ReBuzz.* §7.1 does not ask upstream to stay sane about takes (it lists lane roles among what upstream loses), so nothing in the saved core data changed: a song with loop recordings still plays every take lane in upstream (doubled notes) until the takes are comped and the lanes deleted. Options, if wanted: (a) **write take lanes' events to the core SEQU empty** and keep them in the Arrangement subsection (upstream plays nothing from takes, but loses them on its next save, as it loses all subsections; changes the saved core data only of songs with take lanes; touches both song writers); (b) **a marker in the core data**: SEQU has no per-sequence mute or disable, so this would be an event trick (say a Break at time 0 of each take lane) whose effect on upstream would have to be checked there, and the studio would drop it on load; (c) **leave it**, and have *Comp* offer to delete the take lanes once the comp is made. Not taken: (a) and (b) change saved core data and want a product choice; (c) is the cheapest.

**Decisions taken from the spec's recommendations or open in it:** one canvas with an orientation (§4.5) for the tracker, kept apart from the Arrangement control; the orientation is a user preference, not song data; the Arrangement stays horizontal; ticks are drawn twice as tall as wide in the vertical; WPF's track-width setting is a constant (104 px).

**Not in AR6:** a vertical Arrangement, the track-width setting, VU meters in headers, MIDI export.

### 8.8 EV1 as built

**Clip envelopes: the Detail panel's lane, and curves on the clips** (option 1C of the envelope mock-ups). A clip is a pattern, and a Session slot and an Arrangement placement hold the same one, so one store holds its envelope: the engine automation column of the pattern (`PatternColumnCore` with `EnginePlays`, found or made by `SessionLayout.ColumnFor`), the store AR4 and the Session View already play. EV1 writes nothing else. The pattern editor's own parameter columns show read only, as in AR4. Every text says "clip".

- **Model** (`ReBuzz/Core/ClipEnvelopes.cs`, `ArrangementAutomation.cs`). `ClipEnvelopes.Read(pattern, key)` reads one parameter of one clip as a `ClipEnvelope`: the engine points as an `AutoSegment` over the clip's whole length (the points of AR4's `AutomationMath.PointsOf`), the pattern editor's column as read-only `Tracker` steps, and the overlaps (`AutomationReader.OverlapsOf`) where both set the parameter. `KeysWithData` lists the parameters that hold data (engine columns first, then the editor's, in the machine's parameter order); `DefaultKey` is the first of them over the machine's clips; `ChoiceOf` is the song's saved choice for the track, else the default; `CurveOf` is what a clip draws. `ClipEnvelopeEditor` is the edit set (`AddPoint`, `Move`, `Delete`, `SetRamp`, `Paste`, `Replace`); each goes through `AutomationEditor.Edit`, which makes one `ColumnEventsAction` on the song's history, so a gesture is one undo step, and the points are kept inside the clip and the parameter's range. The reader's column loop and `Same`/`TrackerColumns` were factored out of AR4's `AutomationReader` (`EngineColumns`), not copied.
- **The lane** (`ReBuzz.Studio/Views/Detail/EnvelopeLane.cs`, `EnvelopeStack.cs`). `EnvelopeStack` is one control that the Tracker can host later (T2): a header (the **Envelopes** label, a chooser with the clip's state parameters, a track parameter once per track, filtered by a box; **+ Envelope**; **Ramp** and **Step** for the selection; the selection count), then one `EnvelopeLane` per parameter in a scroll area, each with a collapse and a remove button; the parameters that hold data show by default; added, removed and collapsed lanes are remembered per clip and, from FU2b, saved with the song (`EnvelopeLaneStore`, the "EnvelopeLanes" subsection). Lanes read the time axis of their host through `IEnvelopeAxis`: the piano roll's (`TrackerRoll.RollAxis`: its zoom, scroll, ruler, grid and loop region; the stack sits under the roll in the Piano roll page, in the detail panel's grid), the Audio page's (`AudioClipPage.WaveAxis`, the waveform's beats), or a ruler of its own when the clip's machine takes no notes. The lane draws the grid, the loop, the curve with its fill (ramps are circles, steps squares, selected points white with the accent ring), the Tracker's steps dashed, the overlaps in a warning band, and a tooltip pill with the value in the parameter's own words (`DescribeValue`), the position as bar.beat.tick and ramp or step.
- **Gestures.** Click on empty space adds a point (a ramp); drag a point moves it, on the grid (Alt held: off the grid, FU2b; it was Shift, which is the additive selection); a double click or Delete deletes; R makes the selection steps, or ramps when all are steps; a drag on empty space is a rubber band; Shift or Ctrl/Cmd-click toggles a point, and a point toggled on can be dragged at once; Ctrl/Cmd+A, Esc; dragging any selected point moves the selection by one delta (clamped inside the clip); Ctrl/Cmd+C, X, V copy, cut and paste points (`EnvelopeClipboard`: the same parameter keeps its values, another is mapped across its range; they land where the pointer last was). Ctrl+wheel zooms and Shift+wheel scrolls the shared axis. A drag shows a preview and writes once, on release: one history step. Undo and Redo in the lane are the song's (`PatternPage.SongHistory` includes `EnvelopesFocused`; the Audio page's target routes the same way).
- **Curves on the clips.** Arrangement: an **Envelopes** toggle in the right panel (key **E**; remembered as `Studio/ClipEnvelopes` in the settings registry) draws on every clip of a track the parameter its header chose (the track header's `∿` button, a `ParameterPicker`), the repeats of a looped clip at half strength and a Tracker column dashed; read only. Session: every slot with data draws a mini curve along its bottom (`SlotCurve`, from 58 % of the height, over an audio clip's waveform), and the track header has the same `∿` chip. The choice is saved in the song's fork data (`ArrangementStore.EnvelopeChoice`/`SetEnvelopeChoice`, an `<Envelope machine group index track/>` element of the "Arrangement" subsection in .bmx, .bmxml and .nbl, nothing written for a track without one); a track with none shows the first parameter with data. A double click on a curve opens the clip in the Detail panel with that lane (`EnvelopeOpener`, set by the window: the Piano roll page, or the Audio page for an audio clip).
- **The agent** (`ReBuzz/Agent/ClipEnvelopeTools.cs`): `clip_envelope` reads, writes and clears a clip's envelope for a pattern, a Session slot (`scene`) or an Arrangement clip (`lane` with `clip` or `at`), through the same `ClipEnvelopeEditor`, with `ValueResolver` and `SafeRange` as `automation_write` has, as one undo step (`host.Engine`). The guide's workflow and docs/agent-coverage.md name it.
- **Exit tests** (`ReBuzz.Studio.Tests/ClipEnvelopeTests.cs`, headless, plus one in `AgentCoverageTests`): each gesture on a Session clip and an Arrangement clip, with its value, one undo step and redo; the tooltip; the selection gestures; save and reopen as .nbl, .bmx and .bmxml (points, ramps and the track's choice); the overlap marked against a pattern editor column; the default and the saved choice; the Arrangement's curves, the E key, the header chooser and the double click opening the Detail lane; the Session slot's curve and chip; **a curve drawn in the Detail lane renders bit for bit as the same points written by AR4's edit action** (`AutomationEditor.AddPoint`, which AR4's lane gestures call); the agent tool's read, write, clear, scene and refusals. The audio path is untouched (`ReBuzz/Core` changed only in the reader's factoring and the store's view data), so the null tests and the 0 bytes per buffer stand.
- **One edit policy.** Every write to a clip's envelope (the lane's click, drag, paste, delete and ramp/step, and `clip_envelope`) goes through `ClipEnvelopeEditor.Edit`, which first asks `ClipEditPolicy.CanEdit(machine, out reason)` (`ReBuzz/Core/ClipEditPolicy.cs`). It allows every machine today; CU3 will make the clips of old machines view only there. A refusal shows in the lane's status line (the agent gets it as the error) and records no undo step; a test stubs the rule to refuse.
- **Decisions and limits.** The lane works on the clip's own time (the pattern's), not a placement's: a looped placement plays it again each repeat, as AR4's column does. Lane view state is saved with the song since FU2b, and the Arrangement's roll panel has the lanes since FU2b (docs/specs/clips.md, "FU2b as built"). Not in EV1: curves other than ramps and steps, envelopes of other machines on the track (needs MT1's track model and CU0's store), Tracker lanes (T2), unlinked envelope lengths.

### 8.9 NM1: note maps (key names and Fold: playable)

**The decision (2026-11-24).** A machine that plays sounds on notes can say which keys make a sound and what to call them, and the piano roll shows it: the key column names the rows ("Kick" on C2), and a fourth fold, **Fold: playable**, shows only the keys that play (plus any key that holds notes: a note never disappears). It is built as an architecture, not as special cases in the views: any new Neo machine, any manifest and any hosted VST3 or CLAP plug-in that names its keys shows them, and the views know none of them.

**Architecture.**

- **One core model, `NoteMap`** (`ReBuzzGUI/BuzzGUI.Interfaces/NoteMaps/NoteMap.cs`): per machine (and MIDI channel where a plug-in cares), for each key 0 to 127 whether it is playable, a short name (trimmed, at most 40 characters), an optional group and an optional colour hint, and a **version**. A snapshot is immutable: any thread reads it with no lock, and a change makes a new snapshot with a higher version. `NoteMap.None` (version 0, no playable key) means "this machine says nothing": the views then behave exactly as they always did.
- **One interface, `INoteMapProvider`** (`ReBuzzGUI/BuzzGUI.Interfaces/MachineInterface/INoteMapProvider.cs`), implemented on a machine's managed class: `NoteMapVersion` (any thread, cheap, never waits on the audio thread), `ReadNoteMap(channel)` (the playable keys as `NoteMapEntry` key, name, group, colour; null: none) and `NoteMapChanged` (raised from any thread when the machine knows it changed). The studio reads it through the static service **`NoteMaps`** (`NoteMaps.cs`): `For(machine, channel)` gives the snapshot, caches it per machine and channel, looks at the provider's version first (so a change shows at the next call) and raises `NoteMaps.Changed` once, on the UI thread (`NoteMaps.Marshal`, set by the core to the dispatcher), when a snapshot is replaced. `Poll(machine)` is what a view's timer calls (four times a second) for machines whose maps follow their parameters or the song's waves, which have no event to wait for.
- **Providers, in this order.** (1) **The machine's own** (`INoteMapProvider`): **Neo machines** through the Neo machine library (`NeoMachineBase`: override `BuildNoteMap(channel)` and, if the map depends on state the base can't see, `NoteMapSignature()`; the base hashes the built map, bumps the version when the hash moves and raises the event), which every future Neo machine and the SDK get: **Neo Sampler** from its zones (Kit mode: key Kit base + zone for each zone that holds a wave, named by the wave; Instrument mode: each zone's key range, grouped by the zone's wave) and **Neo Drums** from its voices (names and groups, by `DrumsEngine.VoiceOfKey`); **Neo Plug** from the hosted plug-in (CLAP `clap.note-name`, VST3 `IUnitInfo` pitch names: `docs/specs/plugin-host.md` §12). (2) **The manifest:** a machine with a fixed map declares it in its `.machine.json` as `note_map` (`[{"key": 36, "name": "Kick", "group": "Drums", "color": "#E0457B"}, {"key": "C3", "to": "B3"}]`: a key as a number or a pitch name, `to` for a range, name, group and colour optional), read once through `SongModel.Manifest` (`ReBuzz/Core/Notes/NoteMapSources.cs`); the profiler's `notes.map` (name to key) is a note map too. `tools/gen-machine-params.py` writes it from `notekey KEY "Name" [Group]` and `notekey FROM TO [Group]` lines in a machine's Params.def. (3) **None:** `NoteMap.None`.
- **Saved songs and presets are unchanged:** the map is derived, never saved, and the machines' old `KeyNames` property (read by the machine keyboard and the tracker) is kept and now derives from the same map.
- **Threads.** Nothing here runs on the audio thread, and a provider must not take a lock the audio thread holds. A Neo machine builds its map on the UI thread from its parameters' host values (`Raw`), never from an audio-thread buffer; reading a snapshot allocates nothing and blocks nothing. Neo Plug reads the plug-in's names on its pump thread (the plug-in's main thread, as CLAP and VST3 require), when the plug-in opens, loads state or says they changed, and hands out an immutable array.

**Consumers.**

- **The piano roll** (`ReBuzz.Studio/Views/Session/PianoRoll.cs`): the key column (`KeyColumn`: 46 px as before, wider, at most 132, when the machine names its keys) shows the key's name with the note name beside it ("Kick  C2"), or the name alone when the column is narrow, a colour stripe from the key's colour, and the rows of keys that make no sound dimmed. Its tooltip is "Kick · C2 · Drums", or "C4 · no sound". The roll takes the machine's map each time its timer or `NoteMaps.Changed` says it changed (`SyncMap`), so a renamed, added or removed zone changes the rows with no reopening. A machine with no map: 46 px, no names, nothing dimmed: the same drawing as before (the existing roll tests and the screenshots).
- **Fold: playable** (`FoldMode.Playable`, `NoteScale.Rows`): the fold box (`TrackerRoll`) lists Off, Used, Scale and Playable. Playable shows the map's playable keys plus every key that holds a note (so a note on a silent key stays on screen, dimmed), top key first. With no map the item is disabled, with the tooltip "This machine reports no playable keys", and a selection of it falls back to Off when the map goes (the machine was replaced).
- **The tracker** (`ModernPatternEditor/Avalonia/PatternGrid.cs`): hovering a note cell of a machine that names its keys shows "Kick · C2" (the machine's name and the pitch); the status bar line shows the name as before. `MachineNoteNames` reads `NoteMaps` first, the machine's `KeyNames` after.
- **The agent:** `machine_describe` has a `note_map` (playable count, ranges as note numbers, at most 64 keys each with its note, name and group, and the source), and the composition guide says to write a drum machine's notes on the keys listed there.

**Exit tests** (`ReBuzz.Studio.Tests/NoteMapTests.cs`, headless; `ReBuzz.AgentTests/DraftManifestTests.cs`; the native ones in `tools/ci-plugin-host.sh`): the snapshot (playable, names, ranges, version, immutability); Fold: playable keeps the rows with notes; a provider that changes is followed and the change is raised once; the manifest's map is used when the machine has none; a Neo Sampler kit of six zones gives six playable named keys, and renaming, adding and removing a zone moves the version and the rows follow, with the keys outside the zones folded away; an Instrument-mode sampler says which keys its zones cover; Neo Drums names its voices on their keys; a machine with no map keeps the old roll and disables Fold: playable; the tracker's tooltip; the agent's `note_map`; the CLAP test plug-ins (`neoplug.test.drums`, static names, and `neoplug.test.drums-morph`, whose Kit parameter renames the keys at run time and tells the host through the note-name extension's `changed`), through the C ABI (`neoplug-probe names`) and through the hosted machine (`tools/plugin-host-test.py`); and the VST3 adapter against a **fake `IUnitInfo`** (`neoplug-notenames-test`): the SDK's example plug-ins name no pitch, so there is no VST3 fixture, and the adapter's reading (`np_vst3_names.h`, the code `np_vst3.cpp` runs) is tested with a fake unit info whose programs name keys differently, a unit with no names and no units. The Mac gallery shows the piano roll on a Neo Sampler kit and on Neo Drums with Fold: playable, in dark and light (`059-piano-roll-note-map-kit`, `061-piano-roll-note-map-drums`).

**Limits.** Names are per key, not per velocity layer; a zone's velocity range does not change the map. A plug-in with names per MIDI channel answers for the machine's channel; the roll asks for "any" (the first name of each key). CLAP note names on ports other than the main one are left out. The tracker's note column still shows the first three characters of a name ("Kic"); the full name is in the tooltip and the status bar.

## 9. Phases

Effort in person-weeks (pw), with coding agents doing most of the typing, as in the other specs. Each phase also updates the MCP tools for what it adds, within its pw.

| Phase | When | Delivers | Exit check | pw | Risk |
|---|---|---|---|---|---|
| **AR0 Seams** (built, §8.1) | now, beside P3 | S1–S4; MCP reads clips and the meter | ReBuzzTests and studio tests green. A song with clips, loops, ramps and a meter round-trips in .bmx and .bmxml, core sections byte-equal. 0 bytes per buffer. Both piano rolls behave as before | 1.5–2 | low |
| **AR1 Arrangement view** (built, §8.2) | after P3's exit (S9) | The Sequence tab's Arrangement mode: tracks with lanes; clips (draw, move, copy, split, join, trim, loop, make unique, shared badge); the meter grid; Master with tempo and markers; overridden lanes greyed; S5 | Build an 8-bar song with looped and trimmed clips by mouse (headless). It renders the same as the equivalent plain events, and the same as upstream's playback apart from trims | 2–3 | medium |
| **AR2 Piano roll everywhere** (built, §8.3) | after AR1; the Pattern tab toggle after S6 | `PianoRoll` in the arrangement panel and the Pattern tab; velocity and CC lanes; scale and fold; step input; context ghosts | A bass line drawn in the arrangement plays in its session clip. The Pattern tab's toggle edits the same notes. Undo is on the song's history | 1.5–2 | low–medium |
| **AR3 The tracker sees the notes** (built, §8.4) | after S6 merges | S7: MPE's computed note lanes and the Note-column note source (D3 A) | A take recorded in the session shows in the tracker at once. Editing a row changes only that note. In a random round trip of 1,000 notes through tracker edits, untouched notes stay exact. Old songs' MPE data stays byte-equal | 3–4 | high |
| **AR4 Automation** (built, §8.5) | after AR1 | Lanes for state parameters; clip automation stitched along the timeline; automation clips on automation lanes; S3 ramps drawn; knob moves recorded into lanes | A 16-bar filter sweep over a looped 1-bar clip renders as drawn. Tracker columns show as steps. Overlaps are marked | 2–3 | medium |
| **AR5 Recording and links** (built, §8.6) | after AR2 | S6: MIDI recording into the arrangement; loop recording to take lanes; comping; launching from the arrangement; dragging between session and arrangement | Record 3 loop passes and comp one bar from each: the render equals the comp. Launch an arrangement clip in the session, then go back to the arrangement | 2–3 | medium |
| **AR6 Tracker mode** (built, §8.7) | with P4 | The canvas's vertical orientation (Buzz's default sequence view). WPF is retired, so its compatibility work ends | The WPF vertical editor's parity checklist | 1 | low |

**Total: 12–18 pw** (AR0–AR6). P3 itself was planned at 10–15 pw.

Order (D5 A):
1. AR0 now; it touches only the engine and the piano roll classes.
2. AR1 and AR2 after P3's exit, beside plugin-host H1. Different code: views here, a machine host there.
3. AR3–AR5 before P4. AR3 can go first if the tracker matters most to you.

## 10. Risks

| Risk | Likelihood | Impact | Mitigation |
|---|---|---|---|
| MPE's computed note lanes are the hardest piece: a 12k-LOC editor, three builds, its own undo | high | AR3 slips | AR3 stands alone; the 0.7.1 moves remain meanwhile. Plan-then-write as in 0.7.2 (`PlanClipNotes`, `WriteClipNotes`) |
| Shared patterns surprise Live users | low (D1 A1) | an edit in one place changes another | Copies are independent unless Alt/Option-dragged; shared badge with a use count; *Make unique* on every clip menu |
| One play position per pattern | certain | a shared pattern can't play on two lanes at once | Overlaps warned; *Make unique* |
| Upstream plays trims whole | certain | songs differ in upstream | Documented since 0.5.1; nothing to do within upstream |
| A tracker column and a lane write one parameter | medium | an unexpected value | Overlaps marked; precedence checked in AR4 (§3.4) |
| Native machines' MIDI support can't be detected | medium | a silent piano roll on some machines | Managed: detected. Native: a test note and a per-machine switch; the song census (cross-platform.md §8) |
| TPB ≠ 4 | low (unmeasured) | tracker and roll grids disagree | Count in the census; the projection follows MPE's rows |
| Avalonia drawing of long arrangements with previews | medium | a sluggish view | Layers as in S4; previews cached per pattern |
| Several undo histories (song, session, MPE, sequence editors) | medium | confusing undo | studio-mvp.md §3.10's rule; the arrangement and piano roll use the song's history. Done in [`history-snapshots.md`](history-snapshots.md) HS1: the Session View's edits are steps of the song's history too, so there is one |
| Scope creep toward "a full DAW" | high | never finished | Each phase usable alone, with an exit check |

## 11. Sources

**Repository** (fork `90b0850` and the S4 and S6 branches, read 2026-11-03):
- Interfaces: `ReBuzzGUI/BuzzGUI.Interfaces/` (`IPattern.cs`, `IPatternColumn.cs`, `ISequence.cs`, `ISong.cs`, `ISession.cs`, `IParameter.cs`, `IBuzz.cs`).
- Song model and stores: `ReBuzz/Core/` (`PatternCore.cs`, `PatternColumnCore.cs`, `SequenceCore.cs`, `EngineColumns.cs`, `ArrangementEventStore.cs`, `SongMarkerStore.cs`, `ViewState.cs`).
- Session: `ReBuzz/Core/Session/` (`ClipNotes.cs`, `SessionLayout.Notes.cs`, `SessionLayout.Takes.cs`, `SessionArrangement.cs`, `SessionCore.Recording.cs`, `SessionTake.cs`, `SessionMixer.cs`).
- Engine: `ReBuzz/Audio/WorkManager.cs`, `ReBuzz/MachineManagement/MachineManager.cs`, `ReBuzz/ManagedMachine/ManagedMachineHost.cs`.
- Files: `ReBuzz/FileOps/BMXFile.cs` (PATT, TAP2), `BuiltInPattern.cs`.
- Tracker side: `ReBuzzGUI/BuzzGUI.Common/TrackerNotes.cs`; `ModernPatternEditor/ModernPatternEditor.NET/` (`MPEStructures/`, `PatternEditorUtils.cs`, `PlayRecordManager.cs`, `ModernPatternEditorMachine.cs`); `Machines/ModernPianoroll/`.
- Sequence editors: `ReBuzzGUI/ModernSequenceEditorHorizontal/` (`TimeSignatureList.cs`, `SequenceEditor.xaml.cs`), `ReBuzzGUI/BuzzGUI.SequenceEditorExtended Rebuzz/SequenceEditor.xaml.cs`.
- Studio: `ReBuzz.Studio/Views/` (`StudioViews.cs`, `Session/PianoRoll.cs`); S4 `Views/Sequence/`; S6 `ModernPatternEditor/Avalonia/`, `Portable/`.
- Agent: `ReBuzz/Agent/PatternTools.cs`, `ReBuzz.Agent/Model/Theory.cs`.

**Web:**
- A pattern-based DAW, playlist patterns: https://www.image-line.com/fl-studio-learning/fl-studio-online-manual/html/playlist_patterns.htm
- A tracker DAW, Pattern Matrix (aliases, muting): https://tutorials.renoise.com/wiki/Pattern_Matrix
- A second clip-launcher DAW, One DAW, Two Sequencers: https://bitwig.com/userguide/latest/one_daw_two_sequencers
- A clip-launcher DAW, Comping (take lanes): https://www.ableton.com/en/live-manual/12/comping/
