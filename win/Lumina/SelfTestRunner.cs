using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lumina.Core;
using Lumina.Models;
using Lumina.Services;

namespace Lumina;

internal static class SelfTestRunner
{
    public static int Run()
    {
        try
        {
            Console.WriteLine($"Lumina Windows Self-Test | Version: {GitBuildInfo.FullVersion}");

            // 1. Verify assets
            string icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
            string logoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "logo.png");
            if (!File.Exists(icoPath) || !File.Exists(logoPath))
            {
                Console.Error.WriteLine($"FAIL: Missing asset files ({icoPath}, {logoPath})");
                return 2;
            }
            Console.WriteLine($"[OK] Assets present: app.ico ({new FileInfo(icoPath).Length}B), logo.png ({new FileInfo(logoPath).Length}B)");

            // 2. Verify settings & logger
            var logger = ShanghaiLogger.Shared;
            logger.Info("Running --self-test verification");
            var settings = SettingsModel.Shared;
            Console.WriteLine($"[OK] Settings path ready, brightnessStep={settings.BrightnessStep}, log={logger.LogFilePath}");

            // 3. Verify monitor enumeration
            var screens = ScreenLocator.GetAllScreens();
            Console.WriteLine($"[OK] Detected {screens.Count} monitor(s):");
            foreach (var summary in ScreenLocator.AllDisplaySummaries())
            {
                Console.WriteLine($"     - {summary}");
            }

            // 4. Verify WASAPI audio device enumeration
            AudioOutputManager.Shared.RefreshAndEvaluate("Self-Test");
            var audioDevices = AudioOutputManager.Shared.OutputDevices;
            Console.WriteLine($"[OK] Detected {audioDevices.Count} audio output device(s):");
            foreach (var dev in audioDevices)
            {
                bool isCurrent = dev.Id == AudioOutputManager.Shared.CurrentOutputDevice?.Id;
                Console.WriteLine($"     - {(isCurrent ? "[默认] " : "")}{dev.Name} ({dev.TransportDescription})");
            }

            // 5. Verify WH_KEYBOARD_LL hook install/uninstall
            using (var hook = new KeyboardHookService())
            {
                bool started = hook.Start();
                if (!started)
                {
                    Console.Error.WriteLine("FAIL: KeyboardHookService.Start() returned false");
                    return 3;
                }
                hook.Stop();
            }
            Console.WriteLine("[OK] WH_KEYBOARD_LL hook install & clean uninstall succeeded");

            // 5.5 Verify Win32 NativeOsdSuppressor WinEventHook install/uninstall
            using (var osdSuppressor = new NativeOsdSuppressor())
            {
                bool started = osdSuppressor.Start();
                if (!started)
                {
                    Console.Error.WriteLine("FAIL: NativeOsdSuppressor.Start() returned false");
                    return 4;
                }
                osdSuppressor.Stop();
            }
            Console.WriteLine("[OK] NativeOsdSuppressor WinEventHook install & clean uninstall succeeded");

            // 6. Verify Cary Audio TCP loopback protocol
            VerifyCaryLoopbackAsync().GetAwaiter().GetResult();
            Console.WriteLine("[OK] Cary Audio TCP MPD loopback handshake & volume command succeeded");

            // 7. Verify Liquid-Glass layered HUD offscreen frame rendering
            using (var hud = new Lumina.Views.HudWindow())
            {
                hud.RenderTestFrame();
            }
            Console.WriteLine("[OK] Liquid-Glass layered HUD frame rendering succeeded");

            Console.WriteLine("SELF-TEST PASSED");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"SELF-TEST FAILED: {ex}");
            return 1;
        }
    }

    private static async Task VerifyCaryLoopbackAsync()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var serverTask = Task.Run(async () =>
        {
            using var serverClient = await listener.AcceptTcpClientAsync(cts.Token);
            await using var stream = serverClient.GetStream();
            var greeting = Encoding.UTF8.GetBytes("OK MPD 0.35\n");
            await stream.WriteAsync(greeting, cts.Token);
            using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);

            while (!cts.IsCancellationRequested)
            {
                string? line = await reader.ReadLineAsync(cts.Token);
                if (line == null) break;
                string resp = line.StartsWith("status", StringComparison.OrdinalIgnoreCase)
                    ? "volume: 20\nstate: play\nOK\n"
                    : "OK\n";
                var bytes = Encoding.UTF8.GetBytes(resp);
                await stream.WriteAsync(bytes, cts.Token);
            }
        }, cts.Token);

        try
        {
            string tempSettings = Path.Combine(Path.GetTempPath(), $"lumina_selftest_{Guid.NewGuid():N}.json");
            try
            {
                var testSettings = new SettingsModel(tempSettings, syncRegistry: false);
                using var controller = new CaryAudioController(testSettings);
                bool ok = await controller.ConnectAsync("127.0.0.1", port);
                if (!ok) throw new InvalidOperationException("Failed to connect to local mock Cary Audio server.");
                await Task.Delay(100, cts.Token);
                int pct = await controller.SetVolumeByPercentageAsync(75);
                if (pct != 75 || controller.CurrentVolume != 30)
                {
                    throw new InvalidOperationException($"Unexpected Cary volume state: pct={pct}, raw={controller.CurrentVolume}");
                }
            }
            finally
            {
                if (File.Exists(tempSettings)) File.Delete(tempSettings);
            }
        }
        finally
        {
            listener.Stop();
            try { await serverTask; } catch { }
        }
    }
}
