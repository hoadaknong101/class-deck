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
        Assert.Equal(7443, loaded.TeacherPort);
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

    [Theory]
    [InlineData("", "room")]
    [InlineData("PHONG 1", "room")]
    [InlineData("P1", "fp")]
    public void Invalid_Config_Reports_Errors(string room, string bad)
    {
        var cfg = new StudentConfig { RoomId = room, TeacherFingerprint = bad == "fp" ? "123" : new string('A', 64) };
        Assert.NotEmpty(cfg.Validate());
    }
}
