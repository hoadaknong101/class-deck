using QLPM.Core.Classroom;

namespace QLPM.Tests;

public sealed class RoomLayoutTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "qlpm-layout-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public void Save_Then_Load_Round_Trips()
    {
        var layout = LayoutMath.CreateDefault(["PC01", "PC02", "PC03"]);
        string path = Path.Combine(_dir, "rooms", "A1.layout.json");
        layout.Save(path);
        var loaded = RoomLayout.Load(path);
        Assert.NotNull(loaded);
        Assert.Equal(layout.Width, loaded.Width);
        Assert.Equal(layout.Items.Count, loaded.Items.Count);
        var pc2 = loaded.FindMachine("pc02");
        Assert.NotNull(pc2);
        Assert.Equal(layout.FindMachine("PC02")!.X, pc2.X);
        Assert.Contains("\"kind\": \"Board\"", File.ReadAllText(path));
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void Load_Missing_Or_Corrupt_Returns_Null()
    {
        Assert.Null(RoomLayout.Load(Path.Combine(_dir, "none.json")));
        Directory.CreateDirectory(_dir);
        string bad = Path.Combine(_dir, "bad.json");
        File.WriteAllText(bad, "{ not json");
        Assert.Null(RoomLayout.Load(bad));
    }

    [Fact]
    public void Normalize_Fixes_Bad_Values()
    {
        var layout = RoomLayout.Parse("""
            { "width": 50, "height": 99999, "items": [
              { "id": "a", "kind": "Machine", "machine": "PC1", "x": -40, "y": 10, "w": 0, "h": -5, "rotation": 450 },
              { "id": "a", "kind": "Machine", "machine": "pc1", "x": 0, "y": 0 },
              { "kind": "Machine", "x": 0, "y": 0 },
              { "kind": "Board", "x": 5000, "y": 5000, "w": 420, "h": 40 }
            ] }
            """);
        Assert.NotNull(layout);
        Assert.Equal(RoomLayout.MinSize, layout.Width);
        Assert.Equal(RoomLayout.MaxSize, layout.Height);
        Assert.Equal(2, layout.Items.Count); // máy trùng tên và máy không tên bị bỏ
        var pc = layout.Items[0];
        Assert.Equal(0, pc.X);
        Assert.Equal(LayoutDefaults.MachineW, pc.W);
        Assert.Equal(90, pc.Rotation);
        var board = layout.Items[1];
        Assert.Equal(layout.Width - board.W, board.X);
        Assert.False(string.IsNullOrEmpty(board.Id));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(9, 0)]
    [InlineData(11, 20)]
    [InlineData(-11, -20)]
    [InlineData(31, 40)]
    public void Snap_To_Grid(double value, double expected) => Assert.Equal(expected, LayoutMath.Snap(value));

    [Theory]
    [InlineData(90, 90)]
    [InlineData(-90, 270)]
    [InlineData(360, 0)]
    [InlineData(100, 90)]
    [InlineData(540, 180)]
    public void Rotation_Normalized(int input, int expected) => Assert.Equal(expected, LayoutDefaults.NormalizeRotation(input));

    [Fact]
    public void Rotate_Board_Swaps_Size_Around_Center()
    {
        var layout = new RoomLayout { Width = 1000, Height = 1000 };
        var board = new LayoutItem { Kind = LayoutKind.Board, X = 200, Y = 300, W = 420, H = 40 };
        layout.Items.Add(board);
        LayoutMath.Rotate(board, 90, layout);
        Assert.Equal(90, board.Rotation);
        Assert.Equal((40.0, 420.0), (board.W, board.H));
        Assert.Equal(410, board.CenterX, 0);
        Assert.Equal(320, board.CenterY, 0);
    }

    [Fact]
    public void Rotate_Machine_Keeps_Size()
    {
        var layout = new RoomLayout();
        var pc = new LayoutItem { Kind = LayoutKind.Machine, Machine = "PC1", W = 140, H = 108 };
        LayoutMath.Rotate(pc, -90, layout);
        Assert.Equal(270, pc.Rotation);
        Assert.Equal((140.0, 108.0), (pc.W, pc.H));
    }

    [Fact]
    public void Rotate_Keeps_Item_Inside_Room()
    {
        var layout = new RoomLayout { Width = 600, Height = 600 };
        var board = new LayoutItem { Kind = LayoutKind.Board, X = 100, Y = 0, W = 420, H = 40 };
        LayoutMath.Rotate(board, 90, layout);
        Assert.True(board.Y >= 0 && board.Y + board.H <= layout.Height);
    }

    [Fact]
    public void Arrange_Rows_With_Aisle_And_Snake()
    {
        var o = new ArrangeOptions(Columns: 4, AisleEvery: 2, StartX: 0, StartY: 0, GapX: 10, GapY: 20, AisleWidth: 50);
        var spots = LayoutMath.Arrange(6, o, w: 100, h: 80);
        Assert.Equal((0.0, 0.0), spots[0]);
        Assert.Equal((110.0, 0.0), spots[1]);
        Assert.Equal((270.0, 0.0), spots[2]); // 2*110 + lối đi 50
        Assert.Equal((0.0, 100.0), spots[4]);
        var extent = LayoutMath.ArrangeExtent(6, o, w: 100, h: 80);
        Assert.Equal((480.0, 180.0), extent);

        var snake = LayoutMath.Arrange(6, o with { Snake = true }, w: 100, h: 80);
        Assert.Equal((spots[3].X, 100.0), snake[4]); // hàng 2 bắt đầu từ cuối hàng
    }

    [Fact]
    public void FreeSlot_Avoids_Existing_Items()
    {
        var layout = new RoomLayout { Width = 600, Height = 400 };
        layout.Items.Add(new LayoutItem { Kind = LayoutKind.Machine, Machine = "A", X = 20, Y = 0, W = 140, H = 108 });
        var slot = LayoutMath.FreeSlot(layout, 140, 108);
        Assert.NotNull(slot);
        Assert.False(layout.Items[0].Overlaps(slot.Value.X, slot.Value.Y, 140, 108));

        var full = new RoomLayout { Width = 400, Height = 400 };
        full.Items.Add(new LayoutItem { Kind = LayoutKind.Cabinet, X = 0, Y = 0, W = 400, H = 400 });
        Assert.Null(LayoutMath.FreeSlot(full, 140, 108));
    }

    [Fact]
    public void Default_Layout_Places_Every_Machine_Without_Overlap()
    {
        var names = Enumerable.Range(1, 30).Select(i => $"PC{i:00}").ToList();
        var layout = LayoutMath.CreateDefault(names);
        var machines = layout.Items.Where(i => i.Kind == LayoutKind.Machine).ToList();
        Assert.Equal(30, machines.Count);
        Assert.Single(layout.Items, i => i.Kind == LayoutKind.Board);
        Assert.Single(layout.Items, i => i.Kind == LayoutKind.TeacherDesk);
        foreach (var item in layout.Items)
            Assert.True(item.X >= 0 && item.Y >= 0 && item.X + item.W <= layout.Width && item.Y + item.H <= layout.Height, item.Kind + " ra ngoài phòng");
        for (int i = 0; i < machines.Count; i++)
            for (int j = i + 1; j < machines.Count; j++)
                Assert.False(machines[i].Overlaps(machines[j].X, machines[j].Y, machines[j].W, machines[j].H), $"{machines[i].Machine} đè {machines[j].Machine}");
        Assert.Equal("PC01", machines[0].Machine);
    }
}
