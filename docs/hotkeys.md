# PocketPlayer hotkeys

Press **F1** in the main player to see the bindings active in your build. These are the shipped defaults. See the [usage guide](usage.md) for workflows.

## Configurable keys

| Key | Action | `settings.json` key under `shortcuts` |
| --- | --- | --- |
| Space | Play or pause | `playPause` |
| A | Pause and step back one frame | `previousFrame` |
| D | Pause and step forward one frame | `nextFrame` |
| Left Arrow | Back five seconds | `backFiveSeconds` |
| Right Arrow | Forward five seconds | `forwardFiveSeconds` |
| 1 (top row) | Capture span start | `spanStart` |
| 2 (top row) | Capture span end and open the annotation editor | `spanEnd` |
| Backtick | Capture a marker at the playhead | `marker` |
| S | Jump to the start of the active span | `jumpToSpanStart` |
| Z | Toggle picture zoom | `zoom` |
| H | Hide or restore on-screen controls | `toggleControls` |
| M | Mute or unmute | `mute` |
| F | Toggle fullscreen | `fullscreen` |
| Esc | Close PocketPlayer | `exit` |

## Fixed shortcuts

| Key | Action |
| --- | --- |
| F1 | Open the keyboard shortcut guide |
| Ctrl+K | Search and run commands |
| Ctrl+M | Toggle the compact always-on-top player |
| Ctrl+Shift+U | Compare the current frame with an upscaled export |
| A / D (in the comparison window) | Step both versions one frame back or forward |
| C (in the comparison window) | Switch between the original and upscale |
| Ctrl+O | Open a local file |
| Ctrl+V | Download and open the copied media link from the main player |
| Ctrl+Shift+V | Open the session download queue |
| Ctrl+G | Jump to a timestamp and pause |
| Ctrl+Shift+C | Copy the current timestamp |

**Enter** saves and closes the annotation editor when you opened it with a capture shortcut and supplied a label. In the live viewer, use the on-screen recording and replay buttons.

## Mouse controls

| Gesture | Action |
| --- | --- |
| Click the picture | Play or pause |
| Hover over the seek bar | Preview the frame at the pointer |
| Click or drag on the seek bar or waveform | Seek or scrub |
| Left-click a marker or span | Jump to its timestamp or start |
| Right-click a span | Activate and loop the span |
| Scroll over the picture with zoom enabled | Zoom around the pointer |
| Left-drag the zoomed picture | Pan the image |

## Change a binding

Edit the `shortcuts` object in `settings.json` beside `PocketPlayer.exe` and restart. Use unique WPF key names such as `A`, `Left`, `D1` (top-row 1), and `Oem3` (the backtick key on a US keyboard). Use `None` to disable a configurable binding. Set the top-level `exitShortcutClosesPlayer` option to `false` if you want the exit key to leave fullscreen without closing the player.
