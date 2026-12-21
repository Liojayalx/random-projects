using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using IPhoneMirror.App.Localization;
using IPhoneMirror.App.Services;
using IPhoneMirror.App.Updater;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace IPhoneMirror.App.Windows;

// Hosts the PULSO control editor (embedded Pulso.html) inside the app. The page is
// served from a private virtual host, never from a network or local HTTP server, and
// "Aplicar a Pulso" hands the profile to the native keyboard mapping.
internal sealed class PulsoEditorWindow : Window
{
    private const string Host = "pulso.editor";
    private static readonly Uri Start = new($"https://{Host}/Pulso.html");
    private readonly Func<KeyboardMappingSettings> _current;
    private readonly Func<KeyboardMappingSettings, string?> _apply;
    private readonly Func<string, JsonElement, Task<object?>>? _command;
    internal event Action<bool, string>? Applied;
    internal WebView2 View => _view;
    private readonly WebView2 _view = new() { DefaultBackgroundColor = System.Drawing.Color.FromArgb(12, 14, 18) };

    internal PulsoEditorWindow(Func<KeyboardMappingSettings> current, Func<KeyboardMappingSettings, string?> apply,
        Func<string, JsonElement, Task<object?>>? command = null)
    {
        (_current, _apply, _command) = (current, apply, command);
        Title = LocalizationService.Get("PulsoEditorTitle");
        Width = 1280;
        Height = 820;
        MinWidth = 720;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(12, 14, 18));
        Content = _view;
        AppIdentity.Attach(this);
        Loaded += async (_, _) => await InitializeAsync();
        Closed += (_, _) => _view.Dispose();
    }

    private async Task InitializeAsync()
    {
        try
        {
            var root = Path.Combine(UpdateSettingsStore.UserDataDirectory, "PulsoEditor");
            var site = Path.Combine(root, "site");
            Directory.CreateDirectory(site);
            using (var page = typeof(PulsoEditorWindow).Assembly.GetManifestResourceStream("IPhoneMirror.App.PulsoEditor.html")
                ?? throw new FileNotFoundException("Embedded PULSO editor is missing."))
            await using (var file = File.Create(Path.Combine(site, "Pulso.html")))
                await page.CopyToAsync(file);

            var environment = await CoreWebView2Environment.CreateAsync(null, Path.Combine(root, "WebView2"));
            await _view.EnsureCoreWebView2Async(environment);
            var web = _view.CoreWebView2;
            web.Settings.AreDevToolsEnabled = false;
            web.Settings.AreDefaultContextMenusEnabled = false;
            web.Settings.IsStatusBarEnabled = false;
            web.Settings.IsZoomControlEnabled = false;
            web.Settings.AreBrowserAcceleratorKeysEnabled = false;
            web.SetVirtualHostNameToFolderMapping(Host, site, CoreWebView2HostResourceAccessKind.Deny);
            web.NavigationStarting += (_, e) =>
            {
                if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) || uri.Host != Host) e.Cancel = true;
            };
            // External links (such as the game's rules page) never open inside PULSO.
            web.NewWindowRequested += (_, e) => e.Handled = true;
            web.WebMessageReceived += OnMessage;
            web.Navigate(Start.AbsoluteUri);
        }
        catch (Exception error) when (error is WebView2RuntimeNotFoundException or IOException or
                                      UnauthorizedAccessException or COMException)
        {
            DiagnosticLogger.Warning("pulso_editor", "start_failed", ("type", error.GetType().Name));
            MessageBox.Show(this, LocalizationService.Get("PulsoEditorUnavailable"),
                LocalizationService.Get("PulsoEditorTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
        }
    }

    private void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        bool ok;
        string text;
        try
        {
            using var message = JsonDocument.Parse(e.WebMessageAsJson);
            if (message.RootElement.ValueKind == JsonValueKind.Object && _command is not null &&
                message.RootElement.TryGetProperty("type", out var command) && command.GetString() is { } name && name != "apply" &&
                message.RootElement.TryGetProperty("rid", out var rid) && rid.ValueKind == JsonValueKind.Number)
            {
                _ = RunCommandAsync(name, message.RootElement.Clone(), rid.GetInt32());
                return;
            }
            if (message.RootElement.ValueKind != JsonValueKind.Object ||
                !message.RootElement.TryGetProperty("type", out var type) || type.GetString() != "apply" ||
                !message.RootElement.TryGetProperty("profile", out var profile) || profile.ValueKind != JsonValueKind.String)
                return;
            var result = PulsoProfileImport.Import(profile.GetString()!, _current());
            var error = _apply(result.Settings);
            ok = error is null;
            text = error ?? LocalizationService.Format("PulsoImportDone", result.Name, result.Imported) +
                (result.Skipped.Count > 0 ? " " + LocalizationService.Format("PulsoImportSkipped", string.Join(", ", result.Skipped)) : "");
            DiagnosticLogger.ReverseControl("keyboard_mapping", ok ? "pulso_editor_applied" : "pulso_editor_rejected",
                ("count", result.Imported));
        }
        catch (Exception error) when (error is InvalidDataException or JsonException)
        {
            ok = false;
            text = LocalizationService.Get("PulsoImportInvalid");
        }
        _view.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "applied", ok, text }));
        Applied?.Invoke(ok, text);
    }

    private async Task RunCommandAsync(string name, JsonElement message, int rid)
    {
        object reply;
        try
        {
            reply = new { type = "reply", rid, ok = true, data = await _command!(name, message) };
        }
        catch (Exception error)
        {
            DiagnosticLogger.Warning("pulso_editor", "command_failed", ("command", name), ("type", error.GetType().Name));
            reply = new { type = "reply", rid, ok = false, error = error is InvalidDataException ? LocalizationService.Get("PulsoImportInvalid") : error.Message };
        }
        _view.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(reply));
    }
}
