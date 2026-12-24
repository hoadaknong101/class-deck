using System.Text.Json;
using System.Text.Json.Serialization;
using QLPM.Core.Protocol;

namespace QLPM.Core.Classroom;

/// <summary>Loại vật trên sơ đồ phòng.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LayoutKind>))]
public enum LayoutKind
{
    Machine,
    TeacherDesk,
    Board,
    Screen,
    Door,
    Window,
    Pillar,
    Cabinet,
    Label,
    Zone,
}

/// <summary>
/// Một vật trên sơ đồ. X, Y, W, H là khung đang hiện trên sơ đồ (đơn vị = điểm ảnh ở mức thu phóng 100%).
/// Rotation (0/90/180/270) là hướng: với máy là phía có màn hình (0 = màn hình ở phía trên, học sinh nhìn lên bảng),
/// với bảng/cửa/bàn GV là hướng của hình vẽ. Machine chỉ dùng cho Kind = Machine; Text là chữ hiện trên vật.
/// </summary>
public sealed class LayoutItem
{
    public string Id { get; set; } = NewId();
    public LayoutKind Kind { get; set; }
    public string? Machine { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; }
    public double H { get; set; }
    public int Rotation { get; set; }
    public string? Text { get; set; }

    public static string NewId() => Guid.NewGuid().ToString("N")[..12];

    public LayoutItem Clone() => (LayoutItem)MemberwiseClone();

    [JsonIgnore] public double CenterX => X + W / 2;
    [JsonIgnore] public double CenterY => Y + H / 2;

    public bool Overlaps(double x, double y, double w, double h, double margin = 0) =>
        x < X + W + margin && X < x + w + margin && y < Y + H + margin && Y < y + h + margin;
}

/// <summary>Sơ đồ một phòng máy. Lưu ở %LocalAppData%\QLPM\rooms\{phòng}.layout.json.</summary>
public sealed class RoomLayout
{
    public const int CurrentVersion = 1;
    public const double MinSize = 400, MaxSize = 6000;

    public int Version { get; set; } = CurrentVersion;
    public double Width { get; set; } = 1400;
    public double Height { get; set; } = 900;
    public List<LayoutItem> Items { get; set; } = [];

    /// <summary>JSON dễ đọc: thụt dòng, giữ nguyên chữ tiếng Việt, bỏ trường rỗng.</summary>
    private static readonly JsonSerializerOptions FileJson = new(QlpmJson.Options)
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string PathForRoom(string roomId) => Path.Combine(QlpmPaths.UserDataDir, "rooms", roomId + ".layout.json");

    public LayoutItem? FindMachine(string machine) =>
        Items.FirstOrDefault(i => i.Kind == LayoutKind.Machine && string.Equals(i.Machine, machine, StringComparison.OrdinalIgnoreCase));

    public RoomLayout Clone() => new()
    {
        Version = Version,
        Width = Width,
        Height = Height,
        Items = Items.Select(i => i.Clone()).ToList(),
    };

    public string ToJson() => JsonSerializer.Serialize(this, FileJson);

