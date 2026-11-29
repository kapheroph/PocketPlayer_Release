using System.Windows;

namespace PocketPlayer;

public partial class Player
{
    private FolderPlaylistPanel playlistPanel;
    private Window detachedPlaylist;

    private void ShowPlaylistClick(object sender, RoutedEventArgs e)
    {
        if (closing)
            return;

        if (detachedPlaylist != null)
        {
            if (detachedPlaylist.WindowState == WindowState.Minimized)
                detachedPlaylist.WindowState = WindowState.Normal;
            detachedPlaylist.Activate();
            return;
        }

        if (playlistPanel == null)
        {
            playlistPanel = new FolderPlaylistPanel(Open, TogglePlaylistDock, TogglePlaying, StopPlaylistPlayback);
            playlistPanel.Resources.MergedDictionaries.Add(VideoOverlay.Resources);
            playlistPanel.SetCurrentFile(mediaPath);
            playlistPanel.SetPlaybackState(ready, playing);
            PlaylistDock.Content = playlistPanel;
        }

        bool hide = PlaylistDock.Visibility == Visibility.Visible;
        PlaylistDock.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;
        if (hide)
        {
            playlistPanel.CancelPreview();
            VideoOverlay.Focus();
        }
    }

    private void TogglePlaylistDock()
    {
        if (detachedPlaylist != null)
        {
            detachedPlaylist.Close();
            return;
        }

        playlistPanel.CancelPreview();
        PlaylistDock.Content = null;
        PlaylistDock.Visibility = Visibility.Collapsed;
        playlistPanel.SetDetached(true);
        var window = new Window
        {
            Owner = this, Title = "Playlist", Content = playlistPanel, Background = playlistPanel.Background,
            Width = 420, Height = 440, MinWidth = 270, MinHeight = 240,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false
        };
        detachedPlaylist = window;
        window.Closed += (_, _) =>
        {
            playlistPanel.CancelPreview();
            window.Content = null;
            detachedPlaylist = null;
            if (!closing)
            {
                playlistPanel.SetDetached(false);
                PlaylistDock.Content = playlistPanel;
                PlaylistDock.Visibility = Visibility.Visible;
            }
        };
        window.Show();
    }

    private void ClosePlaylist()
    {
        playlistPanel?.Stop();
        detachedPlaylist?.Close();
    }

    private void StopPlaylistPlayback()
    {
        if (!ready)
            return;

        if (loopSpan != null && spanDecode == null)
            JumpToSpanStart();
        else
        {
            SetPlaying(false);
            if (loopSpan == null)
                Video.Position = System.TimeSpan.Zero;
        }
        ShowBar();
    }
}
