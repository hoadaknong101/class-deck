using System.Runtime.InteropServices;
using SharpGen.Runtime;
using Vortice.MediaFoundation;

namespace QLPM.Core.Media;

/// <summary>Khởi động Media Foundation một lần cho cả tiến trình.</summary>
internal static class MfRuntime
{
    // Lazy (an toàn luồng): luồng thứ hai gọi cùng lúc phải CHỜ MFStartup xong, không được đọc kết quả "chưa khởi động"
    // (trước đây trả false → tạo bộ nén/giải nén thất bại ngẫu nhiên khi hai nơi dùng H.264 cùng lúc).
    private static readonly Lazy<bool> Started = new(() =>
    {
        try { return MediaFactory.MFStartup(useLightVersion: true).Success; }
        catch (Exception ex) when (ex is DllNotFoundException or SharpGenException or COMException) { return false; }
    }, LazyThreadSafetyMode.ExecutionAndPublication);

    public static bool Ensure() => Started.Value;

    public const int MF_E_TRANSFORM_NEED_MORE_INPUT = unchecked((int)0xC00D6D72);
    public const int MF_E_TRANSFORM_STREAM_CHANGE = unchecked((int)0xC00D6D61);
    /// <summary>MF_LOW_LATENCY / CODECAPI_AVLowLatencyMode.</summary>
    public static readonly Guid LowLatency = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");
    public static readonly Guid ForceKeyFrame = new("398c1b98-8353-475a-9ef2-8f265d260345");
    public static readonly Guid GopSize = new("95f31b26-95a4-41aa-9303-246a7fc6eef1");

    public static IMFTransform? Create(Guid category, Guid inputSubtype, Guid outputSubtype)
    {
        if (!Ensure()) return null;
        const uint flags = 0x1 /*SYNCMFT*/ | 0x10 /*LOCALMFT*/ | 0x40 /*SORTANDFILTER*/;
        using var list = MediaFactory.MFTEnumEx(category, flags,
            new RegisterTypeInfo { GuidMajorType = MediaTypeGuids.Video, GuidSubtype = inputSubtype },
            new RegisterTypeInfo { GuidMajorType = MediaTypeGuids.Video, GuidSubtype = outputSubtype });
        foreach (var activate in list)
        {
            try { return activate.ActivateObject<IMFTransform>(); }
            catch (SharpGenException) { }
        }
        return null;
    }

    public static IMFSample NewSample(ReadOnlySpan<byte> data, long time, long duration)
    {
        var buffer = MediaFactory.MFCreateMemoryBuffer(data.Length);
        buffer.Lock(out IntPtr ptr, out _, out _);
        unsafe { data.CopyTo(new Span<byte>((void*)ptr, data.Length)); }
        buffer.Unlock();
        buffer.CurrentLength = data.Length;
        var sample = MediaFactory.MFCreateSample();
        sample.AddBuffer(buffer);
        buffer.Dispose();
        sample.SampleTime = time;
        sample.SampleDuration = duration;
        return sample;
    }

    /// <summary>
    /// Giải phóng mẫu sau ProcessOutput. Khi ta tự cấp mẫu (<paramref name="own"/>), Vortice trả lại một đối tượng bọc MỚI
    /// cho cùng con trỏ COM nhưng KHÔNG AddRef (đo được: refcount 1, hai đối tượng bọc). Dispose cả hai là Release hai lần:
    /// hỏng bộ nhớ, tiến trình sập ngẫu nhiên về sau (lỗi c0000005). Ở đây tách đối tượng bọc thừa ra khỏi con trỏ rồi
    /// chỉ Release một lần.
    /// </summary>
    public static void ReleaseOutput(ref OutputDataBuffer buffer, IMFSample? own)
    {
        var returned = buffer.Sample;
        buffer.Sample = null;
        if (returned is not null && !ReferenceEquals(returned, own))
        {
            if (own is not null && returned.NativePointer == own.NativePointer) returned.NativePointer = IntPtr.Zero;
            else returned.Dispose(); // mẫu do MFT cấp: ta giữ đúng một tham chiếu
        }
        own?.Dispose();
        buffer.Events?.Dispose();
        buffer.Events = null;
    }

