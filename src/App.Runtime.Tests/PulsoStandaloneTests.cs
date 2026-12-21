using System.Net;
using System.Windows;
using System.Net.Sockets;
using IPhoneMirror.App.Services.Automation;

namespace IPhoneMirror.App.Runtime.Tests;

internal static partial class Program
{
    // PULSO is standalone: enabling the former Automation API must not open a loopback listener.
    private static int RunPulsoNoAutomationApiTests()
    {
        var app = new App { IsUiPreviewMode = true, ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();
        var window = CreateWorkspaceTestWindow(app, includeNativePreview: false);
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(
            new System.Windows.Threading.DispatcherSynchronizationContext(window.Dispatcher));
        try
        {
            var port = FreeLoopbackPort();
            var configure = window.ConfigureAutomationAsync(
                new AutomationSettings { Enabled = true, Port = port }, save: false);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (!configure.IsCompleted && timer.Elapsed < TimeSpan.FromSeconds(10))
                AdvanceDispatcher(TimeSpan.FromMilliseconds(20));
            if (!configure.IsCompleted) throw new InvalidOperationException("Automation configure did not finish.");
            if (window.AutomationRunning) throw new InvalidOperationException("PULSO started the Automation API.");
            using var client = new TcpClient();
            var connected = false;
            try { client.Connect(IPAddress.Loopback, port); connected = true; }
            catch (SocketException) { }
            if (connected) throw new InvalidOperationException("PULSO opened a loopback API port.");
            var background = window.StartAutomationBackgroundAsync();
            if (!background.IsCompleted || window.AutomationRunning)
                throw new InvalidOperationException("Background automation mode started the API.");
            Console.WriteLine("PULSO standalone check passed: no Automation API listener.");
            return 0;
        }
        finally
        {
            window.Close();
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    private static int FreeLoopbackPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try { return ((IPEndPoint)listener.LocalEndpoint).Port; }
        finally { listener.Stop(); }
    }
}
