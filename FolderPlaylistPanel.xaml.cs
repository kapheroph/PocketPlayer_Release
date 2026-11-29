using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace PocketPlayer;

internal sealed partial class FolderPlaylistPanel : UserControl
{
    private sealed record Entry(string FilePath)
    {
        public string Name => Path.GetFileName(FilePath);
    }

    private static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".m4v", ".mov", ".wmv", ".avi", ".mkv", ".webm", ".mpg", ".mpeg", ".ts", ".m2ts",
        ".3gp", ".flv", ".ogv", ".vob", ".mp3", ".m4a", ".aac", ".flac", ".wav", ".ogg", ".opus", ".wma", ".aiff"
    };

    private readonly Action<string> openMedia;
    private readonly Action toggleDock;
    private readonly Action togglePlayback;
    private readonly Action stopPlayback;
    private CancellationTokenSource previewCancellation;
    private ToolTip previewTip;
    private Entry[] entries = [];
    private string folder;
    private string currentPath;
    private int currentIndex = -1;
    private bool playbackReady;
    private bool playing;
    private bool closed;
    private string FileCount => entries.Length == 1 ? "1 file" : $"{entries.Length} files";

    internal FolderPlaylistPanel(Action<string> openMedia, Action toggleDock, Action togglePlayback, Action stopPlayback)
    {
        this.openMedia = openMedia;
        this.toggleDock = toggleDock;
        this.togglePlayback = togglePlayback;
        this.stopPlayback = stopPlayback;
        InitializeComponent();
        ToolbarIcons.Set(PreviousButton, ToolbarIcons.SkipBack, "Previous file");
        ToolbarIcons.Set(NextButton, ToolbarIcons.SkipForward, "Next file");
        ToolbarIcons.Set(StopButton, ToolbarIcons.Square, "Stop", "Stop and return to the start");
        RefreshTransport();
    }

    internal void SetDetached(bool detached) => DockButton.Content = detached ? "Attach" : "Detach";

    internal void Stop()
    {
        closed = true;
        CancelPreview();
    }

    private void DockClick(object sender, RoutedEventArgs e) => toggleDock();

    private int NavigationIndex => currentIndex >= 0 ? currentIndex : Items.SelectedIndex;

    private void PreviousClick(object sender, RoutedEventArgs e) => PlayNearby(-1);
    private void NextClick(object sender, RoutedEventArgs e) => PlayNearby(1);
    private void StopClick(object sender, RoutedEventArgs e) => stopPlayback();

    private void PlaybackClick(object sender, RoutedEventArgs e)
    {
        if (playbackReady && (playing || Items.SelectedIndex < 0 || Items.SelectedIndex == currentIndex))
            togglePlayback();
        else if (Items.SelectedItem is Entry entry)
            PlayEntry(entry);
    }

    private void SelectionChanged(object sender, SelectionChangedEventArgs e) => RefreshTransport();

    internal void SetPlaybackState(bool ready, bool isPlaying)
    {
        playbackReady = ready;
        playing = isPlaying;
        RefreshTransport();
    }

    private void RefreshTransport()
    {
        int index = NavigationIndex;
        PreviousButton.IsEnabled = index > 0;
        NextButton.IsEnabled = index >= 0 && index + 1 < entries.Length;
        bool canPause = playbackReady && playing;
        ToolbarIcons.Set(PlaybackButton, canPause ? ToolbarIcons.Pause : ToolbarIcons.Play,
            canPause ? "Pause" : "Play");
        PlaybackButton.IsEnabled = playbackReady || Items.SelectedItem is Entry;
        StopButton.IsEnabled = playbackReady;
    }

    private void PlayDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left &&
            ItemsControl.ContainerFromElement(Items, e.OriginalSource as DependencyObject) is ListBoxItem row &&
            row.Content is Entry entry)
            PlayEntry(entry);
    }

    private void PlaylistKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Items.SelectedItem is not Entry entry)
            return;

        PlayEntry(entry);
        e.Handled = true;
    }

    private async void OpenFolderClick(object sender, RoutedEventArgs e) => await ChooseFolderAsync();

    internal async Task ChooseFolderAsync()
    {
        if (closed || !ChooseFolder.IsEnabled)
            return;

        var picker = new OpenFolderDialog { Title = "Open a folder as a playlist", InitialDirectory = folder ?? "" };
        if (picker.ShowDialog(Window.GetWindow(this)) != true)
            return;

        string selected = picker.FolderName;
        ChooseFolder.IsEnabled = false;
        Feedback.Text = "Reading folder…";
        try
        {
            var files = await Task.Run(() => ReadFolder(selected));
            if (!closed)
                LoadFolder(selected, files);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (!closed)
                Feedback.Text = $"Could not read the folder. {error.Message}";
        }
        finally
        {
            if (!closed)
                ChooseFolder.IsEnabled = true;
        }
    }

    private void LoadFolder(string selected, Entry[] files)
    {
        folder = selected;
        entries = files;
        CancelPreview();
        Items.ItemsSource = entries;
        FolderLabel.Text = folder;
        FolderLabel.ToolTip = folder;
        SetCurrentFile(currentPath);
        Feedback.Text = entries.Length == 0 ? "No supported media files in this folder." : FileCount;
        if (entries.Length == 0)
            return;

        if (currentIndex < 0)
            Items.SelectedIndex = 0;
        if (Autoplay.IsChecked == true)
            PlayEntry(entries[0]);
    }

    private static Entry[] ReadFolder(string path) => Directory.EnumerateFiles(path)
        .Where(file => MediaExtensions.Contains(Path.GetExtension(file)))
        .Select(file => new Entry(file))
        .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
        .ThenBy(entry => entry.Name, StringComparer.Ordinal)
        .ToArray();

    internal void SetCurrentFile(string path)
    {
        currentPath = path;
        currentIndex = Array.FindIndex(entries, entry => string.Equals(entry.FilePath, path, StringComparison.OrdinalIgnoreCase));
        if (currentIndex < 0)
        {
            Current.Text = "";
            Current.ToolTip = null;
            RefreshTransport();
            return;
        }

        var entry = entries[currentIndex];
        Current.Text = $"Current file · {entry.Name}";
        Current.ToolTip = entry.Name;
        Items.SelectedIndex = currentIndex;
        Items.ScrollIntoView(entry);
        RefreshTransport();
    }

    internal bool TryAutoAdvance() => Autoplay.IsChecked == true && currentIndex >= 0 && PlayNearby(1);

    private bool PlayNearby(int direction)
    {
        for (int index = NavigationIndex + direction; index >= 0 && index < entries.Length; index += direction)
        {
            if (PlayEntry(entries[index]))
                return true;
        }

        return false;
    }

    private bool PlayEntry(Entry entry)
    {
        if (!File.Exists(entry.FilePath))
        {
            Feedback.Text = $"File is no longer available. {entry.Name}";
            return false;
        }

        Feedback.Text = FileCount;
        CancelPreview();
        openMedia(entry.FilePath);
        return true;
    }

    internal void CancelPreview()
    {
        var tip = previewTip;
        previewTip = null;
        previewCancellation?.Cancel();
        previewCancellation = null;
        if (tip != null)
            tip.IsOpen = false;
    }

    private async void PreviewOpened(object sender, RoutedEventArgs e)
    {
        if (closed || sender is not ToolTip tip || tip.PlacementTarget is not FrameworkElement { DataContext: Entry entry })
            return;

        CancelPreview();
        var title = new TextBlock { Text = entry.Name, TextWrapping = TextWrapping.Wrap, MaxWidth = 230 };
        var status = new TextBlock { Text = "Loading preview…", Margin = new Thickness(0, 4, 0, 0) };
        var content = new StackPanel();
        content.Children.Add(title);
        content.Children.Add(status);
        tip.Content = content;

        using var request = new CancellationTokenSource();
        previewTip = tip;
        previewCancellation = request;
        var token = request.Token;
        try
        {
            byte[] bytes = await Task.Run(() => ReadThumbnailAsync(entry.FilePath, token), token);
            token.ThrowIfCancellationRequested();
            using var stream = new MemoryStream(bytes);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            content.Children.Remove(status);
            content.Children.Add(new Image { Source = bitmap, Margin = new Thickness(0, 6, 0, 0) });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or Win32Exception or UnauthorizedAccessException or
            OperationCanceledException or NotSupportedException or FormatException)
        {
            if (!token.IsCancellationRequested)
                status.Text = "Preview unavailable";
        }
        finally
        {
            if (previewCancellation == request)
                previewCancellation = null;
        }
    }

    private void PreviewClosed(object sender, RoutedEventArgs e)
    {
        if (sender == previewTip)
            CancelPreview();
    }

    private static async Task<byte[]> ReadThumbnailAsync(string path, CancellationToken token)
    {
        try { return await Ffmpeg.ReadPreviewAsync(path, 1, token).ConfigureAwait(false); }
        catch (IOException) { return await Ffmpeg.ReadPreviewAsync(path, 0, token).ConfigureAwait(false); }
    }
}
