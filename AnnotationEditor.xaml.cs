using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace PocketPlayer;

public partial class AnnotationEditor : Window
{
    private readonly AnnotationStore store;
    private readonly long positionMs;
    private readonly long durationMs;
    private List<TimelineAnnotation> items;
    private readonly string captureType;
    internal bool CaptureSaved { get; private set; }
    internal long? JumpToMs { get; private set; }

    internal AnnotationEditor(AnnotationStore store, List<TimelineAnnotation> annotations,
        long positionMs, long durationMs, bool captured = false, long? capturedEnd = null)
    {
        this.store = store;
        this.positionMs = positionMs;
        this.durationMs = durationMs;
        items = annotations;
        InitializeComponent();
        RefreshList();
        StartInput.Text = FormatSeconds(positionMs);
        if (captured)
        {
            captureType = capturedEnd.HasValue ? "span" : "marker";
            if (capturedEnd is long end)
            {
                EndInput.Text = FormatSeconds(end);
                SpanButton.IsDefault = true;
            }
            else
            {
                MarkerButton.IsDefault = true;
            }
            Loaded += (_, _) => LabelInput.Focus();
        }
    }

    private static string FormatSeconds(long timeMs) => (timeMs / 1000m).ToString("0.###");

    private void RefreshList(Guid? selectedId = null)
    {
        Entries.ItemsSource = items.OrderBy(item => item.PositionMs).ToArray();
        Entries.SelectedItem = items.FirstOrDefault(item => item.Id == selectedId);
    }

    private void SelectItem(object sender, SelectionChangedEventArgs e)
    {
        var item = Entries.SelectedItem as TimelineAnnotation;
        LabelInput.Text = item?.Label ?? "";
        StartInput.Text = FormatSeconds(item?.PositionMs ?? positionMs);
        EndInput.Text = item?.EndMs is long end ? FormatSeconds(end) : "";
        Feedback.Text = "";
    }

    private bool ParseTime(string input, out long milliseconds)
    {
        milliseconds = 0;
        if (!decimal.TryParse(input, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign |
            NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite,
            CultureInfo.CurrentCulture, out decimal seconds) ||
            seconds < 0 || seconds > durationMs / 1000m)
            return false;

        milliseconds = (long)Math.Round(seconds * 1000);
        return true;
    }

    private void AddMarker(object sender, RoutedEventArgs e) => SaveItem("marker", null);
    private void AddSpan(object sender, RoutedEventArgs e) => SaveItem("span", null);

    private void UpdateItem(object sender, RoutedEventArgs e)
    {
        if (Entries.SelectedItem is TimelineAnnotation item)
            SaveItem(item.Type, item.Id);
        else
            Feedback.Text = "Select an annotation to update.";
    }

    private void SaveItem(string type, Guid? existing)
    {
        string label = LabelInput.Text.Trim();
        if (label.Length == 0 || !ParseTime(StartInput.Text, out long start))
        {
            Feedback.Text = $"Enter a label and a time from 0 to {FormatSeconds(durationMs)} seconds.";
            return;
        }

        var id = existing ?? Guid.NewGuid();
        TimelineAnnotation item;
        if (type == "span")
        {
            if (!ParseTime(EndInput.Text, out long end) || end <= start)
            {
                Feedback.Text = "Enter an end time after the start and within the video.";
                return;
            }
            item = new TimelineAnnotation(id, type, label, StartMs: start, EndMs: end);
        }
        else
        {
            item = new TimelineAnnotation(id, type, label, TimeMs: start);
        }

        var updated = items.Where(old => old.Id != id).Append(item).ToList();
        if (Save(updated, id) && existing == null && type == captureType)
        {
            CaptureSaved = true;
            Close();
        }
    }

    private void DeleteItem(object sender, RoutedEventArgs e)
    {
        if (Entries.SelectedItem is not TimelineAnnotation item)
        {
            Feedback.Text = "Select an annotation to delete.";
            return;
        }
        if (MessageBox.Show(this, $"Delete {item.Label}?", "Annotations", MessageBoxButton.YesNo)
            == MessageBoxResult.Yes)
            Save(items.Where(old => old.Id != item.Id).ToList(), null);
    }

    private bool Save(List<TimelineAnnotation> updated, Guid? selectedId)
    {
        try
        {
            store.Save(updated);
            items = updated;
            RefreshList(selectedId);
            Feedback.Text = "Saved.";
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Feedback.Text = error.Message;
            return false;
        }
    }

    private void Jump(object sender, RoutedEventArgs e)
    {
        if (Entries.SelectedItem is TimelineAnnotation item)
        {
            JumpToMs = Math.Min(item.PositionMs, durationMs);
            Close();
        }
    }
}
