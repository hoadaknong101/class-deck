using System.Globalization;
using System.Text;
using QLPM.Core.Classroom;
using SymbolRegular = Wpf.Ui.Controls.SymbolRegular;
using Thickness = System.Windows.Thickness;
using WpfButton = Wpf.Ui.Controls.Button;
using WpfStyle = System.Windows.Style;
using WpfTextBlock = System.Windows.Controls.TextBlock;

namespace QLPM.Agent;

/// <summary>Chọn một tên trong danh sách lớp: gõ để tìm, hoặc gõ tay khi tên không có trong danh sách.</summary>
internal sealed class PickNameWindow : Wpf.Ui.Controls.FluentWindow
{
    private sealed record Row(RosterName Student)
    {
        public override string ToString() => $"{Student.No}. {Student.Name}";
    }

    private readonly IReadOnlyList<RosterName> _roster;
    private readonly System.Windows.Controls.ListBox _list = new() { Height = 300, FontSize = 16 };
    private readonly Wpf.Ui.Controls.TextBox _search = new() { PlaceholderText = "Gõ tên để tìm, có dấu hay không dấu đều được" };
    private readonly Wpf.Ui.Controls.TextBox _other = new() { PlaceholderText = "Họ và tên của em", MaxLength = AssignmentRoster.MaxName };
    private readonly WpfTextBlock _empty = new() { Text = "Không thấy tên nào khớp. Xóa bớt chữ trong ô tìm." };

    public PickNameWindow(IReadOnlyList<RosterName> roster, string title, bool allowOther = true)
    {
        _roster = roster;
        Title = title;
        Width = 460;
        MinHeight = 0;
        SizeToContent = System.Windows.SizeToContent.Height;
        ResizeMode = System.Windows.ResizeMode.NoResize;
        WindowStartupLocation = System.Windows.WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontSize = 14;
        ExtendsContentIntoTitleBar = true;
        WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType.Mica;
        WindowCornerPreference = Wpf.Ui.Controls.WindowCornerPreference.Round;

        var body = new System.Windows.Controls.StackPanel { Margin = new Thickness(24, 4, 24, 24) };
        body.Children.Add(new WpfTextBlock { Text = title, Style = (WpfStyle)FindResource("PageTitle"), FontSize = 20, Margin = new Thickness(0, 0, 0, 12) });
        System.Windows.Automation.AutomationProperties.SetName(_search, "Tìm tên");
        System.Windows.Automation.AutomationProperties.SetName(_list, "Danh sách lớp");
        System.Windows.Automation.AutomationProperties.SetName(_other, "Tên không có trong danh sách");
        body.Children.Add(_search);
        _empty.Style = (WpfStyle)FindResource("HintText");
        _empty.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
        _empty.VerticalAlignment = System.Windows.VerticalAlignment.Center;
        var listArea = new System.Windows.Controls.Grid { Margin = new Thickness(0, 8, 0, 0) };
        listArea.Children.Add(_list);
        listArea.Children.Add(_empty);
        body.Children.Add(listArea);
        if (allowOther)
        {
            body.Children.Add(new WpfTextBlock { Text = "Tên em không có ở đây", Style = (WpfStyle)FindResource("FieldLabel") });
            var otherRow = new System.Windows.Controls.DockPanel();
            var useOther = new WpfButton { Content = "Dùng tên này", Margin = new Thickness(8, 0, 0, 0) };
            System.Windows.Controls.DockPanel.SetDock(useOther, System.Windows.Controls.Dock.Right);
            useOther.Click += (_, _) => UseOther();
            otherRow.Children.Add(useOther);
            otherRow.Children.Add(_other);
            body.Children.Add(otherRow);
        }
        var buttons = new System.Windows.Controls.StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0),
        };
        var choose = new WpfButton { Content = "Chọn", MinWidth = 96, Style = (WpfStyle)FindResource("PrimaryButton"), IsDefault = true };
        choose.Click += (_, _) => { if (_other.IsKeyboardFocused) UseOther(); else Choose(); };
        buttons.Children.Add(choose);
        buttons.Children.Add(new WpfButton { Content = "Hủy", MinWidth = 96, Margin = new Thickness(8, 0, 0, 0), IsCancel = true });
        body.Children.Add(buttons);

        var root = new System.Windows.Controls.DockPanel();
        var bar = new Wpf.Ui.Controls.TitleBar { Title = title, ShowMaximize = false, ShowMinimize = false };
        System.Windows.Controls.DockPanel.SetDock(bar, System.Windows.Controls.Dock.Top);
        root.Children.Add(bar);
        root.Children.Add(body);
        Content = root;

        _search.TextChanged += (_, _) => Filter();
        _list.SelectionChanged += (_, _) => choose.IsEnabled = _list.SelectedItem is not null || allowOther;
        _list.MouseDoubleClick += (_, _) => Choose();
        Loaded += (_, _) => _search.Focus();
        Filter();
    }

    public Submitter? Picked { get; private set; }

    private void Filter()
    {
        string wanted = Plain(_search.Text);
        _list.ItemsSource = _roster.Where(r => wanted.Length == 0 || Plain(r.Name).Contains(wanted, StringComparison.Ordinal)).Select(r => new Row(r)).ToList();
        _empty.Visibility = _list.Items.Count == 0 ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
        if (_list.Items.Count == 1) _list.SelectedIndex = 0;
    }

    private void Choose()
    {
        if (_list.SelectedItem is not Row row) return;
        Picked = new Submitter(row.Student.Name, row.Student.No);
        DialogResult = true;
    }

    private void UseOther()
    {
        string name = QuizNames.Clean(_other.Text);
        if (name.Length < 2) { _other.Focus(); return; }
        Picked = new Submitter(name);
        DialogResult = true;
    }

    /// <summary>Bỏ dấu để em gõ không dấu vẫn tìm được.</summary>
    internal static string Plain(string text)
    {
        var sb = new StringBuilder();
        foreach (char c in QuizNames.Key(text).Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c == 'đ' ? 'd' : c);
        return sb.ToString();
    }
}

