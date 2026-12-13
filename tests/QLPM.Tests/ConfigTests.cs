using QLPM.Core.Config;

namespace QLPM.Tests;

public class ConfigTests
{
    [Fact]
    public void Student_Config_Roundtrip_And_Validation()
    {
        using var dir = new TempDir();
        var cfg = new StudentConfig { RoomId = "PHONG-TIN-1", TeacherFingerprint = new string('A', 64) };
        Assert.Empty(cfg.Validate());
        cfg.Save(dir.File("student.json"));
        var loaded = StudentConfig.Load(dir.File("student.json"));
        Assert.Equal("PHONG-TIN-1", loaded.RoomId);
        Assert.Equal(47743, loaded.TeacherPort);
        Assert.DoesNotContain("roomKey", File.ReadAllText(dir.File("student.json")));
    }

    [Fact]
    public void Old_Format_With_RoomKey_Still_Loads_But_Key_Is_Ignored()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("s.json"), """
            {"roomId":"PHONG-TIN-1","roomKey":"649610C83FFB29C8","teacherFingerprint":"%FP%","teacherHost":"","teacherPort":7443}
            """.Replace("%FP%", new string('b', 64)));
        var cfg = StudentConfig.Load(dir.File("s.json"));
        Assert.Empty(cfg.Validate());
    }

    [Fact]
    public void Legacy_Ports_Migrate_But_Custom_Ports_Stay()
    {
        using var dir = new TempDir();
        var fp = new string('c', 64);
        // Bản 0.1.0 ghi 7443/7444: trùng cổng TCP 7443 của phần mềm quản lý phòng máy khác → chuyển sang cổng mới.
        File.WriteAllText(dir.File("old.json"), $$"""{"roomId":"P1","teacherFingerprint":"{{fp}}","teacherPort":7443,"discoveryPort":7444}""");
        var old = StudentConfig.Load(dir.File("old.json"));
        Assert.Equal(QLPM.Core.Protocol.ProtocolConstants.DefaultTlsPort, old.TeacherPort);
        Assert.Equal(QLPM.Core.Protocol.ProtocolConstants.DefaultDiscoveryPort, old.DiscoveryPort);
        // Cổng GV tự chọn thì giữ nguyên, kể cả khi chỉ một trong hai là cổng cũ.
        File.WriteAllText(dir.File("custom.json"), $$"""{"roomId":"P1","teacherFingerprint":"{{fp}}","teacherPort":7443,"discoveryPort":9000}""");
        Assert.Equal(7443, StudentConfig.Load(dir.File("custom.json")).TeacherPort);

        File.WriteAllText(dir.File("teacher.json"), """{"roomId":"P1","tlsPort":7443,"discoveryPort":7444,"multicastPort":7445}""");
        var t = TeacherSettings.LoadOrDefault(dir.File("teacher.json"));
        Assert.Equal((47743, 47744, 47745), (t.TlsPort, t.DiscoveryPort, t.MulticastPort));
        File.WriteAllText(dir.File("teacher2.json"), """{"roomId":"P1","tlsPort":8443,"discoveryPort":8444}""");
        var t2 = TeacherSettings.LoadOrDefault(dir.File("teacher2.json"));
        Assert.Equal((8443, 8444), (t2.TlsPort, t2.DiscoveryPort));
    }

    [Theory]
    [InlineData("", "room")]
    [InlineData("PHONG 1", "room")]
    [InlineData("P1", "fp")]
    public void Invalid_Config_Reports_Errors(string room, string bad)
    {
        var cfg = new StudentConfig { RoomId = room, TeacherFingerprint = bad == "fp" ? "123" : new string('A', 64) };
        Assert.NotEmpty(cfg.Validate());
    }

    [Fact]
    public void Log_File_Is_Read_Back_With_Time_And_Level()
    {
        using var dir = new TempDir();
        string path = dir.File("console.log");
        using (var provider = new QLPM.Core.Logging.FileLoggerProvider(path, Microsoft.Extensions.Logging.LogLevel.Debug))
        {
            var log = provider.CreateLogger("QLPM.Console");
            Microsoft.Extensions.Logging.LoggerExtensions.LogDebug(log, "chi tiet");
            Microsoft.Extensions.Logging.LoggerExtensions.LogInformation(log, "PC01 <- agent.ping: OK");
            Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(log, new InvalidOperationException("boom"), "PC02: loi");
        }
        File.AppendAllText(path, "dong hong khong co dinh dang" + Environment.NewLine);
        var entries = QLPM.Core.Logging.LogFileReader.ReadRecent(path, 100);
        Assert.Equal(2, entries.Count); // bỏ Debug, dòng stack trace và dòng hỏng
        Assert.Equal("PC01 <- agent.ping: OK", entries[0].Text);
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Warning, entries[1].Level);
        Assert.Equal("Console", entries[1].Category);
        Assert.True(DateTimeOffset.Now - entries[1].Time < TimeSpan.FromMinutes(1));
        Assert.Single(QLPM.Core.Logging.LogFileReader.ReadRecent(path, 1));
    }
}
