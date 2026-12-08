using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lumina.Core;
using Lumina.Models;
using Lumina.Services;
using Xunit;

namespace Lumina.Tests;

public class StepMathTests
{
    [Theory]
    [InlineData(50, 5, 50)]
    [InlineData(52, 5, 50)]
    [InlineData(53, 5, 55)]
    [InlineData(54, 10, 50)]
    [InlineData(56, 10, 60)]
    [InlineData(33, 20, 40)]
    [InlineData(27, 20, 20)]
    [InlineData(47, 1, 47)]
    public void RoundToStep_MatchesExpected(int current, int step, int expected)
    {
        Assert.Equal(expected, StepMath.RoundToStep(current, step));
    }

    [Theory]
    [InlineData("luminance", 0x10)]
    [InlineData("contrast", 0x12)]
    [InlineData("volume", 0x62)]
    [InlineData("input", 0x60)]
    [InlineData("0x10", 0x10)]
    [InlineData("0x60", 0x60)]
    [InlineData("27", 27)]
    [InlineData("unknown_param", 0x10)]
    public void ParseVcpCode_HandlesPresetsAndHex(string input, byte expected)
    {
        Assert.Equal(expected, StepMath.ParseVcpCode(input, 0x10));
    }
}

public class ThrottleEngineTests
{
    [Fact]
    public async Task RapidUpdates_ExecuteLeadingImmediatelyAndCoalesceTrailing()
    {
        var writes = new ConcurrentQueue<(int displayId, int value)>();
        using var engine = new ThrottleEngine(
            () => TimeSpan.FromMilliseconds(120),
            (id, val) => writes.Enqueue((id, val)));

        engine.Enqueue(1, 20);
        await Task.Delay(25);
        engine.Enqueue(1, 25);
        engine.Enqueue(1, 30);
        engine.Enqueue(1, 35);

        await Task.Delay(220);

        var recorded = writes.ToArray();
        Assert.Equal(2, recorded.Length);
        Assert.Equal((1, 20), recorded[0]);
        Assert.Equal((1, 35), recorded[1]);
    }
}

public class KeyBindingTests
{
    [Fact]
    public void KeyBinding_RespectsExactModifiers()
    {
        var binding = new KeyBinding { VirtualKey = 0x73, Ctrl = true, Alt = true }; // Ctrl+Alt+F4
        Assert.True(binding.Matches(0x73, 0, ctrl: true, alt: true, shift: false, win: false));
        Assert.False(binding.Matches(0x73, 0, ctrl: false, alt: true, shift: false, win: false)); // Never match bare Alt+F4
    }

    [Fact]
    public void MediaKeyWithoutModifiers_MatchesEvenIfModifierHeld()
    {
        var binding = new KeyBinding { VirtualKey = 0xAF }; // VK_VOLUME_UP
        Assert.True(binding.Matches(0xAF, 0, ctrl: false, alt: false, shift: false, win: false));
        Assert.True(binding.Matches(0xAF, 0, ctrl: false, alt: false, shift: true, win: false));
    }

    [Fact]
    public void HidConsumerBrightnessKey_MatchesConsumerOnlyAndFormatsCleanly()
    {
        var up = new KeyBinding { VirtualKey = -1, HidConsumerUsage = KeyBinding.HidUsageBrightnessUp };
        var down = new KeyBinding { VirtualKey = -1, HidConsumerUsage = KeyBinding.HidUsageBrightnessDown };

        Assert.True(up.IsBound);
        Assert.True(down.IsBound);
        Assert.True(up.MatchesHidConsumer(0x006F));
        Assert.False(up.MatchesHidConsumer(0x0070));
        // Must never collide with standard keyboard VK 0x6F (VK_DIVIDE)
        Assert.False(up.Matches(0x6F, 0, ctrl: false, alt: false, shift: false, win: false));
        Assert.Equal("亮度增加键 (HID 0x6F)", up.ToDisplayString());
        Assert.Equal("亮度降低键 (HID 0x70)", down.ToDisplayString());
    }

