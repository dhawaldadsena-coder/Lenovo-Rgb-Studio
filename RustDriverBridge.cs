using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace LoqRgbStudio.Net6;

public sealed class RustDriverBridge : IDisposable
{
    private readonly object _sync = new();
    private readonly string _helperPath;
    private Process? _process;
    private StreamWriter? _stdin;
    private StreamReader? _stdout;

    public RustDriverBridge()
    {
        _helperPath = ResolveHelperPath();
    }

    public void Probe()
    {
        lock (_sync)
        {
            EnsureProcess();
            SendCommandLocked("probe");
        }
    }

    public void Apply(LightingConfig config, ZoneColor[] frame)
    {
        var effect = config.Effect.IsHardware() ? config.Effect switch
        {
            EffectKind.Static => "static",
            EffectKind.Breath => "breath",
            EffectKind.Smooth => "smooth",
            EffectKind.LeftWave => "left-wave",
            EffectKind.RightWave => "right-wave",
            _ => "static"
        } : "static";

        var colors = string.Join(",", frame.SelectMany(color => new[] { color.R, color.G, color.B }));
        var command =
            $"apply {effect} {Math.Clamp(config.Speed, 1, 4).ToString(CultureInfo.InvariantCulture)} {Math.Clamp(config.Brightness, 1, 2).ToString(CultureInfo.InvariantCulture)} {colors}";

        lock (_sync)
        {
            EnsureProcess();
            SendCommandLocked(command);
        }
    }

    public void Reset()
    {
        lock (_sync)
        {
            ShutdownLocked();
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            ShutdownLocked();
        }
    }

    private void EnsureProcess()
    {
        if (_process is { HasExited: false } && _stdin is not null && _stdout is not null)
        {
            return;
        }

        ShutdownLocked();

        var startInfo = new ProcessStartInfo
        {
            FileName = _helperPath,
            Arguments = "serve",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            RedirectStandardInput = true,
            StandardErrorEncoding = Encoding.UTF8,
            StandardOutputEncoding = Encoding.UTF8,
        };

        _process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start the Rust keyboard helper.");
        _stdin = _process.StandardInput;
        _stdout = _process.StandardOutput;

        var ready = _stdout.ReadLine();
        if (!string.Equals(ready, "READY", StringComparison.Ordinal))
        {
            var stderr = _process.StandardError.ReadToEnd().Trim();
            ShutdownLocked();
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(stderr) ? ready ?? "Rust helper did not initialize." : stderr);
        }
    }

    private void SendCommandLocked(string command)
    {
        if (_process is null || _stdin is null || _stdout is null)
        {
            throw new InvalidOperationException("Rust helper session is not available.");
        }

        _stdin.WriteLine(command);
        _stdin.Flush();

        var response = _stdout.ReadLine();
        if (string.IsNullOrWhiteSpace(response))
        {
            var stderr = _process.StandardError.ReadToEnd().Trim();
            ShutdownLocked();
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(stderr) ? "Rust helper returned no response." : stderr);
        }

        if (!response.StartsWith("OK", StringComparison.Ordinal))
        {
            var message = response.StartsWith("ERR:", StringComparison.OrdinalIgnoreCase)
                ? response[4..].Trim()
                : response.Trim();
            ShutdownLocked();
            throw new InvalidOperationException(message);
        }
    }

    private void ShutdownLocked()
    {
        try
        {
            if (_process is { HasExited: false } && _stdin is not null)
            {
                _stdin.WriteLine("exit");
                _stdin.Flush();
                _process.WaitForExit(1000);
            }
        }
        catch
        {
        }

        try
        {
            if (_process is { HasExited: false })
            {
                _process.Kill(true);
            }
        }
        catch
        {
        }

        _stdin?.Dispose();
        _stdout?.Dispose();
        _process?.Dispose();
        _stdin = null;
        _stdout = null;
        _process = null;
    }

    private static string ResolveHelperPath()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "loq-rgb-helper.exe"),
            Path.Combine(AppContext.BaseDirectory, "loq-rgb-helper", "loq-rgb-helper.exe"),
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "loq-rgb-helper", "target", "release", "loq-rgb-helper.exe"),
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "loq-rgb-helper", "target", "debug", "loq-rgb-helper.exe"),
            Path.Combine(Environment.CurrentDirectory, "loq-rgb-helper", "target", "release", "loq-rgb-helper.exe"),
            Path.Combine(Environment.CurrentDirectory, "loq-rgb-helper", "target", "debug", "loq-rgb-helper.exe"),
        };

        foreach (var candidate in candidates.Select(Path.GetFullPath))
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException("Could not find loq-rgb-helper.exe. Build the helper first.");
    }
}
