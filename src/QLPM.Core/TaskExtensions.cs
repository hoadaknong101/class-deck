namespace QLPM.Core;

internal static class TaskExtensions
{
    /// <summary>Chạy nền, không chờ. Lỗi đã được xử lý bên trong tác vụ.</summary>
    public static void Forget(this Task task) => task.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
}
