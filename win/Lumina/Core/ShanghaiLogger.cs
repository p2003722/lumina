using System;
using System.Diagnostics;
using System.IO;

namespace Lumina.Core;

public sealed class ShanghaiLogger
{
    public static ShanghaiLogger Shared { get; } = new();

    private readonly object _lock = new();
    private readonly TimeZoneInfo _shanghaiZone;
    private readonly string _logFilePath;
    private const long MaxLogBytes = 2 * 1024 * 1024;

    public bool DebugEnabled { get; set; }

    private ShanghaiLogger()
    {
        _shanghaiZone = ResolveShanghaiTimeZone();
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Lumina");
        Directory.CreateDirectory(dir);
        _logFilePath = Path.Combine(dir, "lumina.log");
    }

    public string LogDirectory => Path.GetDirectoryName(_logFilePath)!;
    public string LogFilePath => _logFilePath;

    public void Info(string message) => Write("INFO", message);
    public void Warning(string message) => Write("WARN", message);
    public void Error(string message) => Write("ERROR", message);

    public void Debug(string message)
    {
        if (!DebugEnabled) return;
        Write("DEBUG", message);
    }

    public string CurrentTimestamp()
    {
        var shanghaiNow = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, _shanghaiZone);
        return shanghaiNow.ToString("yyyy-MM-dd HH:mm:ss");
    }

    private void Write(string level, string message)
    {
        var line = $"[{CurrentTimestamp()}] [{level}] {message}";
        System.Diagnostics.Debug.WriteLine(line);
        try
        {
            Console.WriteLine(line);
        }
        catch
        {
            // Ignore when running without console handle
        }

        lock (_lock)
        {
            try
            {
                if (File.Exists(_logFilePath))
                {
                    var info = new FileInfo(_logFilePath);
                    if (info.Length > MaxLogBytes)
                    {
                        var backup = _logFilePath + ".1";
                        File.Move(_logFilePath, backup, overwrite: true);
                    }
                }
                File.AppendAllText(_logFilePath, line + Environment.NewLine);
            }
            catch
            {
                // Logging must never crash caller
            }
        }
    }

    private static TimeZoneInfo ResolveShanghaiTimeZone()
    {
        foreach (var id in new[] { "Asia/Shanghai", "China Standard Time" })
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch
            {
                // Try fallback ID
            }
        }
        return TimeZoneInfo.CreateCustomTimeZone("Asia/Shanghai", TimeSpan.FromHours(8), "China Standard Time", "CST");
    }
}
