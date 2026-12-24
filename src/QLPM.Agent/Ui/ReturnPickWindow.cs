using System.Windows;
using System.Windows.Controls;
using QLPM.Core.Classroom;
using CheckBox = System.Windows.Controls.CheckBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using WpfButton = Wpf.Ui.Controls.Button;

namespace QLPM.Agent;

/// <summary>GV mở nhận kết quả theo tên: chọn một hoặc hai em ngồi ở máy này để xem kết quả.</summary>
internal sealed class ReturnPickWindow : Wpf.Ui.Controls.FluentWindow
{
    private readonly ReturnOpenArgs _args;
    private readonly Func<IReadOnlyList<int>, bool> _pick;
    private readonly List<(RosterName Student, CheckBox Box)> _rows = [];
    private readonly Wpf.Ui.Controls.TextBox _search = new() { PlaceholderText = "Gõ tên để tìm, có dấu hay không dấu đều được" };
    private readonly TextBlock _empty = new() { Text = "Không thấy tên nào khớp. Xóa bớt chữ trong ô tìm.", Visibility = Visibility.Collapsed };
    private readonly TextBlock _error = new() { Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    private readonly WpfButton _view = new() { Content = "Xem kết quả", MinWidth = 96 };
    private HashSet<int> _taken = [];
    private bool _waiting;

    /// <param name="pick">Gửi lựa chọn cho máy GV. False: chưa kết nối.</param>
    public ReturnPickWindow(ReturnOpenArgs args, Func<IReadOnlyList<int>, bool> pick)
    {
        (_args, _pick) = (args, pick);
        Title = "Xem kết quả bài";
        Width = 480;
        MinHeight = 0;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontSize = 14;
        ExtendsContentIntoTitleBar = true;
        WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType.Mica;
        WindowCornerPreference = Wpf.Ui.Controls.WindowCornerPreference.Round;

        var body = new StackPanel { Margin = new Thickness(24, 4, 24, 24) };
        body.Children.Add(new TextBlock { Text = $"Bài \"{args.Title}\" đã chấm xong. Em chọn tên mình để xem.", Style = (Style)FindResource("PageTitle"), FontSize = 20, TextWrapping = TextWrapping.Wrap });
        body.Children.Add(new TextBlock { Text = "Hai bạn ngồi chung máy thì chọn cả hai tên.", Style = (Style)FindResource("HintText"), Margin = new Thickness(0, 6, 0, 12) });
        System.Windows.Automation.AutomationProperties.SetName(_search, "Tìm tên");
        body.Children.Add(_search);
        var list = new StackPanel();
        foreach (var student in args.Roster)
        {
            var box = new CheckBox { FontSize = 16 };
            box.Checked += (_, _) => UpdateRows();
            box.Unchecked += (_, _) => UpdateRows();
            _rows.Add((student, box));
            list.Children.Add(box);
        }
        _empty.Style = (Style)FindResource("HintText");
        list.Children.Add(_empty);
        body.Children.Add(new ScrollViewer { Content = list, Height = 300, Margin = new Thickness(0, 8, 0, 0), VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        _error.Style = (Style)FindResource("ErrorText");
        _error.TextWrapping = TextWrapping.Wrap;
        body.Children.Add(_error);
        _view.Style = (Style)FindResource("PrimaryButton");
        _view.HorizontalAlignment = HorizontalAlignment.Right;
        _view.Margin = new Thickness(0, 16, 0, 0);
        _view.Click += (_, _) => Send();
        body.Children.Add(_view);

        var root = new DockPanel();
        var bar = new Wpf.Ui.Controls.TitleBar { Title = Title, ShowMaximize = false };
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
        root.Children.Add(body);
        Content = root;
        _search.TextChanged += (_, _) => UpdateRows();
        Loaded += (_, _) => _search.Focus();
        UpdateRows();
    }

    public string AssignmentId => _args.AssignmentId;

    private List<int> Chosen => _rows.Where(r => r.Box.IsChecked == true).Select(r => r.Student.No).ToList();

    private void UpdateRows()
    {
        string wanted = PickNameWindow.Plain(_search.Text);
        int chosen = Chosen.Count, shown = 0;
        foreach (var (student, box) in _rows)
        {
            bool taken = _taken.Contains(student.No);
            box.Content = $"{student.No}. {student.Name}" + (taken ? " · đang xem ở máy khác" : "");
            box.IsEnabled = !_waiting && !taken && (box.IsChecked == true || chosen < AssignmentRoster.MaxSubmitters);
            // Tên đã chọn luôn hiện, để em không quên mình đang chọn ai
            bool visible = box.IsChecked == true || wanted.Length == 0 || PickNameWindow.Plain(student.Name).Contains(wanted, StringComparison.Ordinal);
            box.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (visible) shown++;
        }
        _empty.Visibility = shown == 0 ? Visibility.Visible : Visibility.Collapsed;
        _view.IsEnabled = !_waiting && chosen > 0;
        _view.Content = _waiting ? "Đang lấy kết quả…" : "Xem kết quả";
    }

    private void Send()
    {
        ShowError(null);
        if (!_pick(Chosen)) { ShowError("Máy chưa kết nối với giáo viên. Em chờ một chút rồi bấm lại."); return; }
        _waiting = true;
        UpdateRows();
    }

    /// <summary>Kết quả đã tới, hoặc GV gỡ tên: về lại danh sách trống.</summary>
    public void Reset()
    {
        _waiting = false;
        foreach (var (_, box) in _rows) box.IsChecked = false;
        ShowError(null);
        UpdateRows();
    }

    /// <summary>Mất kết nối trong lúc chờ: máy GV không trả lời nữa, cho em bấm lại.</summary>
    public void OnDisconnected()
    {
        if (!_waiting) return;
        _waiting = false;
        ShowError("Mất kết nối với giáo viên. Em chờ kết nối lại rồi bấm lại.");
        UpdateRows();
    }

    public void OnState(ReturnStateMessage state)
    {
        _taken = [.. state.Taken ?? []];
        foreach (var (student, box) in _rows) if (_taken.Contains(student.No)) box.IsChecked = false;
        if (state.Error is not null)
        {
            _waiting = false;
            ShowError(state.Error switch
            {
                "taken" => "Tên này đang được xem ở máy khác. Nếu không phải bạn em, hãy báo giáo viên.",
                "closed" => "Giáo viên đã dừng nhận bài theo tên.",
                "too-many" => "Em chọn tối đa hai tên.",
                "not-in-roster" => "Tên này chưa có kết quả.",
                _ => "Chưa lấy được kết quả. Em bấm lại, vẫn không được thì báo giáo viên.",
            });
        }
        UpdateRows();
    }

    private void ShowError(string? text)
    {
        _error.Text = text ?? "";
        _error.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }
}
