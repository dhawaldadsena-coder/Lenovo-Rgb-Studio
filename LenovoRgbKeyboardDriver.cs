using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace LoqRgbStudio.Net6;

public sealed class LenovoRgbKeyboard : IDisposable
{
    private static readonly KnownDeviceInfo[] KnownDeviceInfos =
    {
        new(0x048d, 0xc995, 0xff89, 0x00cc),
        new(0x048d, 0xc994, 0xff89, 0x00cc),
        new(0x048d, 0xc993, 0xff89, 0x00cc),
        new(0x048d, 0xc985, 0xff89, 0x00cc),
        new(0x048d, 0xc984, 0xff89, 0x00cc),
        new(0x048d, 0xc983, 0xff89, 0x00cc),
        new(0x048d, 0xc975, 0xff89, 0x00cc),
        new(0x048d, 0xc973, 0xff89, 0x00cc),
        new(0x048d, 0xc965, 0xff89, 0x00cc),
        new(0x048d, 0xc963, 0xff89, 0x00cc),
        new(0x048d, 0xc955, 0xff89, 0x00cc),
    };

    private readonly SafeFileHandle _handle;
    private LightingState _state = new();

    private LenovoRgbKeyboard(SafeFileHandle handle)
    {
        _handle = handle;
    }

    public static LenovoRgbKeyboard Open()
    {
        HidD_GetHidGuid(out var hidGuid);
        var deviceInfoSet = SetupDiGetClassDevs(ref hidGuid, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (deviceInfoSet == IntPtr.Zero || deviceInfoSet.ToInt64() == -1)
        {
            throw new InvalidOperationException("Could not enumerate HID devices.");
        }

        try
        {
            var index = 0;
            CandidateDevice? bestFallback = null;
            var interfaceData = new SP_DEVICE_INTERFACE_DATA
            {
                cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>()
            };

            while (SetupDiEnumDeviceInterfaces(deviceInfoSet, IntPtr.Zero, ref hidGuid, index, ref interfaceData))
            {
                index++;
                if (!TryGetDevicePath(deviceInfoSet, interfaceData, out var path) || string.IsNullOrWhiteSpace(path))
                {
                    continue;
                }

                var handle = CreateFile(
                    path,
                    GENERIC_READ | GENERIC_WRITE,
                    FILE_SHARE_READ | FILE_SHARE_WRITE,
                    IntPtr.Zero,
                    OPEN_EXISTING,
                    0,
                    IntPtr.Zero);

                if (handle.IsInvalid)
                {
                    continue;
                }

                if (!TryReadDeviceInfo(handle, out var attributes, out var caps))
                {
                    handle.Dispose();
                    continue;
                }

                if (IsExactSupportedKeyboard(attributes, caps))
                {
                    return new LenovoRgbKeyboard(handle);
                }

                if (IsSupportedProduct(attributes.ProductID))
                {
                    var score = ScoreFallbackCandidate(path, caps);
                    if (bestFallback is null || score > bestFallback.Score)
                    {
                        bestFallback?.Handle.Dispose();
                        bestFallback = new CandidateDevice(handle, path, score, attributes.ProductID, caps.UsagePage, caps.Usage);
                        continue;
                    }
                }

                handle.Dispose();
            }

            if (bestFallback is not null)
            {
                return new LenovoRgbKeyboard(bestFallback.Handle);
            }

            throw new InvalidOperationException("No supported Lenovo RGB keyboard was detected.");
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(deviceInfoSet);
        }
    }

    public void ApplyHardwareEffect(EffectKind effect, int speed, int brightness, ZoneColor[] colors)
    {
        _state.Speed = (byte)Math.Clamp(speed, 1, 4);
        _state.Brightness = (byte)Math.Clamp(brightness, 1, 2);
        _state.Colors = Flatten(colors);
        _state.Effect = effect switch
        {
            EffectKind.Static => BaseEffect.Static,
            EffectKind.Breath => BaseEffect.Breath,
            EffectKind.Smooth => BaseEffect.Smooth,
            EffectKind.LeftWave => BaseEffect.LeftWave,
            EffectKind.RightWave => BaseEffect.RightWave,
            _ => BaseEffect.Static
        };

        Refresh();
    }

    public void ApplyStaticFrame(int brightness, ZoneColor[] colors)
    {
        _state.Effect = BaseEffect.Static;
        _state.Brightness = (byte)Math.Clamp(brightness, 1, 2);
        _state.Colors = Flatten(colors);
        Refresh();
    }

    public void Dispose()
    {
        _handle.Dispose();
    }

    private void Refresh()
    {
        var payload = BuildPayload();
        if (!HidD_SetFeature(_handle, payload, payload.Length))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to send the RGB feature report.");
        }
    }