/// <summary>
/// Họ tên một hoặc hai em ngồi ở máy này. Bài có danh sách lớp thì chọn tên, không có thì gõ tay.
/// </summary>
internal sealed class NamePicker : System.Windows.Controls.StackPanel
{
    private IReadOnlyList<RosterName> _roster = [];
    private readonly List<Submitter?> _people = [null];
    private readonly WpfTextBlock _error = new() { Margin = new Thickness(0, 4, 0, 0), Visibility = System.Windows.Visibility.Collapsed };

    /// <summary>HS đổi tên, thêm hoặc bỏ bạn.</summary>
    public event Action? Changed;

    /// <summary>Các em đã có tên. Còn ô trống hoặc trùng nhau thì <see cref="Problem"/> khác null.</summary>
    public IReadOnlyList<Submitter> People => _people.OfType<Submitter>().Where(p => p.Name.Length > 0).ToList();

    public string? Problem =>
        People.Count == 0 ? _roster.Count > 0 ? "Hãy chọn họ tên của em." : "Hãy ghi họ tên của em."
        : People.Count < _people.Count ? "Hãy điền tên bạn ngồi cùng máy, hoặc bấm Bỏ."
        : AssignmentRoster.Validate(People) is not null ? "Hai bạn phải khác nhau." : null;

    public void Show(IReadOnlyList<RosterName>? roster, IReadOnlyList<Submitter> people)
    {
        _roster = roster ?? [];
        _people.Clear();
        _people.AddRange(people.Take(AssignmentRoster.MaxSubmitters));
        if (_people.Count == 0) _people.Add(null);
        Render();
    }

    private void Render()
    {
        Children.Clear();
        for (int i = 0; i < _people.Count; i++) Children.Add(_roster.Count > 0 ? PickRow(i) : TypeRow(i));
        if (_people.Count < AssignmentRoster.MaxSubmitters)
        {
            var add = new WpfButton { Content = "Bạn ngồi cùng máy", Icon = new Wpf.Ui.Controls.SymbolIcon(SymbolRegular.Add24), Margin = new Thickness(0, 6, 0, 0) };
            add.Click += (_, _) => { _people.Add(null); Render(); if (_roster.Count > 0) Pick(1); else OnChanged(); };
            Children.Add(add);
        }
        _error.Style = (WpfStyle)FindResource("ErrorText");
        Children.Add(_error);
        ShowDuplicate();
    }

