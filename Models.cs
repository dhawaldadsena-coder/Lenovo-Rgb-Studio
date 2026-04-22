using MediaBrush = System.Windows.Media.Brush;
using MediaColor = System.Windows.Media.Color;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace LoqRgbStudio.Net6;

public enum EffectKind
{
    Static,
    Breath,
    Smooth,
    LeftWave,
    RightWave,
    SpectrumCycle,
    PulseBlend,
    ZoneWave,
    Strobe,
    RandomFlash,
    GradientDrift
}

public sealed class LightingConfig
{
    public EffectKind Effect { get; set; } = EffectKind.Static;
    public int Speed { get; set; } = 2;
    public int Brightness { get; set; } = 2;
    public ZoneColor[] ZoneColors { get; set; } = new[]
    {
        ZoneColor.FromHex("#FF6B00"),
        ZoneColor.FromHex("#F5FF5B"),
        ZoneColor.FromHex("#00D1FF"),
        ZoneColor.FromHex("#FF00C8"),
    };

    public LightingConfig Clone()
    {
        return new LightingConfig
        {
            Effect = Effect,
            Speed = Speed,
            Brightness = Brightness,
            ZoneColors = ZoneColors.Select(color => color with { }).ToArray()
        };
    }
}

public sealed class AppSettings
{
    public LightingConfig Current { get; set; } = new();
    public List<Preset> Presets { get; set; } = DefaultPresets();
    public bool SyncAllZones { get; set; }
    public bool ApplyAutomatically { get; set; } = true;

    private static List<Preset> DefaultPresets()
    {
        return new List<Preset>
        {
            new()
            {
                Name = "Gaming Red",
                Lighting = new LightingConfig
                {
                    Effect = EffectKind.Static,
                    ZoneColors = new[]
                    {
                        ZoneColor.FromHex("#E63946"),
                        ZoneColor.FromHex("#E63946"),
                        ZoneColor.FromHex("#E63946"),
                        ZoneColor.FromHex("#E63946"),
                    }
                }
            },
            new()
            {
                Name = "Cool Blue",
                Lighting = new LightingConfig
                {
                    Effect = EffectKind.Static,
                    ZoneColors = new[]
                    {
                        ZoneColor.FromHex("#1D4ED8"),
                        ZoneColor.FromHex("#2563EB"),
                        ZoneColor.FromHex("#38BDF8"),
                        ZoneColor.FromHex("#67E8F9"),
                    }
                }
            },
            new()
            {
                Name = "Sunset",
                Lighting = new LightingConfig
                {
                    Effect = EffectKind.GradientDrift,
                    Speed = 2,
                    ZoneColors = new[]
                    {
                        ZoneColor.FromHex("#F97316"),
                        ZoneColor.FromHex("#FB7185"),
                        ZoneColor.FromHex("#F59E0B"),
                        ZoneColor.FromHex("#FDE68A"),
                    }
                }
            },
            new()
            {
                Name = "Rainbow Wave",
                Lighting = new LightingConfig
                {
                    Effect = EffectKind.SpectrumCycle,
                    Speed = 3,
                    ZoneColors = new[]
                    {
                        ZoneColor.FromHex("#22D3EE"),
                        ZoneColor.FromHex("#818CF8"),
                        ZoneColor.FromHex("#F472B6"),
                        ZoneColor.FromHex("#FACC15"),
                    }
                }
            }
        };
    }
}

public sealed class Preset
{
    public string Name { get; set; } = string.Empty;
    public LightingConfig Lighting { get; set; } = new();
}

public sealed class DeviceStatus
{
    public bool Connected { get; set; }
    public string StatusLine { get; set; } = "Searching for supported Lenovo RGB hardware";
    public string? LastError { get; set; }
}

public sealed class NamedColorEntry
{
    public string Name { get; init; } = string.Empty;
    public ZoneColor Color { get; init; } = ZoneColor.FromRgb(0, 0, 0);
    public string Hex => Color.ToHex();
    public MediaBrush Brush => Color.ToBrush();
}

