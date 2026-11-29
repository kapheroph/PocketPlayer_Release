using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace PocketPlayer;

public partial class Player
{
    private CancellationTokenSource linkCancellation;
    private Task linkDownload;
    private DownloadQueueWindow downloadQueue;

    internal static string MediaLink(string input)
    {
        string link = input?.Trim();
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || uri.Host.Length == 0 || uri.UserInfo.Length != 0 ||
            link.Any(ch => char.IsControl(ch) || char.IsWhiteSpace(ch)))
            return null;

        // Keep the original path and query for links with signed parameters.
        return link;
    }

    private void OpenLinkClick(object sender, RoutedEventArgs e)
    {
        var input = new TextBox { MinWidth = 400, Margin = new Thickness(0, 6, 0, 10) };
        var accept = new Button { Content = "Download & Open", IsDefault = true, Padding = new Thickness(8, 4, 8, 4) };
        var watch = new Button { Content = "Watch Live", Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(8, 0, 0, 0) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        actions.Children.Add(accept);
        actions.Children.Add(watch);
        var queue = new Button { Content = "Download queue", Padding = watch.Padding, Margin = watch.Margin };
        actions.Children.Add(queue);
        var content = new StackPanel { Margin = new Thickness(12) };
        content.Children.Add(new Label { Content = "Video or audio link", Target = input });
        content.Children.Add(input);
        content.Children.Add(actions);
        var dialog = new Window
        {
            Owner = this, Title = "Open media link", Content = content, ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.WidthAndHeight, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false
        };
        bool watchLive = false;
        bool showQueue = false;
        ApplyDialogTheme(dialog);
        accept.Click += (_, _) => dialog.DialogResult = true;
        watch.Click += (_, _) =>
        {
            watchLive = true;
            dialog.DialogResult = true;
        };
        queue.Click += (_, _) =>
        {
            showQueue = true;
            dialog.DialogResult = true;
        };
        dialog.Loaded += (_, _) => input.Focus();
        if (dialog.ShowDialog() != true)
            return;
        if (showQueue)
            ShowDownloadQueue(input.Text);
        else if (watchLive)
            OpenLiveStream(input.Text);
        else
            BeginLinkDownload(input.Text);
    }

    private void OpenLiveStream(string input)
    {
        string link = MediaLink(input);
        if (link == null)
        {
            ReportLinkStatus("Enter an HTTP or HTTPS stream link.");
            return;
        }

        SetPlaying(false);
        var viewer = new LiveStreamWindow(link, DefaultMediaFolder()) { Owner = this };
        viewer.ShowDialog();
        if (!closing && viewer.RecordingToOpen != null)
            Open(viewer.RecordingToOpen);
    }

    private static string DefaultMediaFolder()
    {
        string videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos,
            Environment.SpecialFolderOption.DoNotVerify);
        if (string.IsNullOrEmpty(videos))
            videos = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Videos");
        return Path.Combine(videos, "PocketPlayer");
    }

    private void PasteVideoLink()
    {
        try { BeginLinkDownload(Clipboard.GetText()); }
        catch (ExternalException) { ReportLinkStatus("The clipboard is busy. Try pasting again."); }
    }

    private static string DroppedLink(IDataObject data)
    {
        object url = data.GetData("UniformResourceLocatorW", autoConvert: false);
        if (url is string link)
            return link.TrimEnd('\0');
        if (url is MemoryStream stream && stream.Length <= 16384)
            return Encoding.Unicode.GetString(stream.ToArray()).TrimEnd('\0');
        return data.GetData(DataFormats.UnicodeText) as string ?? data.GetData(DataFormats.Text) as string;
    }

    private void MediaDragOver(object sender, DragEventArgs e)
    {
        if (closing)
            return;
        if (e.Data.GetDataPresent(DataFormats.FileDrop, autoConvert: false))
            e.Effects = e.AllowedEffects & DragDropEffects.Copy;
        else
            e.Effects = MediaLink(DroppedLink(e.Data)) != null ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void MediaDrop(object sender, DragEventArgs e)
    {
        if (closing)
            return;

        if (e.Data.GetDataPresent(DataFormats.FileDrop, autoConvert: false))
        {
            e.Handled = true;
            var files = e.Data.GetData(DataFormats.FileDrop, autoConvert: false) as string[];
            string path = files?.FirstOrDefault(File.Exists);
            e.Effects = path == null ? DragDropEffects.None : e.AllowedEffects & DragDropEffects.Copy;
            if (path == null || e.Effects == DragDropEffects.Copy)
                OpenDroppedFile(path);
            return;
        }

        string link = MediaLink(DroppedLink(e.Data));
        if (link == null)
            return;
        e.Handled = true;
        BeginLinkDownload(link);
    }

    private void OpenLinkShortcut(string path)
    {
        try
        {
            if (new FileInfo(path).Length > 16384)
                return;
            string url = File.ReadLines(path).FirstOrDefault(line =>
                line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase));
            BeginLinkDownload(url?[4..]);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ReportLinkStatus("Could not read the dropped link.");
        }
    }

    private void ReportLinkStatus(string text)
    {
        Status.Text = text;
        ShowBar();
    }

    private void BeginLinkDownload(string input)
    {
        if (closing)
            return;
        if (linkCancellation != null)
        {
            ReportLinkStatus("A download is already running.");
            return;
        }

        string link = MediaLink(input);
        if (link == null)
        {
            ReportLinkStatus("Enter an HTTP or HTTPS media link.");
            return;
        }

        string folder = ChooseMediaDownloadFolder(this);
        if (folder == null)
            return;

        SetPlaying(false);
        linkCancellation = new CancellationTokenSource();
        CancelLinkDownload.Visibility = Visibility.Visible;
        CancelLinkDownload.IsEnabled = true;
        ReportLinkStatus("Starting download…");
        linkDownload = DownloadAndOpenAsync(link, folder, linkCancellation);
    }

    internal static string ChooseMediaDownloadFolder(Window owner)
    {
        var folder = new OpenFolderDialog { Title = "Choose a download folder" };
        string defaultFolder = DefaultMediaFolder();
        try
        {
            Directory.CreateDirectory(defaultFolder);
            folder.InitialDirectory = defaultFolder;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            string parent = Path.GetDirectoryName(defaultFolder);
            if (Directory.Exists(parent))
                folder.InitialDirectory = parent;
        }
        return folder.ShowDialog(owner) == true ? folder.FolderName : null;
    }

    private void ShowDownloadQueue(string initialLink = null)
    {
        if (closing)
            return;

        if (downloadQueue == null)
        {
            downloadQueue = new DownloadQueueWindow(Open) { Owner = this };
            ApplyDialogTheme(downloadQueue);
        }
        downloadQueue.ShowQueue(initialLink);
    }

    private void CancelLinkDownloadClick(object sender, RoutedEventArgs e)
    {
        CancelLinkDownload.IsEnabled = false;
        linkCancellation?.Cancel();
        ReportLinkStatus("Cancelling download…");
    }

    private async Task DownloadAndOpenAsync(string link, string folder, CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        var progress = new Progress<string>(percent =>
        {
            if (!closing && ReferenceEquals(linkCancellation, cancellation) && !token.IsCancellationRequested)
                ReportLinkStatus($"Downloading video… {percent}");
        });
        try
        {
            string path = await Task.Run(() => DownloadVideoAsync(link, folder, progress, token));
            if (!closing && !token.IsCancellationRequested)
                Open(path);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (!closing)
                ReportLinkStatus("Download cancelled.");
        }
        catch (Win32Exception)
        {
            if (!closing)
                ReportLinkStatus("Could not start yt-dlp.exe. Put it beside PocketPlayer.exe or on PATH.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (!closing)
                ReportLinkStatus(error.Message);
        }
        finally
        {
            linkCancellation = null;
            cancellation.Dispose();
            CancelLinkDownload.Visibility = Visibility.Collapsed;
        }
    }

    internal static async Task<string> DownloadVideoAsync(string link, string folder,
        IProgress<string> progress, CancellationToken token)
    {
        string staging = Path.Combine(folder, $"PocketPlayer-download-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        try
        {
            token.ThrowIfCancellationRequested();
            string bundled = Path.Combine(AppContext.BaseDirectory, "yt-dlp.exe");
            var start = new ProcessStartInfo(File.Exists(bundled) ? bundled : "yt-dlp.exe")
            {
                WorkingDirectory = staging, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            string[] arguments = ["--ignore-config", "--no-playlist", "--playlist-items", "1", "--match-filter", "!is_live",
                "--windows-filenames", "--newline",
                "--progress", "--progress-template", "download:%(progress._percent_str)s",
                "--socket-timeout", "20", "--js-runtimes", "node",
                "-f", "bv*[height<=1080]+ba/b[height<=1080]/ba",
                "--merge-output-format", "mkv", "--remux-video", "mkv",
                "-o", "%(title).100B [%(id)s].%(ext)s"];
            foreach (string argument in arguments)
                start.ArgumentList.Add(argument);
            if (File.Exists(Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe")))
            {
                start.ArgumentList.Add("--ffmpeg-location");
                start.ArgumentList.Add(AppContext.BaseDirectory);
            }
            start.ArgumentList.Add("--");
            start.ArgumentList.Add(link);

            using var process = Process.Start(start);
            var output = ReadDownloadProgressAsync(process, progress);
            var errors = process.StandardError.ReadToEndAsync();
            try
            {
                await process.WaitForExitAsync(token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                await process.WaitForExitAsync();
                await Task.WhenAll(output, errors);
                throw;
            }

            await output;
            string error = (await errors).Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .LastOrDefault(line => line.StartsWith("ERROR:", StringComparison.Ordinal))?.Trim();
            token.ThrowIfCancellationRequested();
            string[] videos = Directory.GetFiles(staging, "*.mkv");
            if (process.ExitCode != 0)
                throw new IOException(error ?? "yt-dlp could not download this link.");
            if (videos.Length != 1)
                throw new IOException("This link did not produce a downloadable media file. Try a video or audio link that is not live.");

            string video = videos[0];
            string title = Path.GetFileNameWithoutExtension(video);
            for (int copy = 1; ; copy++)
            {
                string target = Path.Combine(folder, copy == 1 ? $"{title}.mkv" : $"{title} ({copy}).mkv");
                try
                {
                    File.Move(video, target);
                    return target;
                }
                catch (IOException) when (File.Exists(target) || Directory.Exists(target)) { }
            }
        }
        finally
        {
            try { Directory.Delete(staging, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static async Task ReadDownloadProgressAsync(Process process, IProgress<string> progress)
    {
        string line;
        while ((line = await process.StandardOutput.ReadLineAsync()) != null)
        {
            string value = line.Trim();
            if (value.EndsWith('%') && value.Length <= 8)
                progress.Report(value);
        }
    }
}

