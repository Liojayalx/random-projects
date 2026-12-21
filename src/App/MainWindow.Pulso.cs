using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using IPhoneMirror.App.Interop;
using IPhoneMirror.App.Models;
using IPhoneMirror.App.Services;
using IPhoneMirror.App.Services.Automation;
using IPhoneMirror.App.Windows;

namespace IPhoneMirror.App;

// PULSO's main experience: the game control editor is the app window, and this
// (hidden) workspace is the engine behind it — USB devices, mirroring, touch
// control and the keyboard mapping. Commands arrive from the editor page.
public partial class MainWindow
{
    private PulsoEditorWindow? _pulsoHub;

    internal bool PulsoHubOpen => _pulsoHub is not null;

    internal void ShowPulsoHub()
    {
        if (_pulsoHub is not null) { _pulsoHub.Activate(); return; }
        ShowInTaskbar = false;
        new WindowInteropHelper(this).EnsureHandle();
        StartDeviceServices();
        _pulsoHub = new PulsoEditorWindow(() => _mappingSettings, ApplyKeyboardMapping, HandlePulsoCommandAsync)
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            WindowState = WindowState.Maximized,
        };
        _pulsoHub.Closed += (_, _) =>
        {
            _pulsoHub = null;
            if (!_shutdownStarted) ExitApplication();
        };
        _pulsoHub.Show();
    }

    private void ShowAdvancedWorkspace()
    {
        ShowInTaskbar = true;
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private async Task<object?> HandlePulsoCommandAsync(string command, JsonElement message)
    {
        string? Id() => message.TryGetProperty("id", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        DeviceViewModel Device() => _viewModel.Devices.FirstOrDefault(d => d.Udid == Id())
            ?? throw new InvalidOperationException("El iPhone ya no está conectado.");
        var backend = (IAutomationBackend)_viewModel;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        switch (command)
        {
            case "state":
            {
                var devices = new List<object>();
                foreach (var d in _viewModel.Devices.Where(d => !d.IsMediaCast))
                {
                    bool capturing = false, control = false;
                    try
                    {
                        var target = await backend.ResolveAsync(AutomationDeviceId.Encode(d.Udid), timeout.Token);
                        (capturing, control) = (target.Device.Capturing, target.Device.ControlAvailable);
                    }
                    catch (AutomationException) { }
                    devices.Add(new
                    {
                        id = d.Udid, name = d.DisplayName, usb = !d.IsWireless && !d.IsPairedNetwork,
                        ready = d.Ready, state = d.State.ToString(), capturing, control,
                    });
                }
                return new { devices };
            }
            case "connect":
            {
                var device = Device();
                var started = await _viewModel.StartBackgroundSessionAsync(device, timeout.Token);
                if (!started.Success) throw new InvalidOperationException(started.Message);
                string? controlMessage = null;
                try { await _viewModel.StartAutomationControlAsync(device.Udid, device.IsWireless || device.IsPairedNetwork, timeout.Token); }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    controlMessage = error.Message;
                }
                var target = await backend.ResolveAsync(AutomationDeviceId.Encode(device.Udid), timeout.Token);
                return new
                {
                    name = device.DisplayName, capturing = target.Device.Capturing, control = target.Device.ControlAvailable,
                    message = target.Device.ControlAvailable ? null : controlMessage ??
                        "Duplicación lista. Para enviar toques activa el Modo desarrollador en el iPhone y vuelve a conectar.",
                };
            }
            case "control":
            {
                var device = Device();
                string? failure = null;
                try { await _viewModel.StartAutomationControlAsync(device.Udid, device.IsWireless || device.IsPairedNetwork, timeout.Token); }
                catch (Exception error) when (error is not OperationCanceledException) { failure = error.Message; }
                var target = await backend.ResolveAsync(AutomationDeviceId.Encode(device.Udid), timeout.Token);
                return new
                {
                    control = target.Device.ControlAvailable,
                    message = target.Device.ControlAvailable ? null : failure ??
                        "El control táctil no se pudo iniciar. Activa el Modo desarrollador en el iPhone (Ajustes → Privacidad y seguridad), reinícialo y vuelve a intentarlo.",
                };
            }
            case "frame":
            {
                var shot = await backend.ResolveScreenshotAsync(AutomationDeviceId.Encode(Device().Udid), timeout.Token);
                if (await shot.Capture(timeout.Token) is not { } frame) return new { none = true };
                return new { data = EncodePreviewJpeg(frame), width = frame.Width, height = frame.Height };
            }
            case "play":
            {
                var device = Device();
                if (!message.TryGetProperty("profile", out var profile) || profile.ValueKind != JsonValueKind.String)
                    throw new InvalidDataException();
                var result = PulsoProfileImport.Import(profile.GetString()!, _mappingSettings);
                if (ApplyKeyboardMapping(result.Settings) is { } error) throw new InvalidOperationException(error);
                var shown = await _secondaryMirrors.ShowAsync(device, timeout.Token);
                if (!shown.Success) throw new InvalidOperationException(shown.Message);
                return new { imported = result.Imported, skipped = result.Skipped };
            }
            case "advanced":
                ShowAdvancedWorkspace();
                return new { };
            default:
                throw new InvalidOperationException("Comando desconocido.");
        }
    }

    // Small JPEG for the editor background; the game window keeps the full-rate D3D preview.
    private static string EncodePreviewJpeg(VideoFrame frame)
    {
        BitmapSource bitmap = ScreenshotService.CreateBitmap(frame);
        var scale = Math.Min(1.0, 1280.0 / Math.Max(bitmap.PixelWidth, bitmap.PixelHeight));
        if (scale < 1) bitmap = new TransformedBitmap(bitmap, new ScaleTransform(scale, scale));
        var encoder = new JpegBitmapEncoder { QualityLevel = 72 };
        encoder.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(bitmap, PixelFormats.Bgr24, null, 0)));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return "data:image/jpeg;base64," + Convert.ToBase64String(stream.ToArray());
    }
}
