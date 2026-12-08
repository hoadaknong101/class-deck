namespace QLPM.Core.Media;

/// <summary>Đổi BGRA ↔ NV12 (BT.601, dải giới hạn 16–235), đủ nhanh cho 1080p ở 15 khung/s trên CPU.</summary>
public static class YuvConvert
{
    public static void BgraToNv12(ReadOnlySpan<byte> bgra, int stride, int width, int height, Span<byte> nv12)
    {
        int ySize = width * height;
        var y = nv12[..ySize];
        var uv = nv12[ySize..];
        for (int row = 0; row < height; row++)
        {
            var src = bgra.Slice(row * stride, width * 4);
            var dst = y.Slice(row * width, width);
            for (int x = 0, s = 0; x < width; x++, s += 4)
                dst[x] = (byte)(((66 * src[s + 2] + 129 * src[s + 1] + 25 * src[s] + 128) >> 8) + 16);
        }
        for (int row = 0; row < height; row += 2)
        {
            var a = bgra.Slice(row * stride, width * 4);
            var b = bgra.Slice(Math.Min(row + 1, height - 1) * stride, width * 4);
            var dst = uv.Slice(row / 2 * width, width);
            for (int x = 0; x < width; x += 2)
            {
                int s = x * 4, s2 = Math.Min(x + 1, width - 1) * 4;
                int bl = a[s] + a[s2] + b[s] + b[s2];
                int g = a[s + 1] + a[s2 + 1] + b[s + 1] + b[s2 + 1];
                int r = a[s + 2] + a[s2 + 2] + b[s + 2] + b[s2 + 2];
                dst[x] = (byte)(((-38 * r - 74 * g + 112 * bl + 512) >> 10) + 128);
                dst[x + 1] = (byte)(((112 * r - 94 * g - 18 * bl + 512) >> 10) + 128);
            }
        }
    }

    /// <param name="stride">Bước dòng của mặt phẳng Y (và UV) trong bộ đệm giải nén.</param>
    /// <param name="planeHeight">Số dòng của mặt phẳng Y trong bộ đệm (có thể lớn hơn ảnh do đệm tới bội số 16).</param>
    public static void Nv12ToBgra(ReadOnlySpan<byte> nv12, int stride, int planeHeight, int width, int height, Span<byte> bgra)
    {
        int uvOffset = stride * planeHeight;
        for (int row = 0; row < height; row++)
        {
            var yRow = nv12.Slice(row * stride, width);
            var uvRow = nv12.Slice(uvOffset + row / 2 * stride, width);
            var dst = bgra.Slice(row * width * 4, width * 4);
            for (int x = 0; x < width; x++)
            {
                int c = 298 * (yRow[x] - 16);
                int d = uvRow[x & ~1] - 128, e = uvRow[(x & ~1) + 1] - 128;
                int o = x * 4;
                dst[o] = Clip((c + 516 * d + 128) >> 8);
                dst[o + 1] = Clip((c - 100 * d - 208 * e + 128) >> 8);
                dst[o + 2] = Clip((c + 409 * e + 128) >> 8);
                dst[o + 3] = 255;
            }
        }
    }

    private static byte Clip(int v) => (byte)(v < 0 ? 0 : v > 255 ? 255 : v);
}
