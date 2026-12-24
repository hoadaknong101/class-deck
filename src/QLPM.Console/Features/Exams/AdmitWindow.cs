using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using QLPM.Core.Classroom;

namespace QLPM.Console.Features.Exams;

/// <summary>
/// Đưa học sinh vào thi khi ca đã bắt đầu (vào trễ quá giới hạn tự vào, vào lại sau khi máy khởi động lại, đổi sang máy khác).
/// Tick máy cần đưa vào; ô "Gán tên" có tên thì máy vào thi ngay với tên đó (không cần HS chọn), để trống thì máy hiện danh sách tên.
/// GV đưa vào không bị giới hạn vào trễ. Gán tên của HS đang làm ở máy khác (máy hỏng) = đổi máy: bài từ máy cũ không nhận nữa.
/// </summary>
public sealed class AdmitWindow : Wpf.Ui.Controls.FluentWindow
{
    private readonly QuizBook _book;
    private readonly QuizPage.IHost _host;
    private readonly QuizRecord _record;
    private readonly ObservableCollection<AdmitRow> _rows = [];
    private readonly DataGrid _grid;
    private readonly TextBlock _error = new() { Style = (Style)System.Windows.Application.Current.FindResource("ErrorText"), Margin = new Thickness(0, 8, 0, 0) };
    private readonly Wpf.Ui.Controls.Button _go = new()
    {
        Content = "Đưa vào thi", Style = (Style)System.Windows.Application.Current.FindResource("PrimaryButton"),
        Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.ArrowEnterLeft24),
    };
    private readonly CheckBox _all = new() { Content = "Chọn tất cả máy cần đưa vào thi", VerticalAlignment = VerticalAlignment.Center };

    /// <summary>Nhật ký việc đã làm, trang thi ghi lại sau khi đóng.</summary>
    public List<string> Done { get; } = [];

    public AdmitWindow(QuizBook book, QuizPage.IHost host, QuizRecord record)
    {
        _book = book;
        _host = host;
        _record = record;
        Title = $"Đưa học sinh vào thi · ca {record.Session}";
        Width = 860;
        Height = 600;
        MinWidth = 640;
        MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ExtendsContentIntoTitleBar = true;
        WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType.Mica;

        var done = book.DoneNames(record.RunId ?? record.Args.Id, record.Args.Id);
        var names = record.Roster.Where(n => !done.Contains(QuizNames.Key(n))).ToList();
        _grid = new DataGrid
        {
            ItemsSource = _rows, AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false, HeadersVisibility = DataGridHeadersVisibility.Column,
            SelectionUnit = DataGridSelectionUnit.FullRow, Margin = new Thickness(0, 10, 0, 0),
        };
        System.Windows.Automation.AutomationProperties.SetName(_grid, "Máy học sinh");
        // ô tích nằm thẳng trong ô bảng: bấm một lần là tích (cột DataGridCheckBoxColumn cần bấm chọn dòng trước)
        var tick = new FrameworkElementFactory(typeof(CheckBox));
        tick.SetResourceReference(StyleProperty, "TableCheckEdit");
        tick.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, "Chọn máy");
        tick.SetValue(ToolTipService.ShowOnDisabledProperty, true);
        tick.SetBinding(IsEnabledProperty, new Binding(nameof(AdmitRow.CanEdit)));
        tick.SetBinding(ToolTipProperty, new Binding(nameof(AdmitRow.LockedTip)));
        tick.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty,
            new Binding(nameof(AdmitRow.Selected)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged, Mode = BindingMode.TwoWay });
        _grid.Columns.Add(new DataGridTemplateColumn
        {
            Header = "Chọn", Width = DataGridLength.Auto, MinWidth = 60, CellTemplate = new DataTemplate { VisualTree = tick },
        });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Máy học sinh", Binding = new Binding(nameof(AdmitRow.Machine)), IsReadOnly = true, Width = 140 });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Trạng thái hiện tại", Binding = new Binding(nameof(AdmitRow.Status)), IsReadOnly = true, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        // ô tên: gõ hoặc chọn trong danh sách lớp (HS chưa thi kỳ này)
        var nameCell = new FrameworkElementFactory(typeof(ComboBox));
        nameCell.SetValue(ComboBox.IsEditableProperty, true);
        nameCell.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, "Tên học sinh");
        nameCell.SetValue(ComboBox.ItemsSourceProperty, names);
        nameCell.SetValue(ComboBox.IsEnabledProperty, new Binding(nameof(AdmitRow.CanEdit)));
        nameCell.SetBinding(ComboBox.TextProperty, new Binding(nameof(AdmitRow.AssignName)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged, Mode = BindingMode.TwoWay });
        _grid.Columns.Add(new DataGridTemplateColumn
        {
            Header = "Gán tên HS (tùy chọn)", Width = 260, CellTemplate = new DataTemplate { VisualTree = nameCell },
        });

        _all.Click += (_, _) =>
        {
            foreach (var r in _rows.Where(r => r.CanEdit)) r.Selected = _all.IsChecked == true;
        };
        _go.Click += Go_Click;
        var close = new Button { Content = "Đóng", IsCancel = true, Style = (Style)System.Windows.Application.Current.FindResource("DialogButton") };
        close.Click += (_, _) => Close();

        var hint = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, FontSize = 12.5,
            Text = $"Dùng cho HS vào muộn (quá {record.LateLimitMinutes} phút sau khi bắt đầu thì không tự vào được), máy khởi động lại mất bài, hoặc HS đổi sang máy khác. " +
                   "GV đưa vào thì không giới hạn thời gian; HS vào muộn vẫn hết giờ cùng cả ca.\n" +
                   "• Gán tên: máy vào thi ngay với tên đó, HS không phải chọn. Tên đang làm bài ở máy khác → chuyển sang máy này, bài ở máy cũ không nhận nữa.\n" +
                   "• Để trống: máy hiện danh sách tên để HS tự chọn" + (record.InLobby ? "." : ", chọn xong vào thi ngay."),
        };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        var top = new DockPanel();
        DockPanel.SetDock(_all, Dock.Left);
        top.Children.Add(_all);
        var refresh = new Wpf.Ui.Controls.Button { Content = "Làm mới", Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.ArrowClockwise24), HorizontalAlignment = HorizontalAlignment.Right };
        refresh.Click += (_, _) => Fill();
        top.Children.Add(refresh);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(_go);
        buttons.Children.Add(close);

        var body = new DockPanel { Margin = new Thickness(20, 4, 20, 18) };
        var head = new StackPanel();
        head.Children.Add(hint);
        head.Children.Add(new Border { Height = 10 });
        head.Children.Add(top);
        DockPanel.SetDock(head, Dock.Top);
        body.Children.Add(head);
        var foot = new StackPanel();
        foot.Children.Add(_error);
        foot.Children.Add(buttons);
        DockPanel.SetDock(foot, Dock.Bottom);
        body.Children.Add(foot);
        body.Children.Add(_grid);

        var root = new DockPanel();
        var bar = new Wpf.Ui.Controls.TitleBar { Title = Title, ShowMinimize = false };
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
        root.Children.Add(body);
        Content = root;
        Fill();
    }

    /// <summary>Máy trực tuyến cùng mọi máy đã ở trong ca; máy cần đưa vào (đã chọn tên chưa vào thi, mất bài) tick sẵn.</summary>
    private void Fill()
    {
        var keep = _rows.Where(r => r.Selected || r.AssignName.Length > 0).ToDictionary(r => r.Machine, StringComparer.OrdinalIgnoreCase);
        _rows.Clear();
        var r = _record;
        var machines = _host.OnlineMachines().Union(r.LobbyMachines, StringComparer.OrdinalIgnoreCase).Union(r.Machines, StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase);
        foreach (var m in machines)
        {
            bool online = _host.RowFor(m)?.Online == true;
            string? name = r.Joined.GetValueOrDefault(m);
            bool started = r.Machines.Contains(m, StringComparer.OrdinalIgnoreCase);
            bool final = r.Results.TryGetValue(m, out var res) && res.Final;
            bool needed = false, editable = online;
            string status;
            if (r.Transferred.TryGetValue(m, out var to)) { status = $"HS đã đổi sang máy {to}"; editable = online; }
            else if (final) { status = $"Đã nộp bài ({name ?? res!.StudentName})"; editable = false; }
            else if (started) { status = (online ? "Đang làm bài" : "Mất kết nối") + $": {name}" + (r.Notes.GetValueOrDefault(m) is { } n ? $" · {n}" : ""); }
            else if (name is not null) { status = $"Đã chọn tên \"{name}\", chưa vào thi"; needed = !r.InLobby; }
            else if (r.LobbyMachines.Contains(m, StringComparer.OrdinalIgnoreCase)) status = online ? "Đang hiện danh sách tên, chưa chọn" : "Mất kết nối (chưa chọn tên)";
            else status = online ? "Chưa vào phòng thi" : "Không trực tuyến";
            if (!online && !final) status += " · máy đang tắt / mất mạng";
            var row = new AdmitRow { Machine = m, Status = status, CanEdit = editable, Selected = editable && needed };
            if (keep.TryGetValue(m, out var old) && editable) { row.Selected = old.Selected; row.AssignName = old.AssignName; }
            _rows.Add(row);
        }
        _all.IsChecked = _rows.Where(x => x.CanEdit).All(x => x.Selected) && _rows.Any(x => x.CanEdit);
    }

    private async void Go_Click(object sender, RoutedEventArgs e)
    {
        _error.Text = "";
        _grid.CommitEdit(DataGridEditingUnit.Row, true);
        var picked = _rows.Where(r => r.Selected && r.CanEdit).ToList();
        if (picked.Count == 0) { _error.Text = "Chưa tick máy nào."; return; }
        var dup = picked.Where(p => p.AssignName.Trim().Length > 0).GroupBy(p => QuizNames.Key(p.AssignName)).FirstOrDefault(g => g.Count() > 1);
        if (dup is not null) { _error.Text = $"Tên \"{dup.First().AssignName.Trim()}\" gán cho {dup.Count()} máy."; return; }
        _go.IsEnabled = false;
        var errors = new List<string>();
        foreach (var p in picked)
        {
            string? name = p.AssignName.Trim() is { Length: > 0 } n ? n : null;
            string? error = await _host.AssignAndStartAsync(_record, p.Machine, name);
            if (error is null) Done.Add($"GV đưa {p.Machine} vào thi" + (name is null ? " (HS tự chọn tên)" : $" với tên {name}"));
            else errors.Add($"{p.Machine}: {error}");
        }
        _go.IsEnabled = true;
        if (errors.Count == 0) { Close(); return; }
        _error.Text = string.Join("\n", errors);
        Fill();
    }

    private sealed class AdmitRow : INotifyPropertyChanged
    {
        private bool _selected;
        private string _assign = "";
        public required string Machine { get; init; }
        public required string Status { get; init; }
        public bool CanEdit { get; init; }
        public string? LockedTip => CanEdit ? null : "Máy đã nộp bài hoặc không trực tuyến, chưa đưa vào thi được.";
        public bool Selected { get => _selected; set { if (_selected != value) { _selected = value; On(); } } }
        public string AssignName
        {
            get => _assign;
            set
            {
                value ??= "";
                if (_assign == value) return;
                _assign = value;
                On();
                if (value.Trim().Length > 0 && CanEdit) Selected = true;
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
        private void On([CallerMemberName] string? p = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
    }
}
