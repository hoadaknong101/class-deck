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
