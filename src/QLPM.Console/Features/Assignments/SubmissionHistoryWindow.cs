using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using QLPM.Core.Classroom;

namespace QLPM.Console.Features.Assignments;

/// <summary>Các lần nộp của một máy hoặc một em trong một bài, lần mới nhất ở trên. Nhấp đúp hoặc Enter mở thư mục của lần đó.</summary>
public sealed class SubmissionHistoryWindow : Wpf.Ui.Controls.FluentWindow
{
    private sealed record Row(int Number, string Time, string Kind, string Machine, string Student, string Files, string Size, string Receipt, string Folder);

    private readonly DataGrid _grid;
    private readonly SubmissionFolders _folders;

    public SubmissionHistoryWindow(SubmissionFolders folders, AssignmentRecord record, string who, IEnumerable<SubmissionRecord> list)
    {
        _folders = folders;
        Title = $"Các lần nộp của {who}";
        Width = 940;
        Height = 420;
        MinWidth = 640;
        MinHeight = 300;
        FontSize = 15;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ExtendsContentIntoTitleBar = true;
        WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType.Mica;
        WindowCornerPreference = Wpf.Ui.Controls.WindowCornerPreference.Round;

        var submissions = list.OrderBy(s => s.ReceivedAt).ToList();
        _grid = new DataGrid
        {
            AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, HeadersVisibility = DataGridHeadersVisibility.Column, SelectionMode = DataGridSelectionMode.Single,
            ItemsSource = submissions.Select((s, i) => new Row(i + 1, s.ReceivedAt.ToLocalTime().ToString("HH:mm dd/MM"), Kind(record, s), s.Machine, s.StudentName,
                string.Join(", ", s.Files), AttachedFile.FormatSize(s.TotalBytes), s.Receipt, s.Folder)).Reverse().ToList(),
        };
        System.Windows.Automation.AutomationProperties.SetName(_grid, Title);
        void Column(string header, string path, DataGridLength width, double min) =>
            _grid.Columns.Add(new DataGridTextColumn { Header = header, Binding = new Binding(path), Width = width, MinWidth = min });
        Column("Lần", nameof(Row.Number), 56, 50);
        Column("Lúc", nameof(Row.Time), 110, 100);
        Column("Kiểu", nameof(Row.Kind), 150, 90);
        Column("Máy", nameof(Row.Machine), 100, 80);
        Column("Học sinh", nameof(Row.Student), 150, 110);
        Column("File", nameof(Row.Files), new DataGridLength(1, DataGridLengthUnitType.Star), 120);
        Column("Dung lượng", nameof(Row.Size), 100, 90);
        Column("Mã kiểm tra", nameof(Row.Receipt), 130, 110);
        _grid.MouseDoubleClick += (_, e) => { if (e.ChangedButton == MouseButton.Left) OpenSelected(); };
        _grid.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { OpenSelected(); e.Handled = true; } };
        if (_grid.Items.Count > 0) _grid.SelectedIndex = 0;

        var open = new Wpf.Ui.Controls.Button
        {
            Content = "Mở thư mục", Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.FolderOpen24), Style = (Style)System.Windows.Application.Current.FindResource("PrimaryButton"),
        };
        open.Click += (_, _) => OpenSelected();
        var close = new Button { Content = "Đóng", IsCancel = true };
        close.SetResourceReference(StyleProperty, "DialogButton");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(open);
        buttons.Children.Add(close);

        var body = new DockPanel { Margin = new Thickness(20, 4, 20, 20) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        body.Children.Add(buttons);
        body.Children.Add(_grid);
        var root = new DockPanel();
        var bar = new Wpf.Ui.Controls.TitleBar { Title = Title, ShowMinimize = false };
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
        root.Children.Add(body);
        Content = root;
    }

    private static string Kind(AssignmentRecord record, SubmissionRecord s) =>
        s.Collected ? "GV thu" : AssignmentStatus.LateBy(record, s) is { } late ? $"Tự nộp, muộn {AssignmentStatus.LateText(late)}" : "Tự nộp";

    private void OpenSelected()
    {
        if (_grid.SelectedItem is Row row) AssignmentsPage.OpenSubmission(this, _folders, row.Folder);
    }
}
