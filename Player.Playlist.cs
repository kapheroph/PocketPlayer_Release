using System.Windows;

namespace PocketPlayer;

public partial class Player
{
    private FolderPlaylistPanel playlistPanel;
    private Window detachedPlaylist;

    private void ShowPlaylistClick(object sender, RoutedEventArgs e) => OpenPlaylist(toggle: true);

    private async void OpenMediaFolderClick(object sender, RoutedEventArgs e)
    {
        OpenPlaylist(toggle: false);
        if (!closing && playlistPanel != null)
            await playlistPanel.ChooseFolderAsync();
    }

    private void OpenPlaylist(bool toggle)
    {
        if (closing)
            return;

        if (compact)
            ToggleCompact();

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

        bool hide = toggle && PlaylistDock.Visibility == Visibility.Visible;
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
        UseNativeCaption(window);
        window.Loaded += (_, _) => RestorePlacement(window, playlistPlacement);
        window.PreviewKeyDown += HandlePlayerToolKey;
        window.Closing += (_, _) => playlistPlacement = CapturePlacement(window) ?? playlistPlacement;
        window.Closed += (_, _) =>
        {
            playlistPanel.CancelPreview();
            window.Content = null;
            detachedPlaylist = null;
            if (!closing)
            {
                playlistPanel.SetDetached(false);
                PlaylistDock.Content = playlistPanel;
                if (compact)
                    dockedBeforeCompact = true;
                else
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
