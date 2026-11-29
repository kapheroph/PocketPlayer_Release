# Pocket Player

PocketPlayer is a Windows x64 media player built in C# with WPF and LibVLC.

## Documentation

- [Usage guide](docs/usage.md)
- [Hotkeys and mouse controls](docs/hotkeys.md)

## Run

With the .NET 8 SDK installed, run `dotnet run --project PocketPlayer.csproj` from the repository root.
For a Release build, run `dotnet build PocketPlayer.csproj -c Release`.

## Controls

- Open a file or drag it onto the window. H.264/AAC MP4 is a good starting format.
- Drag the title bar to move the window and drag an edge or corner to resize.
- Click the picture or press Space to play or pause. Use the timeline to seek.
- Press F or use Fullscreen to toggle fullscreen. Escape closes the player by default.
- Turn on **Loop** to replay the current file automatically. Each window starts with looping off.
- Press Ctrl+O to open a different file.
- Run PocketPlayer.exe again for each additional independent player window.
  You can also pass a local media path as the first command-line argument.

The bundled LibVLC engine determines which files play. The app preserves the video aspect
ratio as you resize and declares per-monitor DPI awareness. To test the display
setup, move a playing window between your monitors, resize on each one and
toggle fullscreen. Repeat with several of your usual videos.

## Download and open a media link

