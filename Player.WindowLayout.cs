using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;

namespace PocketPlayer;

public partial class Player
{
    private enum PlaylistLayout { Hidden, Docked, Detached }

    private sealed record WindowPlacement(int Left, int Top, int Right, int Bottom, bool Maximized)
    {
        public bool HasValidBounds() => (long)Right - Left is > 0 and <= 100_000 &&
                                        (long)Bottom - Top is > 0 and <= 100_000;
    }

    private sealed record WindowLayout(WindowPlacement Player, PlaylistLayout Playlist, WindowPlacement PlaylistWindow);

    private static string WindowLayoutPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PocketPlayer", "window-layout.json");

    private WindowPlacement windowedPlacement;
    private WindowPlacement playlistPlacement;

    private void RestoreWindowLayout(object sender, RoutedEventArgs e)
    {
        Loaded -= RestoreWindowLayout;
        try
        {
            ApplyWindowLayout(JsonSerializer.Deserialize<WindowLayout>(File.ReadAllText(WindowLayoutPath)));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
        }
    }

    private void ApplyWindowLayout(WindowLayout layout)
    {
        if (layout == null)
            return;

        RestorePlacement(this, layout.Player);
        playlistPlacement = layout.PlaylistWindow;
        if (layout.Playlist is PlaylistLayout.Docked or PlaylistLayout.Detached)
            OpenPlaylist(toggle: false);
        if (layout.Playlist == PlaylistLayout.Detached)
            TogglePlaylistDock();
    }

    private WindowLayout CaptureWindowLayout()
    {
        var placement = compact ? placementBeforeCompact : fullscreen ? windowedPlacement : CapturePlacement(this);
        if (placement == null)
            return null;

        var mode = detachedPlaylist != null ? PlaylistLayout.Detached
            : (compact ? dockedBeforeCompact : PlaylistDock.Visibility == Visibility.Visible)
                ? PlaylistLayout.Docked : PlaylistLayout.Hidden;
        var detached = detachedPlaylist == null ? playlistPlacement : CapturePlacement(detachedPlaylist) ?? playlistPlacement;
        return new WindowLayout(placement, mode, detached);
    }

    private void SaveWindowLayout(string path)
    {
        var layout = CaptureWindowLayout();
        if (layout == null)
            return;

        string temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(layout));
            File.Move(temporaryPath, path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temporaryPath); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
        }
    }

    private const int ShowNormal = 1;
    private const int ShowMaximized = 3;
    private const int RestoreToMaximized = 2;

    private static WindowPlacement CapturePlacement(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        var placement = new NativeWindowPlacement { Length = Marshal.SizeOf<NativeWindowPlacement>() };
        if (hwnd == IntPtr.Zero || !GetWindowPlacement(hwnd, ref placement))
            return null;

        return new WindowPlacement(placement.Left, placement.Top, placement.Right, placement.Bottom,
            placement.ShowCommand == ShowMaximized ||
            (window.WindowState == WindowState.Minimized && (placement.Flags & RestoreToMaximized) != 0));
    }

    private static void RestorePlacement(Window window, WindowPlacement saved)
    {
        if (saved?.HasValidBounds() != true)
            return;

        var hwnd = new WindowInteropHelper(window).Handle;
        var placement = new NativeWindowPlacement { Length = Marshal.SizeOf<NativeWindowPlacement>() };
        if (hwnd == IntPtr.Zero || !GetWindowPlacement(hwnd, ref placement))
            return;

        placement.Flags = 0;
        placement.ShowCommand = saved.Maximized ? ShowMaximized : ShowNormal;
        placement.Left = saved.Left;
        placement.Top = saved.Top;
        placement.Right = saved.Right;
        placement.Bottom = saved.Bottom;
        // Keep the native workspace coordinates paired. Windows adjusts placements on removed monitors.
        SetWindowPlacement(hwnd, ref placement);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeWindowPlacement
    {
        public int Length, Flags, ShowCommand;
        public int MinX, MinY, MaxX, MaxY;
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowPlacement(IntPtr hwnd, ref NativeWindowPlacement placement);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPlacement(IntPtr hwnd, ref NativeWindowPlacement placement);
}
