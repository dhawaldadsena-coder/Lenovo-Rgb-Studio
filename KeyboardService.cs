namespace LoqRgbStudio.Net6;

public sealed class KeyboardService : IDisposable
{
    private readonly object _lock = new();
    private readonly Thread _workerThread;
    private readonly AutoResetEvent _wakeSignal = new(false);
    private readonly ManualResetEvent _shutdownSignal = new(false);
    private readonly RustDriverBridge _bridge = new();

    private LightingConfig _config;
    private bool _forceReconnect = true;
    private bool _pendingApply = true;
    private long _tick;
    private bool _keyboardAvailable;
    private DeviceStatus _status = new();

    public KeyboardService(LightingConfig initialConfig)
    {
        _config = initialConfig.Clone();
        _workerThread = new Thread(WorkerLoop)
        {
            IsBackground = true,
            Name = "KeyboardServiceWorker"
        };
        _workerThread.Start();
    }

    public event EventHandler<DeviceStatus>? StatusChanged;

    public void Apply(LightingConfig config)
    {
        lock (_lock)
        {
            _config = config.Clone();
            _tick = 0;
            _pendingApply = true;
        }

        _wakeSignal.Set();
    }

    public void Refresh()
    {
        lock (_lock)
        {
            _forceReconnect = true;
            _tick = 0;
            _pendingApply = true;
        }

        _wakeSignal.Set();
    }

    public DeviceStatus SnapshotStatus()
    {
        lock (_lock)
        {
            return new DeviceStatus
            {
                Connected = _status.Connected,
                StatusLine = _status.StatusLine,
                LastError = _status.LastError
            };
        }
    }

    public void Dispose()
    {
        _shutdownSignal.Set();
        _wakeSignal.Set();
        _workerThread.Join();
        _bridge.Dispose();
        _wakeSignal.Dispose();
        _shutdownSignal.Dispose();
    }

    private void WorkerLoop()
    {
        try
        {
            while (true)
            {
                var current = GetConfigSnapshot();

                if (_shutdownSignal.WaitOne(0))
                {
                    return;
                }

                EnsureKeyboard();
                if (_keyboardAvailable)
                {
                    try
                    {
                        if (current.Effect.IsHardware())
                        {
                            if (ConsumePendingApply())
                            {
                                var frame = current.Effect is EffectKind.Static or EffectKind.Breath
                                    ? EffectCatalog.ApplyBrightness(current.ZoneColors, current.Brightness)
                                    : current.ZoneColors;
                                _bridge.Apply(current, frame);
                                UpdateStatus(true, $"{current.Effect.ToLabel()} active", null);
                            }

                            WaitForSignal(600);
                        }
                        else
                        {
                            var frame = EffectCatalog.ApplyBrightness(
                                EffectCatalog.BuildSoftwareFrame(current, _tick++),
                                current.Brightness);
                            _bridge.Apply(current, frame);
                            MarkApplied();
                            UpdateStatus(true, $"{current.Effect.ToLabel()} active", null);
                            WaitForSignal(current.Effect.FrameDelayMs(current.Speed));
                        }
                    }
                    catch (Exception ex)
                    {
                        _bridge.Reset();
                        _keyboardAvailable = false;
                        lock (_lock)
                        {
                            _pendingApply = true;
                        }
                        UpdateStatus(false, "Lost connection to the keyboard, retrying", ex.Message);
                        WaitForSignal(500);
                    }
                }
                else
                {
                    WaitForSignal(800);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private LightingConfig GetConfigSnapshot()
    {
        lock (_lock)
        {
            return _config.Clone();
        }
    }

    private void EnsureKeyboard()
    {
        lock (_lock)
        {
            if (_forceReconnect)
            {
                _bridge.Reset();
                _keyboardAvailable = false;
                _forceReconnect = false;
                _pendingApply = true;
            }
        }

        if (_keyboardAvailable)
        {
            return;
        }

        try
        {
            _bridge.Probe();
            _keyboardAvailable = true;
            UpdateStatus(true, "Keyboard connected and ready", null);
        }
        catch (Exception ex)
        {
            _keyboardAvailable = false;
            UpdateStatus(false, "Waiting for a supported Lenovo 4-zone RGB keyboard", ex.Message);
        }
    }

    private bool ConsumePendingApply()
    {
        lock (_lock)
        {
            if (!_pendingApply)
            {
                return false;
            }

            _pendingApply = false;
            return true;
        }
    }

    private void MarkApplied()
    {
        lock (_lock)
        {
            _pendingApply = false;
        }
    }

    private void WaitForSignal(int delayMs)
    {
        var index = WaitHandle.WaitAny(new WaitHandle[] { _shutdownSignal, _wakeSignal }, delayMs);
        if (index == 0)
        {
            throw new OperationCanceledException();
        }
    }

    private void UpdateStatus(bool connected, string line, string? error)
    {
        DeviceStatus snapshot;
        lock (_lock)
        {
            _status = new DeviceStatus
            {
                Connected = connected,
                StatusLine = line,
                LastError = error
            };
            snapshot = new DeviceStatus
            {
                Connected = _status.Connected,
                StatusLine = _status.StatusLine,
                LastError = _status.LastError
            };
        }

        StatusChanged?.Invoke(this, snapshot);
    }
}
