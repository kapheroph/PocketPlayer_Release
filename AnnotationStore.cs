using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PocketPlayer;

internal sealed record TimelineAnnotation(Guid Id, string Type, string Label,
    long? TimeMs = null, long? StartMs = null, long? EndMs = null)
{
    [JsonIgnore]
    public long PositionMs => TimeMs ?? StartMs ?? 0;

    public override string ToString()
    {
        string start = TimeSpan.FromMilliseconds(PositionMs).ToString(@"hh\:mm\:ss\.fff");
        string time = EndMs is long end
            ? start + " - " + TimeSpan.FromMilliseconds(end).ToString(@"hh\:mm\:ss\.fff") : start;
        return $"{time}  {Label}";
    }
}

internal sealed record AnnotationDocument(int SchemaVersion, string MediaFile, List<TimelineAnnotation> Annotations);

internal sealed class AnnotationStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true
    };
    private readonly string path;
    private readonly string legacyPath;
    private readonly string mediaFile;
    private string original;
    private string originalPath;

    public AnnotationStore(string mediaPath)
    {
        mediaFile = Path.GetFileName(mediaPath);
        path = Path.Combine(MediaFolder(mediaPath), "annotations.json");
        legacyPath = Path.Combine(Path.GetDirectoryName(mediaPath), "annotations", mediaFile + ".annotations.json");
    }

    internal static string MediaFolder(string mediaPath) =>
        Path.Combine(Path.GetDirectoryName(mediaPath), "PocketPlayer", Path.GetFileName(mediaPath));

    private string ReadPath() => File.Exists(path) ? path : File.Exists(legacyPath) ? legacyPath : null;

    public List<TimelineAnnotation> Load()
    {
        originalPath = ReadPath();
        original = originalPath == null ? null : File.ReadAllText(originalPath);
        if (original == null)
            return new List<TimelineAnnotation>();

        var document = JsonSerializer.Deserialize<AnnotationDocument>(original, Options);
        if (document?.SchemaVersion != 1 || document.Annotations == null ||
            !string.Equals(document.MediaFile, mediaFile, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The annotation file has an unsupported schema or belongs to another file.");

        var ids = new HashSet<Guid>();
        foreach (var item in document.Annotations)
        {
            if (item == null || item.Id == Guid.Empty || !ids.Add(item.Id) ||
                string.IsNullOrWhiteSpace(item.Label) || !ValidTimes(item))
                throw new InvalidDataException("The annotation file contains an invalid entry.");
        }
        return document.Annotations;
    }

    private static bool ValidTimes(TimelineAnnotation item)
    {
        const long max = 315576000000;
        return item.Type switch
        {
            "marker" => item.TimeMs is >= 0 and <= max && item.StartMs == null && item.EndMs == null,
            "span" => item.TimeMs == null && item.StartMs is >= 0 and <= max &&
                      item.EndMs is >= 0 and <= max && item.EndMs.Value > item.StartMs.Value,
            _ => false
        };
    }

    public void Save(List<TimelineAnnotation> annotations)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        using var gate = new FileStream(path + ".lock", FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        string currentPath = ReadPath();
        string current = currentPath == null ? null : File.ReadAllText(currentPath);
        if (currentPath != originalPath || !string.Equals(current, original, StringComparison.Ordinal))
            throw new IOException("Annotations changed in another window. Reopen the editor to reload them.");

        string json = JsonSerializer.Serialize(new AnnotationDocument(1, mediaFile, annotations), Options);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, json + Environment.NewLine);
            File.Move(temporary, path, overwrite: true);
            originalPath = path;
            original = json + Environment.NewLine;
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