public readonly record struct ZoneColor(byte R, byte G, byte B)
{
    public static ZoneColor FromRgb(byte r, byte g, byte b) => new(r, g, b);

    public static ZoneColor FromHex(string hex)
    {
        if (!TryParse(hex, out var color))
        {
            throw new ArgumentException($"Invalid hex color: {hex}", nameof(hex));
        }

        return color;
    }

    public string ToHex() => $"#{R:X2}{G:X2}{B:X2}";

    public MediaColor ToMediaColor() => MediaColor.FromRgb(R, G, B);

    public MediaBrush ToBrush() => new SolidColorBrush(ToMediaColor());

    public byte[] ToTriplet() => new[] { R, G, B };

    public ZoneColor Blend(ZoneColor other, double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        return new ZoneColor(
            (byte)Math.Round(R + ((other.R - R) * t)),
            (byte)Math.Round(G + ((other.G - G) * t)),
            (byte)Math.Round(B + ((other.B - B) * t))
        );
    }

    public ZoneColor Scale(double factor)
    {
        factor = Math.Max(factor, 0.0);
        return new ZoneColor(
            (byte)Math.Clamp(Math.Round(R * factor), 0, 255),
            (byte)Math.Clamp(Math.Round(G * factor), 0, 255),
            (byte)Math.Clamp(Math.Round(B * factor), 0, 255)
        );
    }

    public static bool TryParse(string? input, out ZoneColor color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var normalized = input.Trim();
        if (normalized.StartsWith("#", StringComparison.Ordinal))
        {
            normalized = normalized[1..];
        }
        else if (normalized.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[2..];
        }

        if (normalized.Length == 3)
        {
            normalized = string.Concat(normalized.Select(ch => $"{ch}{ch}"));
        }

        if (normalized.Length != 6)
        {
            return false;
        }

        if (!byte.TryParse(normalized[0..2], System.Globalization.NumberStyles.HexNumber, null, out var r)
            || !byte.TryParse(normalized[2..4], System.Globalization.NumberStyles.HexNumber, null, out var g)
            || !byte.TryParse(normalized[4..6], System.Globalization.NumberStyles.HexNumber, null, out var b))
        {
            return false;
        }

        color = new ZoneColor(r, g, b);
        return true;
    }
}

public static class EffectCatalog
{
    public static IReadOnlyList<EffectKind> All { get; } = Enum.GetValues<EffectKind>();

    public static string ToLabel(this EffectKind effect) => effect switch
    {
        EffectKind.Static => "Static",
        EffectKind.Breath => "Breath",
        EffectKind.Smooth => "Smooth",
        EffectKind.LeftWave => "Left Wave",
        EffectKind.RightWave => "Right Wave",
        EffectKind.SpectrumCycle => "Spectrum Cycle",
        EffectKind.PulseBlend => "Pulse Blend",
        EffectKind.ZoneWave => "Zone Wave",
        EffectKind.Strobe => "Strobe",
        EffectKind.RandomFlash => "Random Flash",
        EffectKind.GradientDrift => "Gradient Drift",
        _ => effect.ToString()
    };

    public static string Description(this EffectKind effect) => effect switch
    {
        EffectKind.Static => "Solid colors with exact per-zone control.",
        EffectKind.Breath => "Firmware breathing effect using your selected colors.",
        EffectKind.Smooth => "Software-rendered rainbow fade with reliable low and high brightness.",
        EffectKind.LeftWave => "Software-rendered wave moving left across the zones.",
        EffectKind.RightWave => "Software-rendered wave moving right across the zones.",
        EffectKind.SpectrumCycle => "Software rainbow sweep tuned for four zones.",
        EffectKind.PulseBlend => "Smoothly blends each zone into the next color.",
        EffectKind.ZoneWave => "Rotates your four zone colors like a marquee.",
        EffectKind.Strobe => "High-contrast flash between your colors and black.",
        EffectKind.RandomFlash => "Random highlight bursts using your current palette.",
        EffectKind.GradientDrift => "Layered gradients that drift between adjacent zones.",
        _ => string.Empty
    };

