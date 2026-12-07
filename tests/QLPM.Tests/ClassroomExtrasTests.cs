using QLPM.Core.Admin;
using QLPM.Core.Classroom;
using QLPM.Core.Protocol;

namespace QLPM.Tests;

public class ClassroomExtrasTests
{
    [Fact]
    public void Spotlight_Calls_Everyone_Once_Per_Round()
    {
        var picker = new SpotlightPicker(new Random(7));
        string[] machines = ["PC01", "PC02", "PC03", "PC04"];
        var round = Enumerable.Range(0, 4).Select(_ => picker.Next(machines)).ToList();
        Assert.Equal(machines.Order(), round.Order()!);
        // vòng mới bắt đầu sau khi cả lớp đã được gọi
        Assert.Contains(picker.Next(machines), machines);
        Assert.Single(picker.Called);
        Assert.Null(picker.Next([]));
    }

    [Fact]
    public void Spotlight_Skips_Machines_That_Went_Offline()
    {
        var picker = new SpotlightPicker(new Random(1));
        picker.Next(["PC01"]);
        Assert.Equal("PC02", picker.Next(["PC01", "PC02"]));
        Assert.True(new SpotlightArgs(new string('a', 201)).Validate() is not null);
    }

    [Fact]
    public void FilePush_Validates_Folder_And_Files()
    {
        var file = new AssignmentFile(StreamIds.New(), "a.txt", 3, new string('A', 64));
        Assert.Null(new FilePushArgs([file], "Tệp từ GV").Validate());
        Assert.Null(new FilePushArgs([file]).Validate());
        Assert.Equal("bad-folder", new FilePushArgs([file], "..\\x").Validate());
        Assert.Equal("bad-folder", new FilePushArgs([file], "a/b").Validate());
        Assert.Equal("no-files", new FilePushArgs([]).Validate());
        Assert.Equal("bad-file-name", new FilePushArgs([file, file with { TransferId = StreamIds.New() }]).Validate());
        Assert.Equal("too-large", new FilePushArgs([file with { Size = FilePushArgs.MaxBytes + 1 }]).Validate());
    }

    [Fact]
    public void Browser_List_Matches_Process_Names()
    {
        Assert.True(BrowserProcesses.IsBrowser("chrome"));
        Assert.True(BrowserProcesses.IsBrowser("MSEDGE"));
        Assert.False(BrowserProcesses.IsBrowser("explorer"));
        Assert.False(BrowserProcesses.IsBrowser("QLPM.Agent"));
    }

    [Fact]
    public void RoomMove_Needs_Valid_Room()
    {
        Assert.Null(new RoomMoveArgs("PHONG-2").Validate());
        Assert.Equal("bad-room", new RoomMoveArgs("").Validate());
        Assert.Equal("bad-room", new RoomMoveArgs("phòng 2").Validate());
    }

    private static InventoryReport Report(long free = 100L << 30, long ram = 8L << 30, long speed = 1000, NetCheck? net = null, long uptime = 3600) => new(
        "PC01", null, "Windows 11", "CPU", 4, ram, [new DiskInfo("C:\\", 256L << 30, free)], null, "1920×1080",
        [new NicInfo("Ethernet", "00-11-22-33-44-55", ["192.168.1.10"], "192.168.1.1", speed, false, ["192.168.1.1"])],
        uptime, null, null, net ?? new NetCheck(1, 20, 30), DateTimeOffset.UtcNow);

    [Fact]
    public void Inventory_Health_Warnings()
    {
        Assert.Empty(InventoryHealth.Warnings(Report()));
        Assert.Contains(InventoryHealth.Warnings(Report(free: 2L << 30)), w => w.Contains("sắp đầy"));
        Assert.Contains(InventoryHealth.Warnings(Report(ram: 2L << 30)), w => w.Contains("RAM"));
        Assert.Contains(InventoryHealth.Warnings(Report(speed: 10)), w => w.Contains("10 Mbps"));
        var offline = InventoryHealth.Warnings(Report(net: new NetCheck(null, null, null)));
        Assert.Equal(3, offline.Count);
        Assert.Contains(InventoryHealth.Warnings(Report(uptime: 10 * 86400)), w => w.Contains("10 ngày"));
        Assert.Equal("1.5 GB", InventoryHealth.Gb(3L << 29).Replace(',', '.'));
    }
}
