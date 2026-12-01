using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace OneMinusBuds.Bluetooth;

public sealed record BtPairedDevice(ulong Address, string Mac, string Name, bool Connected, bool HasVendorService);

/// <summary>
/// Discovers paired Windows Bluetooth Classic devices and checks vendor SDP services via Win32 Bluetooth APIs.
/// </summary>
public static class BtDeviceDiscovery
{
    private static readonly Guid[] VendorUuids =
    {
        Protocol.OpoCodec.SppUuidFallback,
        Protocol.OpoCodec.SppUuidPrimary
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct BLUETOOTH_DEVICE_SEARCH_PARAMS
    {
        public uint dwSize;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnAuthenticated;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnRemembered;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnUnknown;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnConnected;
        [MarshalAs(UnmanagedType.Bool)] public bool fIssueInquiry;
        public byte cTimeoutMultiplier;
        public IntPtr hRadio;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEMTIME
    {
        public ushort wYear, wMonth, wDayOfWeek, wDay, wHour, wMinute, wSecond, wMilliseconds;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct BLUETOOTH_DEVICE_INFO
    {
        public uint dwSize;
        public ulong Address;
        public uint ulClassofDevice;
        [MarshalAs(UnmanagedType.Bool)] public bool fConnected;
        [MarshalAs(UnmanagedType.Bool)] public bool fRemembered;
        [MarshalAs(UnmanagedType.Bool)] public bool fAuthenticated;
        public SYSTEMTIME stLastSeen;
        public SYSTEMTIME stLastUsed;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)] public string szName;
    }

    [DllImport("bthprops.cpl", SetLastError = true)]
    private static extern IntPtr BluetoothFindFirstDevice(ref BLUETOOTH_DEVICE_SEARCH_PARAMS pbtsp, ref BLUETOOTH_DEVICE_INFO pbtdi);

    [DllImport("bthprops.cpl", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BluetoothFindNextDevice(IntPtr hFind, ref BLUETOOTH_DEVICE_INFO pbtdi);

    [DllImport("bthprops.cpl", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BluetoothFindDeviceClose(IntPtr hFind);

    [DllImport("bthprops.cpl", SetLastError = true)]
    private static extern uint BluetoothEnumerateInstalledServices(
        IntPtr hRadio,
        ref BLUETOOTH_DEVICE_INFO pbtdi,
        ref uint pcServices,
        [Out] Guid[] pGuidServices);

    public static List<BtPairedDevice> GetPairedDevices()
    {
        var list = new List<BtPairedDevice>();
        var search = new BLUETOOTH_DEVICE_SEARCH_PARAMS
        {
            dwSize = (uint)Marshal.SizeOf<BLUETOOTH_DEVICE_SEARCH_PARAMS>(),
            fReturnAuthenticated = true,
            fReturnRemembered = true,
            fReturnConnected = true,
            fReturnUnknown = false,
            fIssueInquiry = false,
            cTimeoutMultiplier = 0,
            hRadio = IntPtr.Zero
        };

        var info = new BLUETOOTH_DEVICE_INFO
        {
            dwSize = (uint)Marshal.SizeOf<BLUETOOTH_DEVICE_INFO>()
        };

        IntPtr handle = BluetoothFindFirstDevice(ref search, ref info);
        if (handle == IntPtr.Zero) return list;

        try
        {
            do
            {
                bool hasVendor = false;
                var guids = new Guid[32];
                uint count = (uint)guids.Length;
                if (BluetoothEnumerateInstalledServices(IntPtr.Zero, ref info, ref count, guids) == 0)
                {
                    int n = (int)Math.Min(count, (uint)guids.Length);
                    for (int i = 0; i < n; i++)
                    {
                        if (Array.IndexOf(VendorUuids, guids[i]) >= 0)
                        {
                            hasVendor = true;
                            break;
                        }
                    }
                }

                string mac = FormatMac(info.Address);
                list.Add(new BtPairedDevice(info.Address, mac, info.szName ?? mac, info.fConnected, hasVendor));
            } while (BluetoothFindNextDevice(handle, ref info));
        }
        finally
        {
            BluetoothFindDeviceClose(handle);
        }

        return list;
    }

    public static string FormatMac(ulong address)
    {
        var bytes = BitConverter.GetBytes(address);
        return $"{bytes[5]:X2}:{bytes[4]:X2}:{bytes[3]:X2}:{bytes[2]:X2}:{bytes[1]:X2}:{bytes[0]:X2}";
    }

    public static ulong ParseMac(string mac)
    {
        string hex = mac.Replace(":", "").Replace("-", "").Trim();
        return Convert.ToUInt64(hex, 16);
    }
}