    public static bool IsHardware(this EffectKind effect) =>
        effect is EffectKind.Static or EffectKind.Breath;

    public static int FrameDelayMs(this EffectKind effect, int speed)
    {
        var index = Math.Clamp(speed, 1, 4) - 1;
        return effect switch
        {
            EffectKind.SpectrumCycle => new[] { 140, 100, 70, 45 }[index],
            EffectKind.PulseBlend => new[] { 70, 50, 35, 24 }[index],
            EffectKind.ZoneWave => new[] { 240, 180, 120, 80 }[index],
            EffectKind.Strobe => new[] { 180, 120, 80, 40 }[index],
            EffectKind.RandomFlash => new[] { 260, 180, 110, 70 }[index],
            EffectKind.GradientDrift => new[] { 90, 60, 40, 28 }[index],
            _ => 350
        };
    }

    public static IReadOnlyList<NamedColorEntry> NamedColors { get; } = new List<NamedColorEntry>
    {
        new() { Name = "Scarlet", Color = ZoneColor.FromHex("#FF2400") },
        new() { Name = "Crimson", Color = ZoneColor.FromHex("#DC143C") },
        new() { Name = "Cherry", Color = ZoneColor.FromHex("#DE3163") },
        new() { Name = "Signal Red", Color = ZoneColor.FromHex("#D7263D") },
        new() { Name = "Coral", Color = ZoneColor.FromHex("#FF7F50") },
        new() { Name = "Neon Orange", Color = ZoneColor.FromHex("#FF6B00") },
        new() { Name = "Tangerine", Color = ZoneColor.FromHex("#F97316") },
        new() { Name = "Amber", Color = ZoneColor.FromHex("#FFBF00") },
        new() { Name = "Marigold", Color = ZoneColor.FromHex("#F59E0B") },
        new() { Name = "Gold", Color = ZoneColor.FromHex("#FFD700") },
        new() { Name = "Laser Lemon", Color = ZoneColor.FromHex("#F5FF5B") },
        new() { Name = "Chartreuse", Color = ZoneColor.FromHex("#DFFF00") },
        new() { Name = "Lime Punch", Color = ZoneColor.FromHex("#9EF01A") },
        new() { Name = "Toxic Green", Color = ZoneColor.FromHex("#39FF14") },
        new() { Name = "Matrix Green", Color = ZoneColor.FromHex("#00FF7F") },
        new() { Name = "Mint", Color = ZoneColor.FromHex("#98FF98") },
        new() { Name = "Emerald", Color = ZoneColor.FromHex("#50C878") },
        new() { Name = "Teal", Color = ZoneColor.FromHex("#008080") },
        new() { Name = "Aqua", Color = ZoneColor.FromHex("#00D1FF") },
        new() { Name = "Cyan", Color = ZoneColor.FromHex("#00FFFF") },
        new() { Name = "Sky Blue", Color = ZoneColor.FromHex("#38BDF8") },
        new() { Name = "Glacier", Color = ZoneColor.FromHex("#90E0EF") },
        new() { Name = "Cobalt", Color = ZoneColor.FromHex("#0047AB") },
        new() { Name = "Electric Blue", Color = ZoneColor.FromHex("#1F6BFF") },
        new() { Name = "Sapphire", Color = ZoneColor.FromHex("#0F52BA") },
        new() { Name = "Indigo", Color = ZoneColor.FromHex("#4B0082") },
        new() { Name = "Purple Haze", Color = ZoneColor.FromHex("#7B2CBF") },
        new() { Name = "Violet", Color = ZoneColor.FromHex("#8F00FF") },
        new() { Name = "Lavender", Color = ZoneColor.FromHex("#B57EDC") },
        new() { Name = "Orchid", Color = ZoneColor.FromHex("#DA70D6") },
        new() { Name = "Magenta", Color = ZoneColor.FromHex("#FF00C8") },
        new() { Name = "Fuchsia", Color = ZoneColor.FromHex("#FF00FF") },
        new() { Name = "Pink Glow", Color = ZoneColor.FromHex("#FF5DA2") },
        new() { Name = "Salmon", Color = ZoneColor.FromHex("#FA8072") },
        new() { Name = "Peach", Color = ZoneColor.FromHex("#FFCBA4") },
        new() { Name = "Rose Gold", Color = ZoneColor.FromHex("#B76E79") },
        new() { Name = "Copper", Color = ZoneColor.FromHex("#B87333") },
        new() { Name = "Sand", Color = ZoneColor.FromHex("#C2B280") },
        new() { Name = "Ivory", Color = ZoneColor.FromHex("#FFF8E7") },
        new() { Name = "Silver", Color = ZoneColor.FromHex("#C0C0C0") },
        new() { Name = "Steel", Color = ZoneColor.FromHex("#708090") },
        new() { Name = "Graphite", Color = ZoneColor.FromHex("#2F4F4F") },
        new() { Name = "Cloud", Color = ZoneColor.FromHex("#DDEAF6") },
        new() { Name = "Ice Blue", Color = ZoneColor.FromHex("#E0FFFF") },
        new() { Name = "Arctic White", Color = ZoneColor.FromHex("#F8F9FA") },
        new() { Name = "Coolors 264653", Color = ZoneColor.FromHex("#264653") },
        new() { Name = "Coolors 2A9D8F", Color = ZoneColor.FromHex("#2A9D8F") },
        new() { Name = "Coolors E9C46A", Color = ZoneColor.FromHex("#E9C46A") },
        new() { Name = "Coolors F4F1DE", Color = ZoneColor.FromHex("#F4F1DE") },
        new() { Name = "Coolors EAB69F", Color = ZoneColor.FromHex("#EAB69F") },
        new() { Name = "Coolors E07A5F", Color = ZoneColor.FromHex("#E07A5F") },
        new() { Name = "Coolors 3D405B", Color = ZoneColor.FromHex("#3D405B") },
        new() { Name = "Coolors 81B29A", Color = ZoneColor.FromHex("#81B29A") },
        new() { Name = "Coolors F2CC8F", Color = ZoneColor.FromHex("#F2CC8F") },
        new() { Name = "Coolors 5F4B8B", Color = ZoneColor.FromHex("#5F4B8B") },
        new() { Name = "Coolors 765273", Color = ZoneColor.FromHex("#765273") },
        new() { Name = "Coolors FF496C", Color = ZoneColor.FromHex("#FF496C") },
        new() { Name = "Coolors FF0A3B", Color = ZoneColor.FromHex("#FF0A3B") },
        new() { Name = "Coolors 0053B3", Color = ZoneColor.FromHex("#0053B3") },
        new() { Name = "Coolors 5386E4", Color = ZoneColor.FromHex("#5386E4") },
        new() { Name = "Coolors F39B6D", Color = ZoneColor.FromHex("#F39B6D") },
        new() { Name = "Coolors 00635D", Color = ZoneColor.FromHex("#00635D") },
        new() { Name = "Coolors 260C1A", Color = ZoneColor.FromHex("#260C1A") },
        new() { Name = "Soft Ivory", Color = ZoneColor.FromHex("#F8EDEB") },
        new() { Name = "Soft Blush", Color = ZoneColor.FromHex("#FCD5CE") },
        new() { Name = "Soft Apricot", Color = ZoneColor.FromHex("#F9DCC4") },
        new() { Name = "Soft Rose", Color = ZoneColor.FromHex("#FFCAD4") },
        new() { Name = "Soft Lilac", Color = ZoneColor.FromHex("#CDB4DB") },
        new() { Name = "Powder Blue", Color = ZoneColor.FromHex("#BDE0FE") },
        new() { Name = "Baby Blue", Color = ZoneColor.FromHex("#A2D2FF") },
        new() { Name = "Cotton Candy", Color = ZoneColor.FromHex("#FFC8DD") },
        new() { Name = "Pink Mist", Color = ZoneColor.FromHex("#FFAFCC") },
        new() { Name = "Light Mint", Color = ZoneColor.FromHex("#C4F1BE") },
        new() { Name = "Sage Mist", Color = ZoneColor.FromHex("#A2C3A4") },
        new() { Name = "Soft Sage", Color = ZoneColor.FromHex("#869D96") },
        new() { Name = "Pearl Cream", Color = ZoneColor.FromHex("#FAF3DD") },
        new() { Name = "Pale Olive", Color = ZoneColor.FromHex("#C8D5B9") },
        new() { Name = "Sea Foam", Color = ZoneColor.FromHex("#8FC0A9") },
        new() { Name = "Soft Teal", Color = ZoneColor.FromHex("#68B0AB") },
        new() { Name = "Off", Color = ZoneColor.FromHex("#000000") },
    };

