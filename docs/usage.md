# PocketPlayer usage guide

## Get started

PocketPlayer runs on Windows x64. With the .NET 8 SDK installed, build and launch PocketPlayer from the checkout.

```powershell
dotnet build .\PocketPlayer.csproj -c Release
.\bin\Release\net8.0-windows\PocketPlayer.exe
```

The player bundles LibVLC. Use the following tools for the features you need.

| Tool | Used for |
| --- | --- |
| `ffmpeg.exe` | Audio checks, waveform, seek preview, snapshots, span exports, downloads that need remuxing, and live capture |
| `ffprobe.exe` | Indexed frame stepping and frame counts |
| `yt-dlp.exe` | Downloading media and resolving live stream pages |
| Deno or Node.js on PATH | JavaScript runtime for YouTube support in yt-dlp |

## Play and inspect a file

On the start screen, choose **Open file** or **Open folder**, or drop media onto the player. Elapsed time and duration appear at the edges of the timeline. Open **Tools** on the playback bar for annotations, exports, analysis, and paused-video cover.

1. Click **Open**, press **Ctrl+O**, or drop a file onto the window. You can also pass a local path as the first command-line argument.
2. Click the picture or press **Space** to pause. Click anywhere in the timeline strip or waveform to jump, or drag to move the playhead and seek on release. The hand cursor shows where you can grab the timeline. Hover for a thumbnail preview. Paused buffered spans can display their frames while you drag.
3. Tap **A** or **D** to pause and step back or forward a frame. The first indexed step may take a moment while ffprobe reads the timestamps. While paused, **Show frame count** can index the file as well.
4. Use **Ctrl+G** to jump to a timestamp such as `01:23.456`, or **Ctrl+Shift+C** to copy the current timestamp. See the [hotkey reference](hotkeys.md) for the full list.

**Loop** repeats the whole file until you activate a span. **Waveform** shows the first audio track. The app starts at 10% volume by default and can start a file muted if it detects near-full-scale audio or the audio check fails. Use **Unmute** when ready.

Press **Ctrl+K** or choose **Tools → Search commands** to search for actions available in the current player state, such as **Toggle waveform** or **Export span video**. Use the arrow keys and **Enter** to run a result, or **Esc** to close the menu. The list shows each command’s assigned shortcut where available.

PocketPlayer restores the main window and playlist layout on launch. It saves window positions and the playlist’s hidden, docked, or detached state in `%LOCALAPPDATA%\PocketPlayer\window-layout.json` when you close the player. It opens in a regular window or maximized, depending on its last windowed state. The layout file stores no media paths or playback positions.

### Compact player

Press **Ctrl+M** or choose **Tools → Compact player** to keep a smaller, always-on-top window with play, pause, and seek. Choose **Restore player** or press **Ctrl+M** again to return to your previous window and docked playlist layout. Closing while compact saves the regular layout for the next launch.

### Play files from a folder

Choose **Playlist**, then **Open folder**. PocketPlayer lists supported audio and video files from that folder in filename order. Double-click an entry, press Enter on it, or select it and choose **Play** to start. Hover over a video in the list for a thumbnail.

**Previous** and **Next** move between files. **Play/Pause** controls playback, and **Stop** pauses and returns to the start of the file or active span.

**Autoplay** starts off in each player window. Turn it on before choosing a folder to play the first file automatically. With Autoplay on, playback advances when the current file ends and stops after the last entry. Whole-file and span loops take priority. Use **Playlist** to show or hide the sidebar. **Detach** moves the same playlist into a separate window. Choose **Attach** or close that window to return it to the player.

### Zoom and snapshots

Hover over the picture, press **Z**, and scroll to zoom around the pointer. Hold the left mouse button and drag the zoomed picture to pan. Press **Z** again to reset the view.

**Snapshot** saves the full source frame as a PNG. **Save zoomed area** saves the visible crop at source resolution when the picture is zoomed. If the playback controls obscure the picture, **H** hides or restores them. **Hide paused video** covers the paused picture while keeping controls available.

## Mark, loop, and export a span