    /// <summary>Đọc sơ đồ; null nếu chưa có hoặc file hỏng. Sửa các giá trị sai (cỡ âm, máy trùng, ra ngoài phòng).</summary>
    public static RoomLayout? Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var layout = Parse(File.ReadAllText(path));
            if (layout is null) Admin.RoomFiles.KeepCopy(path); // lần lưu sau sẽ ghi đè
            return layout;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    public static RoomLayout? Parse(string json)
    {
        RoomLayout? layout;
        try { layout = JsonSerializer.Deserialize<RoomLayout>(json, QlpmJson.Options); }
        catch (JsonException) { return null; }
        if (layout is null) return null;
        layout.Normalize();
        return layout;
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path + ".tmp", ToJson());
        File.Move(path + ".tmp", path, overwrite: true);
    }

    /// <summary>Đưa sơ đồ về trạng thái hợp lệ: cỡ phòng trong giới hạn, mỗi máy chỉ một chỗ, vật nằm trong phòng.</summary>
    public void Normalize()
    {
        Width = Math.Clamp(double.IsFinite(Width) ? Width : 1400, MinSize, MaxSize);
        Height = Math.Clamp(double.IsFinite(Height) ? Height : 900, MinSize, MaxSize);
        Items ??= [];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<string>();
        var clean = new List<LayoutItem>();
        foreach (var item in Items)
        {
            if (item is null || !Enum.IsDefined(item.Kind)) continue;
            if (item.Kind == LayoutKind.Machine && (string.IsNullOrWhiteSpace(item.Machine) || !seen.Add(item.Machine))) continue;
            if (string.IsNullOrEmpty(item.Id) || !ids.Add(item.Id)) { item.Id = LayoutItem.NewId(); ids.Add(item.Id); }
            var (dw, dh) = LayoutDefaults.Size(item.Kind);
            item.W = double.IsFinite(item.W) && item.W >= LayoutDefaults.MinItem ? item.W : dw;
            item.H = double.IsFinite(item.H) && item.H >= LayoutDefaults.MinItem ? item.H : dh;
            item.Rotation = LayoutDefaults.NormalizeRotation(item.Rotation);
            if (!double.IsFinite(item.X)) item.X = 0;
            if (!double.IsFinite(item.Y)) item.Y = 0;
            LayoutMath.Clamp(item, this);
            clean.Add(item);
        }
        Items = clean;
    }
}

/// <summary>Cỡ mặc định, nhãn tiếng Việt của từng loại vật.</summary>
public static class LayoutDefaults
{
    public const double Grid = 20;
    public const double MinItem = 10;
    public const double MachineW = 140, MachineH = 108;

    public static (double W, double H) Size(LayoutKind kind) => kind switch
    {
        LayoutKind.Machine => (MachineW, MachineH),
        LayoutKind.TeacherDesk => (200, 100),
        LayoutKind.Board => (420, 40),
        LayoutKind.Screen => (300, 24),
        LayoutKind.Door => (100, 100),
        LayoutKind.Window => (180, 20),
        LayoutKind.Pillar => (40, 40),
        LayoutKind.Cabinet => (160, 60),
        LayoutKind.Label => (160, 40),
        LayoutKind.Zone => (400, 260),
        _ => (100, 100),
    };

    public static string Name(LayoutKind kind) => kind switch
    {
        LayoutKind.Machine => "Máy học sinh",
        LayoutKind.TeacherDesk => "Bàn giáo viên",
        LayoutKind.Board => "Bảng",
        LayoutKind.Screen => "Màn chiếu",
        LayoutKind.Door => "Cửa ra vào",
        LayoutKind.Window => "Cửa sổ",
        LayoutKind.Pillar => "Cột",
        LayoutKind.Cabinet => "Tủ / kệ",
        LayoutKind.Label => "Nhãn chữ",
        LayoutKind.Zone => "Khu vực",
        _ => kind.ToString(),
    };

    /// <summary>Chữ mặc định khi thêm vật mới (null = không ghi chữ).</summary>
    public static string? DefaultText(LayoutKind kind) => kind switch
    {
        LayoutKind.TeacherDesk => "Bàn giáo viên",
        LayoutKind.Board => "BẢNG",
        LayoutKind.Screen => "Màn chiếu",
        LayoutKind.Cabinet => "Tủ",
        LayoutKind.Label => "Nhãn",
        LayoutKind.Zone => "Khu vực",
        _ => null,
    };

    /// <summary>Vật có hình vẽ theo hướng: xoay 90° thì đổi chiều rộng/cao.</summary>
    public static bool SwapsOnRotate(LayoutKind kind) => kind is LayoutKind.TeacherDesk or LayoutKind.Board or LayoutKind.Screen
        or LayoutKind.Door or LayoutKind.Window or LayoutKind.Cabinet or LayoutKind.Zone;

