namespace QLPM.Agent;

/// <summary>
/// Logo QLPM (assets\branding\qlpm.ico, nhúng vào exe). File .ico có nhiều khung (16…256 px, khung 16 vẽ riêng):
/// luôn nạp từ file .ico đầy đủ để Windows chọn đúng khung theo DPI thay vì thu nhỏ khung lớn.
/// </summary>
internal static class AppIcon
{
    private const string ResourceName = "QLPM.Agent.qlpm.ico";

    /// <summary>Icon cho cửa sổ: giữ đủ các khung, WinForms tự lấy khung nhỏ (thanh tiêu đề) và lớn (Alt+Tab, taskbar).</summary>
    public static Icon Window { get; } = Load(null);

    /// <summary>Icon khay hệ thống: chọn khung đúng cỡ icon nhỏ của hệ thống (16 px ở 100%, 20 px ở 125%…).</summary>
    public static Icon Tray() => Load(SystemInformation.SmallIconSize);

    private static Icon Load(Size? size)
    {
        using var stream = typeof(AppIcon).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("Thiếu tài nguyên " + ResourceName);
        return size is { } s ? new Icon(stream, s) : new Icon(stream);
    }
}