    private System.Windows.Controls.DockPanel Line(int index, System.Windows.UIElement content)
    {
        var line = new System.Windows.Controls.DockPanel { Margin = new Thickness(0, index == 0 ? 0 : 6, 0, 0) };
        if (index > 0)
        {
            var remove = new WpfButton { Content = "Bỏ", Margin = new Thickness(8, 0, 0, 0) };
            System.Windows.Automation.AutomationProperties.SetName(remove, "Bỏ bạn ngồi cùng máy");
            System.Windows.Controls.DockPanel.SetDock(remove, System.Windows.Controls.Dock.Right);
            remove.Click += (_, _) => { _people.RemoveAt(index); Render(); OnChanged(); };
            line.Children.Add(remove);
        }
        line.Children.Add(content);
        return line;
    }

    private System.Windows.UIElement PickRow(int index)
    {
        var person = _people[index];
        // Cả ô là một nút: em bấm vào tên để đổi
        var button = new WpfButton
        {
            Content = person is null ? "Chọn tên trong danh sách lớp…" : person.No is { } no ? $"{no}. {person.Name}" : person.Name,
            Icon = new Wpf.Ui.Controls.SymbolIcon(person is null ? SymbolRegular.PersonSearch24 : SymbolRegular.Person24),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch, HorizontalContentAlignment = System.Windows.HorizontalAlignment.Left,
            ToolTip = person is null ? null : "Bấm để chọn tên khác",
        };
        button.Click += (_, _) => Pick(index);
        var line = Line(index, button);
        if (index == 0 && _people.Count > 1 && _people[1] is not null)
        {
            // Hai em nộp riêng: em thứ hai nộp một mình thì bỏ được em thứ nhất
            var remove = new WpfButton { Content = "Bỏ", Margin = new Thickness(8, 0, 0, 0) };
            System.Windows.Automation.AutomationProperties.SetName(remove, $"Bỏ {person?.Name}");
            System.Windows.Controls.DockPanel.SetDock(remove, System.Windows.Controls.Dock.Right);
            remove.Click += (_, _) => { _people.RemoveAt(0); Render(); OnChanged(); };
            line.Children.Insert(0, remove);
        }
        return line;
    }

    private void Pick(int index)
    {
        var window = new PickNameWindow(_roster, index == 0 ? "Chọn họ tên của em" : "Chọn tên bạn ngồi cùng máy") { Owner = System.Windows.Window.GetWindow(this) };
        window.Topmost = window.Owner?.Topmost == true;
        if (window.ShowDialog() != true || window.Picked is null) return;
        _people[index] = window.Picked;
        Render();
        OnChanged();
    }

    private System.Windows.UIElement TypeRow(int index)
    {
        var box = new Wpf.Ui.Controls.TextBox
        {
            Text = _people[index]?.Name ?? "", MaxLength = AssignmentRoster.MaxName,
            PlaceholderText = index == 0 ? "Ví dụ: Nguyễn Văn A" : "Họ tên bạn ngồi cùng máy",
        };
        System.Windows.Automation.AutomationProperties.SetName(box, index == 0 ? "Họ tên của em" : "Họ tên bạn ngồi cùng máy");
        box.TextChanged += (_, _) =>
        {
            string name = QuizNames.Clean(box.Text);
            _people[index] = name.Length == 0 ? null : new Submitter(name);
            ShowDuplicate();
            OnChanged();
        };
        return Line(index, box);
    }

    private void ShowDuplicate()
    {
        bool same = People.Count == 2 && AssignmentRoster.Validate(People) is not null;
        _error.Text = same ? "Hai bạn phải khác nhau." : "";
        _error.Visibility = same ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    }

    private void OnChanged() => Changed?.Invoke();
}
