using System;
using System.Text.Json;
using System.Windows.Input;

namespace PocketPlayer;

internal sealed record PlayerShortcuts(Key PreviousFrame, Key NextFrame, Key PlayPause,
    Key Mute, Key Exit, Key Back, Key Forward, Key Fullscreen, Key SpanStart, Key SpanEnd, Key Marker,
    Key Zoom, Key JumpToSpanStart, Key ToggleControls, bool ExitClosesPlayer)
{
    public static PlayerShortcuts Read(JsonElement root)
    {
        JsonElement keys = default;
        if (root.ValueKind == JsonValueKind.Object)
            root.TryGetProperty("shortcuts", out keys);

        return new PlayerShortcuts(
            ReadKey(keys, "previousFrame", Key.A), ReadKey(keys, "nextFrame", Key.D),
            ReadKey(keys, "playPause", Key.Space), ReadKey(keys, "mute", Key.M),
            ReadKey(keys, "exit", Key.Escape), ReadKey(keys, "backFiveSeconds", Key.Left),
            ReadKey(keys, "forwardFiveSeconds", Key.Right), ReadKey(keys, "fullscreen", Key.F),
            ReadKey(keys, "spanStart", Key.D1), ReadKey(keys, "spanEnd", Key.D2),
            ReadKey(keys, "marker", Key.Oem3), ReadKey(keys, "zoom", Key.Z),
            ReadKey(keys, "jumpToSpanStart", Key.S), ReadKey(keys, "toggleControls", Key.H),
            root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("exitShortcutClosesPlayer", out var exit) || exit.ValueKind != JsonValueKind.False);
    }

    private static Key ReadKey(JsonElement keys, string name, Key fallback)
    {
        if (keys.ValueKind != JsonValueKind.Object || !keys.TryGetProperty(name, out var value) ||
            value.ValueKind != JsonValueKind.String)
            return fallback;

        string text = value.GetString();
        if (string.Equals(text, "Esc", StringComparison.OrdinalIgnoreCase))
            return Key.Escape;

        if (text == "`")
            return Key.Oem3;

        return Enum.TryParse<Key>(text, true, out var key) &&
            Array.Exists(Enum.GetNames<Key>(), keyName => string.Equals(keyName, text, StringComparison.OrdinalIgnoreCase))
            ? key : fallback;
    }
}
