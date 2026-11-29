using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Brushes = System.Windows.Media.Brushes;
using System.Windows.Threading;
using LibVLCSharp.Shared;
using LibVLCSharp.WPF;
using Microsoft.Win32;

namespace PocketPlayer.CodecProbe;

internal sealed class Probe : Window
{
    private readonly LibVLC engine = new();
    private readonly MediaPlayer player;
    private bool opened;
    private readonly VideoView video = new();
    private readonly TextBlock status = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };

    [STAThread]
    public static void Main(string[] args)
    {
        try
        {
            Core.Initialize();
            var app = new Application();
            app.Run(new Probe(args));
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, "LibVLC codec probe");
        }
    }

    private Probe(string[] args)
    {
        Title = "Pocket Player - LibVLC codec probe";
        Width = 850;
        Height = 520;
        MinWidth = 490;
        MinHeight = 290;
        player = new MediaPlayer(engine);
        video.MediaPlayer = player;

        var controls = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8) };
        AddButton(controls, "Open", OpenFile);
        AddButton(controls, "Play / pause", () => { if (opened) player.Pause(); });
        AddButton(controls, "-5 s", () => Seek(-5000));
        AddButton(controls, "+5 s", () => Seek(5000));
        var mute = AddButton(controls, "Unmute", () => player.Mute = !player.Mute);
        controls.Children.Add(status);
        var layout = new DockPanel();
        DockPanel.SetDock(controls, Dock.Bottom);
        layout.Children.Add(controls);
        layout.Children.Add(new Border { Background = Brushes.Black, Child = video });
        Content = layout;

        timer.Tick += (_, _) =>
        {
            status.Text = !opened ? "Open a local video" :
                $"{player.State}  {Format(player.Time)} / {Format(player.Length)}";
            mute.Content = player.Mute ? "Unmute" : "Mute";
        };
        timer.Start();

        if (args.Length > 0)
            Loaded += (_, _) => Open(args[0]);
    }

    private static Button AddButton(Panel panel, string label, Action click)
    {
        var button = new Button { Content = label, Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(2) };
        button.Click += (_, _) => click();
        panel.Children.Add(button);
        return button;
    }

    private void OpenFile()
    {
        var picker = new OpenFileDialog { Filter = "All files|*.*" };
        if (picker.ShowDialog(this) == true)
            Open(picker.FileName);
    }

    private void Open(string path)
    {
        if (!File.Exists(path))
        {
            MessageBox.Show(this, "Choose an existing local file.", Title);
            return;
        }

        player.Stop();
        using var media = new Media(engine, Path.GetFullPath(path), FromType.FromPath);
        media.AddOption(":start-muted");
        player.Volume = 10;
        opened = player.Play(media);
        player.Mute = true;
        if (!opened)
            MessageBox.Show(this, "LibVLC could not start playback.", Title);
    }

    private void Seek(long offset)
    {
        if (player.IsSeekable && player.Length > 0)
            player.Time = Math.Clamp(player.Time + offset, 0, player.Length);
    }

    private static string Format(long milliseconds) =>
        TimeSpan.FromMilliseconds(Math.Max(0, milliseconds)).ToString(@"hh\:mm\:ss");

    protected override void OnClosed(EventArgs e)
    {
        timer.Stop();
        player.Stop();
        video.MediaPlayer = null;
        player.Dispose();
        engine.Dispose();
        video.Dispose();
        base.OnClosed(e);
    }
}
