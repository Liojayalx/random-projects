using System.IO;
using IPhoneMirror.App.Services;

internal static class PulsoProfileImportTests
{
    private const string Profile = """
        {"version":1,"name":"Free Fire","ratio":2.1667,
         "settings":{"enabled":true,"block":false,"wasd":true,"sensitivity":150,"invert":true},
         "bindings":[
          {"name":"Movimiento","key":"WASD","kind":"stick","x":0.154,"y":0.707,"icon":"move","size":14},
          {"name":"Cámara","key":"Drag","kind":"cam","x":0.637,"y":0.456,"icon":"cam","size":12},
          {"name":"Disparar","key":"Mouse0","kind":"hold","x":0.827,"y":0.636,"icon":"mouse","size":12},
          {"name":"Saltar","key":"Space","kind":"tap","x":0.931,"y":0.772,"icon":"jump","size":12},
          {"name":"Correr","key":"ShiftLeft","kind":"hold","x":0.5,"y":0.5,"icon":"keyboard","size":12},
          {"name":"Arriba","key":"ArrowUp","kind":"tap","x":0.4,"y":0.3,"icon":"keyboard","size":12},
          {"name":"Recargar","key":"KeyR","kind":"tap","x":0.819,"y":0.178,"icon":"cycle","size":12}]}
        """;

    internal static void Run()
    {
        var current = new KeyboardMappingSettings { Enabled = false, SuppressOriginalKey = true };
        var result = PulsoProfileImport.Import(Profile, current);
        var s = result.Settings;
        Check(result.Name == "Free Fire", "profile name");
        Check(s.Enabled && !s.SuppressOriginalKey, "enabled/block flags");
        Check(s.Game is { Enabled: true, StickX: 15, StickY: 71, StickRadius: 14, LookX: 64, LookY: 46, LookSpeed: 150, InvertY: true },
            "game stick/look settings: " + s.Game);
        Check(s.Game.IsValid, "game settings valid");
        Check(result.Imported == 5 && s.Mappings.Count == 5, "five bindings imported");
        Check(result.Skipped.Count == 0, "nothing skipped");
        var fire = s.Mappings.Single(m => m.Key!.IsMouseButton);
        Check(fire is { Action: MappedTouchAction.HoldUntilRelease } && fire.Key!.VirtualKey == 0x01, "M1 maps to a held mouse button");
        var jump = s.Mappings.Single(m => m.Key!.VirtualKey == 0x20);
        Check(jump is { Action: MappedTouchAction.Tap, DeviceCoordinates: true } && jump.Key!.ScanCode == 0x39 &&
              Math.Abs(jump.X - 0.931) < 1e-9 && Math.Abs(jump.Y - 0.772) < 1e-9, "space tap position");
        var run = s.Mappings.Single(m => m.Key!.VirtualKey == 0xA0);
        Check(run.Action == MappedTouchAction.HoldUntilRelease, "hold maps to hold-until-release");
        Check(s.Mappings.Single(m => m.Key!.VirtualKey == 0x26).Key!.Extended, "arrow keys are extended");
        Check(s.Mappings.All(m => m.Validate() is null), "all imported entries validate");

        var noWasd = PulsoProfileImport.Import(Profile.Replace("\"wasd\":true", "\"wasd\":false"), current);
        Check(!noWasd.Settings.Game.Enabled, "wasd off disables game stick");

        // A profile from before the settings block existed still imports with defaults.
        var legacy = PulsoProfileImport.Import(
            """{"version":1,"name":"Old","ratio":2,"bindings":[{"name":"Saltar","key":"Space","kind":"tap","x":0.9,"y":0.8,"size":12}]}""",
            current);
        Check(legacy.Settings is { Enabled: true, SuppressOriginalKey: true } && legacy.Imported == 1, "legacy profile defaults");

        foreach (var bad in new[] { "{}", "[]", """{"version":2,"bindings":[]}""",
                     """{"version":1,"bindings":[{"name":"x","key":"KeyA","kind":"tap","x":2,"y":0}]}""",
                     """{"version":1,"bindings":[{"name":"x","key":"KeyA","kind":"evil","x":0,"y":0}]}""",
                     new string(' ', PulsoProfileImport.MaximumBytes + 1) })
        {
            try { PulsoProfileImport.Import(bad, current); Check(false, "rejected invalid profile: " + bad[..Math.Min(40, bad.Length)]); }
            catch (Exception e) when (e is InvalidDataException or System.Text.Json.JsonException) { }
        }
        // BlueStacks game control file (.cfg): Dpad -> WASD stick, Pan -> camera + M1 fire, Tap -> keys.
        var blue = PulsoProfileImport.Import("""
            {"ControlSchemes":[{"Name":"other","Selected":false,"GameControls":[]},
             {"Name":"free fire","Selected":true,"GameControls":[
              {"Type":"Dpad","X":16.77,"Y":75.51,"KeyUp":"W","KeyDown":"S","KeyLeft":"A","KeyRight":"D","XRadius":8.11},
              {"Type":"Pan","X":75.06,"Y":50.21,"LButtonX":86.61,"LButtonY":86.65,"Sensitivity":1.0,"KeyAction":"MouseLButton"},
              {"Type":"Tap","X":97.5,"Y":74.04,"Key":"Space","Guidance":{"Key":"Jump"}},
              {"Type":"Tap","X":3.32,"Y":64.19,"Key":"Tab"},
              {"Type":"Tap","X":96.21,"Y":54.05,"Key":"MouseRButton"},
              {"Type":"Tap","X":10,"Y":10,"Key":"W"},
              {"Type":"Tap","X":87.27,"Y":63.61,"Key":"Space","Guidance":{"Key":"Interact"}},
              {"Type":"Tap","X":86.19,"Y":87.51,"Key":""}]}]}
            """, current);
        Check(blue.Name == "free fire" && blue.Settings.Enabled, "BlueStacks selected scheme");
        Check(blue.Settings.Game is { Enabled: true, StickX: 17, StickY: 76, StickRadius: 8, LookX: 75, LookY: 50, LookSpeed: 100 },
            "BlueStacks Dpad/Pan: " + blue.Settings.Game);
        Check(blue.Imported == 4 && blue.Settings.Mappings.All(m => m.Validate() is null && m.DeviceCoordinates), "BlueStacks taps imported");
        Check(blue.Settings.Mappings.Any(m => m.Key!.VirtualKey == 0x01 && m.Action == MappedTouchAction.HoldUntilRelease &&
            Math.Abs(m.X - .8661) < 1e-9), "BlueStacks fire button");
        Check(blue.Settings.Mappings.Any(m => m.Key!.VirtualKey == 0x09), "BlueStacks Tab key");
        Check(blue.Skipped.Count == 2 && blue.Skipped.Any(x => x.Contains("(W)")) && blue.Skipped.Any(x => x.StartsWith("Interact")),
            "BlueStacks WASD conflict and duplicate key skipped: " + string.Join(", ", blue.Skipped));
        Console.WriteLine("PULSO profile import: settings, game stick/look, key mapping, M1/M2 mouse buttons, BlueStacks .cfg and invalid input passed.");
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("PULSO profile import failed: " + name);
    }
}
