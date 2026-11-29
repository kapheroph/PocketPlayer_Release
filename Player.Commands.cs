using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;

namespace PocketPlayer;

public partial class Player
{
    private void ShowCommandMenuClick(object sender, RoutedEventArgs e) => ShowCommandMenu(this);

    private void HandlePlayerToolKey(object sender, KeyEventArgs e)
    {
        var modifiers = Keyboard.Modifiers;
        if (modifiers == ModifierKeys.Control && e.Key is Key.K or Key.M)
        {
            e.Handled = true;
            if (closing || e.IsRepeat)
                return;
            if (e.Key == Key.K)
                ShowCommandMenu(sender as Window ?? this);
            else
                ToggleCompact();
        }
        else if (e.Key == Key.U && modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            e.Handled = true;
            if (!closing && !e.IsRepeat)
                CompareUpscale();
        }
    }

    private void ShowCommandMenu(Window owner)
    {
        if (closing)
            return;

        HideSeekPreview();
        var menu = new CommandMenu(AvailableCommands()) { Owner = owner };
        ApplyDialogTheme(menu);
        if (menu.ShowDialog() != true || menu.SelectedCommand == null || closing)
            return;

        var command = AvailableCommands().FirstOrDefault(candidate => candidate.Name == menu.SelectedCommand.Name);
        if (command == null)
            return;

        ShowBar();
        command.Run();
    }

    private List<CommandMenu.Command> AvailableCommands()
    {
        var result = new List<CommandMenu.Command>();
        void Add(string name, Action run, string keywords = "", string shortcut = "") =>
            result.Add(new CommandMenu.Command(name, shortcut, keywords, run));

        string KeyLabel(Key key) => key == Key.None ? "" : new KeyConverter().ConvertToString(key);

        Add("Open file", () => OpenClick(this, null), "local media video", "Ctrl+O");
        Add("Open folder", () => OpenMediaFolderClick(this, null), "directory playlist");
        Add("Toggle playlist", () => OpenPlaylist(toggle: true), "show hide folder videos");
        Add("Open media link", () => OpenLinkClick(this, null), "url stream download");
        Add("Paste media link", PasteVideoLink, "clipboard url youtube", "Ctrl+V");
        Add("Download queue", () => ShowDownloadQueue(), "download jobs progress", "Ctrl+Shift+V");

        if (ready)
        {
            Add("Play / pause", TogglePlaying, "resume playback", KeyLabel(shortcuts.PlayPause));
            if (Mute.IsEnabled)
                Add("Mute / unmute", () => SetMuted(!Video.IsMuted), "sound audio volume", KeyLabel(shortcuts.Mute));
            if (Seek.IsEnabled)
            {
                Add("Jump to timestamp", JumpToTimestamp, "seek time position", "Ctrl+G");
                Add("Copy timestamp", CopyTimestamp, "clipboard time position", "Ctrl+Shift+C");
            }
            if (WaveformButton.IsEnabled)
                Add("Toggle waveform", () => WaveformClick(this, null), "show hide audio");
            if (Snapshot.IsEnabled)
                Add("Save snapshot", () => SnapshotClick(this, null), "screenshot frame png");
            if (CanShowFrameStrip)
                Add("Frame strip", ShowFrameStrip, "nearby neighbouring frames thumbnails playhead");
            if (CanCompareUpscale)
                Add("Compare upscale", CompareUpscale, "original before after export resize ab", "Ctrl+Shift+U");
            if (AnnotationButton.IsEnabled)
                Add("Open annotations", () => OpenAnnotationEditor(), "markers labels spans");
            if (AnalyseFaces.IsEnabled)
                Add("Face analysis", () => AnalyseFacesClick(this, null), "scan detect faces search");
            if (loopSpan != null)
            {
                Add("Jump to active span start", JumpToSpanStart, "seek loop start", KeyLabel(shortcuts.JumpToSpanStart));
                Add("Listen to span", () => ListenToSpanClick(this, null), "audio workshop speech transcribe");
                Add("Read text in span", () => ReadSpanTextClick(this, null), "ocr writing scan");
                if (!exportingSpan)
                {
                    Add("Export span video", () => _ = ExportSpanAsync(SpanExport.Video, Int32Rect.Empty), "save clip mp4");
                    Add("Export span frames", () => _ = ExportSpanAsync(SpanExport.Frames, Int32Rect.Empty), "save image sequence png zip");
                    Add("Export span contact sheet", () => _ = ExportSpanAsync(SpanExport.ContactSheet, Int32Rect.Empty), "save frame grid png");
                }
            }
            if (Video.HasVideo && Seek.IsEnabled && mediaAnalysis != null && !exportingSpan)
            {
                Add("AI upscale", () => upscaleTask = ExportUpscaleAsync(Int32Rect.Empty, useAi: true), "export span video enhance resolution");
                Add("Fast resize", () => upscaleTask = ExportUpscaleAsync(Int32Rect.Empty, useAi: false), "export span video upscale resolution");
            }
        }

        if (RevealExport.Visibility == Visibility.Visible)
            Add("Show last export in Explorer", () => RevealExportClick(this, null), "folder reveal output");
        Add("Toggle fullscreen", ToggleFullscreen, "window maximize", KeyLabel(shortcuts.Fullscreen));
        Add("Toggle compact player", ToggleCompact, "mini always on top pin restore window", "Ctrl+M");
        Add("Toggle on-screen controls", ToggleControls, "show hide overlay", KeyLabel(shortcuts.ToggleControls));
        Add("Keyboard shortcuts", ShowShortcutGuide, "hotkeys bindings help", "F1");
        return result;
    }
}