    public static byte[] ReadSample(IMFSample sample)
    {
        using var buffer = sample.ConvertToContiguousBuffer();
        buffer.Lock(out IntPtr ptr, out _, out int length);
        try
        {
            var result = new byte[length];
            Marshal.Copy(ptr, result, 0, length);
            return result;
        }
        finally { buffer.Unlock(); }
    }
}

[ComImport, Guid("901db4c7-31ce-41a2-85dc-8fa0bf41b8da"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ICodecAPI
{
    [PreserveSig] int IsSupported(in Guid api);
    [PreserveSig] int IsModifiable(in Guid api);
    [PreserveSig] int GetParameterRange(in Guid api, IntPtr min, IntPtr max, IntPtr step);
    [PreserveSig] int GetParameterValues(in Guid api, IntPtr values, IntPtr count);
    [PreserveSig] int GetDefaultValue(in Guid api, IntPtr value);
    [PreserveSig] int GetValue(in Guid api, IntPtr value);
    [PreserveSig] int SetValue(in Guid api, [In, MarshalAs(UnmanagedType.Struct)] ref object value);
}

/// <summary>Một khung H.264 đã nén (Annex B, có mã bắt đầu 00 00 00 01).</summary>
public sealed record EncodedFrame(byte[] Data, bool KeyFrame, int Width, int Height, long Sequence);

/// <summary>
/// Nén H.264 bằng bộ nén Media Foundation có sẵn trong Windows (phần mềm, đồng bộ), cấu hình độ trễ thấp,
/// profile Baseline (không B-frame) để mỗi khung vào ra ngay một khung. Khung khóa (IDR) theo chu kỳ và khi được yêu cầu
/// (máy HS mất gói, máy mới vào giữa chừng). SPS/PPS luôn đi kèm mọi khung khóa.
/// </summary>
public sealed class H264Encoder : IDisposable
{
    private readonly IMFTransform _mft;
    private readonly ICodecAPI? _codec;
    private readonly int _fps;
    private readonly bool _providesSamples;
    private readonly int _outputSize;
    private readonly byte[] _nv12;
    private byte[]? _parameterSets;
    private long _frame;
    private long _lastKey = -1;
    private readonly int _keyInterval;

    public int Width { get; }
    public int Height { get; }

    private H264Encoder(IMFTransform mft, int width, int height, int fps, int bitrate, int keyIntervalFrames)
    {
        _mft = mft;
        Width = width;
        Height = height;
        _fps = fps;
        _keyInterval = keyIntervalFrames;
        _nv12 = new byte[width * height * 3 / 2];

        try { mft.Attributes.Set(MfRuntime.LowLatency, 1u); } catch (SharpGenException) { }

        using (var output = MediaFactory.MFCreateMediaType())
        {
            output.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
            output.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.H264);
            output.Set(MediaTypeAttributeKeys.AvgBitrate, (uint)bitrate);
            MediaFactory.MFSetAttributeSize(output, MediaTypeAttributeKeys.FrameSize, (uint)width, (uint)height);
            MediaFactory.MFSetAttributeRatio(output, MediaTypeAttributeKeys.FrameRate, (uint)fps, 1);
            MediaFactory.MFSetAttributeRatio(output, MediaTypeAttributeKeys.PixelAspectRatio, 1, 1);
            output.Set(MediaTypeAttributeKeys.InterlaceMode, 2u); // progressive
            output.Set(MediaTypeAttributeKeys.Mpeg2Profile, 66u); // Baseline
            output.Set(MediaTypeAttributeKeys.MaxKeyframeSpacing, (uint)keyIntervalFrames);
            mft.SetOutputType(0, output, 0);
        }
        using (var input = MediaFactory.MFCreateMediaType())
        {
            input.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
            input.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.NV12);
            MediaFactory.MFSetAttributeSize(input, MediaTypeAttributeKeys.FrameSize, (uint)width, (uint)height);
            MediaFactory.MFSetAttributeRatio(input, MediaTypeAttributeKeys.FrameRate, (uint)fps, 1);
            MediaFactory.MFSetAttributeRatio(input, MediaTypeAttributeKeys.PixelAspectRatio, 1, 1);
            input.Set(MediaTypeAttributeKeys.InterlaceMode, 2u);
            mft.SetInputType(0, input, 0);
        }

        try
        {
            _codec = Marshal.GetObjectForIUnknown(mft.NativePointer) as ICodecAPI;
            if (_codec is not null)
            {
                object low = 1u;
                _codec.SetValue(MfRuntime.LowLatency, ref low);
                object gop = (uint)keyIntervalFrames;
                _codec.SetValue(MfRuntime.GopSize, ref gop);
            }
        }
        catch (Exception ex) when (ex is InvalidCastException or COMException) { _codec = null; }

        var info = mft.GetOutputStreamInfo(0);
        _providesSamples = (info.Flags & (int)(OutputStreamInfoFlags.OutputStreamProvidesSamples | OutputStreamInfoFlags.OutputStreamCanProvideSamples)) != 0;
        _outputSize = Math.Max(info.Size, width * height);
        mft.ProcessMessage(TMessageType.MessageNotifyBeginStreaming, UIntPtr.Zero);
        mft.ProcessMessage(TMessageType.MessageNotifyStartOfStream, UIntPtr.Zero);
    }

    /// <summary>Tạo bộ nén; null nếu máy không có bộ nén H.264 (Windows N chưa cài Media Feature Pack…).</summary>
    /// <param name="width">Được làm tròn xuống số chẵn.</param>
    public static H264Encoder? TryCreate(int width, int height, int fps, int bitrate, int keyIntervalFrames)
    {
        width &= ~1;
        height &= ~1;
        if (width < 16 || height < 16) return null;
        var mft = MfRuntime.Create(TransformCategoryGuids.VideoEncoder, VideoFormatGuids.NV12, VideoFormatGuids.H264);
        if (mft is null) return null;
        try { return new H264Encoder(mft, width, height, Math.Clamp(fps, 1, 60), bitrate, Math.Max(1, keyIntervalFrames)); }
        catch (SharpGenException)
        {
            mft.Dispose();
            return null;
        }
    }

    /// <summary>Nén một khung BGRA (kích thước đúng Width×Height). Null nếu bộ nén chưa trả khung (hiếm, do độ trễ thấp).</summary>
    public EncodedFrame? Encode(ReadOnlySpan<byte> bgra, int stride, bool forceKey)
    {
        // Gọi vào đối tượng COM đã giải phóng là lỗi truy cập bộ nhớ làm sập cả tiến trình, không phải ngoại lệ.
        if (_disposed) return null;
        YuvConvert.BgraToNv12(bgra, stride, Width, Height, _nv12);
        bool wantKey = forceKey || _lastKey < 0 || _frame - _lastKey >= _keyInterval;
        if (wantKey && _codec is not null)
        {
            try { object one = 1u; _codec.SetValue(MfRuntime.ForceKeyFrame, ref one); }
            catch (COMException) { }
        }
        long duration = 10_000_000 / _fps;
        using (var sample = MfRuntime.NewSample(_nv12, _frame * duration, duration))
            _mft.ProcessInput(0, sample, 0);
        _frame++;

        byte[]? data = null;
        while (true)
        {
            var buffer = new OutputDataBuffer { StreamID = 0 };
            IMFSample? own = null;
            if (!_providesSamples)
            {
                own = MediaFactory.MFCreateSample();
                using var mem = MediaFactory.MFCreateMemoryBuffer(_outputSize);
                own.AddBuffer(mem);
                buffer.Sample = own;
            }
            var hr = _mft.ProcessOutput(ProcessOutputFlags.None, 1, ref buffer, out _);
            try
            {
                if (hr.Code == MfRuntime.MF_E_TRANSFORM_NEED_MORE_INPUT) break;
                hr.CheckError();
                var bytes = MfRuntime.ReadSample(buffer.Sample!);
                data = data is null ? bytes : [.. data, .. bytes];
            }
            finally
            {
                MfRuntime.ReleaseOutput(ref buffer, own);
            }
        }
        if (data is null) return null;

        bool key = Nal.ContainsIdr(data);
        if (key)
        {
            _lastKey = _frame - 1;
            var sets = Nal.ParameterSets(data);
            if (sets.Length > 0) _parameterSets = sets;
            else if (_parameterSets is not null) data = [.. _parameterSets, .. data];
        }
        return new EncodedFrame(data, key, Width, Height, _frame - 1);
    }

    private bool _disposed;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _mft.ProcessMessage(TMessageType.MessageNotifyEndOfStream, UIntPtr.Zero); } catch (SharpGenException) { }
        if (_codec is not null) Marshal.ReleaseComObject(_codec);
        _mft.Dispose();
    }
}

