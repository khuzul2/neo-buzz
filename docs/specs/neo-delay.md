# Neo Delay: taps as tracks (EXT2, issue #191)

Neo Delay (the stereo, ping-pong and cross delay; [`machines.md`](machines.md)) gains **up to 8 taps, one for each track of the machine**. A tap is a mono delay of the dry input with its own time, level, pan, feedback and tone. Our own design from published delay and feedback-loop literature; no other product's code, tables or presets.

## The track count

- A new Neo Delay has **0 tracks**: no tap, and the machine is bit for bit what it was (a frozen SHA-256 of every earlier preset, at 120 and 174 BPM, `NeoDelayTapsUnchangedTests`).
- `MachineDecl.MinTracks = 0` (default 1, so every other machine is unchanged) makes a managed machine's tracks optional; Neo Delay declares `MinTracks = 0, MaxTracks = 8`. The engine, `machine_set(tracks=N)` and the editor's Add tap / Remove tap set the count.
- A tap that loses its track fades out over 20 ms and its line is then cleared; a track that is added starts from a clear line and fades in over 20 ms. 0 clicks, 0 bytes allocated.
- The machine reads the track count and **every live track's values each block**, not only the host's list of changed parameters, so eight tracks changing one parameter in the same tick all land.

## Tap parameters (track group, appended; names differ from the globals')

| Parameter | Range | Default |
|---|---|---|
| Tap sync | Free, 1/64 to 8 bars | 1/8 |
| Tap feel | Straight, Dotted, Triplet, Quintuplet | Dotted |
| Tap time | 1 ms to 5 s (used while Tap sync is Free) | 375 ms |
| Tap level | Off, −60 to 0 dB | −6 dB |
| Tap pan | −100 % to +100 % | centre |
| Tap feedback | 0 to 95 % | 0 % |
| Tap tone | 200 Hz to 20 kHz low-pass in the loop (20 kHz is open) | open |
| Tap on | off, on | on |

Tap sync, feel and time follow the shared tempo control ([`../sdk/tempo-sync.md`](../sdk/tempo-sync.md)), through the same table as the main delay (`TapBank.Seconds`); a time change moves like the main delay's (a glide, or a 40 ms crossfade past 50 ms). Level, pan, feedback and tone change over 20 ms.

## Signal

Per tap and sample: read at the delay → tone (one-pole low-pass, in the loop) → written back with `Tap feedback × Amount` (capped at 0.95, so it can't run away) → × level → constant-power pan (cos/sin of (pan + 1)·π/4). The taps take the input summed to mono. Their echoes are **added to the wet signal before ducking and Mix**, so Duck, Mix and Amount cover them: Mix 0 % and Amount 0 % stay bit-exact dry with 8 taps.

## Saving, presets, agents

- Tap values are stateful track parameters: saved per track in the song and in the preset (Group 2, Track t). New parameters only append, so no state-layouts line is needed (the global table is unchanged; state version 1 comes from the chain step `StateMigrations(Params.Table).Step`). The appended-parameter loader already covers a later track-group append (`AppendedParameterTests`).
- Presets carry a `Tracks` attribute, so applying a preset sets the track count: the eight "Taps — …" presets add their taps and every older preset sets 0.
- The guide (`ReBuzz.Agent/Guides/machines/Neo Delay.md`) tells an agent to use `machine_set(tracks=N)` and `param_set` with `track`; a tap's "1/8 dotted" writes its Feel on the same track.

## The editor

`Main | Taps` tabs in the header; the window keeps its size (1069 × 343). The Taps page has one row per tap with the parameters as columns, a shared time line, and Add tap / Remove tap. Tap edits have no undo step yet.

## Presets

Taps — Dotted Cascade (4 taps), Ping-pong Ladder (6), Rhythmic Three (3), Wide Slapback Pair (2), Triplet Shimmer Ring (5), Dark Tape Run (4), Quintuplet Scatter (5), Long Bar Echoes (3). Each is clearly audible against no taps and clearly different from the others (tests).

## Gates (NeoBuzz.MachineTests/NeoDelayTapsTests.cs)

Echo time, level and pan; Off, On and no-track cases; Sync at 90, 120 and 174 BPM in all four feels; feedback decay with no subnormal numbers; Amount 200 % bounded; track add and remove with 0 clicks and 0 bytes; 2000 blocks with 0 bytes; Mix 0 and Amount 0 bit-exact dry with 8 taps; Amount scales the feedback; a fresh track starts from a clear line; presets audible and different.
