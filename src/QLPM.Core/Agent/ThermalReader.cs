using System.Runtime.InteropServices;
using QLPM.Core.Admin;

namespace QLPM.Core.Agent;

/// <summary>
/// Đọc nhiệt độ các "thermal zone" ACPI qua bộ đếm hiệu năng của Windows (\Thermal Zone Information(*)\...), không cần
/// WMI, quyền quản trị hay driver. Hạn chế: đây là cảm biến do BIOS khai báo (thường là bo mạch/vùng CPU), KHÔNG phải nhiệt
/// độ từng nhân CPU; nhiều máy để giá trị cố định hoặc không có vùng nào. Nhiệt độ nhân CPU thật cần driver đọc MSR
/// (kiểu WinRing0), loại driver Windows đã đưa vào danh sách chặn, nên QLPM không cài.
/// </summary>
public static class ThermalReader
{
    private const uint FmtDouble = 0x00000200;
    private const int MoreData = unchecked((int)0x800007D2);
    /// <summary>Ngoài khoảng này coi như cảm biến báo sai (0 K, 6553 K…).</summary>
    public const double MinValidCelsius = 1, MaxValidCelsius = 130;

    public static IReadOnlyList<ThermalReading> Read()
    {
        // "High Precision Temperature" (phần mười độ K) có từ Windows 10 1803; máy cũ chỉ có "Temperature" (độ K).
        var precise = ReadCounter(@"\Thermal Zone Information(*)\High Precision Temperature", 10.0);
        return precise.Count > 0 ? precise : ReadCounter(@"\Thermal Zone Information(*)\Temperature", 1.0);
    }

    /// <summary>Đổi giá trị đọc được (độ K × <paramref name="scale"/>) sang °C; null nếu vô lý.</summary>
    public static double? ToCelsius(double raw, double scale)
    {
        if (scale <= 0 || double.IsNaN(raw)) return null;
        double c = Math.Round(raw / scale - 273.15, 1);
        return c is >= MinValidCelsius and <= MaxValidCelsius ? c : null;
    }

    private static List<ThermalReading> ReadCounter(string path, double scale)
    {
        var list = new List<ThermalReading>();
        IntPtr query = IntPtr.Zero;
        try
        {
            if (PdhOpenQueryW(null, IntPtr.Zero, out query) != 0) return list;
            if (PdhAddEnglishCounterW(query, path, IntPtr.Zero, out var counter) != 0) return list;
            if (PdhCollectQueryData(query) != 0) return list;
            uint size = 0;
            int status = PdhGetFormattedCounterArrayW(counter, FmtDouble, ref size, out uint count, IntPtr.Zero);
            if (status != MoreData || size == 0) return list;
            IntPtr buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PdhGetFormattedCounterArrayW(counter, FmtDouble, ref size, out count, buffer) != 0) return list;
                int itemSize = Marshal.SizeOf<FmtItem>();
                for (int i = 0; i < count && i < 32; i++)
                {
                    var item = Marshal.PtrToStructure<FmtItem>(buffer + i * itemSize);
                    if (item.Value.CStatus is not (0 or 1)) continue; // PDH_CSTATUS_VALID_DATA / NEW_DATA
                    if (ToCelsius(item.Value.Value, scale) is not { } celsius) continue;
                    string zone = Marshal.PtrToStringUni(item.Name) ?? $"zone{i}";
                    list.Add(new ThermalReading(zone.TrimStart('\\'), celsius));
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
        finally
        {
            if (query != IntPtr.Zero) PdhCloseQuery(query);
        }
        return list;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FmtValue
    {
        public uint CStatus;
        public double Value;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FmtItem
    {
        public IntPtr Name;
        public FmtValue Value;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhOpenQueryW(string? source, IntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern int PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")] private static extern int PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, out uint count, IntPtr buffer);
    [DllImport("pdh.dll")] private static extern int PdhCloseQuery(IntPtr query);
}
