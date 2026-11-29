## How it sounds

A looping melody that changes bit by bit. It makes no sound itself: it sends note-on and note-off events down a note wire to any instrument, such as Neo Poly. A 16-bit shift register of `Loop` steps (2 to 16) turns once a step, and the bit that leaves the end comes back in at the start, flipped with the probability `Change`. The register sets the pitch, whether a step plays and how hard.

- **Change is the whole character:** `0 %` locks the loop, so it repeats exactly every `Loop` steps. `100 %` flips every bit, so it repeats every twice `Loop` steps with the bits inverted on the second pass. In between it slowly mutates. `Lock` freezes it at once whatever `Change` says.
- **Pitch:** the register's top bits are spread over `Range` (1 to 4 octaves) and held to a `Key` and a `Scale type` (Chromatic, Major, Natural minor, Harmonic minor, Melodic minor, Dorian, Phrygian, Lydian, Mixolydian, Locrian, Major pentatonic, Minor pentatonic). `Octave` (-3 to +3) moves the lowest note, which is the key's first note. Every note is in the scale.
- **Rhythm:** `Density` (0 to 100 %) is how many steps play, `Gate` (5 to 100 %) how long each note is held, `Velocity` the loudest and `Accent` (0 to 100 %) how far the register lowers some notes from it.
- **Clock:** `Timing` is `Song tempo` (`Rate` from `8 bars` to `1/64` with a `Feel` of Straight, Dotted, Triplet or Quintuplet) or `Free time` (`Free time` 20 to 2000 ms).
- **Triggers** act on the 0 to 1 edge, at the next step: `Mutate` flips one to three random bits, `Reset` goes back to the stored loop, `Write 1` and `Write 0` force the next bit in, and `Keep` stores the loop as it is now. `Lock` blocks Change, Mutate and Write; Reset and Keep still work.
- **Seed** (1 to 9999) makes the stored loop and the random numbers: the same seed always plays the same melody, and so does a song reopened or rendered twice. Every start of the song begins from the stored loop.

## Use it for

- A riff that never changes (Change 0), a line that slowly drifts (Change 5 to 15 %), or a restless, ever-changing melody (Change 40 % and more); basses and arpeggios with a short `Loop`; leads over a wide `Range`.

## Key controls

| Parameter | Value | Why |
|---|---|---|
| Loop | 8 | steps before the melody comes round (2 to 16) |
| Change | 25 % | chance that the returning bit is flipped: 0 % locked, 100 % inverted every pass |
| Key | C | the scale's first note, and the lowest note |
| Scale type | Natural minor | the scale every note is in |
| Range | 2 | octaves the melody spreads over (1 to 4) |
| Density | 80 % | share of steps that play |
| Gate | 60 % | note length as a share of a step |
| Seed | 1 | picks the stored loop: change it for a new melody |

## Starting points

- On a Neo Poly lead: "Riff — Locked Riff", "Drift — Slow Drift", "Mutation — Busy Mutation", "Arp — Triplet Roll", "Lead — Wide Leaps", "Wander — Quintuplet Wander", "Glitch — Chromatic Stabs".
- On a bass voice: "Bass — Sparse Bass".

## Pitfalls

- Neo Mutate makes no audio by itself: connect it with `note_wire_connect(source="Mutate", target="Poly")` to hear it.
- Nothing is sent while the song is stopped, and `Keep` and the other triggers are ignored then. Press them while it plays.
- Changing `Seed` replaces the stored loop with the seed's own, and a loop you kept is lost; `Keep` again after changing it.
- At `Density` 100 % and `Gate` 100 % every note joins the next (legato); a synth in mono mode will glide.

## Pairs well with

- Neo Poly, Neo FM6 or Neo Wave as the instrument, Neo Notes after it on the wire to fold the notes to another scale or add echoes, and Neo Delay or Neo Verb after the instrument.

## Checklist

- [ ] `note_wire_connect(source="Mutate", target="Poly")` wires Neo Mutate to the instrument.
- [ ] `preset_load(machine="Mutate", preset="Riff — Locked Riff")` and `render(probes=["Poly"])` confirms the notes land on the grid.
- [ ] `param_get(machine="Mutate", params=["Loop", "Change", "Seed"])` verifies the loop settings.
- [ ] `transport(action="stop")`, then `machine_readings(machine="Poly")`: no note is left sounding.
