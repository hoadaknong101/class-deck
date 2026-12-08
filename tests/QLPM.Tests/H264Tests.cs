using QLPM.Core.Media;

namespace QLPM.Tests;

public class H264Tests
{
    /// <summary>Ảnh thử: nền xám, ô vuông màu chạy ngang theo khung.</summary>
    internal static byte[] Frame(int w, int h, int i)
    {
        var px = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int o = (y * w + x) * 4;
                bool box = x >= (i * 8) % (w - 64) && x < (i * 8) % (w - 64) + 64 && y >= h / 3 && y < h / 3 + 64;
                px[o] = (byte)(box ? 30 : 200); px[o + 1] = (byte)(box ? 90 : (x + y) % 256); px[o + 2] = (byte)(box ? 220 : 120); px[o + 3] = 255;
            }
        return px;
    }

    internal static double Psnr(byte[] a, byte[] b)
    {
        double se = 0; int n = 0;
        for (int i = 0; i < a.Length; i += 4)
            for (int c = 0; c < 3; c++) { double d = a[i + c] - b[i + c]; se += d * d; n++; }
        return se == 0 ? 99 : 10 * Math.Log10(255.0 * 255 / (se / n));
    }

    [Fact]
    public void Yuv_Round_Trip_Is_Close()
    {
        var src = Frame(128, 32, 1);
        var nv12 = new byte[128 * 32 * 3 / 2];
        YuvConvert.BgraToNv12(src, 128 * 4, 128, 32, nv12);
        var back = new byte[src.Length];
        YuvConvert.Nv12ToBgra(nv12, 128, 32, 128, 32, back);
        Assert.True(Psnr(src, back) > 30, "PSNR " + Psnr(src, back));
    }

    [Fact]
    public void Encode_Then_Decode_Gives_Same_Picture_And_Periodic_Keyframes()
    {
        const int w = 640, h = 360;
        using var enc = H264Encoder.TryCreate(w, h, 10, 2_000_000, keyIntervalFrames: 10);
        Assert.NotNull(enc); // Windows có sẵn bộ nén H.264 (trừ bản N)
        using var dec = H264Decoder.TryCreate();
        Assert.NotNull(dec);

        int keys = 0;
        H264Decoder.DecodedFrame? last = null;
        byte[]? lastSrc = null;
        long totalBytes = 0;
        for (int i = 0; i < 25; i++)
        {
            var src = Frame(w, h, i);
            var f = enc!.Encode(src, w * 4, forceKey: i == 17);
            Assert.NotNull(f);
            if (f!.KeyFrame) keys++;
            if (i == 0 || i == 17) Assert.True(f.KeyFrame, $"khung {i} phải là khung khóa");
            if (f.KeyFrame) Assert.Contains(Nal.Units(f.Data), u => u.Type == 7); // SPS đi kèm khung khóa
            totalBytes += f.Data.Length;
            var d = dec!.Decode(f.Data);
            if (d is not null) { last = d; lastSrc = src; }
        }
        Assert.InRange(keys, 3, 6);
        Assert.NotNull(last);
        Assert.Equal(w, last!.Width);
        Assert.Equal(h, last.Height);
        Assert.True(Psnr(lastSrc!, last.Bgra) > 25, "PSNR " + Psnr(lastSrc!, last.Bgra));
        Assert.True(totalBytes < 25 * w * h / 4, $"nén được: {totalBytes} byte");
    }

    [Fact]
    public void Decoder_Waits_For_Keyframe_After_Joining_Late()
    {
        const int w = 320, h = 240;
        using var enc = H264Encoder.TryCreate(w, h, 10, 1_000_000, keyIntervalFrames: 100)!;
        using var dec = H264Decoder.TryCreate()!;
        var frames = Enumerable.Range(0, 5).Select(i => enc.Encode(Frame(w, h, i), w * 4, false)!).ToList();
        Assert.Null(dec.Decode(frames[3].Data)); // vào giữa: chưa có khung khóa thì bỏ
        var key = enc.Encode(Frame(w, h, 5), w * 4, forceKey: true)!;
        Assert.True(key.KeyFrame);
        Assert.NotNull(dec.Decode(key.Data));
    }
}