/// <summary>
/// Giải nén H.264 (Annex B) bằng bộ giải nén Media Foundation; trả ảnh BGRA. Chưa có khung khóa thì bỏ khung
/// (trả null) — bên gọi xin khung khóa.
/// </summary>
public sealed class H264Decoder : IDisposable
{
    private readonly IMFTransform _mft;
    private bool _outputSet;
    private int _width, _height, _stride, _alignedHeight;
    private bool _providesSamples;
    private int _outputSize;
    private bool _haveKey;
    private long _time;

    private H264Decoder(IMFTransform mft)
    {
        _mft = mft;
        try { mft.Attributes.Set(MfRuntime.LowLatency, 1u); } catch (SharpGenException) { }
        using var input = MediaFactory.MFCreateMediaType();
        input.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
        input.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.H264);
        input.Set(MediaTypeAttributeKeys.InterlaceMode, 2u);
        mft.SetInputType(0, input, 0);
        SetOutputType();
        mft.ProcessMessage(TMessageType.MessageNotifyBeginStreaming, UIntPtr.Zero);
        mft.ProcessMessage(TMessageType.MessageNotifyStartOfStream, UIntPtr.Zero);
    }

    public static H264Decoder? TryCreate()
    {
        var mft = MfRuntime.Create(TransformCategoryGuids.VideoDecoder, VideoFormatGuids.H264, VideoFormatGuids.NV12);
        if (mft is null) return null;
        try { return new H264Decoder(mft); }
        catch (SharpGenException)
        {
            mft.Dispose();
            return null;
        }
    }

    public bool HasKeyFrame => _haveKey;

    private bool SetOutputType()
    {
        for (int i = 0; ; i++)
        {
            IMFMediaType type;
            try { type = _mft.GetOutputAvailableType(0, i); }
            catch (SharpGenException) { return false; }
            using (type)
            {
                if (type.GetGUID(MediaTypeAttributeKeys.Subtype) != VideoFormatGuids.NV12) continue;
                _mft.SetOutputType(0, type, 0);
                if (MediaFactory.MFGetAttributeSize(type, MediaTypeAttributeKeys.FrameSize, out uint w, out uint h).Success && w > 0)
                {
                    (_width, _height) = ((int)w, (int)h);
                    _alignedHeight = _height;
                    _stride = (int)MediaFactory.MFGetAttributeUInt32(type, MediaTypeAttributeKeys.DefaultStride, w);
                    if (_stride < _width) _stride = _width;
                    try
                    {
                        // Ảnh hiển thị (bỏ phần đệm tới bội số 16 ở cạnh dưới).
                        var blob = type.GetBlob(MediaTypeAttributeKeys.MinimumDisplayAperture);
                        if (blob.Length >= 16)
                        {
                            int aw = BitConverter.ToInt32(blob, 8), ah = BitConverter.ToInt32(blob, 12);
                            if (aw > 0 && ah > 0 && aw <= _width && ah <= _height) { _width = aw; _height = ah; }
                        }
                    }
                    catch (SharpGenException) { }
                }
                var info = _mft.GetOutputStreamInfo(0);
                _providesSamples = (info.Flags & (int)(OutputStreamInfoFlags.OutputStreamProvidesSamples | OutputStreamInfoFlags.OutputStreamCanProvideSamples)) != 0;
                _outputSize = info.Size;
                _outputSet = true;
                return true;
            }
        }
    }

    /// <summary>Ảnh BGRA đã giải nén.</summary>
    public sealed record DecodedFrame(byte[] Bgra, int Width, int Height);

    /// <summary>Nạp một khung; trả ảnh mới nhất có được (null = chưa có / đang chờ khung khóa).</summary>
    public DecodedFrame? Decode(ReadOnlySpan<byte> annexB)
    {
        if (_disposed) return null; // xem H264Encoder.Encode
        if (!_haveKey)
        {
            if (!Nal.ContainsIdr(annexB)) return null;
            _haveKey = true;
        }
        using (var sample = MfRuntime.NewSample(annexB, _time, 333_333))
            _mft.ProcessInput(0, sample, 0);
        _time += 333_333;

        DecodedFrame? last = null;
        for (int guard = 0; guard < 8; guard++)
        {
            var buffer = new OutputDataBuffer { StreamID = 0 };
            IMFSample? own = null;
            if (!_providesSamples && _outputSet)
            {
                own = MediaFactory.MFCreateSample();
                using var mem = MediaFactory.MFCreateMemoryBuffer(Math.Max(_outputSize, _stride * _alignedHeight * 3 / 2));
                own.AddBuffer(mem);
                buffer.Sample = own;
            }
            var hr = _mft.ProcessOutput(ProcessOutputFlags.None, 1, ref buffer, out _);
            try
            {
                if (hr.Code == MfRuntime.MF_E_TRANSFORM_NEED_MORE_INPUT) break;
                if (hr.Code == MfRuntime.MF_E_TRANSFORM_STREAM_CHANGE) { _outputSet = false; SetOutputType(); continue; }
                hr.CheckError();
                byte[] nv12 = MfRuntime.ReadSample(buffer.Sample!);
                int planeHeight = _stride > 0 ? nv12.Length * 2 / 3 / _stride : _height;
                var bgra = new byte[_width * _height * 4];
                YuvConvert.Nv12ToBgra(nv12, _stride, planeHeight, _width, _height, bgra);
                last = new DecodedFrame(bgra, _width, _height);
            }
            finally
            {
                MfRuntime.ReleaseOutput(ref buffer, own);
            }
        }
        return last;
    }

    /// <summary>Mất khung giữa chừng: bỏ trạng thái, chờ khung khóa kế tiếp.</summary>
    public void Reset()
    {
        if (_disposed) return;
        _haveKey = false;
        try { _mft.ProcessMessage(TMessageType.MessageCommandFlush, UIntPtr.Zero); } catch (SharpGenException) { }
    }

    private bool _disposed;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _mft.ProcessMessage(TMessageType.MessageNotifyEndOfStream, UIntPtr.Zero); } catch (SharpGenException) { }
        _mft.Dispose();
    }
}

