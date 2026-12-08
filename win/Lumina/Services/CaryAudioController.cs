using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lumina.Core;
using Lumina.Models;

namespace Lumina.Services;

public sealed class CaryAudioController : IDisposable
{
    public static CaryAudioController Shared { get; } = new();

    private readonly SettingsModel _settings;
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly SemaphoreSlim _commandQueueLock = new(1, 1);
    private TcpClient? _client;
    private NetworkStream? _stream;
    private CancellationTokenSource? _connectionCts;
    private Timer? _heartbeatTimer;
    private Timer? _reconnectTimer;
    private string _targetIp = "";
    private int _targetPort = 6600;
    private int? _preMuteVolumePct;
    private volatile bool _isConnected;
    private volatile bool _isConnecting;
    private volatile bool _manualDisconnect;

    public int CurrentVolume { get; private set; }
    public bool IsConnected => _isConnected;

    public event Action<int>? VolumeChanged;
    public event Action<bool>? ConnectionStateChanged;

    public CaryAudioController() : this(SettingsModel.Shared)
    {
    }

    public CaryAudioController(SettingsModel settings)
    {
        _settings = settings;
    }

    public int CurrentVolumePercentage
    {
        get
        {
            int minVol = _settings.CaryVolumeMin;
            int maxVol = _settings.CaryVolumeMax;
            int range = Math.Max(1, maxVol - minVol);
            return StepMath.Clamp((int)Math.Round((CurrentVolume - minVol) / (double)range * 100.0), 0, 100);
        }
    }

    public async Task<bool> ConnectAsync(string ip, int port = 6600)
    {
        string trimmed = ip.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            ShanghaiLogger.Shared.Warning("Cary Audio IP 为空，取消连接");
            return false;
        }

