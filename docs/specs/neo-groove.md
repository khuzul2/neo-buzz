# Neo Groove (GRV1)

Neo Groove is a note effect: notes in, the same notes out, moved in time and velocity to match a groove. Put it before an instrument (a note insert) or on a free note wire (docs/specs/note-wires.md). It follows Neo Notes (docs/specs/neo-notes.md): no audio, so no Mix or Amount (Timing and Velocity are its amounts), clean room (our own code and published methods only), no trademarked names.

Engine: `Machines/NeoGroove/Engine/GrooveEngine.cs` (one timeline, the placement), `BuiltInGrooves.cs` (twelve grooves of our own code). The template and its analysis are `Machines/NeoBuzz.Dsp/GrooveAnalysis.cs`; reading the wave is `GrooveWaves.cs` (Neo Space's rules); the beats come from the host's beat model (`Beats/GrooveBeats.cs` asks `IBeatAnalysisHost`; there is one copy of the model and its weights, in the host).

## 1. The template

A groove laid out over **Bars** (1, 2 or 4 bars of four beats) on a **Grid** (1/8, 1/16, 1/32 of a whole note, that is steps of an eighth, sixteenth or thirty-second note) with a **Feel** (Straight, or Triplet: three steps where there were two). 2 to 12 steps per beat, at most 192 steps (4 bars of 1/32 triplets). Each step holds:

* **Offset**: how far its hit sits from its grid line, in 1/100 % of a step (late is positive, stored as int16, so up to 327 %; analysis clamps to 150 %). A fraction of a step, so it follows the song's tempo and a tempo change mid-template changes the milliseconds, never the groove.
* **Level**: its loudness against the mean level of the template's hits, in 1/100 dB (an accent is positive, a ghost note negative).
* A step with no hit is neutral (0, 0).

## 2. Applying it

The song's beat at the start of each block (transport position plus the position in the tick) plus the note's offset in the block at the tempo of the moment gives the note's place on the grid, in steps; the nearest step takes it. The song has to play: while it does not, notes pass unchanged (after the lookahead).

* **Timing** (0 to 150 %): the note moves `Timing x (step line + offset - where the note was)`, so at 100 % it lands on its step's groove position, at 0 % exactly where it was, at 150 % a half again as far. Notes already on the grid move by the offset alone; a note played off the grid is pulled toward the groove position. (A decision of the build: a groove template applied as an offset only would leave a part played at straight sixteenths unmoved by a triplet groove.)
* **Velocity** (0 to 150 %): the velocity is scaled by `Velocity x the step's level` in dB, rounded and kept within 1 to 127. At 0 % it is unchanged.
* **Length**: As played: the note off moves by the same delay as its note on, so the length is kept. Follow groove: the note off is placed like a note on, by the groove position of the step it falls on, never before its note on.
* **Lookahead** (0 to 60 ms): every note leaves this long after it arrives, plus its shift; a shift earlier than the lookahead is cut to it. See section 4.

## 3. Built-in grooves

Twelve, made by our own code as functions of a step's place in its beat and bar, so each fits every grid, feel and length: Straight; Light swing (offbeat steps a sixth of a step late, 58 %); Medium swing (0.24, 62 %); Heavy shuffle (0.4, 70 %); Laid back (every step 0.2 late, the backbeats 0.28); Pushed (offbeats 0.15 early, the first beat of the bar and the beats accented); Triplet roll (accents every third step); Backbeat accent (levels only); Dragged offbeats (offbeats a quarter step late and 4 dB soft); Rushing sixteenths (each step of a beat earlier than the one before); Human drift (a fixed pseudo-random pattern); Ghost notes (offbeats 6 dB soft). The tables are made once at construction and cached, so choosing one on the audio thread allocates nothing.

## 4. Early notes, latency and the compensated track

A groove pushes some notes early, which needs notes to be known before they sound. Neo Groove holds every note back by **Lookahead** ms (default 20) and reports it as its latency (`GetLatency`: `Lookahead x rate / 1000` samples at the current setting; it changes only when the user moves the control). The delay compensation counts the note machine's latency for the machine its notes feed (note-wires.md section 12), so the song stays aligned: the track sounds as written and the other tracks wait. A note 20 ms early plays 20 ms before the unmoved notes of its track. Live MIDI played through it is Lookahead ms late (the editor and the guide say so); Lookahead 0 has no latency and then only on-time and late shifts work.

## 5. The groove from a wave

* **Reading**: the wave of a slot (a reference, saved as the slot: `Wave` 1 to 200) is read by `GrooveWaves`, a copy of Neo Space's `SpaceWaves` rules: a timer makes room, `Work` copies up to 16 384 frames a block under the audio lock (no allocation), the first layer, at most 30 s, mixed to mono. It reads only when asked (the slot picked, `Analyse the wave` in the machine's menu or the editor's button), never when a song opens, and once: a wave that changes later changes nothing.
* **Analysis** runs on a worker thread (`Task.Run`), never the audio thread. The onsets come from `OnsetDetector` (the real-time detector of Neo Voice to MIDI, refined to the sample), each hit's level is the RMS from 1 ms before to 16 ms after it (or half way to the next hit). Each hit is placed on the grid and folded onto the template: the median offset and the mean level of each step.
* **Grid from Loop**: the wave is exactly `Bars` bars of a steady loop with its first beat at its start (the end of the loop is put in front so that a hit at sample 0 is heard). **Grid from Beats**: the auto-warp beat model (the host's `BeatTracker.Of`, reached through `IBeatAnalysisHost`; a host without it gives the reason "this host has no beat model") finds the beats; the bar's first beat is the phase whose beats the model hears as downbeats most; a hit's grid position runs on the line between the two beats around it, so a player who drifts does not read as groove.
* While it runs the machine keeps the groove it had; the new template swaps in at a block edge, notes already queued keep their times. When it fails (silence, no hits, no beats) the old one stays and the editor says why.
* The template is **state** (section 6), so the song plays the same when the wave changes or goes missing, and the editor says "Template from wave N 'name'" and, when the slot holds no wave or another one, that the saved template plays.

## 6. State and versions

Parameters (version 0, 11 of them, appended only): Source, Groove, Wave, Grid from, Grid, Feel, Bars, Timing, Velocity, Length, Lookahead. The song also saves `GrooveState` (XML through ReBuzz's `MachineState`): version 1, the slot, the wave's name, its fingerprint (frames, rate and a hash of 64 frames spread over it), how the grid was found and the template (`GrooveTemplate.ToBytes`, base64: a header of version, grid, feel, bars and steps as int16, then 4 bytes a step, at most 10 + 192 x 4 = 778 bytes). A newer template version is left alone (no template, a built-in plays). New fields are appended.

## 7. Every note ends

Everything sent goes through one timeline (a heap by sample, then by arrival, as in Neo Notes). A note on keeps its delay, and the note off that follows is placed after it; per key nothing is sent earlier than the last thing sent for that key, so a retrigger never lets an old note off silence the new note. Note ons that wait for their note offs are counted per key (16 deep). A stop, a transport stop or controllers 123 and 120 drop what has not been sent (a note on and its note off together) and send a note off for each note that sounds. A tempo change, a template change or a parameter change touches only notes that arrive afterwards. The timeline keeps a reserve for note offs, as Neo Notes' queue does.

## 8. Editor

In the house style (one source for WPF and Avalonia, Control identity): a **Groove** section (Source, the built-in groove, the Wave slot, Grid from, the Analyse button and a status line that says Reading, Analysing, the template's origin and when the wave is missing or has changed), a **Grid** section (Grid, Feel, Bars), the **template** as a bar of steps (a grid line per step, heavier on the beats and the bar, each step's hit drawn as a nudge left or right of its line and its level as a bar's height, the current step lit while the song plays, a tick on each line at the lookahead's reach: a nudge to the left of it is cut), and **Amounts** (Timing, Velocity, Length, Lookahead and the note that live MIDI through it is that late).

## 9. Presets

Eight, with built-in grooves, clearly different on a straight hat and kick line: Swing — Light Swing, Swing — Heavy Shuffle (Length follows), Feel — Laid Back, Feel — Pushed (Lookahead 30), Triplet — Triplet Roll (1/16 triplets), Accent — Backbeat Accent (Timing 0, Velocity 120, Lookahead 0: velocity only), Feel — Dragged Offbeats, Feel — Rushing Sixteenths (Lookahead 30).

## 10. Gates and where each is tested

| Gate | Test |
|---|---|
| Extract: a loop of ours with 60 % swing and known accents gives a template within 2 ms and 1 dB, at 90, 120 and 174 BPM (Loop); at 90 and 120 BPM through the beat model | `NeoGrooveTests.Extract_*`; `GrooveBeatsTests` |
| Apply: straight sixteenths land within 1 sample of their target with the target velocity, blocks of 16 to 512; Timing and Velocity 0 % pass notes unchanged, sample-exact | `Apply_*` |
| Early notes: a template 20 ms early plays 20 ms before the compensated track | `EarlyNotes_*`; `ReBuzz.SessionTests/NoteLatencyTests` (the compensation) |
| Notes end: 10 000 notes, tempo changes (60 to 180 BPM), template changes, Follow groove, stop | `NotesEnd_*` |
| Audio thread: 0 bytes a block over 2000 blocks; the analysis runs off the audio thread | `AudioThread_*`; `GrooveMachineTests` |
| Save and load: the template round-trips; the song plays the same with the wave removed | `Template_RoundTripsThroughBytes`; `GrooveMachineTests` |
| A song with no latency-reporting note machine has the plan it had | `NoteLatencyTests.NoNoteMachineWithLatencyChangesNothing` |
| The rest of AGENTS.md section 4 | catalogue, generators, guide and its test lists, state-layouts, this file, machines.md, FORK.md, the gallery shots |

## 11. Limits

* Notes need the song to play to be placed; live play passes (late by the lookahead).
* A groove is placed by nearest step: a note farther than half a step from a step is pulled to the one nearest it.
* The beat model finds beats at its own level (55 to 215 BPM) and a bar of four beats; other metres are read as four.
* The analysis assumes a loop's first beat at the start of the wave; a loop with a lead-in is a Beats analysis.
* The machine carries no copy of the beat model: its DLLs are about 0.4 MB (Portable) and 0.5 MB (Studio), where a linked copy made them 2.4 and 2.5 MB. `tools/package-check.py` keeps Neo Groove's DLL under 1 MB.