    public static bool CanRotate(LayoutKind kind) => kind is not (LayoutKind.Label or LayoutKind.Pillar);
    public static bool CanResize(LayoutKind kind) => kind is not LayoutKind.Machine;
    public static bool HasText(LayoutKind kind) => kind is not (LayoutKind.Machine or LayoutKind.Door or LayoutKind.Window or LayoutKind.Pillar);

    public static int NormalizeRotation(int degrees) => ((int)Math.Round(degrees / 90.0) * 90 % 360 + 360) % 360;
}

/// <summary>Hướng các máy khi tự xếp: phía có màn hình.</summary>
public sealed record ArrangeOptions(
    int Columns = 6,
    int AisleEvery = 3,
    int Facing = 0,
    double StartX = 80,
    double StartY = 240,
    double GapX = 20,
    double GapY = 40,
    double AisleWidth = 80,
    bool Snake = false);

/// <summary>Tính toán hình học của sơ đồ: bắt lưới, giữ trong phòng, xoay, tự xếp, tìm chỗ trống.</summary>
public static class LayoutMath
{
    public static double Snap(double value, double grid = LayoutDefaults.Grid) =>
        grid <= 0 ? value : Math.Round(value / grid) * grid;

    /// <summary>Giữ vật nằm trọn trong phòng (vật to hơn phòng thì bám góc trên trái).</summary>
    public static void Clamp(LayoutItem item, RoomLayout layout)
    {
        item.W = Math.Min(item.W, layout.Width);
        item.H = Math.Min(item.H, layout.Height);
        item.X = Math.Clamp(item.X, 0, Math.Max(0, layout.Width - item.W));
        item.Y = Math.Clamp(item.Y, 0, Math.Max(0, layout.Height - item.H));
    }

    /// <summary>Xoay vật quanh tâm một góc bội số 90°. Vật có hình theo hướng thì đổi rộng/cao.</summary>
    public static void Rotate(LayoutItem item, int degrees, RoomLayout layout)
    {
        if (!LayoutDefaults.CanRotate(item.Kind)) return;
        int steps = LayoutDefaults.NormalizeRotation(degrees) / 90;
        if (steps == 0) return;
        item.Rotation = LayoutDefaults.NormalizeRotation(item.Rotation + steps * 90);
        if (steps % 2 == 1 && LayoutDefaults.SwapsOnRotate(item.Kind))
        {
            double cx = item.CenterX, cy = item.CenterY;
            (item.W, item.H) = (item.H, item.W);
            item.X = Snap(cx - item.W / 2, LayoutDefaults.Grid / 2);
            item.Y = Snap(cy - item.H / 2, LayoutDefaults.Grid / 2);
        }
        Clamp(item, layout);
    }

    /// <summary>
    /// Vị trí (góc trên trái) cho <paramref name="count"/> máy xếp thành hàng: mỗi hàng <see cref="ArrangeOptions.Columns"/> máy,
    /// chừa lối đi sau mỗi <see cref="ArrangeOptions.AisleEvery"/> máy (0 = không có lối đi). Snake: hàng chẵn đi ngược lại.
    /// </summary>
    public static IReadOnlyList<(double X, double Y)> Arrange(int count, ArrangeOptions o,
        double w = LayoutDefaults.MachineW, double h = LayoutDefaults.MachineH)
    {
        int cols = Math.Max(1, o.Columns);
        var result = new List<(double, double)>(count);
        for (int i = 0; i < count; i++)
        {
            int row = i / cols, col = i % cols;
            if (o.Snake && row % 2 == 1) col = cols - 1 - col;
            int aisles = o.AisleEvery > 0 ? col / o.AisleEvery : 0;
            double x = o.StartX + col * (w + o.GapX) + aisles * o.AisleWidth;
            double y = o.StartY + row * (h + o.GapY);
            result.Add((x, y));
        }
        return result;
    }

