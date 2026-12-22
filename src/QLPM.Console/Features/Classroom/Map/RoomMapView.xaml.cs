using QLPM.Ui;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using QLPM.Core.Classroom;

namespace QLPM.Console.Features.Classroom.Map;

/// <summary>
/// Sơ đồ phòng máy: xem trạng thái máy theo đúng chỗ ngồi (chọn máy để ra lệnh như ở lưới màn hình),
/// và chế độ chỉnh để kéo thả máy, bàn giáo viên, bảng, cửa… Lưu theo phòng ở rooms\{phòng}.layout.json.
/// </summary>
public partial class RoomMapView : UserControl
{
    private const string KindFormat = "qlpm/layout-kind";
    private const string MachinesFormat = "qlpm/machines";
    private const double MinZoom = 0.2, MaxZoom = 3;

    private RoomLayout _layout = new();
    private string? _path;
    private string _savedJson = "";
    /// <summary>Sơ đồ tự dựng (phòng chưa lưu sơ đồ): máy mới tự vào chỗ trống thay vì nằm ở hàng "chưa xếp chỗ".</summary>
    private bool _generated;
    private IReadOnlyList<StudentRow> _rows = [];
    private Func<StudentRow, bool>? _filter;
    private readonly ObservableCollection<MapNode> _nodes = [];
    private readonly ObservableCollection<MapNode> _tray = [];
    private readonly List<string> _history = [];
    private int _historyIndex = -1;
    private double _zoom = 1;
    private bool _autoFit = true;
    private bool _syncingProps;

    public RoomMapView()
    {
        InitializeComponent();
        Items.ItemsSource = _nodes;
        TrayItems.ItemsSource = _tray;
        UnplacedList.ItemsSource = _tray;
        foreach (var button in Palette.Children.OfType<Wpf.Ui.Controls.Button>())
        {
            button.Click += Palette_Click;
            button.PreviewMouseLeftButtonDown += Palette_MouseDown;
            button.PreviewMouseMove += Palette_MouseMove;
            button.ToolTip = "Kéo vào sơ đồ, hoặc bấm để thêm vào chỗ trống";
        }
        ApplyRoomSize();
        UpdateChrome();
    }

    /// <summary>Đổi tập máy đang chọn (để Console bật/tắt các nút lệnh).</summary>
    public event EventHandler? SelectionChanged;
    /// <summary>Nhấp đúp một máy: mở cửa sổ điều khiển máy đó.</summary>
    public event Action<StudentRow>? MachineActivated;

    public bool IsEditing { get; private set; }
    public bool IsDirty => _layout.ToJson() != _savedJson;

    private IEnumerable<MapNode> AllNodes => _nodes.Concat(_tray);
    private List<MapNode> SelectedNodes => AllNodes.Where(n => n.IsSelected).ToList();

    public IReadOnlyList<StudentRow> SelectedRows =>
        AllNodes.Where(n => n.IsSelected && n.Row is not null).Select(n => n.Row!).ToList();

    // ───────────── Nạp phòng, đồng bộ danh sách máy ─────────────

