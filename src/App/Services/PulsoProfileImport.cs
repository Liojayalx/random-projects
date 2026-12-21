using System.IO;
using System.Text.Json;

namespace IPhoneMirror.App.Services;

// Converts a profile exported by the PULSO control editor (pulso-editor/Pulso.html)
// into the app's native keyboard mapping, so the editor never needs a local API.
internal static class PulsoProfileImport
{
    internal const int MaximumBytes = 64_000;

    internal sealed record Result(KeyboardMappingSettings Settings, string Name,
        int Imported, IReadOnlyList<string> Skipped);

    // US set-1 scan codes; the app matches physical keys by scan code.
    private static readonly Dictionary<string, MappedKey> Keys = BuildKeys();

    private static Dictionary<string, MappedKey> BuildKeys()
    {
        var keys = new Dictionary<string, MappedKey>(StringComparer.Ordinal);
        const string letters = "QWERTYUIOPASDFGHJKLZXCVBNM";
        int[] letterScans = [0x10, 0x11, 0x12, 0x13, 0x14, 0x15, 0x16, 0x17, 0x18, 0x19,
            0x1E, 0x1F, 0x20, 0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x2C, 0x2D, 0x2E, 0x2F, 0x30, 0x31, 0x32];
        for (var i = 0; i < letters.Length; i++)
            keys["Key" + letters[i]] = new(letters[i], letterScans[i], false);
        for (var digit = 1; digit <= 9; digit++)
            keys["Digit" + digit] = new(0x30 + digit, 0x01 + digit, false);
        keys["Digit0"] = new(0x30, 0x0B, false);
        keys["Space"] = new(0x20, 0x39, false);
        keys["Enter"] = new(0x0D, 0x1C, false);
        keys["ShiftLeft"] = new(0xA0, 0x2A, false);
        keys["ShiftRight"] = new(0xA1, 0x36, false);
        keys["ArrowUp"] = new(0x26, 0x48, true);
        keys["ArrowLeft"] = new(0x25, 0x4B, true);
        keys["ArrowDown"] = new(0x28, 0x50, true);
        keys["ArrowRight"] = new(0x27, 0x4D, true);
        keys["Mouse0"] = new(0x01, 0, false);
        keys["Mouse2"] = new(0x02, 0, false);
        return keys;
    }

    internal static Result Import(string json, KeyboardMappingSettings current)
    {
        if (json.Length > MaximumBytes) throw new InvalidDataException("Profile is too large.");
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number || version.GetInt32() != 1 ||
            !root.TryGetProperty("bindings", out var bindings) || bindings.ValueKind != JsonValueKind.Array ||
            bindings.GetArrayLength() is < 1 or > 32)
            throw new InvalidDataException("Not a PULSO profile.");
        var name = root.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String
            ? n.GetString()!.Trim() : "Pulso";

        var options = root.TryGetProperty("settings", out var s) && s.ValueKind == JsonValueKind.Object ? s : default;
        bool Flag(string key, bool fallback) =>
            options.ValueKind == JsonValueKind.Object && options.TryGetProperty(key, out var v) &&
            v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : fallback;
        int Number(string key, int fallback) =>
            options.ValueKind == JsonValueKind.Object && options.TryGetProperty(key, out var v) &&
            v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : fallback;

        var next = current.Clone();
        next.Enabled = Flag("enabled", true);
        next.SuppressOriginalKey = Flag("block", true);
        var useGame = Flag("wasd", true);
        var game = current.Game with { Enabled = false };
        var mappings = new List<KeyboardMappingEntry>();
        var skipped = new List<string>();

        foreach (var binding in bindings.EnumerateArray())
        {
            if (binding.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Not a PULSO profile.");
            var label = Text(binding, "name") ?? "?";
            var key = Text(binding, "key") ?? "";
            var kind = Text(binding, "kind") ?? "";
            if (!Coordinate(binding, "x", out var x) || !Coordinate(binding, "y", out var y))
                throw new InvalidDataException("Not a PULSO profile.");
            var size = binding.TryGetProperty("size", out var sz) && sz.ValueKind == JsonValueKind.Number && sz.TryGetInt32(out var si) ? si : 12;
            switch (kind)
            {
                case "stick":
                    game = game with { Enabled = useGame, StickX = Percent(x, 2, 98), StickY = Percent(y, 2, 98),
                        StickRadius = Math.Clamp(size, 2, 30) };
                    break;
                case "cam":
                    game = game with { LookX = Percent(x, 10, 90), LookY = Percent(y, 10, 90) };
                    break;
                case "tap" or "hold":
                    if (!Keys.TryGetValue(key, out var mapped))
                    {
                        skipped.Add($"{label} ({key})");
                        break;
                    }
                    if (useGame && GameMappingSettings.UsesKey(mapped.VirtualKey))
                    {
                        skipped.Add($"{label} ({key})");
                        break;
                    }
                    var entry = new KeyboardMappingEntry
                    {
                        Key = mapped,
                        Action = kind == "hold" ? MappedTouchAction.HoldUntilRelease : MappedTouchAction.Tap,
                        X = x, Y = y, DeviceCoordinates = true,
                    };
                    if (entry.Validate() is null && !mappings.Any(m => m.Key!.SamePhysicalKey(mapped)))
                        mappings.Add(entry);
                    else skipped.Add($"{label} ({key})");
                    break;
                default:
                    throw new InvalidDataException("Not a PULSO profile.");
            }
        }

        game = game with { InvertY = Flag("invert", false), LookSpeed = Math.Clamp(Number("sensitivity", 100), 20, 300) };
        next.Game = game.IsValid ? game : current.Game with { Enabled = false };
        next.Mappings = mappings;
        next.HadInvalidEntries = false;
        return new(next, name, mappings.Count, skipped);
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool Coordinate(JsonElement element, string name, out double value)
    {
        value = 0;
        return element.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number &&
            v.TryGetDouble(out value) && double.IsFinite(value) && value is >= 0 and <= 1;
    }

    private static int Percent(double value, int min, int max) => Math.Clamp((int)Math.Round(value * 100), min, max);
}
