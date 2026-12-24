using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using QLPM.Core.Classroom;
using QLPM.Ui;

namespace QLPM.Console.Features.Assignments;

/// <summary>Kho bài mẫu: tìm, lọc, dùng, sửa, xóa, lấy lại mục đã xóa.</summary>
public partial class TemplatesPanel : UserControl
{
    private const string AllGrades = "Mọi khối", AllSubjects = "Mọi môn";

    private sealed record Row(TemplateEntry Entry)
    {
        public string Title => Entry.Template.Title;
        public string? Problem => Entry.Problem;
        public string Grade => Entry.Template.Grade ?? "";
        public string Subject => Entry.Template.Subject ?? "";
        public int FileCount => Entry.Template.Files.Count;
        public long Size => Entry.Size;
        public string SizeText => FileCount == 0 ? "" : AttachedFile.FormatSize(Size);
        public DateTimeOffset UpdatedAt => Entry.Template.UpdatedAt;
        public string UpdatedText => UpdatedAt.ToLocalTime().ToString("HH:mm dd/MM/yyyy");
    }

    private readonly AssignmentTemplateLibrary _library;
    private readonly AssignmentsPage.IHost _host;
    private IReadOnlyList<TemplateEntry> _entries = [];
    private bool _deleted, _filling;

    public TemplatesPanel(AssignmentTemplateLibrary library, AssignmentsPage.IHost host)
    {
        InitializeComponent();
        (_library, _host) = (library, host);
    }

    public event Action<TemplateEntry>? Used;
    public event Action? CloseRequested;

    /// <summary>Đọc lại kho. GV có thể vừa chép tay một bài mẫu từ máy khác vào.</summary>
    public void Refresh()
    {
        try { _entries = _deleted ? _library.Deleted : _library.All; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _entries = [];
            FluentMessageBox.Show(Window.GetWindow(this), "Không đọc được kho bài mẫu.\n\n" + ex.Message, "Bài mẫu", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        _filling = true;
        Fill(GradeFilter, AllGrades, _entries.Select(e => e.Template.Grade));
        Fill(SubjectFilter, AllSubjects, _entries.Select(e => e.Template.Subject));
        _filling = false;
        HeadingText.Text = _deleted ? "Bài mẫu đã xóa" : "Bài mẫu";
        DeletedButton.Content = _deleted ? "Về kho bài mẫu" : "Xem mục đã xóa";
        RestoreButton.Visibility = _deleted ? Visibility.Visible : Visibility.Collapsed;
        UseButton.Visibility = EditButton.Visibility = DeleteButton.Visibility = _deleted ? Visibility.Collapsed : Visibility.Visible;
        ShowRows();
    }

    private static void Fill(ComboBox combo, string all, IEnumerable<string?> values)
    {
        string? old = combo.SelectedItem as string;
        combo.Items.Clear();
        combo.Items.Add(all);
        foreach (string value in values.OfType<string>().Distinct(StringComparer.CurrentCultureIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase)) combo.Items.Add(value);
        combo.SelectedItem = old is not null && combo.Items.Contains(old) ? old : all;
    }

    private void ShowRows()
    {
        string search = SearchInput.Text.Trim();
        string? selected = Selected?.Id;
        static bool Match(ComboBox combo, string? value) => combo.SelectedIndex <= 0 || string.Equals(combo.SelectedItem as string, value, StringComparison.CurrentCultureIgnoreCase);
        var rows = _entries.Where(e => (search.Length == 0 || e.Template.Title.Contains(search, StringComparison.CurrentCultureIgnoreCase))
            && Match(GradeFilter, e.Template.Grade) && Match(SubjectFilter, e.Template.Subject)).Select(e => new Row(e)).ToList();
        Table.ItemsSource = rows;
        Table.SelectedItem = rows.FirstOrDefault(r => r.Entry.Id == selected);
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = _entries.Count > 0 ? "Không có bài mẫu nào khớp." : _deleted ? "Chưa xóa bài mẫu nào." : "Chưa có bài mẫu. Mở một bài đã giao rồi chọn Thêm, Cất thành bài mẫu.";
        UpdateButtons();
    }

    private TemplateEntry? Selected => (Table.SelectedItem as Row)?.Entry;

    private void UpdateButtons()
    {
        var entry = Selected;
        UseButton.IsEnabled = entry is { Problem: null };
        UseButton.ToolTip = entry is null ? "Chọn một bài mẫu." : entry.Problem is { } problem ? problem + ". Bấm Sửa để bỏ hoặc thêm lại file." : "Mở form soạn có sẵn nội dung này";
        EditButton.IsEnabled = entry is { Readable: true };
        DeleteButton.IsEnabled = RestoreButton.IsEnabled = entry is not null;
    }

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (!_filling && _library is not null) ShowRows();
    }

    private void Table_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        e.Handled = true;
        UpdateButtons();
    }

    private void Table_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.OriginalSource is FrameworkElement { DataContext: Row }) Use();
    }

    private void Table_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Use();
        else if (e.Key == Key.Delete && !_deleted && Selected is not null) Delete_Click(sender, e);
        else return;
        e.Handled = true;
    }

    private void Use_Click(object sender, RoutedEventArgs e) => Use();

    private async void Use()
    {
        if (_deleted || Selected is not { Problem: null } entry) return;
        UseButton.IsEnabled = false;
        TemplateEntry? checkedEntry;
        try { checkedEntry = await Task.Run(() => _library.Verify(entry.Id)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { checkedEntry = entry with { Problem = "Không đọc được file: " + ex.Message }; }
        if (checkedEntry is { Problem: null }) { UpdateButtons(); Used?.Invoke(checkedEntry); return; }
        Refresh();
        FluentMessageBox.Show(Window.GetWindow(this), checkedEntry is null ? "Bài mẫu này không còn trong kho." : $"Chưa dùng được bài mẫu này.\n\n{checkedEntry.Problem}. Bấm Sửa để bỏ hoặc thêm lại file.",
            "Dùng bài mẫu", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private async void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is { Readable: true } entry && await TemplateDialogs.EditAsync(Window.GetWindow(this), _library, _host.Classes(), entry)) Refresh();
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } entry) return;
        if (FluentMessageBox.Confirm(Window.GetWindow(this), "Xóa bài mẫu", $"Xóa bài mẫu \"{entry.Template.Title}\"?\n\nBài nằm trong mục đã xóa và lấy lại được. Bài đã giao từ mẫu này không đổi.", "Xóa", FluentMessageBox.Kind.Danger))
            Run("Xóa bài mẫu", () => _library.Delete(entry.Id));
    }

    private void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is { } entry) Run("Lấy lại bài mẫu", () => _library.Restore(entry.Id));
    }

    private void Run(string caption, Func<string?> action)
    {
        string? error;
        try { error = action() switch { null => null, "already-there" => "Đã có một thư mục cùng tên ở đó.", _ => "Bài mẫu này không còn trong kho." }; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { error = "Hãy đóng file của bài mẫu này nếu đang mở rồi thử lại.\n\n" + ex.Message; }
        if (error is not null) FluentMessageBox.Show(Window.GetWindow(this), error, caption, MessageBoxButton.OK, MessageBoxImage.Warning);
        Refresh();
    }

    private void Deleted_Click(object sender, RoutedEventArgs e)
    {
        _deleted = !_deleted;
        Refresh();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();
}
