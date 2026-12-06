namespace QLPM.Core;

public static class QlpmRuntime
{
    /// <summary>
    /// Máy phòng tin thường chỉ 2–4 nhân → thread pool khởi đầu chỉ 2–4 luồng. Một số thao tác chặn luồng
    /// (NamedPipeClientStream.ConnectAsync thực chất chờ đồng bộ trên thread pool, chụp GDI, ghi log file),
    /// và thread pool chỉ thêm luồng chậm (~1 luồng/giây) → lệnh bị trễ hàng giây dù CPU rảnh.
    /// Nâng mức tối thiểu để tránh thiếu luồng.
    /// </summary>
    public static void ConfigureThreadPool(int minimum = 16)
    {
        ThreadPool.GetMinThreads(out int worker, out int io);
        ThreadPool.SetMinThreads(Math.Max(worker, minimum), Math.Max(io, minimum));
    }
}
