# Choosing a sidechain source (issue #376)

A machine with a second input named as a sidechain (Neo Comp, Neo Gate, Neo EQ, Neo Multiband, Neo Vocoder, Neo Follow) has one wire into it, and the place to choose it is the machine itself.

## In the Studio

- **Source menu** (`SidechainPicker`): "Sidechain: Kick" in the device's header, on the Device page and above the machine's editor window. It lists None, the tracks, the same tracks before their effects, and other machines. The small meter beside it shows what arrives.
- Choosing a source makes the wire (or moves the one there) and sets the machine to listen to it, as one undo step. None removes the wire and sets the machine back to its own input. Neo EQ and Neo Multiband choose per band, so there only the wire is made and the tooltip says which control to set.
- Warnings: the machine listens to the sidechain with nothing wired ("Choose a Source"), or a source is wired and the machine does not listen ("Kick (Off)").
- **Dropping a wire** on such a machine shows two halves: Sidechain (top) and Input (bottom). A sidechain wire is dashed and enters from above. Its menu moves it between the inputs ("Wires Into"); the machine's menu has the same source list ("Sidechain Source").
- A sidechain wire only steers: a source that also plays into something else keeps its own track, and the steered track does not become a group (`SongTracks.OnlySteers`).

## In the plug-ins

A plug-in cannot see its host's tracks or set its routing, so it cannot offer the menu. A row under the editor (`SidechainBar`) says what it does know:

| State | Row |
|---|---|
| Nothing on the sidechain, listening to its own input | how to use a sidechain |
| Audio on the sidechain, not listening to it | "Audio is arriving on the sidechain" and one button that switches over |
| Listening, nothing has arrived | "No sidechain audio yet" and the steps to choose the source in the host |
| Listening, arrived before, quiet now | waiting for the source |
| Listening and arriving | says so |

The steps are chosen from the host's process name, and are general for a host we don't know. The row names no host.

## Tests and limits

`SidechainTests` (menu, undo, warnings, drop halves, tracks, a kick that ducks a bass by more than 6 dB and by less than 0.1 dB with None) and `editor-smoke` (`CheckSidechain`). The steps for a host come from its manual; the row has not been tried inside a real one.