    [Theory]
    [InlineData(0x00E9, true)]  // Volume Up -> VK_VOLUME_UP
    [InlineData(0x00EA, true)]  // Volume Down -> VK_VOLUME_DOWN
    [InlineData(0x00E2, true)]  // Mute -> VK_VOLUME_MUTE
    [InlineData(0x006F, false)] // Brightness Up -> HID Consumer only
    [InlineData(0x0070, false)] // Brightness Down -> HID Consumer only
    [InlineData(0x02A0, false)] // Launchpad -> HID Consumer only
    public void IsConsumerUsageTranslatedToVk_DistinguishesVkAndRawHid(ushort usage, bool expected)
    {
        Assert.Equal(expected, KeyBinding.IsConsumerUsageTranslatedToVk(usage));
    }

    [Fact]
    public void BidirectionalVkAndHidConsumerMatching_WorksAcrossChannels()
    {
        Assert.Equal(0xAF, KeyBinding.TryMapConsumerUsageToVirtualKey(0x00E9));
        Assert.Equal(0xAE, KeyBinding.TryMapConsumerUsageToVirtualKey(0x00EA));
        Assert.Equal(0xAD, KeyBinding.TryMapConsumerUsageToVirtualKey(0x00E2));
        Assert.Equal(-1, KeyBinding.TryMapConsumerUsageToVirtualKey(0x006F));
        Assert.Equal(-1, KeyBinding.TryMapConsumerUsageToVirtualKey(0x0070));

        var vkVolUp = new KeyBinding { VirtualKey = 0xAF };
        Assert.True(vkVolUp.MatchesHidConsumer(0x00E9));

        var modifiedVkVolUp = new KeyBinding { VirtualKey = 0xAF, Ctrl = true };
        Assert.False(modifiedVkVolUp.MatchesHidConsumer(0x00E9));

        var hidVolUp = new KeyBinding { VirtualKey = -1, HidConsumerUsage = 0x00E9 };
        Assert.True(hidVolUp.Matches(0xAF, 0, ctrl: false, alt: false, shift: false, win: false));
    }
}

public class SettingsModelTests
{
    [Fact]
    public void SettingsModel_PersistsReloadsAndResetsDefaults()
    {
        string path = Path.Combine(Path.GetTempPath(), $"lumina_settings_test_{Guid.NewGuid():N}.json");
        try
        {
            var m1 = new SettingsModel(path, syncRegistry: false);
            m1.BrightnessStep = 10;
            m1.HudStyle = HudStyle.Classic;
            m1.CaryAudioIP = "192.168.1.88";
            m1.InputSourceA = 15;
            m1.InputSourceAName = "DisplayPort";
            m1.KeyBrightnessUp = new KeyBinding { VirtualKey = -1, HidConsumerUsage = 0x0072 };

            var m2 = new SettingsModel(path, syncRegistry: false);
            Assert.Equal(10, m2.BrightnessStep);
            Assert.Equal(HudStyle.Classic, m2.HudStyle);
            Assert.Equal("192.168.1.88", m2.CaryAudioIP);
            Assert.Equal(15, m2.InputSourceA);
            Assert.Equal("DisplayPort", m2.InputSourceAName);
            Assert.Equal(0x0072, m2.KeyBrightnessUp.HidConsumerUsage);

            m2.ResetToDefaults();
            Assert.Equal(5, m2.BrightnessStep);
            Assert.Equal(HudStyle.Compact, m2.HudStyle);
            Assert.Equal(27, m2.InputSourceA);
            Assert.Equal(KeyBinding.HidUsageBrightnessUp, m2.KeyBrightnessUp.HidConsumerUsage);
            Assert.Equal(KeyBinding.HidUsageBrightnessDown, m2.KeyBrightnessDown.HidConsumerUsage);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}

public class CaryAudioControllerTests
{
    [Fact]
    public async Task CaryAudioController_ParsesStatusAndControlsVolumeViaTcp()
    {
        var receivedCommands = new List<string>();
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        int serverRawVolume = 20;

        var serverTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(cts.Token);
            await using var stream = client.GetStream();
            await stream.WriteAsync(Encoding.UTF8.GetBytes("OK MPD 0.35\n"), cts.Token);
            using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);

            while (!cts.IsCancellationRequested)
            {
                string? line = await reader.ReadLineAsync(cts.Token);
                if (line == null) break;
                lock (receivedCommands) receivedCommands.Add(line);

                string resp;
                if (line.Equals("status", StringComparison.OrdinalIgnoreCase))
                {
                    resp = $"volume: {serverRawVolume}\nstate: play\nOK\n";
                }
                else if (line.StartsWith("dmsvolume ", StringComparison.OrdinalIgnoreCase))
                {
                    serverRawVolume = int.Parse(line.Split(' ')[1]);
                    resp = "OK\n";
                }
                else
                {
                    resp = "OK\n";
                }

                await stream.WriteAsync(Encoding.UTF8.GetBytes(resp), cts.Token);
            }
        }, cts.Token);