1. Pause or seek to the first frame and press **1**. Move to the first frame you want to exclude and press **2**. Enter a label and press **Enter** to save. For a single point, use the backtick key. You can also create, edit, delete, and jump to entries in **Annotations**. The editor uses seconds.
2. Left-click a marker or span on the annotation lane to jump to it. Right-click a span to activate and loop it. **Focus span** fits the seek bar and waveform to that range. Press **S** to return to its start.
3. Step with **A** or **D** to inspect the active span. The status bar can show the current frame within the span and the span's total. At either boundary, the first press stops at the edge. Press the same key again to step out of the loop.
4. To adjust a boundary, position the playhead and select **Edit span → Set start here** or **Set end here**. Playback and exports stop before the end frame.
5. Select **Tools → Export span** and choose **Video** (MP4), **Contact sheet** (PNG), or **PNG sequence** (ZIP with numbered frames and timestamps). When zoomed, choose a zoomed export to capture the visible crop. **Show in Explorer** selects the last exported file.

### Upscale a video or span

In **Tools**, choose **Export span** with a saved span active or **Export video** to process the whole clip. **Fast resize** uses Lanczos in FFmpeg. **AI upscale** adds a Real-ESRGAN model picker. The **zoomed area** options process the visible crop.

Both modes offer **1080p**, **2×**, and **4×** output. The 1080p option fits a 1920 × 1080 landscape frame or a 1080 × 1920 portrait frame while keeping its aspect ratio. Use **Light sharpening** for a mild edge boost after resizing. It's off by default.