        _targetIp = trimmed;
        _targetPort = port;
        _manualDisconnect = false;
        return await StartConnectionAsync(trimmed, port);
    }

    public void Disconnect()
    {
        _manualDisconnect = true;
        StopHeartbeat();
        StopReconnectTimer();
        CleanupConnection();
        _isConnected = false;
        _isConnecting = false;
        ConnectionStateChanged?.Invoke(false);
        ShanghaiLogger.Shared.Info("已断开 Cary Audio 连接");
    }

    public void HandleSystemWake()
    {
        if (string.IsNullOrWhiteSpace(_targetIp) && string.IsNullOrWhiteSpace(_settings.CaryAudioIP))
        {
            return;
        }
        ShanghaiLogger.Shared.Info("系统唤醒，主动重建 Cary Audio (AiOS) TCP 长连接...");
        string ip = string.IsNullOrWhiteSpace(_targetIp) ? _settings.CaryAudioIP : _targetIp;
        _ = ConnectAsync(ip, _targetPort);
    }

    private async Task<bool> StartConnectionAsync(string ip, int port)
    {
        await _lifecycleLock.WaitAsync();
        try
        {
            if (_isConnecting)
            {
                return _isConnected;
            }

            CleanupConnection();
            _isConnecting = true;
            _connectionCts = new CancellationTokenSource();

            var client = new TcpClient();
            client.NoDelay = true;
            ConfigureKeepAlive(client.Client);

            using var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(_connectionCts.Token);
            connectTimeout.CancelAfter(TimeSpan.FromSeconds(4));

            await client.ConnectAsync(ip, port, connectTimeout.Token);
            var stream = client.GetStream();

            _client = client;
            _stream = stream;
            _isConnected = true;
            _isConnecting = false;
            StopReconnectTimer();

            ShanghaiLogger.Shared.Info($"Cary Audio (AiOS) 套接字连接成功: {ip}:{port}");
            ConnectionStateChanged?.Invoke(true);

            // Consume initial "OK MPD ..." handshake greeting
            string greeting = await ReadLineAsync(stream, TimeSpan.FromSeconds(2));
            if (!string.IsNullOrEmpty(greeting))
            {
                ShanghaiLogger.Shared.Info($"Cary handshake: {greeting.Trim()}");
            }

            StartHeartbeat();
            _ = SyncStatusAsync();
            return true;
        }
        catch (Exception ex)
        {
            ShanghaiLogger.Shared.Error($"Cary Audio 套接字连接失败 ({ip}:{port}): {ex.Message}");
            _isConnecting = false;
            HandleConnectionDrop();
            return false;
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task<string> SendCommandAsync(string command, CancellationToken ct = default)
    {
        if (!_isConnected)
        {
            string ip = string.IsNullOrWhiteSpace(_targetIp) ? _settings.CaryAudioIP : _targetIp;
            if (string.IsNullOrWhiteSpace(ip)) return "";
            bool ok = await StartConnectionAsync(ip, _targetPort);
            if (!ok) return "";
        }

        await _commandQueueLock.WaitAsync(ct);
        try
        {
            var stream = _stream;
            if (stream == null || !_isConnected) return "";

            using var cmdTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cmdTimeout.CancelAfter(TimeSpan.FromSeconds(3));

            byte[] payload = Encoding.UTF8.GetBytes(command + "\n");
            await stream.WriteAsync(payload, cmdTimeout.Token);
            await stream.FlushAsync(cmdTimeout.Token);

            var sb = new StringBuilder();
            var buf = new byte[4096];
            while (!cmdTimeout.IsCancellationRequested)
            {
                int read = await stream.ReadAsync(buf.AsMemory(0, buf.Length), cmdTimeout.Token);
                if (read <= 0)
                {
                    HandleConnectionDrop();
                    return sb.ToString();
                }

                sb.Append(Encoding.UTF8.GetString(buf, 0, read));
                string accumulated = sb.ToString();
                if (accumulated.Contains("OK\n", StringComparison.Ordinal)
                    || accumulated.Contains("OK\r\n", StringComparison.Ordinal)
                    || accumulated.EndsWith("OK", StringComparison.Ordinal)
                    || accumulated.Contains("ACK", StringComparison.Ordinal))
                {
                    return accumulated;
                }
            }

            return sb.ToString();
        }
        catch (Exception ex)
        {
            ShanghaiLogger.Shared.Error($"Cary 命令 ({command}) 失败: {ex.Message}");
            HandleConnectionDrop();
            return "";
        }
        finally
        {
            _commandQueueLock.Release();
        }
    }

    public async Task SyncStatusAsync()
    {
        string cmd = string.IsNullOrWhiteSpace(_settings.TcpStatusCmd) ? "status" : _settings.TcpStatusCmd.Trim();
        string response = await SendCommandAsync(cmd);
        if (string.IsNullOrEmpty(response)) return;

        foreach (var line in response.Split('\n'))
        {
            if (line.StartsWith("volume:", StringComparison.OrdinalIgnoreCase))
            {
                var parts = line.Split(':', 2);
                if (parts.Length == 2 && int.TryParse(parts[1].Trim(), out int vol))
                {
                    CurrentVolume = vol;
                    VolumeChanged?.Invoke(CurrentVolumePercentage);
                }
            }
        }
    }

    public async Task<int> IncreaseVolumeAsync(int step = 5)
    {
        string upCmd = _settings.TcpVolUpCmd.Trim();
        if (!string.IsNullOrEmpty(upCmd))
        {
            await SendCommandAsync(upCmd);
            await SyncStatusAsync();
            return CurrentVolumePercentage;
        }

        int currentPct = CurrentVolumePercentage;
        int basePct = StepMath.RoundToStep(currentPct, step);
        int targetPct = Math.Min(100, basePct + step);
        return await SetVolumeByPercentageAsync(targetPct);
    }

    public async Task<int> DecreaseVolumeAsync(int step = 5)
    {
        string downCmd = _settings.TcpVolDownCmd.Trim();
        if (!string.IsNullOrEmpty(downCmd))
        {
            await SendCommandAsync(downCmd);
            await SyncStatusAsync();
            return CurrentVolumePercentage;
        }

        int currentPct = CurrentVolumePercentage;
        int basePct = StepMath.RoundToStep(currentPct, step);
        int targetPct = Math.Max(0, basePct - step);
        return await SetVolumeByPercentageAsync(targetPct);
    }

    public async Task<int> ToggleMuteAsync()
    {
        string muteCmd = _settings.TcpMuteCmd.Trim();
        if (!string.IsNullOrEmpty(muteCmd))
        {
            await SendCommandAsync(muteCmd);
            await SyncStatusAsync();
            return CurrentVolumePercentage;
        }

        int currentPct = CurrentVolumePercentage;
        if (currentPct > 0)
        {
            _preMuteVolumePct = currentPct;
            return await SetVolumeByPercentageAsync(0);
        }

        int restorePct = _preMuteVolumePct is > 0 ? _preMuteVolumePct.Value : 20;
        return await SetVolumeByPercentageAsync(restorePct);
    }

    public async Task<int> SetVolumeAsync(int rawVol)
    {
        int minVol = _settings.CaryVolumeMin;
        int maxVol = _settings.CaryVolumeMax;
        int clamped = StepMath.Clamp(rawVol, minVol, maxVol);

        string template = string.IsNullOrWhiteSpace(_settings.TcpVolSetCmd) ? "dmsvolume %d" : _settings.TcpVolSetCmd.Trim();
        string cmd = template.Replace("%d", clamped.ToString(), StringComparison.Ordinal);

        await SendCommandAsync(cmd);
        CurrentVolume = clamped;
        int pct = CurrentVolumePercentage;
        VolumeChanged?.Invoke(pct);
        return pct;
    }

    public async Task<int> SetVolumeByPercentageAsync(int pct)
    {
        int minVol = _settings.CaryVolumeMin;
        int maxVol = _settings.CaryVolumeMax;
        int clampedPct = StepMath.Clamp(pct, 0, 100);
        double range = Math.Max(1, maxVol - minVol);
        int targetRaw = minVol + (int)Math.Round(range * clampedPct / 100.0);
        await SetVolumeAsync(targetRaw);
        return clampedPct;
    }

    private void StartHeartbeat()
    {
        StopHeartbeat();
        _heartbeatTimer = new Timer(async _ =>
        {
            if (!_isConnected)
            {
                ScheduleReconnect();
                return;
            }
            string resp = await SendCommandAsync("ping");
            if (!resp.Contains("OK", StringComparison.Ordinal))
            {
                ShanghaiLogger.Shared.Warning($"AiOS 心跳未收到预期 OK: {resp}，重置连接...");
                HandleConnectionDrop();
            }
        }, null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(15));
    }

    private void StopHeartbeat()
    {
        _heartbeatTimer?.Dispose();
        _heartbeatTimer = null;
    }

    private void HandleConnectionDrop()
    {
        bool wasConnected = _isConnected;
        _isConnected = false;
        _isConnecting = false;
        CleanupConnection();
        if (wasConnected)
        {
            ConnectionStateChanged?.Invoke(false);
        }
        if (!_manualDisconnect)
        {
            ScheduleReconnect();
        }
    }

    private void ScheduleReconnect()
    {
        if (_manualDisconnect || string.IsNullOrWhiteSpace(_targetIp)) return;
        if (_reconnectTimer != null) return;

        _reconnectTimer = new Timer(_ =>
        {
            StopReconnectTimer();
            if (!_manualDisconnect && !_isConnected && !_isConnecting && !string.IsNullOrWhiteSpace(_targetIp))
            {
                ShanghaiLogger.Shared.Info($"执行自动重连 Cary Audio: {_targetIp}:{_targetPort}");
                _ = StartConnectionAsync(_targetIp, _targetPort);
            }
        }, null, TimeSpan.FromSeconds(5), Timeout.InfiniteTimeSpan);
    }

    private void StopReconnectTimer()
    {
        _reconnectTimer?.Dispose();
        _reconnectTimer = null;
    }

    private void CleanupConnection()
    {
        try { _connectionCts?.Cancel(); } catch { }
        try { _connectionCts?.Dispose(); } catch { }
        _connectionCts = null;

        try { _stream?.Dispose(); } catch { }
        _stream = null;

        try { _client?.Dispose(); } catch { }
        _client = null;
    }

    private static async Task<string> ReadLineAsync(NetworkStream stream, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        var buf = new byte[1024];
        try
        {
            int n = await stream.ReadAsync(buf.AsMemory(0, buf.Length), cts.Token);
            return n > 0 ? Encoding.UTF8.GetString(buf, 0, n) : "";
        }
        catch
        {
            return "";
        }
    }

    private static void ConfigureKeepAlive(Socket socket)
    {
        try
        {
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 10);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 5);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 3);
        }
        catch
        {
            // Older socket implementations may reject extended keepalive options
        }
    }

    public void Dispose()
    {
        Disconnect();
        _lifecycleLock.Dispose();
        _commandQueueLock.Dispose();
    }
}