    /// <summary>Kích thước khối máy khi tự xếp (để tính cỡ phòng, căn giữa).</summary>
    public static (double W, double H) ArrangeExtent(int count, ArrangeOptions o,
        double w = LayoutDefaults.MachineW, double h = LayoutDefaults.MachineH)
    {
        if (count <= 0) return (0, 0);
        int cols = Math.Min(Math.Max(1, o.Columns), count);
        int rows = (count + Math.Max(1, o.Columns) - 1) / Math.Max(1, o.Columns);
        int aisles = o.AisleEvery > 0 ? (cols - 1) / o.AisleEvery : 0;
        return (cols * w + (cols - 1) * o.GapX + aisles * o.AisleWidth, rows * h + (rows - 1) * o.GapY);
    }

    /// <summary>Chỗ trống đầu tiên (quét theo hàng trên lưới) đủ cho vật cỡ w×h, không đè vật nào; null nếu phòng đã kín.</summary>
    public static (double X, double Y)? FreeSlot(RoomLayout layout, double w, double h, double startY = 0, IEnumerable<LayoutItem>? ignore = null)
    {
        var skip = ignore?.ToHashSet() ?? [];
        var others = layout.Items.Where(i => !skip.Contains(i) && i.Kind is not (LayoutKind.Zone or LayoutKind.Label)).ToList();
        double step = LayoutDefaults.Grid;
        for (double y = Snap(startY); y + h <= layout.Height; y += step)
            for (double x = step; x + w <= layout.Width; x += step)
                if (!others.Any(o => o.Overlaps(x, y, w, h, margin: step - 1)))
                    return (x, y);
        return null;
    }

    /// <summary>Gợi ý số cột theo số máy (phòng 20–40 máy thường 6–8 máy một hàng).</summary>
    public static int SuggestColumns(int count) => count <= 4 ? Math.Max(1, count) : count <= 9 ? 3 : count <= 16 ? 4 : count <= 24 ? 6 : 8;

    /// <summary>
    /// Sơ đồ mặc định cho phòng chưa có sơ đồ: bảng ở giữa tường trên, bàn GV phía trước bên trái, máy xếp thành hàng
    /// quay lên bảng, lối đi giữa, cửa ra vào ở góc dưới phải.
    /// </summary>
    public static RoomLayout CreateDefault(IEnumerable<string> machines)
    {
        var names = machines.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        int cols = SuggestColumns(Math.Max(names.Count, 12));
        var o = new ArrangeOptions(Columns: cols, AisleEvery: cols >= 6 ? cols / 2 : 0, StartY: 240);
        var (ew, eh) = ArrangeExtent(Math.Max(names.Count, cols), o);
        double width = Math.Max(1000, Snap(ew + 2 * 80));
        double height = Math.Max(700, Snap(o.StartY + eh + 140));
        o = o with { StartX = Snap((width - ew) / 2) };
        var layout = new RoomLayout { Width = width, Height = height };
        var (bw, bh) = LayoutDefaults.Size(LayoutKind.Board);
        layout.Items.Add(new LayoutItem { Kind = LayoutKind.Board, X = Snap((width - bw) / 2), Y = 20, W = bw, H = bh, Text = "BẢNG" });
        var (dw, dh) = LayoutDefaults.Size(LayoutKind.TeacherDesk);
        layout.Items.Add(new LayoutItem { Kind = LayoutKind.TeacherDesk, X = o.StartX, Y = 100, W = dw, H = dh, Rotation = 180, Text = "Bàn giáo viên" });
        var (rw, rh) = LayoutDefaults.Size(LayoutKind.Door);
        layout.Items.Add(new LayoutItem { Kind = LayoutKind.Door, X = width - rw - 20, Y = height - rh, W = rw, H = rh, Rotation = 0 });
        var spots = Arrange(names.Count, o);
        for (int i = 0; i < names.Count; i++)
            layout.Items.Add(new LayoutItem
            {
                Kind = LayoutKind.Machine, Machine = names[i], X = spots[i].X, Y = spots[i].Y,
                W = LayoutDefaults.MachineW, H = LayoutDefaults.MachineH, Rotation = o.Facing,
            });
        layout.Normalize();
        return layout;
    }
}
