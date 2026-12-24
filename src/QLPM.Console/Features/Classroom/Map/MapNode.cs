using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using QLPM.Core.Classroom;

namespace QLPM.Console.Features.Classroom.Map;

/// <summary>
/// Một vật đang hiện trên sơ đồ (hoặc một máy chưa được đặt vào sơ đồ, Placed = false).
/// Bọc LayoutItem (dữ liệu lưu file) và StudentRow (trạng thái trực tiếp của máy, null nếu máy chưa từng kết nối).
/// </summary>
public sealed class MapNode : INotifyPropertyChanged
{
    private StudentRow? _row;
    private bool _selected, _dimmed, _editing;

    public MapNode(LayoutItem item, StudentRow? row, bool placed = true)
    {
        Item = item;
        _row = row;
        Placed = placed;
    }

    public LayoutItem Item { get; }
    public bool Placed { get; }
    public LayoutKind Kind => Item.Kind;
    public bool IsMachine => Item.Kind == LayoutKind.Machine;
    public bool CanResize => LayoutDefaults.CanResize(Item.Kind);
    public string KindName => LayoutDefaults.Name(Item.Kind);

    public StudentRow? Row
    {
        get => _row;
        set { if (_row == value) return; _row = value; Raise(); Raise(nameof(HasRow)); }
    }

    public bool HasRow => _row is not null;
    public string MachineName => Item.Machine ?? "";

    public double X { get => Item.X; set { Item.X = value; Raise(); } }
    public double Y { get => Item.Y; set { Item.Y = value; Raise(); } }
    public double W { get => Item.W; set { Item.W = value; Raise(); } }
    public double H { get => Item.H; set { Item.H = value; Raise(); } }

    public int Rotation
    {
        get => Item.Rotation;
        set { Item.Rotation = value; RaiseGeometry(); }
    }

    public string Text
    {
        get => Item.Text ?? "";
        set { Item.Text = string.IsNullOrWhiteSpace(value) ? null : value; Raise(); Raise(nameof(DisplayText)); }
    }

    public string DisplayText => Item.Text ?? (IsMachine ? MachineName : "");

    public bool IsSelected
    {
        get => _selected;
        set { if (_selected == value) return; _selected = value; Raise(); }
    }

    /// <summary>Máy không khớp bộ lọc (Đang kết nối / Giơ tay…): hiện mờ thay vì ẩn để giữ nguyên sơ đồ.</summary>
    public bool IsDimmed
    {
        get => _dimmed;
        set { if (_dimmed == value) return; _dimmed = value; Raise(); }
    }

    /// <summary>Sơ đồ đang ở chế độ chỉnh: mọi vật bấm/kéo được.</summary>
    public bool IsEditing
    {
        get => _editing;
        set { if (_editing == value) return; _editing = value; Raise(); }
    }

    /// <summary>Thứ tự vẽ: khu vực dưới cùng, rồi đồ đạc, máy, nhãn chữ trên cùng.</summary>
    public int Z => Kind switch
    {
        LayoutKind.Zone => 0,
        LayoutKind.Machine => 2,
        LayoutKind.Label => 3,
        _ => 1,
    };

    // ── Hình vẽ theo hướng ──
    // Rotation xoay hình mặc định theo chiều kim đồng hồ. Máy, bàn GV: màn hình ở phía trên khi 0°.
    // Bảng, màn chiếu, tủ: mặt trước (phía học sinh) ở dưới khi 0°.

    /// <summary>Phía có màn hình (máy, bàn GV).</summary>
    public Dock ScreenSide => Side(0);
    /// <summary>Phía ghế ngồi: đối diện màn hình.</summary>
    public Dock SeatSide => Side(180);
    /// <summary>Mặt trước của bảng / màn chiếu / tủ.</summary>
    public Dock FrontSide => Side(180);

    private Dock Side(int offset) => ((Rotation + offset) % 360) switch
    {
        0 => Dock.Top,
        90 => Dock.Right,
        180 => Dock.Bottom,
        _ => Dock.Left,
    };

    public bool IsVertical => Rotation is 90 or 270;
    /// <summary>Chữ trên bảng / tủ / bàn khi xoay dọc: đọc từ dưới lên (270°) hoặc trên xuống (90°).</summary>
    public double TextAngle => Rotation switch { 90 => 90, 270 => -90, _ => 0 };

    /// <summary>Dải màn hình của máy: dày 7 theo phía màn hình.</summary>
    public Thickness ScreenEdge => Edge(ScreenSide, 7);
    /// <summary>Viền mặt trước của bảng / tủ.</summary>
    public Thickness FrontEdge => Edge(FrontSide, 4);

    private static Thickness Edge(Dock side, double t) => side switch
    {
        Dock.Top => new Thickness(0, t, 0, 0),
        Dock.Right => new Thickness(0, 0, t, 0),
        Dock.Bottom => new Thickness(0, 0, 0, t),
        _ => new Thickness(t, 0, 0, 0),
    };

    public string Tooltip => IsMachine
        ? MachineName + (_row?.StudentName is { Length: > 0 } st ? " · " + st : "") + $"\nMàn hình quay {DirectionName(Rotation)}"
          + (_row is null ? "\nChưa kết nối lần nào" : "\n" + _row.Status) + (_row?.RepairNote is { } rn ? "\nSửa chữa: " + rn : "")
        : LayoutDefaults.Name(Kind) + (string.IsNullOrEmpty(Item.Text) ? "" : ": " + Item.Text);

    public static string DirectionName(int rotation) => rotation switch
    {
        0 => "lên trên",
        90 => "sang phải",
        180 => "xuống dưới",
        _ => "sang trái",
    };

    public void RaiseAll()
    {
        Raise(nameof(X)); Raise(nameof(Y)); Raise(nameof(W)); Raise(nameof(H));
        Raise(nameof(Text)); Raise(nameof(DisplayText));
        RaiseGeometry();
    }

    private void RaiseGeometry()
    {
        Raise(nameof(Rotation)); Raise(nameof(ScreenSide)); Raise(nameof(SeatSide)); Raise(nameof(FrontSide));
        Raise(nameof(IsVertical)); Raise(nameof(TextAngle)); Raise(nameof(ScreenEdge)); Raise(nameof(FrontEdge)); Raise(nameof(Tooltip));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>Chọn mẫu vẽ theo loại vật.</summary>
public sealed class MapTemplateSelector : DataTemplateSelector
{
    public override DataTemplate? SelectTemplate(object item, DependencyObject container)
    {
        if (item is not MapNode node || container is not FrameworkElement fe) return null;
        return fe.TryFindResource("Map" + node.Kind) as DataTemplate;
    }
}
