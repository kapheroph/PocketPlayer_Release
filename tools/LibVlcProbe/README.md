# LibVLC codec probe

From the repo root on Windows x64 with the .NET SDK installed:

```powershell
dotnet run --project .\tools\LibVlcProbe\LibVlcProbe.csproj
```

Use **Open** to try the AV1 clip that fails in Pocket Player. Then try an AV1
MP4, an AV1 MKV, and a known-good H.264 MP4. Check that the picture appears,
press **Unmute** to check sound, and use the five-second buttons to check
seeking. Run a second copy to check simultaneous playback. This is a standalone
codec test with a native LibVLC video surface. Pocket Player's own annotation and
scrubbing controls are outside the scope of this probe.