/// <summary>Đọc đơn vị NAL trong luồng Annex B.</summary>
public static class Nal
{
    /// <summary>Kiểu NAL (5 bit thấp của byte sau mã bắt đầu).</summary>
    public static IEnumerable<(int Type, int Start, int End)> Units(byte[] data)
    {
        var starts = new List<(int Header, int Prefix)>();
        for (int i = 0; i + 3 < data.Length; i++)
        {
            if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1) { starts.Add((i + 3, i)); i += 2; }
        }
        for (int k = 0; k < starts.Count; k++)
        {
            int prefix = starts[k].Prefix;
            if (prefix > 0 && data[prefix - 1] == 0) prefix--; // mã bắt đầu 4 byte
            int end = k + 1 < starts.Count ? starts[k + 1].Prefix - (starts[k + 1].Prefix > 0 && data[starts[k + 1].Prefix - 1] == 0 ? 1 : 0) : data.Length;
            if (starts[k].Header < data.Length) yield return (data[starts[k].Header] & 0x1F, prefix, end);
        }
    }

    public static bool ContainsIdr(ReadOnlySpan<byte> data)
    {
        for (int i = 0; i + 3 < data.Length; i++)
            if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1 && (data[i + 3] & 0x1F) == 5) return true;
        return false;
    }

    /// <summary>SPS (7) và PPS (8) có trong khung, nối lại (kèm mã bắt đầu).</summary>
    public static byte[] ParameterSets(byte[] data) =>
        [.. Units(data).Where(u => u.Type is 7 or 8).SelectMany(u => data[u.Start..u.End])];
}
