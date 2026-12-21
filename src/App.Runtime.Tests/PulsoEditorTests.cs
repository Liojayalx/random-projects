using System.IO;
using System.Text.Json;
using System.Windows;
using IPhoneMirror.App.Services;
using IPhoneMirror.App.Windows;
using Microsoft.Web.WebView2.Core;

namespace IPhoneMirror.App.Runtime.Tests;

internal static partial class Program
{
    // Opens the built-in PULSO editor (WebView2), presses "Aplicar a Pulso" and checks
    // that the default Free Fire profile reaches the native keyboard mapping.
    private static int RunPulsoEditorTests(string output)
    {
        Directory.CreateDirectory(output);
        var app = new App { IsUiPreviewMode = true, ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();
        var saved = new KeyboardMappingSettings();
        (bool Ok, string Text)? applied = null;
        var window = new PulsoEditorWindow(() => saved, next => { saved = next; return null; });
        window.Applied += (ok, text) => applied = (ok, text);
        T Wait<T>(Task<T> task, string what)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (!task.IsCompleted && timer.Elapsed < TimeSpan.FromSeconds(60)) AdvanceDispatcher(TimeSpan.FromMilliseconds(50));
            if (!task.IsCompleted) throw new TimeoutException(what);
            return task.GetAwaiter().GetResult();
        }
        void Until(Func<bool> ready, string what)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (!ready() && timer.Elapsed < TimeSpan.FromSeconds(60)) AdvanceDispatcher(TimeSpan.FromMilliseconds(50));
            if (!ready()) throw new TimeoutException(what);
        }
        string Script(string js) => JsonSerializer.Deserialize<string>(Wait(window.View.CoreWebView2.ExecuteScriptAsync(js), js)) ?? "";
        try
        {
            window.Show();
            Until(() => window.View.CoreWebView2 is not null, "WebView2 did not initialize (runtime missing?)");
            Until(() => Script("document.readyState") == "complete" &&
                        Script("document.getElementById('connectlabel')?.textContent ?? ''") == "Aplicar a Pulso",
                "PULSO editor page did not load inside the app");
            var source = window.View.Source?.AbsoluteUri ?? "";
            if (source != "https://pulso.editor/Pulso.html") throw new InvalidOperationException("Unexpected editor URL: " + source);
            if (Script("String(!document.body.innerHTML.includes('Clave local'))") != "true")
                throw new InvalidOperationException("Editor still contains the Mirract key flow.");
            Script("document.getElementById('mapbtn').click(); 'ok'");
            AdvanceDispatcher(TimeSpan.FromMilliseconds(400));
            using (var shot = File.Create(Path.Combine(output, "pulso-editor-mapping.png")))
                Wait(window.View.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, shot).ContinueWith(_ => true), "screenshot");
            Script("document.getElementById('mapping').close(); document.getElementById('connect').click(); 'ok'");
            Until(() => applied is not null, "Aplicar a Pulso did not reach the app");
            if (applied is not { Ok: true }) throw new InvalidOperationException("Apply failed: " + applied?.Text);
            if (saved is not { Enabled: true, SuppressOriginalKey: true } || !saved.Game.Enabled || saved.Mappings.Count != 5)
                throw new InvalidOperationException($"Unexpected mapping: enabled={saved.Enabled} game={saved.Game} keys={saved.Mappings.Count}");
            Until(() => Script("document.getElementById('linkmsg').textContent") == "Aplicado en Pulso", "editor did not show the result");
            using (var shot = File.Create(Path.Combine(output, "pulso-editor-applied.png")))
                Wait(window.View.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, shot).ContinueWith(_ => true), "screenshot");
            File.WriteAllText(Path.Combine(output, "result.txt"),
                $"{applied.Value.Text}\nGame={saved.Game}\nKeys={string.Join(", ", saved.Mappings.Select(m => $"0x{m.Key!.VirtualKey:X2}:{m.Action}@{m.X:0.###},{m.Y:0.###}"))}\n");
            Console.WriteLine("PULSO editor: loaded in WebView2, Aplicar a Pulso applied 5 keys + WASD/camera to the native mapping. " + applied.Value.Text);
            return 0;
        }
        finally
        {
            window.Close();
        }
    }
}