**General footage** runs the Real-ESRGAN 4× model and resizes to the chosen output. **Animation** uses the faster animation model at 2× or 4×. For AI export, extract the full [Real-ESRGAN Windows ZIP](https://github.com/xinntao/Real-ESRGAN/releases/download/v0.2.5.0/realesrgan-ncnn-vulkan-20220424-windows.zip) and select `realesrgan-ncnn-vulkan.exe` when prompted. PocketPlayer saves the selection as `realEsrganPath` in the `settings.json` beside `PocketPlayer.exe`. The value can be an absolute path or a path relative to the player, and supports Windows environment variables such as `%USERPROFILE%`. AI also needs FFprobe and uses temporary disk space for PNG frames. It exports at a constant frame rate based on the source's average rate.

The MP4 includes the first audio track when present. Follow progress in the status bar or choose **Cancel export** to stop. Start with a short span when comparing models.

### Browse nearby frames

Choose **Tools → Frame strip** or search for **Frame strip** with **Ctrl+K**. PocketPlayer pauses and shows up to seven neighbouring frames. Click a thumbnail to return to that frame in the main player. The first opening may take a moment while FFprobe reads the source timestamps.

### Compare an upscale with the original

Pause the original on a frame you want to inspect. Press **Ctrl+Shift+U** or choose **Tools → Compare upscale**, then select the exported video. PocketPlayer reads the start time and crop from new PocketPlayer exports. For older or external exports, enter where the export starts in the original. If the file was exported from a zoomed crop, match that crop in the player before comparing.

Press **A** or **D** to step both versions together, or click **Previous** or **Next**. The first step may take a moment while FFprobe reads the source timestamps. Press **C** to switch versions at the current frame. Stepping and switching preserve the zoom and pan. The view starts from the player’s zoomed area where it overlaps the export. Scroll to zoom, drag to pan, and use **Fit** to see the full comparison area. AI exports from variable-frame-rate footage may show a neighbouring frame because the export is resampled to a constant rate.

Choose **Use this frame** to save a PNG of the selected version or just the part visible at the current zoom. **Read text in visible crop** opens OCR with those pixels already loaded. Choose a language and select **Read text**. **Jump main player here** closes the comparison and seeks the original video to the selected frame’s timestamp.

### Listen to a quiet part

Mark the conversation as a span, leaving loud music outside its boundaries.
Right-click the span on the timeline, then select **Listen to span**. Adjust
**Boost**, **Bass**, and **Speech clarity**, then choose **Apply and listen**.
The preview uses the first audio track. A limiter controls peaks, and
**Playback volume** adjusts the listening level independently. Choose **Export WAV**
to save the selected span with the current boost, EQ, and limiter. The playback
volume only affects listening. The source file stays untouched.

### Transcribe or translate a span

1. Download a Windows x64 CPU build from the [whisper.cpp releases](https://github.com/ggml-org/whisper.cpp/releases) and extract the whole ZIP so the executable and its DLLs stay together. Download the multilingual [ggml-small.bin model](https://huggingface.co/ggerganov/whisper.cpp/blob/main/ggml-small.bin).
2. In **Listen to span**, choose **Whisper setup** and select `whisper-cli.exe` and the model. PocketPlayer remembers both paths for your Windows account.
3. Set the audio sliders, then choose **Transcribe** to keep the original language or **Translate to English** for English text. Select the result to copy it. **Stop** cancels the current job.
4. Click a timestamped line to jump the paused video to its start and hear that line with the applied audio settings. Tick **Loop this line** to repeat it, then use **Stop** to end playback.

Whisper runs locally on the CPU. It uses the selected span and current boost, EQ,
and limiter settings. PocketPlayer detects the spoken language automatically.
If a very short clip is misidentified, try including a little more dialogue.
The speech tools use temporary audio and do not create a WAV export.

### Read text in a span

1. Activate a saved span and pause on a frame that shows the writing. Select **Read text in span**.
2. Choose **Lower left**, **Lower right**, or **Upper right**, or drag a box around the writing on the clean frame preview.
3. Choose **Read text**. PocketPlayer samples up to eight frames across the span. The **Results** tab pairs each reading with its sample time and source crop, ordered by recognition confidence. Select the text to copy it. **Cancel scan** stops the current job.

#### OCR setup

Install [Tesseract for Windows](https://tesseract-ocr.github.io/tessdoc/Downloads) with English language data. PocketPlayer can find the standard `Program Files\Tesseract-OCR` installation or a copy on your `PATH`. A portable copy can sit in the `ocr` folder beside PocketPlayer, with its DLLs and `tessdata` folder. Run `tesseract --list-langs` to see the available language codes if Tesseract is on your `PATH`.

The default language is `eng`. To read Italian, install `ita.traineddata` in Tesseract's `tessdata` directory, then enter `ita` or `eng+ita`. OCR runs locally. Compare unclear readings against their crops.

### Analyse a whole video for faces

Open a local video, choose **Analyse faces**, and click **Scan video**. The
overlay shows scanned time, the current step, time on that step, and an ETA
after three batches. Set **Confidence threshold** before scanning. The default
is 0.90. Try 0.75 for a more sensitive scan or 0.60 if angled faces are still
being missed. Lower settings may flag more objects that are not faces. This
setting applies to both whole-video and span scans. Run the scan again after
changing it.

Use **Hide** to move it out of the way and click
**Analyse faces** to bring it back. Cancelling a rescan keeps earlier results.

Orange spans appear below the manual annotation lane. Click one or use
**First detection**, **Previous**, and **Next** to jump to a flagged sample.
Use **Show face detections lane** to toggle visibility. Face boxes appear on the video during playback after a scan. Turn off **Show face boxes during playback** to hide the whole-video boxes. The boxes use cached samples and update at the scan’s sampling rate. Analysis samples about
ten frames per second, so brief appearances can be missed and the boundaries
are approximate. Results stay with the open video until you open another file.
Right-click a detection and choose **Copy to manual spans** to save it as a
regular annotation.

### Find this face

Open **Analyse faces** and select **Find this face** to use the current frame,
or **Use a photo** to open a reference image. Pick the face thumbnail to
search for. PocketPlayer looks for likely matches in the currently open
video and shows the best hits with timestamps and similarity scores. Select a
hit and choose **Jump to match**. Use **Face matches** to reopen the list.

The purple face-match lane marks each matching sample in short runs. More
than ten consecutive matching samples form one span. Click a marker or span
to jump to its start. Use **Show face matches lane** to hide or show it.

The search runs locally using YuNet and OpenCV's SFace ONNX model
(`face_recognition_sface_2021dec.onnx`). Put it beside the YuNet model or the
executable, or select it when prompted. The rankings can include lookalikes
or miss obscured faces. Search results clear when you open another file.

### Detect faces in a span

Right-click a saved span, then select **Detect faces**. PocketPlayer uses the YuNet ONNX model selected in the picker or configured as `faceModelPath` in `settings.json`. The scan runs locally. Use **A** and **D** to inspect detection boxes and the status bar to see the scan result. Boxes stay in memory until you leave the span.

After scanning, open **Face results** and select a timestamp to pause at the first flagged frame of that run. **Save detections as spans** adds those runs to the annotation lane and saves them with the video. Consecutive positive detections form one run. Long spans may be sampled, so their timestamps reflect the first flagged sample rather than the exact moment a face appeared.

## Download a video or audio link

- **One item.** Click **Open link → Download & Open**, paste a copied URL with **Ctrl+V** from the main player, or drop a supported link onto it. Choose the destination folder. PocketPlayer downloads and opens the finished MKV. Use **Cancel download** in the status bar to stop it.
- **Several items.** Click **Open link → Download queue** or press **Ctrl+Shift+V**. Paste one URL per line and choose one destination for the batch. Downloads run one at a time while you keep watching. Select an item to cancel, retry, or open its finished file. Closing the queue window hides it. Quitting cancels active work and clears the queue. Completed files stay on disk.

The picker starts in the Windows Videos folder under `PocketPlayer`, usually `%USERPROFILE%\Videos\PocketPlayer`. Video downloads use the best available format at or below 1080p. If no eligible video format is available, yt-dlp can download an audio-only format when offered. Download & Open accepts HTTP and HTTPS links resolved by [yt-dlp](https://github.com/yt-dlp/yt-dlp/blob/master/supportedsites.md). If a page resolves as a collection, PocketPlayer tries its first item. Use **Watch Live** for live links.

## Watch, record, or save a live replay

1. Click **Open link**, paste a stream page or an HTTP(S) HLS (`.m3u8`) or DASH (`.mpd`) URL, and select **Watch Live**. The viewer starts muted. Site pages depend on the playable formats yt-dlp can resolve.
2. Click **Record** and choose where to save the MKV. **Stop recording** finishes the file. **Open recording** opens it in the main player.
3. To catch something after it happens, turn on **Enable replay buffer**. Click **Save last 30 seconds** after it has buffered footage and choose where to save the MKV. The clip uses completed segments, so its length is approximate and can be shorter during warm-up.

Playback, recording, and replay buffering use separate connections. Muting the viewer leaves the recorded audio intact. The replay buffer is off by default and clears its temporary footage when you turn it off or close the live viewer. Saved clips remain in the folder you chose.

## Where files go

| Item | Default location |
| --- | --- |
| Annotations for `clip.mp4` | `PocketPlayer\clip.mp4\annotations.json`, beside the source video |
| PNG snapshots | `PocketPlayer\clip.mp4\snapshots\` |
| Span exports | `PocketPlayer\clip.mp4\exports\<start>--<end>\` |
| Downloads, recordings, and saved replays | Windows Videos folder under `PocketPlayer` |
| Waveform cache | `%LOCALAPPDATA%\PocketPlayer\Waveforms` |

Save dialogs let you choose a different location for exported media. PocketPlayer can read older `annotations\clip.mp4.annotations.json` sidecars when the new one is absent. Saving writes the new sidecar and keeps the legacy file.

## Settings and common issues

- Edit `settings.json` beside the executable and restart PocketPlayer. `startupVolumePercent` sets the startup volume and `fullscreenFadeDelaySeconds` sets the fullscreen controls delay. Set the delay to `0` to disable fullscreen fading.
- If indexed stepping fails, check that ffprobe is installed. Set `useFrameTimestampLookup` to `false` and adjust `fallbackFrameRate` to use interval-based steps. Variable-frame-rate files can repeat or skip frames in that mode.
- If Explorer drag-and-drop fails, run PocketPlayer without elevation or use **Ctrl+O**.
- If a site link fails, check that yt-dlp is current. Try the individual media URL instead of the collection page. Some streams need authentication or a format the viewer cannot resolve.
