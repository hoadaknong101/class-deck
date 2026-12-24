using QLPM.Core.Audit;

namespace QLPM.Tests;

public class AuditLogTests
{
    [Fact]
    public void Entry_With_Time_Zone_Verifies_After_Reopen()
    {
        using var dir = new TempDir();
        var log = new AuditLog(dir.File("audit.jsonl"));
        log.Append("restore.requested", new { created = new DateTimeOffset(2026, 12, 24, 15, 0, 0, TimeSpan.FromHours(7)), path = "a+b <đề>.docx" });
        log.Append("next");
        Assert.Null(AuditLog.Verify(log.FilePath));
        Assert.Contains("a\\u002Bb", SharedFile.ReadAllText(log.FilePath)); // cách ghi ra file không đổi
    }

    /// <summary>Dòng do bản 0.3.0 trở về trước ghi: băm với "+07:00" nhưng ghi ra file "\\u002B07:00".</summary>
    [Fact]
    public void Old_Entry_With_Time_Zone_Is_Not_Reported_As_Tampered()
    {
        using var dir = new TempDir();
        string path = dir.File("audit.jsonl");
        const string hashed = "{\"due\":\"2026-12-24T15:00:00+07:00\",\"title\":\"a\\u002Bb\"}";
        var ts = new DateTimeOffset(2026, 12, 24, 8, 0, 0, TimeSpan.Zero);
        string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            $"1|{ts:O}|assignment.due|{hashed}|{AuditLog.GenesisHash}")));
        string line = $"{{\"seq\":1,\"ts\":\"{ts:yyyy-MM-ddTHH:mm:ss}\\u002B00:00\",\"action\":\"assignment.due\",\"data\":{hashed.Replace("+07:00", "\\u002B07:00")},\"prev\":\"{AuditLog.GenesisHash}\",\"hash\":\"{hash}\"}}\n";
        File.WriteAllText(path, line);
        Assert.Null(AuditLog.Verify(path));
        new AuditLog(path).Append("next");
        Assert.Null(AuditLog.Verify(path));
        File.WriteAllText(path, line.Replace("15:00:00", "16:00:00")); // sửa thật thì vẫn bị phát hiện
        Assert.Equal(1, AuditLog.Verify(path));
    }

    [Fact]
    public void Fresh_Machine_Without_A_Log_Verifies()
    {
        // Máy GV mới cài: chưa có tệp nhật ký, Console không được sập khi kiểm tra lúc khởi động.
        using var dir = new TempDir();
        string path = dir.File("audit\\console-audit.jsonl");
        _ = new AuditLog(path);
        Assert.Null(AuditLog.Verify(path));
    }

    [Fact]
    public void Chain_Verifies_And_Survives_Reopen()
    {
        using var dir = new TempDir();
        string path = dir.File("audit.jsonl");
        var log = new AuditLog(path);
        log.Append("a", new { x = 1 });
        log.Append("b", new { y = "hai" });
        var reopened = new AuditLog(path);
        var e = reopened.Append("c", null);
        Assert.Equal(3, e.Seq);
        Assert.Null(AuditLog.Verify(path));
    }

    [Fact]
    public void Edit_In_Middle_Detected()
    {
        using var dir = new TempDir();
        string path = dir.File("audit.jsonl");
        var log = new AuditLog(path);
        log.Append("command.issued", new { type = "helper.status" });
        log.Append("command.issued", new { type = "agent.ping" });
        log.Append("x", null);

        var lines = File.ReadAllLines(path);
        lines[1] = lines[1].Replace("agent.ping", "agent.pong");
        File.WriteAllLines(path, lines);
        Assert.Equal(2, AuditLog.Verify(path));
    }

    [Fact]
    public void Deleted_Line_Detected()
    {
        using var dir = new TempDir();
        string path = dir.File("audit.jsonl");
        var log = new AuditLog(path);
        for (int i = 0; i < 4; i++) log.Append("e", new { i });
        var lines = File.ReadAllLines(path).ToList();
        lines.RemoveAt(1);
        File.WriteAllLines(path, lines);
        Assert.Equal(2, AuditLog.Verify(path));
    }
}
