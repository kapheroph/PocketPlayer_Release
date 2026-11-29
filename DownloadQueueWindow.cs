using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace PocketPlayer;

internal sealed class DownloadQueueWindow : Window
{
    private enum DownloadState { Waiting, Downloading, Cancelled, Failed, Ready }

    private sealed class DownloadItem(string link, string folder)
    {
        internal string Link { get; } = link;
        internal string Folder { get; } = folder;
        internal DownloadState State { get; set; }
        internal string Path { get; set; }
        internal string Message { get; set; } = "Queued";
        internal ListBoxItem Row { get; } = new();
    }

    private readonly Action<string> openMedia;
    private readonly List<DownloadItem> downloads = new();
    private readonly TextBox links = new()
    {
        AcceptsReturn = true, MinHeight = 74, MaxHeight = 120,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };
    private readonly ListBox items = new();
    private readonly TextBlock feedback = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button cancel = new() { Content = "Cancel selected" };
    private readonly Button retry = new() { Content = "Retry selected" };
    private readonly Button open = new() { Content = "Open file" };
    private CancellationTokenSource activeDownload;
    private Task worker;
    private bool shuttingDown;

    internal DownloadQueueWindow(Action<string> openMedia)
    {
        this.openMedia = openMedia;
        Title = "Download queue";
        Width = 660;
        Height = 440;
        MinWidth = 480;
        MinHeight = 330;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var add = new Button { Content = "Choose folder and queue" };
        add.Click += (_, _) => AddLinks();
        cancel.Click += (_, _) => CancelSelected();
        retry.Click += (_, _) => RetrySelected();
        open.Click += (_, _) => OpenSelected();
        items.SelectionChanged += (_, _) => RefreshButtons();

        var header = new StackPanel();
        header.Children.Add(new Label { Content = "Media links, one per line", Target = links });
        header.Children.Add(links);
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.Padding = new Thickness(8, 4, 8, 4);
        add.Margin = new Thickness(0, 6, 0, 8);
        header.Children.Add(add);

        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var button in new[] { cancel, retry, open })
        {
            button.Padding = new Thickness(8, 4, 8, 4);
            button.Margin = new Thickness(0, 8, 8, 4);
            actions.Children.Add(button);
        }

        var footer = new StackPanel();
        footer.Children.Add(actions);
        footer.Children.Add(feedback);
        var layout = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(header);
        layout.Children.Add(footer);
        layout.Children.Add(items);
        Content = layout;
        RefreshButtons();
    }

    internal void ShowQueue(string initialLink)
    {
        if (!string.IsNullOrWhiteSpace(initialLink))
        {
            if (links.Text.Length > 0 && !links.Text.EndsWith('\n'))
                links.AppendText(Environment.NewLine);
            links.AppendText(initialLink.Trim());
        }
        if (!IsVisible)
            Show();
        Activate();
        links.Focus();
        links.CaretIndex = links.Text.Length;
    }

    private DownloadItem Selected => (items.SelectedItem as ListBoxItem)?.Tag as DownloadItem;

    private void AddLinks()
    {
        string[] lines = links.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string[] urls = lines.Select(Player.MediaLink).ToArray();
        int invalid = Array.FindIndex(urls, url => url == null);
        if (urls.Length == 0 || invalid >= 0)
        {
            feedback.Text = urls.Length == 0
                ? "Paste one or more media links."
                : $"Link {invalid + 1} must be an HTTP or HTTPS URL.";
            return;
        }

        string folder = Player.ChooseMediaDownloadFolder(this);
        if (folder == null || shuttingDown)
            return;

        foreach (string url in urls.Distinct(StringComparer.Ordinal))
        {
            var download = new DownloadItem(url, folder);
            download.Row.Tag = download;
            downloads.Add(download);
            UpdateRow(download);
            items.Items.Add(download.Row);
        }
        links.Clear();
        feedback.Text = "";
        StartWorker();
    }

    private void StartWorker()
    {
        if (!shuttingDown && (worker == null || worker.IsCompleted))
            worker = RunAsync();
    }

    private async Task RunAsync()
    {
        while (!shuttingDown && downloads.FirstOrDefault(item => item.State == DownloadState.Waiting) is { } item)
        {
            using var cancellation = new CancellationTokenSource();
            activeDownload = cancellation;
            var token = cancellation.Token;
            var progress = new Progress<string>(percent =>
            {
                if (ReferenceEquals(activeDownload, cancellation) && !token.IsCancellationRequested)
                    SetState(item, DownloadState.Downloading, $"Downloading… {percent}");
            });

            SetState(item, DownloadState.Downloading, "Starting…");
            try
            {
                item.Path = await Task.Run(() => Player.DownloadVideoAsync(item.Link, item.Folder, progress, token));
                SetState(item, DownloadState.Ready, "Ready to open");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                SetState(item, DownloadState.Cancelled, "Cancelled");
            }
            catch (Win32Exception)
            {
                SetState(item, DownloadState.Failed, "Could not start yt-dlp.exe. Put it beside PocketPlayer.exe or on PATH.");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                SetState(item, DownloadState.Failed, error.Message);
            }
            finally
            {
                activeDownload = null;
            }
        }
    }

    private void CancelSelected()
    {
        var item = Selected;
        if (item?.State == DownloadState.Waiting)
            SetState(item, DownloadState.Cancelled, "Cancelled");
        else if (item?.State == DownloadState.Downloading)
        {
            activeDownload?.Cancel();
            SetState(item, DownloadState.Downloading, "Cancelling…");
        }
    }

    private void RetrySelected()
    {
        var item = Selected;
        if (item?.State is DownloadState.Failed or DownloadState.Cancelled)
        {
            SetState(item, DownloadState.Waiting, "Queued");
            StartWorker();
        }
    }

    private void OpenSelected()
    {
        var item = Selected;
        if (item?.State != DownloadState.Ready)
            return;

        if (File.Exists(item.Path))
            openMedia(item.Path);
        else
        {
            item.Path = null;
            SetState(item, DownloadState.Failed, "The downloaded file has moved or been deleted.");
        }
    }

    private void SetState(DownloadItem item, DownloadState state, string message)
    {
        item.State = state;
        item.Message = message;
        UpdateRow(item);
        RefreshButtons();
    }

    private static void UpdateRow(DownloadItem item)
    {
        string label = item.Path == null ? item.Link : System.IO.Path.GetFileName(item.Path);
        item.Row.Content = $"{label}  ·  {item.Message}";
        item.Row.ToolTip = $"{label}\n{item.Message}";
    }

    private void RefreshButtons()
    {
        var state = Selected?.State;
        cancel.IsEnabled = state == DownloadState.Waiting ||
            state == DownloadState.Downloading && activeDownload?.IsCancellationRequested == false;
        retry.IsEnabled = state is DownloadState.Failed or DownloadState.Cancelled;
        open.IsEnabled = state == DownloadState.Ready;
        feedback.Text = state == DownloadState.Failed ? Selected.Message : "";
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!shuttingDown)
        {
            e.Cancel = true;
            Hide();
        }
    }

    internal async Task ShutdownAsync()
    {
        shuttingDown = true;
        Hide();
        activeDownload?.Cancel();
        if (worker != null)
            await worker;
        Close();
    }
}
