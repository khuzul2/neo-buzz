# Neo Mutate: Specification

| | |
|---|---|
| Status | Implemented (TUR1, issue #204) |
| Date | 2026-11-29 |
| Kind | Note machine (`Neo Mutate.NET.dll`, box name `Mutate`, `note_out`, no audio) |
| Scope | A looping melody that changes bit by bit: a shift register, a key and scale, a density, on a note wire. Follows Neo Pulse (the clock, the note output) and Neo Notes (the words of the scales). |

## 1. What it does

A **register** of 16 bits turns once a step. Its low `Loop` bits (2 to 16) are the loop: the bit that leaves the end (bit `Loop - 1`) comes back in at the start (bit 0), **flipped with the probability Change**.

- Change 0 % locks the loop: the melody repeats exactly every `Loop` steps.
- Change 100 % flips every returning bit: after `Loop` steps every bit is inverted, so the melody repeats every 2 x `Loop` steps, the second pass with its bits inverted.
- In between it slowly mutates (at 10 % about half the notes of a 16-step loop come round the same).
- **Lock** switches the flips off at once, whatever Change says, and blocks Mutate and Write; Reset and Keep still work.

Each step then reads the register three ways, all in integers (the same on every platform):

| Reading | How | Gives |
|---|---|---|
| Pitch | the top `k = min(Loop, 8)` bits as a number `x` in `0 … 2^k - 1` | note `(x * N) >> k` of the N notes of the key and scale in `[low, low + 12 * Range)`, `low = 48 + 12 * Octave + Key` (Octave 0 puts the key's first note in the octave of C3). Notes above 127 or below 0 are left out of the list. |
| Density | the whole loop through a fixed integer mix (SplitMix64) to a 16-bit number `m` | the step plays when `(m + 0.5) / 65536 * 100 < Density`: 0 % never, 100 % always |
| Velocity | a second, different mix `r` | `Velocity - Velocity * Accent * (1 - r)`, at least 1: Accent 0 % is fixed |

Because the three readings are functions of the register alone, a loop that comes round in the register comes round in the notes: the Lock gates below hold exactly. The low bits and the high bits of a 16-bit register beyond `Loop` are not touched by the turn (they are the rest of the stored loop, and join in when Loop grows).

## 2. The clock

Steps are in the song's **beat domain** (as Neo Pulse): step *k* is at beat `k * stepBeats` from the start of the song, and a note on or off lands on the sample `round((beat - blockBeat) * samplesPerBeat)`, within 1 sample at any tempo or block size.

- **Song tempo:** `stepBeats = TempoSync.Beats(division, feel)`; the Rate list is in musical order (8 bars … 1/64, a new machine has no history to keep), Feel is Straight, Dotted, Triplet, Quintuplet. **Free time:** `stepBeats = FreeMs * sampleRate / 1000 / samplesPerBeat` (20 to 2000 ms). The shared control (`ParamTempoTime`, shape B: a Timing switch beside the list, with Free in ms) edits it.
- **Start and jump:** the working register and the random generator are loaded from the stored loop, and the first step is the first on the grid at or after the position. **Stop:** the held note ends at the first sample of the block; nothing is sent while stopped.
- **A change of step length** (Rate, Feel, Free time, or the tempo in Free time): the held note ends, the next step is one new length after the last step, and the register goes on. A tempo change in Song tempo changes nothing (the steps are beats, so the held note's end follows).
- A **Loop change** takes effect at the next step; the held note's end is already scheduled. Lock, Change, Density and the rest are read at each step.

## 3. The note output

One channel (Channel, 1 to 16), one note at a time. Note on at the step; note off after `Gate` % of the step (5 to 100). At the same sample the note off comes **before** the next note on. Every note on has its note off: at the end of its gate, when the song stops or jumps, when the step length changes, on the Panic command, and with the channel it started on if Channel changes meanwhile.

## 4. Parameters (`Machines/NeoMutate/Params.def`, state version 0, 22 parameters)

| Group | Parameter | Range | Default |
|---|---|---|---|
| Clock | Timing (Song tempo, Free time); Rate; Feel; Free time | list; list; 4; 20 - 2000 ms | Song tempo, 1/16, Straight, 125 ms |
| Loop | Loop; Change; Lock | 2 - 16 steps; 0 - 100 %; off/on | 8, 25 %, off |
| Pitch | Key; Scale type; Range; Octave | C - B; 12 words; 1 - 4 octaves; -3 … +3 | C, Natural minor, 2, 0 |
| Rhythm | Density; Gate; Velocity; Accent | 0 - 100 %; 5 - 100 %; 1 - 127; 0 - 100 % | 80 %, 60 %, 100, 40 % |
| Output | Channel; Seed | 1 - 16; 1 - 9999 | 1, 1 |
| Triggers | Mutate, Reset, Write 1, Write 0, Keep | off/on, on the 0 to 1 edge | off |

- **The words** are Neo Notes': Key `C C# … B`; Scale type `Chromatic, Major, Natural minor, Harmonic minor, Melodic minor, Dorian, Phrygian, Lydian, Mixolydian, Locrian`, then **Major pentatonic** and **Minor pentatonic** appended for Neo Mutate (Neo Notes keeps its ten). They come from the shared `Machines/NeoBuzz.Dsp/NoteScale.cs` (names, step tables, the mask of a key and scale, the n-th note of a range); a test compares its tables with Neo Chord's `ChordTheory.Scales` and `NotesEngine.ScaleMask` for every key and scale, and the words with Neo Notes' lists. Neo Chord and Neo Notes are not changed.
- **Loop and Gate** are the loop's length and the note's length (named apart, as two parameters cannot share a name).
- Parameters are real units (steps, %, ms, octaves) through `Params.def` and `tools/gen-machine-params.py`; presets in `Presets.txt`. New parameters are appended with a version step.

## 5. Triggers

A trigger acts once on the **0 to 1 edge** (or a press and release between two blocks: the engine sees that the value was written), at the **next step**, so the result does not depend on the block size. They are parameters, so they are learnable by MIDI and can be automated like any parameter.

- **Mutate:** flips one to three distinct bits of the loop (at least one; never more than Loop), using the saved random generator.
- **Reset:** the working register and generator return to the stored loop.
- **Write 1, Write 0:** the bit that comes in at this step is 1 (or 0), replacing the returning bit. Both: Write 1 wins.
- **Keep:** the working register and generator state are copied into the stored loop (saved with the song; the Seed stays). In the editor the **Keep** button does the same through the machine's state and is **one undo step** (`StateEdit`); a Keep from automation or MIDI changes the stored loop like any trigger, without a step.
- **Lock** blocks Mutate and Write (and the Change flips); a press made while locked is gone. While the song is stopped, presses are ignored (the loop shows the stored one).

## 6. State and determinism

- **Stored loop:** `{ Seed, Register (16 bits), Rng (64 bits) }`, saved with the song as the machine's `MachineState` (`NeoMutateState`: `Seed`, `Register`, `Rng` as hex). The stored loop starts from **Seed**: `MutateEngine.Generate(seed)` (SplitMix64, pinned by a test). **Changing the Seed parameter** replaces the stored loop with the new seed's, unless the song's own state is loaded with it (the engine regenerates only when the parameter changes, and not when a saved loop for that seed arrives).
- **Working loop:** loaded from the stored loop at every start, jump and Reset. It is not saved. A song reopened, or rendered twice, plays the same notes.
- **Random generator:** xorshift64* in integers; a flip draws one number only when `0 < Change < 100`, so 0 and 100 % are exact.
- Songs, presets, MIDI maps and automation store parameter values by position: the table is version 0, and anything added later is appended with a migration step.

## 7. Editor

House style, one source (`NeoMutateEditor.cs`), light and dark:

- **Register** section: the ring of 16 lights (bit 0 at the top, bits move clockwise as it turns; the newest bit lit as the current step; bits beyond the loop dimmed; "in" and "out" mark where a bit enters and leaves), the loop length, the last note and the bits in the middle, and under it the buttons Mutate, Reset, Write 1, Write 0 and Keep.
- **Last notes**: a small piano roll of the last 16 steps (pitch against step, length = gate, brightness = velocity, rests marked), with the scale's notes shaded.
- **Groups:** Clock (the shared tempo control), Loop (Loop, Change, Lock), Output (Channel, Seed), Pitch (Key, Scale type, Range, Octave), Rhythm (Density, Gate, Velocity, Accent).
- Trigger buttons set the parameter to 1 and back to 0 (no undo step); Keep is a state edit.

## 8. Gates and where each is tested (`NeoBuzz.MachineTests/NeoMutateTests.cs`)

| Gate | Test |
|---|---|
| Change 0 repeats every Loop steps (Loop 2, 7, 16); Change 100 every 2 x Loop, inverted | `ChangeZeroRepeatsEveryLoopSteps`, `ChangeHundredRepeats…`, `LockFreezesTheLoop…` |
| Steps on the right sample at 90, 120, 174 BPM, straight, dotted, triplet, quintuplet; in Free on the ms | `StepsLandOnTheRightSample`, `FreeTimeStepsLandOnTheMillisecondValue`, `StepsDoNotDependOnTheBlockSize`, `StartingMidSongPlaysOnTheGrid` |
| Every note in the scale and inside Range, over 10 000 steps | `EveryNoteIsInTheScaleAndInsideTheRange`, `TenThousandStepsOfEveryScale…`, `ThePitchSpreadsOverTheWholeRange` |
| Density 0 / 100 / 50 % (40 - 60 % over 10 000) | `DensityZeroPlaysNothing…`, `DensityPlaysItsShareOfTheSteps` |
| Determinism: twice, and after a save and reload | `TheSameSongRenderedTwice…`, `ASeedsLoopSurvives…`, `AKeptLoopSurvives…` |
| Triggers | `MutateFlipsAtLeastOneBit…`, `ResetRestores…`, `WriteOne…`, `Keep…`, `LockFreezes…` |
| 0 bytes per block over 2000 blocks; no hanging notes on stop, tempo change, Loop change | `ZeroBytesPerBlockOver2000Blocks`, `NoNotesHang…` |
| The words and the shared helper | `TheScaleWordsAre…`, `NoteScaleHolds…`, `NoteScaleHelpers` |
| Eight presets audible and different, on a Neo Poly | `NeoMutateChainTests` |

Also: `python3 tools/machine_catalog.py` 0 problems, both generators `--check`, the guide (`ReBuzz.Agent/Guides/machines/Neo Mutate.md`) within its budget and in the guide test lists, a row in `machines.md` and `FORK.md`, the Mac gallery shots (dark and light), and the Explicit listening pack `NeoMutatePack`.

## 9. Decisions and limits

- Lock freezes Change, Mutate and Write; Reset and Keep work (the project owner, #204).
- Keep is a fifth trigger (the project owner, #204). The stored loop, and not the working loop, is what a song saves.
- Presses while the song is stopped are ignored; Seed changes while stopped do replace the stored loop.
- A shorter Loop does not erase the bits above it: they are the rest of the stored loop and come back with a longer Loop.
- No Humanize, swing or ratchets: a melody that is the register and nothing else; Neo Notes after it on the wire adds echoes and humanize.
