using QLPM.Ui;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using QLPM.Console.Common;
using QLPM.Core.Classroom;

namespace QLPM.Console.Features.Exams;

/// <summary>Thùng rác của thư viện đề (thư mục "Đã xóa"): lấy lại đề, xóa hẳn từng đề hoặc dọn sạch.</summary>
public sealed class ExamTrashWindow : Wpf.Ui.Controls.FluentWindow
{
    private readonly ExamLibrary _library;
    private readonly DataGrid _list = new()
    {
        AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, HeadersVisibility = DataGridHeadersVisibility.Column,
        SelectionMode = DataGridSelectionMode.Extended,
    };
    private readonly TextBlock _empty = new() { Text = "Thùng rác trống.", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Wpf.Ui.Controls.Button _restore, _purge, _purgeAll;

    private sealed record TrashRow(ExamPaper Paper, string Title, string Info, string DeletedAt);

    public ExamTrashWindow(ExamLibrary library)
    {
        _library = library;
        Title = "Thùng rác – đề đã xóa";
        Width = 820;
        Height = 560;
        MinWidth = 600;
        MinHeight = 380;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontSize = 15;
        ExtendsContentIntoTitleBar = true;
        WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType.Mica;
        WindowCornerPreference = Wpf.Ui.Controls.WindowCornerPreference.Round;

        var bar = new Wpf.Ui.Controls.TitleBar { Title = Title };
        DockPanel.SetDock(bar, Dock.Top);

        var hint = new TextBlock
        {
            Text = "Đề bị xóa trong thư viện nằm ở đây cho tới khi xóa hẳn. Chọn một hoặc nhiều đề rồi bấm Lấy lại.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(20, 4, 20, 10),
        };
        hint.SetResourceReference(StyleProperty, "HintText");
        DockPanel.SetDock(hint, Dock.Top);

        var footer = new DockPanel { Margin = new Thickness(20, 10, 20, 14) };
        DockPanel.SetDock(footer, Dock.Bottom);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(buttons, Dock.Right);
        _restore = new Wpf.Ui.Controls.Button
        {
            Content = "Lấy lại", Style = (Style)System.Windows.Application.Current.FindResource("PrimaryButton"), Margin = new Thickness(0, 0, 8, 0),
            Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.ArrowUndo24),
        };
        _restore.Click += (_, _) => Restore();
        _purge = new Wpf.Ui.Controls.Button { Content = "Xóa hẳn", Style = (Style)System.Windows.Application.Current.FindResource("DangerButton"), Margin = new Thickness(0, 0, 8, 0), Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.Delete24) };
        _purge.SetResourceReference(StyleProperty, "DangerButton");
        _purge.Click += (_, _) => Purge(Selected());
        _purgeAll = new Wpf.Ui.Controls.Button { Content = "Dọn sạch thùng rác", Margin = new Thickness(0, 0, 8, 0) };
        _purgeAll.Click += (_, _) => Purge(_list.Items.OfType<TrashRow>().ToList());
        var close = new Button { Content = "Đóng", IsCancel = true };
        close.SetResourceReference(StyleProperty, "DialogButton");
        buttons.Children.Add(_restore);
        buttons.Children.Add(_purge);
        buttons.Children.Add(close);
        footer.Children.Add(buttons);
        footer.Children.Add(new Border { Child = _purgeAll, HorizontalAlignment = HorizontalAlignment.Left });

        var trim = (Style)System.Windows.Application.Current.FindResource("TrimCell");
        _list.Columns.Add(new DataGridTextColumn { Header = "Tên đề", Binding = new System.Windows.Data.Binding(nameof(TrashRow.Title)), Width = new DataGridLength(1, DataGridLengthUnitType.Star), MinWidth = 220, ElementStyle = trim });
        _list.Columns.Add(new DataGridTextColumn { Header = "Môn · khối · số câu", Binding = new System.Windows.Data.Binding(nameof(TrashRow.Info)), Width = DataGridLength.Auto, MinWidth = 160 });
        _list.Columns.Add(new DataGridTextColumn { Header = "Xóa lúc", Binding = new System.Windows.Data.Binding(nameof(TrashRow.DeletedAt)), Width = DataGridLength.Auto, MinWidth = 140 });
        System.Windows.Automation.AutomationProperties.SetName(_list, "Đề đã xóa");
        _list.SelectionChanged += (_, _) => UpdateButtons();
        _list.MouseDoubleClick += (_, _) => Restore();
        _empty.SetResourceReference(StyleProperty, "HintText");

        var body = new Grid { Margin = new Thickness(20, 0, 20, 0) };
        body.Children.Add(_list);
        body.Children.Add(_empty);
        var root = new DockPanel();
        root.Children.Add(bar);
        root.Children.Add(hint);
        root.Children.Add(footer);
        root.Children.Add(body);
        Content = root;
        Reload();
    }

    private void Reload()
    {
        _list.ItemsSource = _library.LoadTrash().Select(t => new TrashRow(t.Paper, t.Paper.Title,
            string.Join(" · ", new[] { t.Paper.Subject, t.Paper.Grade, $"{t.Paper.Questions.Count} câu" }.Where(s => s.Length > 0)),
            t.DeletedAt == default ? "" : t.DeletedAt.ToString("dd/MM/yyyy HH:mm"))).ToList();
        UpdateButtons();
    }

    private List<TrashRow> Selected() => _list.SelectedItems.OfType<TrashRow>().ToList();

    private void UpdateButtons()
    {
        int n = _list.Items.Count;
        _empty.Visibility = n == 0 ? Visibility.Visible : Visibility.Collapsed;
        _restore.Allow(_list.SelectedItems.Count > 0, "Chọn đề trong danh sách trước.");
        _purge.Allow(_list.SelectedItems.Count > 0, "Chọn đề trong danh sách trước.");
        _purgeAll.Allow(n > 0, "Thùng rác đang trống.");
    }

    private void Restore()
    {
        var rows = Selected();
        if (rows.Count == 0) return;
        try { foreach (var r in rows) _library.Restore(r.Paper); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Warn("Không lấy lại được: " + ex.Message); }
        Reload();
    }

    private void Purge(List<TrashRow> rows)
    {
        if (rows.Count == 0) return;
        string what = rows.Count == 1 ? $"đề \"{rows[0].Title}\"" : $"{rows.Count} đề";
        if (!FluentMessageBox.Confirm(this, "Thùng rác", $"Xóa hẳn {what}?\n\nThao tác này không lấy lại được.", "Xóa hẳn",
                FluentMessageBox.Kind.Danger, image: MessageBoxImage.Warning)) return;
        try { foreach (var r in rows) _library.Purge(r.Paper); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Warn("Không xóa được: " + ex.Message); }
        Reload();
    }

    private void Warn(string text) => FluentMessageBox.Show(this, text, "Thùng rác", MessageBoxButton.OK, MessageBoxImage.Warning);
}
