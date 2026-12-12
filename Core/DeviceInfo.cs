using System;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
namespace DiskLens;

internal static class DeviceInfo
{
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle disk, uint code, byte[] input, int inputSize, byte[] result, int max, out int size, IntPtr unused);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool GetVolumeNameForVolumeMountPointW(string mount, StringBuilder name, int size);
    public static bool IsUsb(string root)
    {
        using var disk = Win.CreateFileW(@"\\.\" + root.Substring(0, 2), 0, 7, IntPtr.Zero, 3, 0, IntPtr.Zero);
        var result = new byte[1024];
        // STORAGE_DEVICE_DESCRIPTOR.BusType
        return !disk.IsInvalid && DeviceIoControl(disk, 0x002D1400, new byte[12], 12, result, result.Length, out int actual, IntPtr.Zero)
            && actual >= 32 && BitConverter.ToInt32(result, 28) is 7 or 12 or 13;
    }
    public static string ShadowInfo(string root)
    {
        var volume = new StringBuilder(128);
        if (!GetVolumeNameForVolumeMountPointW(root, volume, volume.Capacity))
            return null;
        try
        {
            int count = 0;
            DateTime latest = default;
            using var query = new ManagementObjectSearcher("SELECT VolumeName, InstallDate FROM Win32_ShadowCopy");
            query.Options.Timeout = TimeSpan.FromSeconds(3);
            using var copies = query.Get();
            foreach (ManagementObject item in copies)
                using (item)
                {
                    if (!F.Eq((string)item["VolumeName"], volume.ToString()))
                        continue;
                    count++;
                    if (item["InstallDate"] is string raw)
                    {
                        DateTime when = ManagementDateTimeConverter.ToDateTime(raw);
                        if (when > latest)
                            latest = when;
                    }
                }
            if (count == 0)
                return null;
            return count + L.T(" 个快照", " snapshots") + (latest == default ? "" : "   ·   " + latest.ToString("yyyy-MM-dd HH:mm"));
        }
        catch { return null; }
    }
}