    private byte[] BuildPayload()
    {
        var payload = new byte[33];
        payload[0] = 0xcc;
        payload[1] = 0x16;
        payload[2] = _state.Effect switch
        {
            BaseEffect.Static => 0x01,
            BaseEffect.Breath => 0x03,
            BaseEffect.Smooth => 0x06,
            BaseEffect.LeftWave => 0x04,
            BaseEffect.RightWave => 0x04,
            _ => 0x01
        };
        payload[3] = _state.Speed;
        payload[4] = _state.Brightness;

        if (_state.Effect == BaseEffect.LeftWave)
        {
            payload[19] = 0x01;
        }
        else if (_state.Effect == BaseEffect.RightWave)
        {
            payload[18] = 0x01;
        }

        if (_state.Effect is BaseEffect.Static or BaseEffect.Breath)
        {
            Array.Copy(_state.Colors, 0, payload, 5, 12);
        }

        return payload;
    }

    private static byte[] Flatten(ZoneColor[] colors)
    {
        var output = new byte[12];
        for (var index = 0; index < 4; index++)
        {
            var triplet = colors[index].ToTriplet();
            Buffer.BlockCopy(triplet, 0, output, index * 3, 3);
        }

        return output;
    }

    private static bool TryReadDeviceInfo(SafeFileHandle handle, out HIDD_ATTRIBUTES attributes, out HIDP_CAPS caps)
    {
        attributes = new HIDD_ATTRIBUTES
        {
            Size = Marshal.SizeOf<HIDD_ATTRIBUTES>()
        };
        caps = default;

        if (!HidD_GetAttributes(handle, ref attributes))
        {
            return false;
        }

        if (!HidD_GetPreparsedData(handle, out var preparsed))
        {
            return false;
        }

        try
        {
            if (HidP_GetCaps(preparsed, out var deviceCaps) != 0)
            {
                return false;
            }

            caps = deviceCaps;
            return true;
        }
        finally
        {
            HidD_FreePreparsedData(preparsed);
        }
    }

    private static bool IsExactSupportedKeyboard(HIDD_ATTRIBUTES attributes, HIDP_CAPS caps)
    {
        return KnownDeviceInfos.Any(known =>
            known.VendorId == attributes.VendorID
            && known.ProductId == attributes.ProductID
            && known.UsagePage == caps.UsagePage
            && known.Usage == caps.Usage);
    }

    private static bool IsSupportedProduct(ushort productId)
    {
        return KnownDeviceInfos.Any(known => known.ProductId == productId);
    }

    private static int ScoreFallbackCandidate(string path, HIDP_CAPS caps)
    {
        var score = 0;

        if (path.Contains("col01", StringComparison.OrdinalIgnoreCase))
        {
            score += 400;
        }
        else if (path.Contains("mi_01", StringComparison.OrdinalIgnoreCase))
        {
            score += 350;
        }
        else if (path.Contains("col02", StringComparison.OrdinalIgnoreCase))
        {
            score += 250;
        }
        else if (path.Contains("col03", StringComparison.OrdinalIgnoreCase))
        {
            score += 150;
        }

        if ((ushort)caps.UsagePage == 0xff89)
        {
            score += 200;
        }

        if ((ushort)caps.Usage == 0x00cc)
        {
            score += 200;
        }

        if (caps.FeatureReportByteLength >= 33)
        {
            score += 100;
        }

        return score;
    }