    /// <summary>Mở sơ đồ của phòng; phòng chưa có sơ đồ thì dựng sơ đồ mặc định (chưa lưu) từ các máy đã biết.</summary>
    public void LoadRoom(string roomId, IReadOnlyList<StudentRow> rows)
    {
        _path = RoomLayout.PathForRoom(roomId);
        _rows = rows;
        var saved = RoomLayout.Load(_path);
        _generated = saved is null;
        _layout = saved ?? LayoutMath.CreateDefault(rows.Select(r => r.MachineName));
        _savedJson = saved is null ? "" : _layout.ToJson();
        if (IsEditing) SetEditing(false);
        _nodes.Clear();
        _tray.Clear();
        Rebuild();
        _autoFit = true;
        Dispatcher.BeginInvoke(Fit, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    public void Clear()
    {
        if (IsEditing) SetEditing(false);
        _path = null;
        _rows = [];
        _layout = new RoomLayout();
        _savedJson = "";
        _nodes.Clear();
        _tray.Clear();
        ApplyRoomSize();
        UpdateChrome();
    }

    /// <summary>Gọi khi danh sách máy của phòng đổi (máy mới kết nối…).</summary>
    public void SyncRows(IReadOnlyList<StudentRow> rows)
    {
        _rows = rows;
        if (_path is null) return;
        var byName = rows.ToDictionary(r => r.MachineName, StringComparer.OrdinalIgnoreCase);
        foreach (var node in _nodes.Where(n => n.IsMachine))
            node.Row = byName.GetValueOrDefault(node.MachineName);

        var placed = _layout.Items.Where(i => i.Kind == LayoutKind.Machine).Select(i => i.Machine!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = rows.Where(r => !placed.Contains(r.MachineName)).ToList();
        bool addedToMap = false;
        if (_generated && !IsEditing)
        {
            // Sơ đồ tự dựng: máy mới tự vào chỗ trống ở khu máy
            foreach (var row in missing.ToList())
            {
                var spot = LayoutMath.FreeSlot(_layout, LayoutDefaults.MachineW, LayoutDefaults.MachineH, startY: MachineAreaTop());
                if (spot is null) break;
                var item = NewMachineItem(row.MachineName, spot.Value.X, spot.Value.Y, 0);
                _layout.Items.Add(item);
                _nodes.Add(CreateNode(item));
                missing.Remove(row);
                addedToMap = true;
            }
        }
        // Hàng "chưa xếp chỗ": giữ nguyên đối tượng cũ để không mất trạng thái chọn
        var want = missing.Select(r => r.MachineName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var old in _tray.Where(t => !want.Contains(t.MachineName)).ToList()) _tray.Remove(old);
        foreach (var row in missing.OrderBy(r => r.MachineName, StringComparer.OrdinalIgnoreCase))
        {
            var existing = _tray.FirstOrDefault(t => string.Equals(t.MachineName, row.MachineName, StringComparison.OrdinalIgnoreCase));
            if (existing is not null) { existing.Row = row; continue; }
            int index = 0;
            while (index < _tray.Count && string.Compare(_tray[index].MachineName, row.MachineName, StringComparison.OrdinalIgnoreCase) < 0) index++;
            _tray.Insert(index, new MapNode(NewMachineItem(row.MachineName, 0, 0, 0), row, placed: false) { IsEditing = IsEditing });
        }
        ApplyFilter(_filter);
        if (addedToMap) Fit();
        UpdateChrome();
    }

    /// <summary>Làm mờ các máy không khớp bộ lọc ở trang Phòng máy (null = không lọc).</summary>
    public void ApplyFilter(Func<StudentRow, bool>? filter)
    {
        _filter = filter;
        foreach (var node in AllNodes.Where(n => n.IsMachine))
            node.IsDimmed = filter is not null && (node.Row is null || !filter(node.Row));
    }

    private MapNode CreateNode(LayoutItem item)
    {
        StudentRow? row = item.Kind == LayoutKind.Machine
            ? _rows.FirstOrDefault(r => string.Equals(r.MachineName, item.Machine, StringComparison.OrdinalIgnoreCase))
            : null;
        return new MapNode(item, row) { IsEditing = IsEditing };
    }

    private static LayoutItem NewMachineItem(string machine, double x, double y, int rotation) => new()
    {
        Kind = LayoutKind.Machine, Machine = machine, X = x, Y = y,
        W = LayoutDefaults.MachineW, H = LayoutDefaults.MachineH, Rotation = rotation,
    };

    /// <summary>Dựng lại các vật trên sơ đồ từ _layout (sau khi nạp, hoàn tác…), giữ trạng thái chọn theo Id / tên máy.</summary>
    private void Rebuild()
    {
        var selectedIds = _nodes.Where(n => n.IsSelected).Select(n => n.Item.Id).ToHashSet();
        var selectedMachines = AllNodes.Where(n => n.IsSelected && n.IsMachine).Select(n => n.MachineName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _nodes.Clear();
        foreach (var item in _layout.Items)
        {
            var node = CreateNode(item);
            node.IsSelected = selectedIds.Contains(item.Id) || (node.IsMachine && selectedMachines.Contains(node.MachineName));
            if (!IsEditing && !node.IsMachine) node.IsSelected = false;
            _nodes.Add(node);
        }
        ApplyRoomSize();
        SyncRows(_rows);
        foreach (var t in _tray) t.IsSelected = t.IsSelected || selectedMachines.Contains(t.MachineName);
        RaiseSelection();
    }

    /// <summary>Mép dưới của bảng / bàn GV / màn chiếu: máy mới đặt từ đây trở xuống.</summary>
    private double MachineAreaTop()
    {
        var front = _layout.Items.Where(i => i.Kind is LayoutKind.Board or LayoutKind.Screen or LayoutKind.TeacherDesk).ToList();
        return front.Count == 0 ? LayoutDefaults.Grid * 2 : LayoutMath.Snap(front.Max(i => i.Y + i.H) + 40);
    }

    private void ApplyRoomSize()
    {
        Room.Width = _layout.Width;
        Room.Height = _layout.Height;
        GridLines.Width = _layout.Width;
        GridLines.Height = _layout.Height;
        if (!RoomW.IsKeyboardFocusWithin) RoomW.Text = _layout.Width.ToString("0");
        if (!RoomH.IsKeyboardFocusWithin) RoomH.Text = _layout.Height.ToString("0");
    }

    // ───────────── Chọn ─────────────

    public void SelectAll()
    {
        foreach (var n in AllNodes) n.IsSelected = IsEditing ? n.Placed || n.IsMachine : n.IsMachine && n.Row is not null;
        RaiseSelection();
    }

    public void ClearSelection()
    {
        bool any = false;
        foreach (var n in AllNodes.Where(n => n.IsSelected)) { n.IsSelected = false; any = true; }
        if (any) RaiseSelection();
    }

    /// <summary>Chọn riêng một máy (bấm phải vào máy chưa nằm trong nhóm đang chọn).</summary>
    public void SelectOnly(StudentRow row)
    {
        foreach (var n in AllNodes) n.IsSelected = n.Row == row;
        RaiseSelection();
    }

    private void SelectOnly(MapNode node)
    {
        foreach (var n in AllNodes) n.IsSelected = n == node;
        RaiseSelection();
    }

    private void RaiseSelection()
    {
        UpdateEditPanel();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Máy hoặc vật dưới phần tử được bấm (null = chỗ trống).</summary>
    public static MapNode? NodeAt(object source)
    {
        for (var node = source as DependencyObject; node is not null; node = ParentOf(node))
        {
            if (node is FrameworkElement { DataContext: MapNode n }) return n;
            if (node is RoomMapView) return null;
        }
        return null;
    }

    private static bool IsGrip(object source)
    {
        for (var node = source as DependencyObject; node is not null; node = ParentOf(node))
        {
            if (node is FrameworkElement { Tag: "resize-grip" }) return true;
            if (node is ContentPresenter or RoomMapView) return false;
        }
        return false;
    }

    private static DependencyObject? ParentOf(DependencyObject node) =>
        node is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);

    // ───────────── Chuột trên sơ đồ: chọn, kéo, đổi cỡ, khoanh vùng ─────────────

    private enum DragMode { None, Move, Resize, Band }
    private DragMode _drag;
    private Point _dragStart;
    private MapNode? _dragNode;
    private bool _dragMoved, _dragAdditive;
    private readonly Dictionary<MapNode, Rect> _dragOrigin = [];
    private HashSet<MapNode> _bandBase = [];

    private void Room_MouseDown(object sender, MouseButtonEventArgs e)
    {
        Focus();
        var pos = e.GetPosition(Room);
        var hit = NodeAt(e.OriginalSource);
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control), shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        if (hit is not null && !IsEditing && !hit.IsMachine) hit = null;

        if (e.ClickCount == 2 && hit is { IsMachine: true, Row: { } row } && !IsEditing)
        {
            MachineActivated?.Invoke(row);
            e.Handled = true;
            return;
        }

        _dragStart = pos;
        _dragMoved = false;
        _dragAdditive = ctrl || shift;
        _dragNode = hit;
        if (hit is null)
        {
            _bandBase = _dragAdditive ? SelectedNodes.ToHashSet() : [];
            if (!_dragAdditive) ClearSelection();
            _drag = DragMode.Band;
            Canvas.SetLeft(Band, pos.X);
            Canvas.SetTop(Band, pos.Y);
            Band.Width = Band.Height = 0;
        }
        else
        {
            if (ctrl) { hit.IsSelected = !hit.IsSelected; RaiseSelection(); }
            else if (shift) { hit.IsSelected = true; RaiseSelection(); }
            else if (!hit.IsSelected || !IsEditing) SelectOnly(hit);

            if (!IsEditing || !hit.IsSelected) { _drag = DragMode.None; e.Handled = true; return; }
            _drag = IsGrip(e.OriginalSource) && hit.CanResize ? DragMode.Resize : DragMode.Move;
            _dragOrigin.Clear();
            foreach (var n in _drag == DragMode.Resize ? [hit] : _nodes.Where(n => n.IsSelected))
                _dragOrigin[n] = new Rect(n.X, n.Y, n.W, n.H);
        }
        RoomHost.CaptureMouse();
        e.Handled = true;
    }

    private void Room_MouseMove(object sender, MouseEventArgs e)
    {
        if (_drag == DragMode.None || e.LeftButton != MouseButtonState.Pressed) return;
        var pos = e.GetPosition(Room);
        double dx = pos.X - _dragStart.X, dy = pos.Y - _dragStart.Y;
        bool snap = SnapCheck.IsChecked == true && !Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
        double grid = snap ? LayoutDefaults.Grid : 0;
        switch (_drag)
        {
            case DragMode.Move when _dragNode is not null && _dragOrigin.TryGetValue(_dragNode, out var primary):
            {
                if (!_dragMoved && Math.Abs(dx) < 3 && Math.Abs(dy) < 3) return;
                // Bắt lưới theo vật được bấm, cả nhóm dịch cùng một khoảng; không cho nhóm ra ngoài phòng
                double ndx = LayoutMath.Snap(primary.X + dx, grid) - primary.X;
                double ndy = LayoutMath.Snap(primary.Y + dy, grid) - primary.Y;
                double minX = _dragOrigin.Values.Min(r => r.X), minY = _dragOrigin.Values.Min(r => r.Y);
                double maxX = _dragOrigin.Values.Max(r => r.Right), maxY = _dragOrigin.Values.Max(r => r.Bottom);
                ndx = Math.Clamp(ndx, -minX, _layout.Width - maxX);
                ndy = Math.Clamp(ndy, -minY, _layout.Height - maxY);
                foreach (var (n, r) in _dragOrigin) { n.X = r.X + ndx; n.Y = r.Y + ndy; }
                _dragMoved = true;
                break;
            }
            case DragMode.Resize when _dragNode is not null && _dragOrigin.TryGetValue(_dragNode, out var r0):
            {
                double w = Math.Clamp(LayoutMath.Snap(r0.Width + dx, grid / 2), 20, _layout.Width - r0.X);
                double h = Math.Clamp(LayoutMath.Snap(r0.Height + dy, grid / 2), 20, _layout.Height - r0.Y);
                _dragNode.W = w;
                _dragNode.H = h;
                _dragMoved = true;
                UpdateEditPanel();
                break;
            }
            case DragMode.Band:
            {
                var rect = new Rect(_dragStart, pos);
                Canvas.SetLeft(Band, rect.X);
                Canvas.SetTop(Band, rect.Y);
                Band.Width = rect.Width;
                Band.Height = rect.Height;
                Band.Visibility = Visibility.Visible;
                foreach (var n in _nodes)
                {
                    bool selectable = IsEditing || n.IsMachine;
                    bool inside = selectable && rect.IntersectsWith(new Rect(n.X, n.Y, n.W, n.H));
                    n.IsSelected = inside || _bandBase.Contains(n);
                }
                _dragMoved = true;
                break;
            }
        }
    }

    private void Room_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_drag == DragMode.None) return;
        var mode = _drag;
        EndDrag();
        if (mode is DragMode.Move or DragMode.Resize)
        {
            if (_dragMoved) Commit();
            else if (!_dragAdditive && _dragNode is not null) SelectOnly(_dragNode);
        }
        else if (mode == DragMode.Band && _dragMoved)
        {
            RaiseSelection();
        }
    }

    private void Room_LostCapture(object sender, MouseEventArgs e)
    {
        if (_drag != DragMode.None && !RoomHost.IsMouseCaptured)
        {
            var mode = _drag;
            EndDrag();
            if (mode is DragMode.Move or DragMode.Resize && _dragMoved) Commit();
            if (mode == DragMode.Band) RaiseSelection();
        }
    }

    private void EndDrag()
    {
        _drag = DragMode.None;
        Band.Visibility = Visibility.Collapsed;
        if (RoomHost.IsMouseCaptured) RoomHost.ReleaseMouseCapture();
    }

    // ───────────── Bàn phím ─────────────

    private void Map_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox) return;
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control), shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        switch (key)
        {
            case Key.Escape: ClearSelection(); break;
            case Key.A when ctrl: SelectAll(); break;
            case Key.Z when ctrl && IsEditing: Undo(); break;
            case Key.Y when ctrl && IsEditing: Redo(); break;
            case Key.S when ctrl && IsEditing: Save(); break;
            case Key.D when ctrl && IsEditing: Duplicate(); break;
            case Key.Delete or Key.Back when IsEditing: DeleteSelected(); break;
            case Key.R when IsEditing && !ctrl: RotateSelected(shift ? -90 : 90); break;
            case Key.Left or Key.Right or Key.Up or Key.Down when IsEditing:
                double step = shift ? 1 : LayoutDefaults.Grid;
                Nudge(key == Key.Left ? -step : key == Key.Right ? step : 0, key == Key.Up ? -step : key == Key.Down ? step : 0);
                break;
            default: return;
        }
        e.Handled = true;
    }

    private void Nudge(double dx, double dy)
    {
        var sel = _nodes.Where(n => n.IsSelected).ToList();
        if (sel.Count == 0) return;
        dx = Math.Clamp(dx, -sel.Min(n => n.X), _layout.Width - sel.Max(n => n.X + n.W));
        dy = Math.Clamp(dy, -sel.Min(n => n.Y), _layout.Height - sel.Max(n => n.Y + n.H));
        foreach (var n in sel) { n.X += dx; n.Y += dy; }
        Commit();
    }

    // ───────────── Thu phóng ─────────────

    private void SetZoom(double zoom, bool auto = false)
    {
        _zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        _autoFit = auto;
        Zoom.ScaleX = Zoom.ScaleY = _zoom;
        ZoomText.Text = $"{_zoom * 100:0}%";
    }

    private void Fit()
    {
        double vw = MapScroll.ViewportWidth - 48, vh = MapScroll.ViewportHeight - 48;
        if (vw <= 0 || vh <= 0) return;
        SetZoom(Math.Min(Math.Min(vw / _layout.Width, vh / _layout.Height), 1.6), auto: true);
    }

    private void MapScroll_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_autoFit) Dispatcher.BeginInvoke(Fit, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void MapScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
        SetZoom(_zoom * (e.Delta > 0 ? 1.1 : 1 / 1.1));
        e.Handled = true;
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => SetZoom(_zoom * 1.2);
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => SetZoom(_zoom / 1.2);
    private void ZoomFit_Click(object sender, RoutedEventArgs e) => Fit();

    // ───────────── Chế độ chỉnh, lưu, hoàn tác ─────────────

    private void Edit_Click(object sender, RoutedEventArgs e) => SetEditing(true);

    private void SetEditing(bool editing)
    {
        IsEditing = editing;
        foreach (var n in AllNodes) n.IsEditing = editing;
        if (editing)
        {
            _history.Clear();
            _historyIndex = -1;
            Commit();
        }
        else
        {
            foreach (var n in _nodes.Where(n => !n.IsMachine && n.IsSelected)) n.IsSelected = false;
            EndDrag();
        }
        UpdateChrome();
        RaiseSelection();
        Dispatcher.BeginInvoke(() => { if (_autoFit) Fit(); }, System.Windows.Threading.DispatcherPriority.Loaded);
        Focus();
    }

    private void Save_Click(object sender, RoutedEventArgs e) => Save();

    private void Save()
    {
        if (_path is null) return;
        try
        {
            _layout.Normalize();
            _layout.Save(_path);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            FluentMessageBox.Show(Window.GetWindow(this), "Không lưu được sơ đồ: " + ex.Message, "Sơ đồ phòng", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        _savedJson = _layout.ToJson();
        _generated = false;
        SetEditing(false);
        Rebuild();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_historyIndex > 0 &&
            FluentMessageBox.Show(Window.GetWindow(this), "Bỏ các thay đổi trên sơ đồ?", "Sơ đồ phòng",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        if (_history.Count > 0 && RoomLayout.Parse(_history[0]) is { } original) _layout = original;
        SetEditing(false);
        Rebuild();
    }

    /// <summary>Ghi một bước vào lịch sử hoàn tác (sau mỗi thay đổi).</summary>
    private void Commit()
    {
        string json = _layout.ToJson();
        if (_historyIndex >= 0 && _history[_historyIndex] == json) { UpdateChrome(); return; }
        if (_historyIndex < _history.Count - 1) _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
        _history.Add(json);
        if (_history.Count > 200) _history.RemoveAt(1); // giữ bản gốc ở [0] để Hủy
        _historyIndex = _history.Count - 1;
        UpdateChrome();
        UpdateEditPanel();
    }

    private void Undo()
    {
        if (_historyIndex <= 0) return;
        Restore(_history[--_historyIndex]);
    }

    private void Redo()
    {
        if (_historyIndex >= _history.Count - 1) return;
        Restore(_history[++_historyIndex]);
    }

    private void Restore(string json)
    {
        if (RoomLayout.Parse(json) is not { } layout) return;
        _layout = layout;
        Rebuild();
        UpdateChrome();
    }

    private void Undo_Click(object sender, RoutedEventArgs e) => Undo();
    private void Redo_Click(object sender, RoutedEventArgs e) => Redo();

    private void UpdateChrome()
    {
        var edit = IsEditing ? Visibility.Visible : Visibility.Collapsed;
        var view = IsEditing ? Visibility.Collapsed : Visibility.Visible;
        EditTools.Visibility = SaveBar.Visibility = EditHint.Visibility = EditPanel.Visibility = GridLines.Visibility = edit;
        EditButton.Visibility = Legend.Visibility = view;
        EditButton.IsEnabled = _path is not null;
        UndoButton.IsEnabled = _historyIndex > 0;
        RedoButton.IsEnabled = _historyIndex >= 0 && _historyIndex < _history.Count - 1;
        TrayBar.Visibility = !IsEditing && _tray.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TrayTitle.Text = $"Chưa xếp chỗ ({_tray.Count}):";
        UnplacedTitle.Text = $"Máy chưa đặt ({_tray.Count})";
        UnplacedEmpty.Visibility = _tray.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UnplacedList.Visibility = _tray.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        PlaceAllButton.IsEnabled = _tray.Count > 0;
        EmptyText.Visibility = _nodes.Count == 0 && !IsEditing ? Visibility.Visible : Visibility.Collapsed;
    }

    // ───────────── Khung thuộc tính ─────────────

    private void UpdateEditPanel()
    {
        if (!IsEditing) return;
        var sel = _nodes.Where(n => n.IsSelected).ToList();
        bool any = sel.Count > 0;
        var rotatable = sel.Where(n => LayoutDefaults.CanRotate(n.Kind)).ToList();
        RotateLeftButton.IsEnabled = RotateRightButton.IsEnabled = rotatable.Count > 0;
        DeleteButton.IsEnabled = any;
        DuplicateButton.IsEnabled = sel.Any(n => !n.IsMachine);
        ArrangeSelectedButton.IsEnabled = AllNodes.Count(n => n.IsSelected && n.IsMachine) > 1;

        PropsNone.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        PropsPanel.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        if (!any) { PropsTitle.Text = "Đang chọn"; return; }

        _syncingProps = true;
        var one = sel.Count == 1 ? sel[0] : null;
        PropsTitle.Text = one is null ? $"Đang chọn {sel.Count} vật"
            : one.IsMachine ? $"Máy {one.MachineName}" : one.KindName;
        TextField.Visibility = one is not null && LayoutDefaults.HasText(one.Kind) ? Visibility.Visible : Visibility.Collapsed;
        if (one is not null && !PropText.IsKeyboardFocusWithin) PropText.Text = one.Item.Text ?? "";
        SizeFields.Visibility = one is { CanResize: true } ? Visibility.Visible : Visibility.Collapsed;
        if (one is not null)
        {
            if (!PropW.IsKeyboardFocusWithin) PropW.Text = one.W.ToString("0");
            if (!PropH.IsKeyboardFocusWithin) PropH.Text = one.H.ToString("0");
        }
        DirectionField.Visibility = rotatable.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        DirectionLabel.Text = rotatable.All(n => n.IsMachine) ? "Hướng màn hình" : rotatable.All(n => !n.IsMachine) ? "Hướng" : "Hướng (máy: phía màn hình)";
        int? common = rotatable.Count > 0 && rotatable.All(n => n.Rotation == rotatable[0].Rotation) ? rotatable[0].Rotation : null;
        foreach (var b in new[] { DirUp, DirRight, DirDown, DirLeft })
            b.Appearance = common?.ToString() == (string)b.Tag ? Wpf.Ui.Controls.ControlAppearance.Primary : Wpf.Ui.Controls.ControlAppearance.Secondary;
        AlignField.Visibility = sel.Count >= 2 ? Visibility.Visible : Visibility.Collapsed;
        _syncingProps = false;
    }

    private void PropText_Changed(object sender, TextChangedEventArgs e)
    {
        if (_syncingProps || !IsEditing) return;
        var sel = _nodes.Where(n => n.IsSelected).ToList();
        if (sel.Count != 1 || !LayoutDefaults.HasText(sel[0].Kind)) return;
        sel[0].Text = PropText.Text;
        Commit();
    }

    private void PropSize_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) PropSize_Commit(sender, e);
    }

    private void PropSize_Commit(object sender, RoutedEventArgs e)
    {
        var sel = _nodes.Where(n => n.IsSelected).ToList();
        if (sel.Count != 1 || !sel[0].CanResize) return;
        var n = sel[0];
        if (double.TryParse(PropW.Text, out double w)) n.W = Math.Clamp(w, 20, _layout.Width);
        if (double.TryParse(PropH.Text, out double h)) n.H = Math.Clamp(h, 20, _layout.Height);
        LayoutMath.Clamp(n.Item, _layout);
        n.RaiseAll();
        PropW.Text = n.W.ToString("0");
        PropH.Text = n.H.ToString("0");
        Commit();
    }

    private void Direction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag } || !int.TryParse(tag, out int target)) return;
        foreach (var n in _nodes.Where(n => n.IsSelected && LayoutDefaults.CanRotate(n.Kind)))
        {
            LayoutMath.Rotate(n.Item, target - n.Rotation, _layout);
            n.RaiseAll();
        }
        Commit();
    }

    private void RoomSize_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) RoomSize_Commit(sender, e);
    }

    private void RoomSize_Commit(object sender, RoutedEventArgs e)
    {
        if (!IsEditing) return;
        // Không cho phòng nhỏ hơn phần đã đặt đồ
        double needW = _layout.Items.Count == 0 ? RoomLayout.MinSize : _layout.Items.Max(i => i.X + i.W);
        double needH = _layout.Items.Count == 0 ? RoomLayout.MinSize : _layout.Items.Max(i => i.Y + i.H);
        if (double.TryParse(RoomW.Text, out double w)) _layout.Width = Math.Clamp(LayoutMath.Snap(w), Math.Max(RoomLayout.MinSize, needW), RoomLayout.MaxSize);
        if (double.TryParse(RoomH.Text, out double h)) _layout.Height = Math.Clamp(LayoutMath.Snap(h), Math.Max(RoomLayout.MinSize, needH), RoomLayout.MaxSize);
        RoomW.Text = _layout.Width.ToString("0");
        RoomH.Text = _layout.Height.ToString("0");
        ApplyRoomSize();
        Commit();
        if (_autoFit) Fit();
    }

    private void FitRoom_Click(object sender, RoutedEventArgs e)
    {
        if (_layout.Items.Count == 0) return;
        // Dời mọi vật sát lề 40 rồi thu phòng vừa khít
        double minX = _layout.Items.Min(i => i.X), minY = _layout.Items.Min(i => i.Y);
        double shiftX = LayoutMath.Snap(minX - 40), shiftY = LayoutMath.Snap(minY - 40);
        foreach (var i in _layout.Items) { i.X -= shiftX; i.Y -= shiftY; }
        _layout.Width = Math.Clamp(LayoutMath.Snap(_layout.Items.Max(i => i.X + i.W) + 40), RoomLayout.MinSize, RoomLayout.MaxSize);
        _layout.Height = Math.Clamp(LayoutMath.Snap(_layout.Items.Max(i => i.Y + i.H) + 40), RoomLayout.MinSize, RoomLayout.MaxSize);
        foreach (var i in _layout.Items) LayoutMath.Clamp(i, _layout);
        foreach (var n in _nodes) n.RaiseAll();
        ApplyRoomSize();
        Commit();
        Fit();
    }

    // ───────────── Thao tác chỉnh ─────────────

    private void RotateLeft_Click(object sender, RoutedEventArgs e) => RotateSelected(-90);
    private void RotateRight_Click(object sender, RoutedEventArgs e) => RotateSelected(90);
    private void Delete_Click(object sender, RoutedEventArgs e) => DeleteSelected();
    private void Duplicate_Click(object sender, RoutedEventArgs e) => Duplicate();

    private void RotateSelected(int degrees)
    {
        var sel = _nodes.Where(n => n.IsSelected && LayoutDefaults.CanRotate(n.Kind)).ToList();
        if (sel.Count == 0) return;
        foreach (var n in sel) { LayoutMath.Rotate(n.Item, degrees, _layout); n.RaiseAll(); }
        Commit();
    }

    private void DeleteSelected()
    {
        var sel = _nodes.Where(n => n.IsSelected).ToList();
        if (sel.Count == 0) return;
        foreach (var n in sel) { _layout.Items.Remove(n.Item); _nodes.Remove(n); }
        SyncRows(_rows); // máy bị gỡ về danh sách "Máy chưa đặt"
        Commit();
        RaiseSelection();
    }

    private void Duplicate()
    {
        var sel = _nodes.Where(n => n.IsSelected && !n.IsMachine).ToList();
        if (sel.Count == 0) return;
        foreach (var n in _nodes) n.IsSelected = false;
        foreach (var n in sel)
        {
            var copy = n.Item.Clone();
            copy.Id = LayoutItem.NewId();
            copy.X += LayoutDefaults.Grid;
            copy.Y += LayoutDefaults.Grid;
            LayoutMath.Clamp(copy, _layout);
            _layout.Items.Add(copy);
            var node = CreateNode(copy);
            node.IsSelected = true;
            _nodes.Add(node);
        }
        Commit();
        RaiseSelection();
    }

    private void AlignLeft_Click(object sender, RoutedEventArgs e) => Align(n => n.X, (n, v) => n.X = v);
    private void AlignTop_Click(object sender, RoutedEventArgs e) => Align(n => n.Y, (n, v) => n.Y = v);

    private void Align(Func<MapNode, double> get, Action<MapNode, double> set)
    {
        var sel = _nodes.Where(n => n.IsSelected).ToList();
        if (sel.Count < 2) return;
        double v = sel.Min(get);
        foreach (var n in sel) set(n, v);
        Commit();
    }

    private void DistributeH_Click(object sender, RoutedEventArgs e) => Distribute(horizontal: true);
    private void DistributeV_Click(object sender, RoutedEventArgs e) => Distribute(horizontal: false);

    /// <summary>Dàn đều: giữ hai vật ở hai đầu, khoảng hở giữa các vật bằng nhau.</summary>
    private void Distribute(bool horizontal)
    {
        var sel = _nodes.Where(n => n.IsSelected).OrderBy(n => horizontal ? n.X : n.Y).ToList();
        if (sel.Count < 3) return;
        double start = horizontal ? sel[0].X : sel[0].Y;
        double end = horizontal ? sel[^1].X + sel[^1].W : sel[^1].Y + sel[^1].H;
        double total = sel.Sum(n => horizontal ? n.W : n.H);
        double gap = (end - start - total) / (sel.Count - 1);
        double pos = start;
        foreach (var n in sel)
        {
            if (horizontal) { n.X = Math.Round(pos); pos += n.W + gap; }
            else { n.Y = Math.Round(pos); pos += n.H + gap; }
        }
        Commit();
    }

    /// <summary>Thêm đồ vật mới. at = tâm vật (tọa độ phòng); null = chỗ trống đầu tiên.</summary>
    private void AddItem(LayoutKind kind, Point? at)
    {
        var (w, h) = LayoutDefaults.Size(kind);
        var item = new LayoutItem { Kind = kind, W = w, H = h, Text = LayoutDefaults.DefaultText(kind) };
        if (at is { } p)
        {
            item.X = LayoutMath.Snap(p.X - w / 2);
            item.Y = LayoutMath.Snap(p.Y - h / 2);
        }
        else if (LayoutMath.FreeSlot(_layout, w, h) is { } slot)
        {
            (item.X, item.Y) = slot;
        }
        else
        {
            item.X = LayoutMath.Snap((_layout.Width - w) / 2);
            item.Y = LayoutMath.Snap((_layout.Height - h) / 2);
        }
        LayoutMath.Clamp(item, _layout);
        _layout.Items.Add(item);
        foreach (var n in AllNodes) n.IsSelected = false;
        var node = CreateNode(item);
        node.IsSelected = true;
        _nodes.Add(node);
        Commit();
        RaiseSelection();
        Focus();
    }

    /// <summary>Đặt các máy chưa có chỗ. at = tâm máy đầu tiên; null = các chỗ trống trong khu máy.</summary>
    private void PlaceMachines(IReadOnlyList<string> machines, Point? at)
    {
        var names = machines.Where(m => _layout.FindMachine(m) is null).ToList();
        if (names.Count == 0) return;
        int rotation = _layout.Items.FirstOrDefault(i => i.Kind == LayoutKind.Machine)?.Rotation ?? 0;
        var placed = new List<string>();
        if (at is { } p)
        {
            var o = new ArrangeOptions(Columns: Math.Min(names.Count, 6), AisleEvery: 0,
                StartX: LayoutMath.Snap(p.X - LayoutDefaults.MachineW / 2), StartY: LayoutMath.Snap(p.Y - LayoutDefaults.MachineH / 2));
            var spots = LayoutMath.Arrange(names.Count, o);
            for (int i = 0; i < names.Count; i++)
            {
                var item = NewMachineItem(names[i], spots[i].X, spots[i].Y, rotation);
                LayoutMath.Clamp(item, _layout);
                _layout.Items.Add(item);
                placed.Add(names[i]);
            }
        }
        else
        {
            foreach (var name in names)
            {
                var slot = LayoutMath.FreeSlot(_layout, LayoutDefaults.MachineW, LayoutDefaults.MachineH, MachineAreaTop())
                           ?? LayoutMath.FreeSlot(_layout, LayoutDefaults.MachineW, LayoutDefaults.MachineH);
                if (slot is null)
                {
                    // Hết chỗ: nới phòng xuống dưới thêm một hàng
                    _layout.Height = Math.Min(RoomLayout.MaxSize, _layout.Height + LayoutDefaults.MachineH + 40);
                    slot = LayoutMath.FreeSlot(_layout, LayoutDefaults.MachineW, LayoutDefaults.MachineH, MachineAreaTop());
                    if (slot is null) break;
                }
                _layout.Items.Add(NewMachineItem(name, slot.Value.X, slot.Value.Y, rotation));
                placed.Add(name);
            }
        }
        foreach (var n in AllNodes) n.IsSelected = false;
        Rebuild();
        foreach (var n in _nodes.Where(n => n.IsMachine && placed.Contains(n.MachineName, StringComparer.OrdinalIgnoreCase))) n.IsSelected = true;
        Commit();
        RaiseSelection();
        if (_autoFit) Fit();
        Focus();
    }

    private void PlaceAll_Click(object sender, RoutedEventArgs e) => PlaceMachines(_tray.Select(t => t.MachineName).ToList(), null);

    private void ArrangeSelected_Click(object sender, RoutedEventArgs e) =>
        Arrange(AllNodes.Where(n => n.IsSelected && n.IsMachine).Select(n => n.MachineName).ToList(), selectedOnly: true);

    private void ArrangeAll_Click(object sender, RoutedEventArgs e)
    {
        var all = _layout.Items.Where(i => i.Kind == LayoutKind.Machine).Select(i => i.Machine!).Concat(_tray.Select(t => t.MachineName)).ToList();
        if (all.Count == 0) return;
        Arrange(all, selectedOnly: false);
    }

    /// <summary>Xếp máy thành hàng theo tên máy, theo các tùy chọn ở khung "Tự xếp máy". Phòng tự nới nếu không đủ chỗ.</summary>
    private void Arrange(List<string> machines, bool selectedOnly)
    {
        if (machines.Count == 0) return;
        machines = machines.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        int cols = int.TryParse(ArrangeCols.Text, out int c) ? Math.Clamp(c, 1, 40) : 6;
        int aisle = int.TryParse(ArrangeAisle.Text, out int a) ? Math.Clamp(a, 0, 40) : 0;
        int facing = ArrangeFacing.SelectedItem is ComboBoxItem { Tag: string t } && int.TryParse(t, out int f) ? f : 0;
        var o = new ArrangeOptions(Columns: cols, AisleEvery: aisle >= cols ? 0 : aisle, Facing: facing, Snake: ArrangeOrder.SelectedIndex == 1);
        var (ew, eh) = LayoutMath.ArrangeExtent(machines.Count, o);

        var existing = machines.Select(m => _layout.FindMachine(m)).Where(i => i is not null).Select(i => i!).ToList();
        double startX, startY;
        if (selectedOnly && existing.Count > 0)
        {
            startX = existing.Min(i => i.X);
            startY = existing.Min(i => i.Y);
        }
        else
        {
            startY = MachineAreaTop();
            startX = LayoutMath.Snap(Math.Max(40, (_layout.Width - ew) / 2));
        }
        _layout.Width = Math.Min(RoomLayout.MaxSize, Math.Max(_layout.Width, LayoutMath.Snap(startX + ew + 40)));
        _layout.Height = Math.Min(RoomLayout.MaxSize, Math.Max(_layout.Height, LayoutMath.Snap(startY + eh + 60)));
        var spots = LayoutMath.Arrange(machines.Count, o with { StartX = startX, StartY = startY });
        for (int i = 0; i < machines.Count; i++)
        {
            var item = _layout.FindMachine(machines[i]);
            if (item is null) { item = NewMachineItem(machines[i], 0, 0, facing); _layout.Items.Add(item); }
            (item.X, item.Y, item.Rotation) = (spots[i].X, spots[i].Y, facing);
            LayoutMath.Clamp(item, _layout);
        }
        var names = machines.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var n in AllNodes) n.IsSelected = n.IsMachine && names.Contains(n.MachineName);
        Rebuild();
        Commit();
        if (_autoFit) Fit();
    }

    // ───────────── Kéo thả từ khung bên phải ─────────────

    private Point _pressPoint;
    private bool _paletteDragged;

    private void Palette_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _pressPoint = e.GetPosition(this);
        _paletteDragged = false;
    }

    private void Palette_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || sender is not FrameworkElement { Tag: string kind } source) return;
        if (!FarEnough(e.GetPosition(this))) return;
        _paletteDragged = true;
        DragDrop.DoDragDrop(source, new DataObject(KindFormat, kind), DragDropEffects.Copy);
        HidePreview();
    }

    private void Palette_Click(object sender, RoutedEventArgs e)
    {
        if (_paletteDragged) { _paletteDragged = false; return; }
        if (sender is FrameworkElement { Tag: string tag } && Enum.TryParse<LayoutKind>(tag, out var kind)) AddItem(kind, null);
    }

    private bool FarEnough(Point now) =>
        Math.Abs(now.X - _pressPoint.X) >= SystemParameters.MinimumHorizontalDragDistance ||
        Math.Abs(now.Y - _pressPoint.Y) >= SystemParameters.MinimumVerticalDragDistance;

    private void Unplaced_MouseDown(object sender, MouseButtonEventArgs e) => _pressPoint = e.GetPosition(this);

    private void Unplaced_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || !FarEnough(e.GetPosition(this))) return;
        var names = UnplacedList.SelectedItems.OfType<MapNode>().Select(n => n.MachineName).ToList();
        if (names.Count == 0 && ItemsControl.ContainerFromElement(UnplacedList, e.OriginalSource as DependencyObject) is ListBoxItem { DataContext: MapNode hit })
            names.Add(hit.MachineName);
        if (names.Count == 0) return;
        DragDrop.DoDragDrop(UnplacedList, new DataObject(MachinesFormat, names.ToArray()), DragDropEffects.Move);
        HidePreview();
    }

    private void Unplaced_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(UnplacedList, e.OriginalSource as DependencyObject) is ListBoxItem { DataContext: MapNode node })
            PlaceMachines([node.MachineName], null);
    }

    /// <summary>Kích thước hình xem trước khi thả (đơn vị phòng).</summary>
    private static Size? DropSize(IDataObject data)
    {
        if (data.GetData(KindFormat) is string k && Enum.TryParse<LayoutKind>(k, out var kind))
        {
            var (w, h) = LayoutDefaults.Size(kind);
            return new Size(w, h);
        }
        if (data.GetData(MachinesFormat) is string[] { Length: > 0 } names)
        {
            var (w, h) = LayoutMath.ArrangeExtent(names.Length, new ArrangeOptions(Columns: Math.Min(names.Length, 6), AisleEvery: 0));
            return new Size(w, h);
        }
        return null;
    }

    private void Room_DragOver(object sender, DragEventArgs e)
    {
        var size = IsEditing ? DropSize(e.Data) : null;
        if (size is null) { e.Effects = DragDropEffects.None; e.Handled = true; return; }
        var p = e.GetPosition(Room);
        bool machines = e.Data.GetDataPresent(MachinesFormat);
        // Máy: góc trên trái máy đầu tiên theo tâm máy đầu; đồ vật: tâm vật ở con trỏ
        double x = machines ? LayoutMath.Snap(p.X - LayoutDefaults.MachineW / 2) : LayoutMath.Snap(p.X - size.Value.Width / 2);
        double y = machines ? LayoutMath.Snap(p.Y - LayoutDefaults.MachineH / 2) : LayoutMath.Snap(p.Y - size.Value.Height / 2);
        x = Math.Clamp(x, 0, Math.Max(0, _layout.Width - size.Value.Width));
        y = Math.Clamp(y, 0, Math.Max(0, _layout.Height - size.Value.Height));
        Canvas.SetLeft(DropPreview, x);
        Canvas.SetTop(DropPreview, y);
        DropPreview.Width = size.Value.Width;
        DropPreview.Height = size.Value.Height;
        DropPreview.Visibility = Visibility.Visible;
        e.Effects = machines ? DragDropEffects.Move : DragDropEffects.Copy;
        e.Handled = true;
    }

    private void Room_DragLeave(object sender, DragEventArgs e) => HidePreview();

    private void HidePreview() => DropPreview.Visibility = Visibility.Collapsed;

    private void Room_Drop(object sender, DragEventArgs e)
    {
        HidePreview();
        if (!IsEditing) return;
        var p = e.GetPosition(Room);
        if (e.Data.GetData(KindFormat) is string k && Enum.TryParse<LayoutKind>(k, out var kind))
            AddItem(kind, p);
        else if (e.Data.GetData(MachinesFormat) is string[] names)
            PlaceMachines(names, p);
        e.Handled = true;
    }

    // ───────────── Hàng "chưa xếp chỗ" ở chế độ xem ─────────────

    private void Tray_MouseDown(object sender, MouseButtonEventArgs e)
    {
        Focus();
        if (NodeAt(e.OriginalSource) is not { Row: { } row } node) return;
        if (e.ClickCount == 2) { MachineActivated?.Invoke(row); e.Handled = true; return; }
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) { node.IsSelected = !node.IsSelected; RaiseSelection(); }
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) { node.IsSelected = true; RaiseSelection(); }
        else SelectOnly(node);
        e.Handled = true;
    }

    // ───────────── Menu chuột phải khi chỉnh ─────────────

    /// <summary>Dựng menu chuột phải cho chế độ chỉnh. false = không có gì để hiện.</summary>
    public bool FillEditMenu(ContextMenu menu, object source)
    {
        var hit = NodeAt(source);
        if (hit is null || !hit.Placed) return false;
        if (!hit.IsSelected) SelectOnly(hit);
        menu.Items.Clear();
        MenuItem Item(string header, Wpf.Ui.Controls.SymbolRegular icon, string? gesture, Action action, bool enabled = true)
        {
            var item = new MenuItem
            {
                Header = header, InputGestureText = gesture, IsEnabled = enabled,
                Icon = new Wpf.Ui.Controls.SymbolIcon(icon) { FontSize = 18 },
            };
            item.Click += (_, _) => action();
            return item;
        }
        var sel = _nodes.Where(n => n.IsSelected).ToList();
        bool rotatable = sel.Any(n => LayoutDefaults.CanRotate(n.Kind));
        menu.Items.Add(Item("Xoay phải 90°", Wpf.Ui.Controls.SymbolRegular.ArrowRotateClockwise24, "R", () => RotateSelected(90), rotatable));
        menu.Items.Add(Item("Xoay trái 90°", Wpf.Ui.Controls.SymbolRegular.ArrowRotateCounterclockwise24, "Shift+R", () => RotateSelected(-90), rotatable));
        menu.Items.Add(Item("Nhân bản", Wpf.Ui.Controls.SymbolRegular.Copy24, "Ctrl+D", Duplicate, sel.Any(n => !n.IsMachine)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(sel.All(n => n.IsMachine) ? "Gỡ khỏi sơ đồ" : "Xóa", Wpf.Ui.Controls.SymbolRegular.Delete24, "Delete", DeleteSelected));
        return true;
    }
}
