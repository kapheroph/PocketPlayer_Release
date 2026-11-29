using System.Windows;

namespace PocketPlayer;

public partial class Player
{
    private bool compact;
    private bool dockedBeforeCompact;
    private bool topmostBeforeCompact;
    private double widthBeforeCompact;
    private double heightBeforeCompact;
    private WindowPlacement placementBeforeCompact;
    private WindowPlacement compactPlacement;

    private void ToggleCompactClick(object sender, RoutedEventArgs e) => ToggleCompact();

    private void ToggleCompact()
    {
        if (fullscreen)
            ToggleFullscreen();

        if (!compact)
        {
            placementBeforeCompact = CapturePlacement(this);
            topmostBeforeCompact = Topmost;
            widthBeforeCompact = MinWidth;
            heightBeforeCompact = MinHeight;
            dockedBeforeCompact = PlaylistDock.Visibility == Visibility.Visible;
            playlistPanel?.CancelPreview();
            PlaylistDock.Visibility = Visibility.Collapsed;
            compact = true;
            MinWidth = 300;
            MinHeight = 180;
            WindowState = WindowState.Normal;
            Topmost = true;
            if (compactPlacement != null)
                RestorePlacement(this, compactPlacement with { Maximized = false });
            else
            {
                Width = 420;
                Height = 290;
            }
        }
        else
        {
            compactPlacement = CapturePlacement(this);
            compact = false;
            Topmost = topmostBeforeCompact;
            MinWidth = widthBeforeCompact;
            MinHeight = heightBeforeCompact;
            RestorePlacement(this, placementBeforeCompact);
            PlaylistDock.Visibility = dockedBeforeCompact && detachedPlaylist == null
                ? Visibility.Visible : Visibility.Collapsed;
        }

        CompactTransport.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        ReviewControls.Visibility = FullTransport.Visibility = FullStatus.Visibility = FullAnalysis.Visibility =
            compact ? Visibility.Collapsed : Visibility.Visible;
        HideSeekPreview();
        ShowBar();
        VideoOverlay.Focus();
    }
}
