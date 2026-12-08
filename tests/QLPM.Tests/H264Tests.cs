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
            if (dec!.Decode(f.Data) is { } d) last = d;
        }
        // Màn hình đứng yên vài khung: ảnh cuối phải khớp nguồn. (Bộ giải nén của Windows chạy trên luồng riêng nên lúc
        // máy bận ảnh có thể ra trễ 1–2 khung, và chất lượng khung đang chuyển động phụ thuộc điều khiển bitrate:
        // so trên khung tĩnh để test không phụ thuộc thời điểm.)
        var still = Frame(w, h, 24);
        for (int i = 0; i < 4; i++)
            if (enc!.Encode(still, w * 4, false) is { } f && dec!.Decode(f.Data) is { } d) last = d;
        double psnr = Psnr(still, last!.Bgra);
        Assert.InRange(keys, 3, 6);
        Assert.NotNull(last);
        Assert.Equal(w, last!.Width);
        Assert.Equal(h, last.Height);
        Assert.True(psnr > 28, "PSNR " + psnr);
        Assert.True(totalBytes < 25 * w * h / 4, $"nén được: {totalBytes} byte");
    }

    [Fact]
    public void Decoder_Waits_For_Keyframe_After_Joining_Late()
    {
        const int w = 320, h = 240;
        using var enc = H264Encoder.TryCreate(w, h, 10, 1_000_000, keyIntervalFrames: 100)!;
        using var dec = H264Decoder.TryCreate()!;
        // Bộ nén/giải nén của Windows chạy trên luồng riêng: lúc máy bận, một lần Encode/Decode có thể chưa ra gì
        // (khung ra ở lần sau). Test không giả định "vào một, ra một".
        int i = 0;
        var frames = new List<EncodedFrame>();
        while (frames.Count(f => !f.KeyFrame) < 3 && i < 30)
            if (enc.Encode(Frame(w, h, i++), w * 4, false) is { } f) frames.Add(f);
        Assert.Null(dec.Decode(frames.Last(f => !f.KeyFrame).Data)); // vào giữa: chưa có khung khóa thì bỏ

        EncodedFrame? key = null;
        bool force = true;
        for (int tries = 0; key is null && tries < 10; tries++)
        {
            var f = enc.Encode(Frame(w, h, i++), w * 4, force);
            if (f is null) continue;
            force = false;
            if (f.KeyFrame) key = f;
        }
        Assert.NotNull(key);
        H264Decoder.DecodedFrame? picture = dec.Decode(key!.Data);
        for (int tries = 0; picture is null && tries < 5; tries++)
            if (enc.Encode(Frame(w, h, i++), w * 4, false) is { } next) picture = dec.Decode(next.Data);
        Assert.NotNull(picture);
    }

    [Fact]
    public void Output_Sample_Is_Released_Exactly_Once()
    {
        // Lỗi cũ: Vortice trả đối tượng bọc mới cho mẫu ta tự cấp, Dispose cả hai = Release hai lần → sập ngẫu nhiên.
        Assert.True(MfRuntime.Ensure());
        var own = Vortice.MediaFoundation.MediaFactory.MFCreateSample();
        IntPtr ptr = own.NativePointer;
        System.Runtime.InteropServices.Marshal.AddRef(ptr); // giữ thêm một tham chiếu để đếm được sau khi giải phóng
        var buffer = new Vortice.MediaFoundation.OutputDataBuffer { Sample = new Vortice.MediaFoundation.IMFSample(ptr) };
        MfRuntime.ReleaseOutput(ref buffer, own);
        int left = System.Runtime.InteropServices.Marshal.Release(ptr);
        Assert.Equal(0, left); // chỉ một Release từ ReleaseOutput
        GC.Collect();
        GC.WaitForPendingFinalizers(); // đối tượng bọc thừa không Release thêm lần nữa khi bị thu gom
    }
}