Choose **Open link**, press **Ctrl+V** with a media link copied, or drag a link
onto the player. PocketPlayer accepts HTTP and HTTPS links and passes them to
[yt-dlp](https://github.com/yt-dlp/yt-dlp). See its
[supported sites](https://github.com/yt-dlp/yt-dlp/blob/master/supportedsites.md)
for examples. Open a single video or audio item at a time. If a playlist or
multi-item page is resolved as a collection, PocketPlayer tries its first item.
Download & Open skips live streams. Use Watch Live for those links.

The folder picker starts in your Windows Videos folder under `PocketPlayer`
(usually `%USERPROFILE%\Videos\PocketPlayer`). You can choose another location.
PocketPlayer saves the media as an MKV and opens it as a local file. Use
**Cancel download** in the status bar to stop an active download.

Put `yt-dlp.exe` beside `PocketPlayer.exe` or on PATH. FFmpeg is needed to
combine audio and video and save the MKV. For full YouTube support, put a
supported JavaScript runtime such as [Deno](https://deno.com/) or Node.js on
PATH. Keep yt-dlp up to date independently of PocketPlayer.

### Queue several downloads

Select **Download queue** in **Open link**, or press **Ctrl+Shift+V**.
Paste one link per line and choose a folder for the batch. PocketPlayer
downloads the items one at a time while playback continues. Select a row
to cancel, retry, or open its finished file. Closing the queue window
hides it. Quitting the player cancels active work and clears the queue.
Finished files stay in the folder you chose.

## Watch and record a live stream

Choose **Open link**, paste the stream page or a direct HLS (`.m3u8`) or DASH
(`.mpd`) link, and select **Watch Live**. For a page link, PocketPlayer uses
yt-dlp to resolve a playable stream with audio and video together when
available. Some sites use separate tracks or require additional authentication.

In the live viewer, select **Record** and choose where to save the MKV.
Recording starts from the current live point. Select **Stop recording** to finish
the file, then **Open recording** to review it in PocketPlayer. FFmpeg records
the source tracks without re-encoding. Playback and recording use separate
connections, and the viewer starts muted without muting the recording.

### Save a live replay

Turn on **Enable replay buffer** in the live viewer. Once a segment has
finished, **Save last 30 seconds** lets you save the most recent completed
segments as an MKV. Clip length is approximate because the buffer splits on
keyframes. A clip saved during warm-up will be shorter.

The buffer is off by default and uses a separate connection to the stream.
PocketPlayer rotates the temporary files and removes them when you turn off
the buffer or close the viewer. Clips you explicitly save remain available
through **Open recording** or from the folder you chose.

## Fullscreen controls

During fullscreen playback, the controls fade after 3 seconds of inactivity.
Move the mouse or press a key to bring them back. The controls stay visible
while paused or while the pointer is over them.

Edit `fullscreenFadeDelaySeconds` in `settings.json` next to
`PocketPlayer.exe`, then restart the player. Set it to `0` to disable the
fullscreen fade. Missing or invalid settings use the 3-second default.

## Startup volume

Each new player starts at 10% volume. To change it, set `startupVolumePercent`
to a number from 0 to 100 in `settings.json` next to `PocketPlayer.exe`, then
restart the player. The volume slider adjusts the current window.

## Audio waveform and opening check

Put `ffmpeg.exe` next to `PocketPlayer.exe` or install FFmpeg on your PATH.
Pocket Player checks the first audio track before autoplay, analysing up to the
first five seconds. It starts muted if a decoded sample reaches within 0.01 dB
of full scale or if the short-window RMS reaches -12 dBFS. This is a decoded
sample check, so it cannot detect every form of clipping or measure true peak.
If the check is unavailable or takes longer than four seconds, playback starts
muted. Use **Unmute** to restore the current slider volume.

Click **Waveform** to generate a peak overview above the seek bar. Pocket Player
caches the image per file in `%LOCALAPPDATA%\PocketPlayer\Waveforms` and shares
cached results across windows. The waveform represents the first audio track.

## Explorer drag-and-drop

Drop a local file from Explorer directly onto the player window. Launch Pocket
Player from a regular PowerShell window. Windows blocks drag-and-drop
from regular Explorer into an administrator process. You can use **Open** or
**Ctrl+O** to check whether the same file opens through the file picker.

## Snapshots and pause cover

- Click **Snapshot** to save a PNG at the current playback position. FFmpeg
  extracts the frame directly from the first video track at its original
  pixel dimensions, without player controls, letterboxing or display rotation.
- Enable **Hide paused video** to cover the picture with black when paused or
  when playback finishes. Controls stay available, and the picture returns on
  resume. The option is off when a new player window opens. You can still save
  a snapshot while the picture is covered.

## Timeline annotations

Open a seekable video and click **Annotations**. The editor pauses playback and
prefills the current position. Enter a label and use **Add marker** for a point
in time, or enter an end time and use **Add span** for a range. Times in the
editor are in seconds. Select an item to edit, delete, or jump to its start.

To capture from the timeline, press **1** at the span start, scrub or step
to the end, then press **2**. Press the **backtick** key to capture a single
marker. The editor opens with the time or range filled in and the label focused.
Type a label and press **Enter** to save and close it. Cancel a span draft to
keep its start and try another end. The shortcuts are configurable as
`spanStart`, `spanEnd`, and `marker` in `settings.json`.

For `clip.mp4`, Pocket Player uses `PocketPlayer/clip.mp4/` beside the video.
Annotations go in `annotations.json`, snapshots in `snapshots/`, and span
exports in `exports/<start>--<end>/`. A PNG sequence is saved as one ZIP containing
numbered frames and their timestamps. Save dialogs let you choose another folder.

If the new annotation file is missing, Pocket Player reads
`annotations/clip.mp4.annotations.json` when it exists. The next annotation save
writes to the new location and preserves the legacy file as a backup. A missing
annotation file is treated as an empty list.

The sidecar format is versioned JSON for use by other applications. Times
are integer milliseconds from the start, and IDs stay stable across edits.
A marker has `timeMs`. A span has `startMs` and `endMs`.

```json
{
  "schemaVersion": 1,
  "mediaFile": "clip.mp4",
  "annotations": [
    {
      "id": "3271c244-8ee3-4799-a281-2df4f5fb86a1",
      "type": "marker",
      "label": "First appearance",
      "timeMs": 42000
    },
    {
      "id": "29aa954d-d31c-487c-978b-74b57cb1df90",
      "type": "span",
      "label": "Interview",
      "startMs": 72000,
      "endMs": 88000
    }
  ]
}
```

## Scrubbing preview

Hover over the timeline to preview a frame. The hand cursor shows where to click or drag.
Click to jump, or drag the playhead and release to seek. Paused buffered spans can show
frames while you drag. FFmpeg generates thumbnails, which PocketPlayer caches in memory.

## Keyboard shortcuts and frame stepping

- **A / D** pause and step back / forward one frame.
- **Space** plays or pauses, **M** mutes or unmutes, and **Escape** closes the player.
- **Left / Right** skip five seconds. **F** toggles fullscreen.
- **H** hides or restores the controls. **Ctrl+G** jumps to a source timestamp and pauses.
- **S** jumps to the start of the active span. **Z** toggles picture zoom.

Change the keys under `shortcuts` in `settings.json` and restart the player.
Use unique single key names such as `A`, `Space`, or `Escape`. Set a binding to
`None` to turn it off. Set `exitShortcutClosesPlayer` to `false` to make the
exit key leave fullscreen without closing the window.

Frame stepping needs `ffprobe.exe` on PATH or beside `PocketPlayer.exe`. The
first step indexes the current file's video timestamps, which can take time
for long videos. The list is reused for subsequent steps.

Set `useFrameTimestampLookup` to `false` to skip indexing. **A / D** then seek
by one interval at `fallbackFrameRate` (30 FPS by default). Match the rate to
the clip for closer stepping. With variable frame rates or a mismatched rate,
this mode can repeat or skip frames. Restart Pocket Player after editing.

## LibVLC integration trial

Run `dotnet run --project PocketPlayer.csproj` to test the integrated player.
Try AV1 in MP4 and MKV, then a known H.264 clip. Check file drops, sound, two
windows at once, paused seeking, A/D frame stepping, hide-on-pause, looping,
and fullscreen on both monitors. FFmpeg and ffprobe still handle the existing
preview, audio analysis, snapshot, and indexed frame-stepping features.

## Face detection prototype

Right-click any saved span to activate it, then click **Detect faces** and select the
[YuNet 2023mar ONNX model](https://github.com/opencv/opencv_zoo/blob/main/models/face_detection_yunet/face_detection_yunet_2023mar.onnx).
Set `faceModelPath` in the `settings.json` beside `PocketPlayer.exe` to load a local
model automatically. Relative paths resolve from that directory, and Windows environment variables such as `%USERPROFILE%` are expanded. PocketPlayer
opens the model picker if the configured file is missing. After the scan,
step through the span with **A** and **D** to inspect the boxes. The status bar
reports how many frames contain detections and how long the scan took. Scanning
runs locally on the CPU and uses the buffered frames, resized to at most 640
pixels on their longest side. The buffer scales down as needed to fit its
384 MiB decoded-pixel budget. Spans that use regular playback are scanned in
batches at about five frames per second. Boxes follow nearby sampled frames during playback and frame stepping. Boxes stay in memory
until you leave the span.
