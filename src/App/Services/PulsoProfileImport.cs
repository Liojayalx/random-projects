using System.IO;
using System.Text.Json;

namespace IPhoneMirror.App.Services;

// Converts a profile exported by the PULSO control editor (pulso-editor/Pulso.html)
// into the app's native keyboard mapping, so the editor never needs a local API.
internal static class PulsoProfileImport
{
    // BlueStacks .cfg files carry ~60 KB of translated guidance strings.
    internal const int MaximumBytes = 1_000_000;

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
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("ControlSchemes", out var schemes))
            return ImportBlueStacks(schemes, current);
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

    // BlueStacks key names (game .cfg) mapped to US set-1 physical keys.
    private static MappedKey? BlueStacksKey(string name)
    {
        if (name.Length == 1 && char.IsAsciiLetterUpper(name[0])) return Keys["Key" + name];
        if (name.Length == 1 && char.IsAsciiDigit(name[0])) return Keys["Digit" + name];
        if (name.Length == 2 && name[0] == 'D' && char.IsAsciiDigit(name[1])) return Keys["Digit" + name[1]];
        if (name.Length is 2 or 3 && name[0] == 'F' && int.TryParse(name[1..], out var f) && f is >= 1 and <= 12)
            return new(0x6F + f, f <= 10 ? 0x3A + f : 0x4C + f, false);
        return name switch
        {
            "Space" => Keys["Space"], "Enter" or "Return" => Keys["Enter"],
            "Shift" or "LeftShift" or "LShift" => Keys["ShiftLeft"], "RightShift" or "RShift" => Keys["ShiftRight"],
            "Ctrl" or "LeftCtrl" or "LControlKey" => new(0xA2, 0x1D, false),
            "Alt" or "LeftAlt" or "LMenu" => new(0xA4, 0x38, false),
            "Tab" => new(0x09, 0x0F, false), "CapsLock" or "Capital" => new(0x14, 0x3A, false),
            "Oem3" => new(0xC0, 0x29, false),
            "Up" => Keys["ArrowUp"], "Down" => Keys["ArrowDown"], "Left" => Keys["ArrowLeft"], "Right" => Keys["ArrowRight"],
            "MouseLButton" => Keys["Mouse0"], "MouseRButton" => Keys["Mouse2"],
            _ => null,
        };
    }

    private static Result ImportBlueStacks(JsonElement schemes, KeyboardMappingSettings current)
    {
        if (schemes.ValueKind != JsonValueKind.Array || schemes.GetArrayLength() == 0)
            throw new InvalidDataException("Not a BlueStacks control file.");
        var scheme = schemes.EnumerateArray().FirstOrDefault(s =>
            s.TryGetProperty("Selected", out var v) && v.ValueKind == JsonValueKind.True);
        if (scheme.ValueKind != JsonValueKind.Object) scheme = schemes[0];
        if (!scheme.TryGetProperty("GameControls", out var controls) || controls.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Not a BlueStacks control file.");
        double Number(JsonElement e, string key) =>
            e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d) ? d : double.NaN;
        string Label(JsonElement control, string field) =>
            control.TryGetProperty("Guidance", out var g) && g.ValueKind == JsonValueKind.Object &&
            g.TryGetProperty(field, out var t) && t.ValueKind == JsonValueKind.String && t.GetString() is { Length: > 0 } text ? text : field;

        var next = current.Clone();
        next.Enabled = true;
        var game = current.Game with { Enabled = false };
        var mappings = new List<KeyboardMappingEntry>();
        var skipped = new List<string>();
        void Add(string label, string keyName, double x, double y, MappedTouchAction action)
        {
            if (keyName.Length == 0) return;
            var key = BlueStacksKey(keyName);
            if (key is null || double.IsNaN(x) || double.IsNaN(y) || x is < 0 or > 100 || y is < 0 or > 100 ||
                (game.Enabled && GameMappingSettings.UsesKey(key.VirtualKey)) ||
                mappings.Any(m => m.Key!.SamePhysicalKey(key)))
            {
                skipped.Add($"{label} ({keyName})");
                return;
            }
            var entry = new KeyboardMappingEntry { Key = key, Action = action, X = x / 100, Y = y / 100, DeviceCoordinates = true };
            if (entry.Validate() is null) mappings.Add(entry); else skipped.Add($"{label} ({keyName})");
        }

        // Stick and camera first so their keys (WASD, F2) are reserved before taps.
        foreach (var control in controls.EnumerateArray())
        {
            var type = control.TryGetProperty("Type", out var t) ? t.GetString() : null;
            if (type == "Dpad" && Number(control, "X") is var x and >= 2 and <= 98 && Number(control, "Y") is var y and >= 2 and <= 98 &&
                (Text(control, "KeyUp"), Text(control, "KeyLeft"), Text(control, "KeyDown"), Text(control, "KeyRight")) == ("W", "A", "S", "D"))
                game = game with { Enabled = true, StickX = (int)Math.Round(x), StickY = (int)Math.Round(y),
                    StickRadius = Math.Clamp((int)Math.Round(Number(control, "XRadius") is var r && !double.IsNaN(r) ? r : 9), 2, 30) };
            else if (type == "Pan" && Number(control, "X") is var px && Number(control, "Y") is var py && !double.IsNaN(px) && !double.IsNaN(py))
            {
                var sensitivity = Number(control, "Sensitivity");
                game = game with { LookX = Math.Clamp((int)Math.Round(px), 10, 90), LookY = Math.Clamp((int)Math.Round(py), 10, 90),
                    LookSpeed = Math.Clamp((int)Math.Round((double.IsNaN(sensitivity) ? 1 : sensitivity) * 100), 20, 300) };
            }
        }
        foreach (var control in controls.EnumerateArray())
        {
            var type = control.TryGetProperty("Type", out var t) ? t.GetString() : null;
            if (type == "Tap")
                Add(Label(control, "Key"), Text(control, "Key") ?? "", Number(control, "X"), Number(control, "Y"), MappedTouchAction.Tap);
            else if (type == "Pan")
                Add(Label(control, "KeyAction"), Text(control, "KeyAction") ?? "",
                    Number(control, "LButtonX"), Number(control, "LButtonY"), MappedTouchAction.HoldUntilRelease);
            else if (type is not ("Dpad" or "Pan"))
                skipped.Add(type ?? "?");
        }
        next.Game = game.IsValid ? game : current.Game with { Enabled = false };
        next.Mappings = mappings;
        next.HadInvalidEntries = false;
        var name = scheme.TryGetProperty("Name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString()! : "BlueStacks";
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