    private static bool TryGetDevicePath(IntPtr infoSet, SP_DEVICE_INTERFACE_DATA interfaceData, out string? path)
    {
        path = null;
        SetupDiGetDeviceInterfaceDetail(infoSet, ref interfaceData, IntPtr.Zero, 0, out var requiredSize, IntPtr.Zero);
        if (requiredSize == 0)
        {
            return false;
        }

        var detailBuffer = Marshal.AllocHGlobal(requiredSize);
        try
        {
            Marshal.WriteInt32(detailBuffer, IntPtr.Size == 8 ? 8 : 6);
            if (!SetupDiGetDeviceInterfaceDetail(infoSet, ref interfaceData, detailBuffer, requiredSize, out _, IntPtr.Zero))
            {
                return false;
            }

            path = Marshal.PtrToStringUni(IntPtr.Add(detailBuffer, 4));
            if (string.IsNullOrWhiteSpace(path) || !path.StartsWith(@"\\?\", StringComparison.Ordinal))
            {
                path = Marshal.PtrToStringUni(IntPtr.Add(detailBuffer, 8));
            }
            return !string.IsNullOrWhiteSpace(path);
        }
        finally
        {
            Marshal.FreeHGlobal(detailBuffer);
        }
    }

    private sealed record CandidateDevice(
        SafeFileHandle Handle,
        string Path,
        int Score,
        ushort ProductId,
        short UsagePage,
        short Usage);

    private readonly record struct KnownDeviceInfo(ushort VendorId, ushort ProductId, ushort UsagePage, ushort Usage);

    private enum BaseEffect
    {
        Static,
        Breath,
        Smooth,
        LeftWave,
        RightWave
    }

    private sealed class LightingState
    {
        public BaseEffect Effect { get; set; } = BaseEffect.Static;
        public byte Speed { get; set; } = 1;
        public byte Brightness { get; set; } = 2;
        public byte[] Colors { get; set; } = new byte[12];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDD_ATTRIBUTES
    {
        public int Size;
        public ushort VendorID;
        public ushort ProductID;
        public ushort VersionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDP_CAPS
    {
        public short Usage;
        public short UsagePage;
        public short InputReportByteLength;
        public short OutputReportByteLength;
        public short FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
        public short[] Reserved;
        public short NumberLinkCollectionNodes;
        public short NumberInputButtonCaps;
        public short NumberInputValueCaps;
        public short NumberInputDataIndices;
        public short NumberOutputButtonCaps;
        public short NumberOutputValueCaps;
        public short NumberOutputDataIndices;
        public short NumberFeatureButtonCaps;
        public short NumberFeatureValueCaps;
        public short NumberFeatureDataIndices;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        public int cbSize;
        public Guid InterfaceClassGuid;
        public int Flags;
        public IntPtr Reserved;
    }

    private const uint DIGCF_PRESENT = 0x00000002;
    private const uint DIGCF_DEVICEINTERFACE = 0x00000010;
    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;

    [DllImport("hid.dll")]
    private static extern void HidD_GetHidGuid(out Guid hidGuid);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool HidD_GetAttributes(SafeFileHandle hidDeviceObject, ref HIDD_ATTRIBUTES attributes);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool HidD_SetFeature(SafeFileHandle hidDeviceObject, byte[] reportBuffer, int reportBufferLength);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle hidDeviceObject, out IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

    [DllImport("hid.dll")]
    private static extern int HidP_GetCaps(IntPtr preparsedData, out HIDP_CAPS capabilities);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, string? enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiEnumDeviceInterfaces(
        IntPtr deviceInfoSet,
        IntPtr deviceInfoData,
        ref Guid interfaceClassGuid,
        int memberIndex,
        ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(
        IntPtr deviceInfoSet,
        ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData,
        IntPtr deviceInterfaceDetailData,
        int deviceInterfaceDetailDataSize,
        out int requiredSize,
        IntPtr deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);
}