        string settingsPath = Path.Combine(Path.GetTempPath(), $"lumina_cary_test_{Guid.NewGuid():N}.json");
        try
        {
            var settings = new SettingsModel(settingsPath, syncRegistry: false);
            using var controller = new CaryAudioController(settings);

            bool connected = await controller.ConnectAsync("127.0.0.1", port);
            Assert.True(connected);

            await Task.Delay(120, cts.Token);
            Assert.Equal(20, controller.CurrentVolume);
            Assert.Equal(50, controller.CurrentVolumePercentage);

            int afterUp = await controller.IncreaseVolumeAsync(10);
            Assert.Equal(60, afterUp);
            Assert.Equal(24, controller.CurrentVolume);

            int afterMute = await controller.ToggleMuteAsync();
            Assert.Equal(0, afterMute);
            Assert.Equal(0, controller.CurrentVolume);

            int afterRestore = await controller.ToggleMuteAsync();
            Assert.Equal(60, afterRestore);
            Assert.Equal(24, controller.CurrentVolume);
        }
        finally
        {
            listener.Stop();
            try { await serverTask; } catch { }
            if (File.Exists(settingsPath)) File.Delete(settingsPath);
        }
    }
}

public class InputSourceTests
{
    [Theory]
    [InlineData(0x0F0F, 15)]
    [InlineData(0x1919, 25)]
    [InlineData(0x001B, 27)]
    [InlineData(0x1111, 17)]
    public void ExtractActiveInputCode_ExtractsLowByteCleanly(int rawReply, int expectedCode)
    {
        Assert.Equal(expectedCode, InputSourcePresets.ExtractActiveInputCode(rawReply));
    }

    [Fact]
    public void DescribeCode_FormatsKnownAndUnknownCodes()
    {
        Assert.Equal("25 (0x19 · Thunderbolt / USB-C)", InputSourcePresets.DescribeCode(25));
        Assert.Equal("15 (0x0F · DisplayPort)", InputSourcePresets.DescribeCode(15));
        Assert.Equal("29 (0x1D)", InputSourcePresets.DescribeCode(29));
    }

    [Theory]
    [InlineData(15, 0, 25, 15, 0)]   // Hardware on DP (B) -> switch immediately to TB/USB-C (A) on first press
    [InlineData(25, 1, 25, 15, 1)]   // Hardware on TB/USB-C (A) -> switch to DP (B)
    [InlineData(17, 0, 25, 15, 1)]   // Unknown hardware port -> fallback to toggling memory index 0 -> 1
    [InlineData(null, 1, 25, 15, 0)] // Unavailable DDC read -> toggle memory index 1 -> 0
    public void ChooseNextInputIndex_HonorsHardwareActivePortFirst(
        int? hardwareActiveVcp, int lastMemoryIndex, int sourceA, int sourceB, int expectedNextIndex)
    {
        int actual = InputSourcePresets.ChooseNextInputIndex(hardwareActiveVcp, lastMemoryIndex, sourceA, sourceB);
        Assert.Equal(expectedNextIndex, actual);
    }
}
