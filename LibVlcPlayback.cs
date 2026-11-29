using System;
using System.Threading.Tasks;
using System.Windows;
using LibVLCSharp.Shared;
using LibVLCSharp.WPF;

namespace PocketPlayer;

internal enum PlaybackNotice { None, Ready, Ended, Error }

// Playback commands are serialized on the UI thread. On close, the UI stops
// issuing commands while the native stop runs on a worker.
public sealed class LibVlcPlayback : VideoView
{
    private readonly LibVLC engine = new();
    private MediaPlayer player;
    private Media media;
    private string sourcePath;
    private Uri streamUri;
    private string streamUserAgent;
    private string streamReferrer;
    private bool disposed;
    private bool stoppedForClose;
    private bool attempted;
    private bool ready;
    private bool ended;
    private bool failed;
    private long restartPosition;
    private long? spanStart;
    private long? spanEnd;
    private long inputStart;
    private bool pauseWhenReady;
    private double volume = 0.1;
    private bool muted;

    internal bool HasVideo => player?.VoutCount > 0;
    internal bool TryGetVideoSize(out uint width, out uint height)
    {
        width = height = 0;
        return HasVideo && player.Size(0, ref width, ref height) && width > 0 && height > 0;
    }

    internal void SetCrop(string geometry)
    {
        if (player != null)
            player.CropGeometry = geometry;
    }

    internal Duration NaturalDuration => player?.Length is long length && length > 0
        ? new Duration(TimeSpan.FromMilliseconds(length)) : Duration.Automatic;

    internal TimeSpan Position
    {
        get => TimeSpan.FromMilliseconds(ended ? restartPosition : Math.Max(0, player?.Time ?? 0));
        set
        {
            if (player == null)
                return;

            long milliseconds = (long)value.TotalMilliseconds;
            if (ended)
                restartPosition = milliseconds;
            else if (player.IsSeekable)
                player.Time = milliseconds;
        }
    }

    internal double Volume
    {
        get => volume;
        set
        {
            volume = value;
            if (player != null)
                player.Volume = (int)Math.Round(value * 100);
        }
    }

    internal bool IsMuted
    {
        get => muted;
        set
        {
            muted = value;
            if (player != null)
                player.Mute = value;
        }
    }

    internal void Open(string path)
    {
        if (player == null)
        {
            player = new MediaPlayer(engine);
            MediaPlayer = player;
        }
        sourcePath = path;
    }

    internal void OpenStream(Uri uri, string userAgent, string referrer)
    {
        Open(uri.AbsoluteUri);
        streamUri = uri;
        streamUserAgent = userAgent;
        streamReferrer = referrer;
    }

    internal void ChangeSpan(long start, long? end, bool play)
    {
        if (sourcePath == null || failed)
            return;

        player.Stop();
        attempted = ended = false;
        restartPosition = 0;
        spanStart = end.HasValue ? start : null;
        spanEnd = end;
        inputStart = start;
        Play();
        if (!play)
            Pause();
    }

    internal void Play()
    {
        if (player == null || sourcePath == null || failed)
            return;

        pauseWhenReady = false;
        if (attempted && !ended)
        {
            player.SetPause(false);
            return;
        }

        if (ended)
            player.Stop();
        ended = false;
        attempted = true;
        ready = false;
        // Apply protection at input startup, before audio output exists.
        media?.Dispose();
        media = streamUri == null ? new Media(engine, sourcePath, FromType.FromPath) : new Media(engine, streamUri);
        if (!string.IsNullOrEmpty(streamUserAgent))
            media.AddOption(":http-user-agent=" + streamUserAgent);
        if (!string.IsNullOrEmpty(streamReferrer))
            media.AddOption(":http-referrer=" + streamReferrer);
        long start = spanStart ?? inputStart;
        if (start > 0)
            media.AddOption(FormattableString.Invariant($":start-time={start / 1000m:0.000}"));
        if (spanEnd is long end)
        {
            media.AddOption(FormattableString.Invariant($":stop-time={end / 1000m:0.000}"));
            media.AddOption(":input-repeat=2147483647");
        }
        inputStart = 0;
        if (muted)
            media.AddOption(":start-muted");
        player.Volume = (int)Math.Round(volume * 100);
        player.Mute = muted;
        failed = !player.Play(media);
    }

    internal void Pause()
    {
        if (attempted && !ended && !failed)
        {
            pauseWhenReady = !ready;
            if (ready)
                player.SetPause(true);
        }
    }

    internal PlaybackNotice Poll()
    {
        if (player == null || !attempted)
            return PlaybackNotice.None;

        var state = player.State;
        if (failed || state == VLCState.Error)
        {
            attempted = false;
            failed = true;
            return PlaybackNotice.Error;
        }
        if (state == VLCState.Ended && !ended)
        {
            ended = true;
            restartPosition = 0;
            return PlaybackNotice.Ended;
        }
        if (!ready && (state == VLCState.Playing || state == VLCState.Paused) && (streamUri != null || player.Length > 0))
        {
            ready = true;
            player.Volume = (int)Math.Round(volume * 100);
            player.Mute = muted;
            if (restartPosition > 0 && player.IsSeekable)
                player.Time = restartPosition;
            restartPosition = 0;
            if (pauseWhenReady)
            {
                pauseWhenReady = false;
                player.SetPause(true);
            }
            return PlaybackNotice.Ready;
        }
        return PlaybackNotice.None;
    }

    internal async Task StopForCloseAsync()
    {
        var activePlayer = player;
        if (activePlayer != null && media != null)
            await Task.Run(activePlayer.Stop);

        stoppedForClose = true;
    }

    internal void StopCurrent()
    {
        if (player != null && media != null)
        {
            if (!stoppedForClose)
                player.Stop();
            player.Media = null;
        }
        media?.Dispose();
        media = null;
        sourcePath = null;
        streamUri = null;
        streamUserAgent = streamReferrer = null;
        spanStart = spanEnd = null;
        inputStart = 0;
        pauseWhenReady = false;
        ready = attempted = ended = failed = false;
        restartPosition = 0;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposed)
            return;

        disposed = true;
        if (disposing)
        {
            StopCurrent();
            MediaPlayer = null;
            player?.Dispose();
            player = null;
        }

        try
        {
            base.Dispose(disposing);
        }
        finally
        {
            if (disposing)
                engine.Dispose();
        }
    }
}
