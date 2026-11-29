using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace PocketPlayer;

internal sealed record SpanSpeech(string Executable, string Model)
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PocketPlayer", "whisper.json");

    [JsonIgnore]
    public bool IsAvailable => Path.IsPathFullyQualified(Executable ?? "") && File.Exists(Executable) &&
        Path.IsPathFullyQualified(Model ?? "") && File.Exists(Model);

    public static SpanSpeech Load()
    {
        try
        {
            return JsonSerializer.Deserialize<SpanSpeech>(File.ReadAllText(SettingsPath));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath));
        string temporary = SettingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(this));
            File.Move(temporary, SettingsPath, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public async Task<string> RunAsync(string audio, bool translateToEnglish, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string result = Path.ChangeExtension(audio, ".txt");
        var start = new ProcessStartInfo(Executable)
        {
            WorkingDirectory = Path.GetDirectoryName(audio),
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string argument in new[]
        {
            "-m", Model, "-f", audio, "-l", "auto", "-ng", "-otxt", "-of", Path.ChangeExtension(result, null)
        })
            start.ArgumentList.Add(argument);
        if (translateToEnglish)
            start.ArgumentList.Add("-tr");

        try
        {
            using var process = Process.Start(start);
            var output = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
            var log = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
            try
            {
                await process.WaitForExitAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                await process.WaitForExitAsync().ConfigureAwait(false);
                await Task.WhenAll(output, log).ConfigureAwait(false);
                throw;
            }

            await Task.WhenAll(output, log).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0 || !File.Exists(result))
                throw new IOException("Whisper could not process the audio. Check the CLI folder and model in Whisper setup.");

            return (await File.ReadAllTextAsync(result, token).ConfigureAwait(false)).Trim();
        }
        catch (Win32Exception error)
        {
            throw new IOException("Could not start Whisper. Check the executable and its DLLs.", error);
        }
        finally
        {
            try { File.Delete(result); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
