## How it sounds

A granular synth. Every note is a cloud of grains: tiny slices of a source, each 5 to 500 ms long, started 1 to 200 times a second, each read from Position in the source plus a random Spray, faded in and out by a window (Hann, Tukey or Gauss). The note transposes the cloud (C3 plays the source at its own pitch); Pitch adds semitones, Pitch spray detunes each grain, Reverse chance plays a share of them backwards, Pan spread scatters them left and right. Scan speed moves the position through the source after the note starts: 100 % is the source's own speed, 0 holds one moment still (a frozen pad), negative runs backwards. An ADSR shapes each note; Drone plays one cloud at C3 with no notes while the song runs. 16 voices and at most 128 grains sounding in all; a stolen voice fades in 5 ms. A seed makes the randomness repeat exactly.

The source is built in (Chord, Bells, Noise, made by code) or a wave of the song: set Source to Song wave and Wave to the slot (1 to 200); an empty slot is silent. Align moves each grain's start within 20 ms to where the sound already playing continues best, so a tonal source stays one clean tone at the note's pitch; with Align at 0 the grain rate adds a comb of sidebands and a tone turns buzzy.

It is an instrument that plays by notes (keyboard, MIDI, a note wire) and takes one audio input. Grains from = Wave (the default) reads the source above and ignores the wire. Grains from = Live records the audio wired into it (`connect` from the source to Grain) into a rolling four-second buffer and cuts the grains from that: Position then means how far back from now (0 % is the input as it arrives, about 0.15 ms late, 100 % is four seconds ago) and Scan, Align and the Source choice do not apply. Freeze stops the recording so the last four seconds are held and the input after it is not heard; the cloud carries on through the moment it goes on or off without a dip. Mix blends the input (not delayed) with the cloud; Amount scales Spray, Pitch, Pitch spray and Reverse chance. The audio of an audio clip as a source is planned for later.

## Use it for

- Frozen pads and drones from any sound, glittering clouds, slow evolving textures, stutters, reversed washes and swarms.

## Key controls

| Parameter | Value | Why |
|---|---|---|
| Grain size | 100 ms | 5 ms is grainy and buzzy, 500 ms a smooth blend |
| Density | 20 /s | grains per second per note; the level is kept steady as it grows |
| Position | 50% | where in the source the grains are read |
| Spray | 80 ms | random scatter of the start: 0 repeats one slice |
| Scan speed | 0% | 0 is frozen, 100 the source's own speed, negative runs backwards |
| Pitch | 0 st | on top of the note; Pitch spray is a random detune in cents |
| Grains from | Wave | Live cuts the grains from the wired audio; then Freeze holds the last four seconds, Mix is dry/wet with no delay (0 is the input untouched) and Amount scales Spray and Pitch (0 is the input bit for bit) |
| Live stereo | Off | Live only: Off cuts the grains from the mono sum (Pan spread places them), Keep reads the input's left and right so a stereo input keeps its width, Wide also gives a centred input a stereo image |
| Bloom | 0% | Live only: lifts the fading end of a decaying note in the cloud by up to 12 dB (no echo; a steady sound is unchanged) |

## Starting points

- "Pads — Frozen Pad", "Pads — Dark Drone", "Textures — Slow Scan Texture", "Textures — Wide Spray".
- With audio wired in and Grains from = Live, try "Live — Soft Halo", "Live — Octave Shimmer" (switch Freeze on while the input holds a moment you like), "Live — Low Octave Bed"; they follow the note being played (Position 0, no spray) and play with no note held (Drone on, at the input's pitch while the transport runs), and a held note transposes the cloud.
- "Glitch — Glitter Cloud", "Glitch — Stutter Grains", "Shimmer — Reverse Shimmer", "Shimmer — Pitched Swarm".

## Pitfalls

- A Song wave source with an empty slot plays silence; the editor says so. Load a sound into that slot first.
- Short grains at low Density leave gaps: raise Density or Grain size for a continuous cloud.
- A dense cloud on many voices hits the 128-grain limit: the newest grains are refused, so a chord of long dense notes thins out.
- Pitching a source up by more than about two octaves above its own brightness can alias: the interpolator low-passes a grain read faster than the source, which also dulls it.
- Drone sounds only while the song plays; it uses Attack and Release and holds at full level.
- In Live mode nothing sounds without a wire, and nothing before the buffer holds the audio Position reaches back to: a grain read from 3 s back is silent for the first 3 s.
- Live grains pitched far up or very long would outrun the input: they are not played, so lower Pitch or Grain size if a cloud thins out.
- Releasing Freeze records again from where it stopped, so the buffer has a seam there.

## Pairs well with

- Neo Verb for space, Neo Delay and Neo Ensemble for width, Neo EQ to shape the cloud.

## Checklist

- [ ] `param_set(machine="Grain", changes=[{"param": "Source", "value": "Bells"}, {"param": "Density", "value": "60"}])`, then `render(probes=["Grain"])`.
- [ ] `machine_readings(machine="Grain")` gives `rms_db` and `peak_db`: `peak_db` under 0 dBFS with a chord.
- [ ] `analyze(source="Grain", metrics=["spectrum"])`: a tonal source with Align up shows lines at the note's harmonics and no comb at the Density.
