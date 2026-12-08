using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Lumina.Core;

/// <summary>
/// Leading-edge immediate write + trailing-edge coalescing throttle engine.
/// Mirrors the I2C bus protection behavior of the macOS BrightnessController.
/// </summary>
public sealed class ThrottleEngine : IDisposable
{
    private readonly Func<TimeSpan> _getInterval;
    private readonly Action<int, int> _writeAction;
    private readonly object _gate = new();
    private readonly Dictionary<int, DateTime> _lastWriteTime = new();
    private readonly Dictionary<int, int?> _pendingValues = new();
    private readonly Dictionary<int, Timer> _timers = new();
    private bool _disposed;

    public ThrottleEngine(Func<TimeSpan> getInterval, Action<int, int> writeAction)
    {
        _getInterval = getInterval ?? throw new ArgumentNullException(nameof(getInterval));
        _writeAction = writeAction ?? throw new ArgumentNullException(nameof(writeAction));
    }

    public void Enqueue(int displayId, int value)
    {
        var interval = _getInterval();
        if (interval < TimeSpan.Zero) interval = TimeSpan.Zero;

        lock (_gate)
        {
            if (_disposed) return;

            var now = DateTime.UtcNow;
            var elapsed = _lastWriteTime.TryGetValue(displayId, out var last)
                ? now - last
                : TimeSpan.MaxValue;

            if (elapsed >= interval)
            {
                _lastWriteTime[displayId] = now;
                _pendingValues.Remove(displayId);
                if (_timers.Remove(displayId, out var existing))
                {
                    existing.Dispose();
                }

                DispatchWriteAsync(displayId, value);
                return;
            }

            _pendingValues[displayId] = value;

            if (!_timers.ContainsKey(displayId))
            {
                var remaining = interval - elapsed;
                if (remaining < TimeSpan.FromMilliseconds(1))
                {
                    remaining = TimeSpan.FromMilliseconds(1);
                }

                var timer = new Timer(OnTimerTick, displayId, remaining, Timeout.InfiniteTimeSpan);
                _timers[displayId] = timer;
            }
        }
    }

    private void OnTimerTick(object? state)
    {
        if (state is not int displayId) return;

        int? pending = null;
        lock (_gate)
        {
            if (_disposed) return;

            if (_timers.Remove(displayId, out var timer))
            {
                timer.Dispose();
            }

            if (_pendingValues.TryGetValue(displayId, out var val) && val.HasValue)
            {
                pending = val.Value;
                _pendingValues.Remove(displayId);
                _lastWriteTime[displayId] = DateTime.UtcNow;
            }
        }

        if (pending.HasValue)
        {
            DispatchWriteAsync(displayId, pending.Value);
        }
    }

    private void DispatchWriteAsync(int displayId, int value)
    {
        Task.Run(() =>
        {
            try
            {
                _writeAction(displayId, value);
            }
            catch (Exception ex)
            {
                ShanghaiLogger.Shared.Error($"ThrottleEngine write failed (display={displayId}, val={value}): {ex.Message}");
            }
        });
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var timer in _timers.Values)
            {
                timer.Dispose();
            }
            _timers.Clear();
            _pendingValues.Clear();
        }
    }
}
