using QLPM.Core.Audit;

namespace QLPM.Tests;

public class AuditLogTests
{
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