    public static ZoneColor[] BuildSoftwareFrame(LightingConfig config, long tick)
    {
        return config.Effect switch
        {
            EffectKind.Smooth => Enumerable.Repeat(
                    Wheel((int)((tick * 6) % 256)),
                    4)
                .ToArray(),
            EffectKind.LeftWave => Enumerable.Range(0, 4)
                .Select(index => Wheel((int)((tick * 10 + index * 36) % 256)))
                .ToArray(),
            EffectKind.RightWave => Enumerable.Range(0, 4)
                .Select(index => Wheel((int)((tick * 10 + (3 - index) * 36) % 256)))
                .ToArray(),
            EffectKind.SpectrumCycle => Enumerable.Range(0, 4)
                .Select(index => Wheel((int)((tick * 7 + index * 48) % 256)))
                .ToArray(),
            EffectKind.PulseBlend => Enumerable.Range(0, 4)
                .Select(index =>
                {
                    var next = config.ZoneColors[(index + 1) % 4];
                    var mix = (Math.Sin(tick / 10.0) + 1.0) * 0.5;
                    return config.ZoneColors[index].Blend(next, mix);
                })
                .ToArray(),
            EffectKind.ZoneWave => Enumerable.Range(0, 4)
                .Select(index => config.ZoneColors[(index + 4 - ((int)tick % 4)) % 4])
                .ToArray(),
            EffectKind.Strobe => tick % 2 == 0
                ? config.ZoneColors.Select(color => color with { }).ToArray()
                : Enumerable.Repeat(ZoneColor.FromRgb(0, 0, 0), 4).ToArray(),
            EffectKind.RandomFlash => Enumerable.Range(0, 4)
                .Select(index => index == tick % 4 ? config.ZoneColors[index] : config.ZoneColors[index].Scale(0.18))
                .ToArray(),
            EffectKind.GradientDrift => Enumerable.Range(0, 4)
                .Select(index =>
                {
                    var phase = Math.Sin((tick / 14.0) + (index * 0.9));
                    var mix = (phase + 1.0) * 0.5;
                    return config.ZoneColors[index].Blend(config.ZoneColors[(index + 1) % 4], mix);
                })
                .ToArray(),
            _ => config.ZoneColors.Select(color => color with { }).ToArray()
        };
    }

    public static ZoneColor[] ApplyBrightness(ZoneColor[] colors, int brightness)
    {
        var factor = brightness switch
        {
            1 => 0.32,
            _ => 1.0
        };

        if (factor >= 0.999)
        {
            return colors.Select(color => color with { }).ToArray();
        }

        return colors.Select(color => color.Scale(factor)).ToArray();
    }

    private static ZoneColor Wheel(int position)
    {
        var p = 255 - position;
        if (p < 85)
        {
            return ZoneColor.FromRgb((byte)(255 - (p * 3)), 0, (byte)(p * 3));
        }

        if (p < 170)
        {
            p -= 85;
            return ZoneColor.FromRgb(0, (byte)(p * 3), (byte)(255 - (p * 3)));
        }

        p -= 170;
        return ZoneColor.FromRgb((byte)(p * 3), (byte)(255 - (p * 3)), 0);
    }
}
