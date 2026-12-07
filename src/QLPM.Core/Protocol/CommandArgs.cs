using System.Text.Json;

namespace QLPM.Core.Protocol;

/// <summary>Tham số lệnh screen.thumbs.start.</summary>
public sealed record ThumbnailSettings(int MaxWidth = 320, int IntervalMs = 1000)
{
    public ThumbnailSettings Clamp() => new(Math.Clamp(MaxWidth, 64, 1280), Math.Clamp(IntervalMs, 200, 10_000));
}

/// <summary>Tham số lệnh msg.show. Link chỉ nhận http/https; máy HS KHÔNG tự mở, học sinh bấm mới mở.</summary>
public sealed record MessageArgs(string Text, string? Url = null)
{
    public const int MaxTextLength = 2000;
    public const int MaxUrlLength = 2048;

    /// <summary>Trả về lỗi, hoặc null nếu hợp lệ.</summary>
    public string? Validate()
    {
        bool hasText = !string.IsNullOrWhiteSpace(Text);
        bool hasUrl = !string.IsNullOrWhiteSpace(Url);
        if (!hasText && !hasUrl) return "empty-message";
        if ((Text?.Length ?? 0) > MaxTextLength) return "text-too-long";
        if (hasUrl && !IsSafeUrl(Url)) return "bad-url";
        return null;
    }

    public static bool IsSafeUrl(string? url) =>
        url is { Length: > 0 and <= MaxUrlLength } &&
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
        !string.IsNullOrEmpty(uri.Host);
}

/// <summary>Khóa màn hình HS. Text: dòng chữ hiện giữa màn hình (null → câu mặc định).</summary>
public sealed record BlankArgs(string? Text = null)
{
    public const int MaxTextLength = 200;
    public const string DefaultText = "Giáo viên đã khóa màn hình. Hãy chú ý lên bảng.";

    public string? Validate() => (Text?.Length ?? 0) > MaxTextLength ? "text-too-long" : null;
    public string DisplayText => string.IsNullOrWhiteSpace(Text) ? DefaultText : Text.Trim();
}

/// <summary>
/// Tham số control.start. <see cref="Stream"/>: id phiên do Console sinh, gắn vào mọi khung hình và gói input.
/// <see cref="ViewOnly"/>: chỉ xem độ phân giải cao, không nhận input.
/// <see cref="Projected"/>: hình của máy này đang được chiếu cho cả lớp; máy HS phải hiện chỉ báo riêng tư.
/// <see cref="Display"/>: màn hình cần chụp khi máy HS có nhiều màn hình: id thiết bị (vd. \\.\DISPLAY2), "primary" hoặc "all";
/// null = cả màn hình ảo (như Agent cũ). Tọa độ chuột trong gói input luôn tính trên ảnh đã chụp.
/// <see cref="MinQuality"/>/<see cref="MaxQuality"/>: khoảng JPEG cho nén thích ứng; 0 = mặc định 25–80.
/// </summary>
public sealed record ControlArgs(string Stream, int MaxWidth = 1600, int IntervalMs = 100, bool ViewOnly = false, bool Projected = false,
    string? Display = null, int MinQuality = 0, int MaxQuality = 0)
{
    public ControlArgs Clamp()
    {
        int min = MinQuality <= 0 ? Agent.AdaptiveQuality.Min : Math.Clamp(MinQuality, 10, 95);
        int max = MaxQuality <= 0 ? Agent.AdaptiveQuality.Max : Math.Clamp(MaxQuality, min, 95);
        return this with
        {
            MaxWidth = Math.Clamp(MaxWidth, 320, 3840), IntervalMs = Math.Clamp(IntervalMs, 50, 2000),
            MinQuality = min, MaxQuality = Math.Max(min, max),
            Display = Display is { Length: > 64 } ? null : Display,
        };
    }

    /// <summary>Tham số theo mức chất lượng đã chọn.</summary>
    public static ControlArgs From(string stream, StreamPreset preset, string? display, bool viewOnly = false, bool projected = false) =>
        new(stream, preset.MaxWidth, preset.IntervalMs, viewOnly, projected, display, preset.MinJpeg, preset.MaxJpeg);

    public string? Validate() => StreamIds.IsValid(Stream) ? null : "bad-stream-id";
}

/// <summary>Một màn hình của máy HS trong kết quả control.start (để Console cho chọn).</summary>
public sealed record DisplayChoice(string Id, string Label, int Width, int Height, bool Primary);

/// <summary>Phần dữ liệu Console cần từ kết quả control.start. Agent cũ không có <see cref="Displays"/>.</summary>
public sealed record ControlStartResult(string? Display = null, IReadOnlyList<DisplayChoice>? Displays = null);

/// <summary>
/// Tham số present.start: máy HS hiện luồng hình <see cref="Stream"/> do Console gửi tới (thumb có Stream).
/// <see cref="LockInput"/>: phủ toàn màn hình và chặn chuột/bàn phím; false thì là cửa sổ HS vẫn chuyển đi được.
/// </summary>
public sealed record PresentArgs(string Stream, bool LockInput = true)
{
    public string? Validate() => StreamIds.IsValid(Stream) ? null : "bad-stream-id";
}

public static class StreamIds
{
    public static string New() => Guid.NewGuid().ToString("N");

    public static bool IsValid(string? id) =>
        !string.IsNullOrEmpty(id) && id.Length <= 64 && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');
}

public static class CommandArgs
{
    public static JsonElement ToElement<T>(T value) => JsonSerializer.SerializeToElement(value, QlpmJson.Options);

    public static T? Read<T>(JsonElement? args) where T : class
    {
        if (args is not { ValueKind: JsonValueKind.Object } e) return null;
        try { return e.Deserialize<T>(QlpmJson.Options); }
        catch (JsonException) { return null; }
    }
}
