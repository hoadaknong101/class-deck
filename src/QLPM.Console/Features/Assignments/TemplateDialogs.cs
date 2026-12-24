using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using QLPM.Console.Common;
using QLPM.Core.Classroom;
using QLPM.Ui;

namespace QLPM.Console.Features.Assignments;

/// <summary>Hộp cất và sửa bài mẫu, dùng ở form soạn, chi tiết bài và kho.</summary>
internal static class TemplateDialogs
{
    /// <summary>Hỏi tên, khối, môn rồi chép vào kho. Trả tên đã cất, null là GV hủy hoặc lỗi (đã báo).</summary>
    public static async Task<string?> SaveAsync(Window? owner, AssignmentTemplateLibrary library, IReadOnlyList<SchoolClass> classes, AssignmentTemplateContent content, IReadOnlyList<(string Path, string Name)> files)
    {
        const string caption = "Cất thành bài mẫu";
        var form = new FormDialog(owner, caption, "Cất", 520);
        var title = form.AddTextBox("Tên bài mẫu", content.Title, maxLength: AssignmentLimits.MaxTitle);
        var (grade, subject) = AddGradeAndSubject(form, classes, content.Grade, content.Subject);
        long size = files.Sum(f => AttachedFile.Open(f.Path, f.Name) is { Missing: false } file ? file.Size : 0);
        form.AddText(files.Count == 0 ? "Bài này không có file kèm." : $"Chép {files.Count} file, {AttachedFile.FormatSize(size)} vào kho.", hint: true);
        form.AddText("Bài mẫu không giữ lớp, máy, học sinh hay bài nộp.", hint: true);
        form.Validate = () => title.Text.Trim().Length == 0 ? "Hãy đặt tên bài mẫu." : null;
        if (form.ShowDialog() != true) return null;

        string name = title.Text.Trim();
        string? replace = null;
        if (library.FindTitle(name) is { } same)
        {
            if (FluentMessageBox.Choose(owner, caption, $"Đã có bài mẫu \"{same.Template.Title}\".\n\nBản cũ bị thay sẽ nằm trong mục đã xóa, lấy lại được.", "Thay bản cũ", "Cất thành bản riêng") is not { } choice) return null;
            if (choice) replace = same.Id;
            else name = library.UniqueTitle(name);
        }
        var wanted = content with { Title = name, Grade = grade.Text, Subject = subject.Text };
        return await RunAsync(owner, caption, () => library.Save(wanted, files, replace)) ? name : null;
    }

    /// <summary>Sửa một bài mẫu tại chỗ. True: đã lưu.</summary>
    public static async Task<bool> EditAsync(Window? owner, AssignmentTemplateLibrary library, IReadOnlyList<SchoolClass> classes, TemplateEntry entry)
    {
        var t = entry.Template;
        var form = new FormDialog(owner, "Sửa bài mẫu", "Lưu", 620, enterConfirms: false);
        var title = form.AddTextBox("Tên bài mẫu", t.Title, maxLength: AssignmentLimits.MaxTitle);
        var (grade, subject) = AddGradeAndSubject(form, classes, t.Grade, t.Subject);
        var instructions = new TextBox { Text = t.Instructions, Height = 84, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxLength = 4000 };
        form.AddElement(Labelled("Hướng dẫn cho học sinh", instructions));
        var (minutes, size) = form.AddPair("Số phút làm bài (trống là không hạn)", new Wpf.Ui.Controls.TextBox { Text = t.DueMinutes?.ToString() ?? "", MaxLength = 4 },
            "Dung lượng bài nộp tối đa (MB)", new Wpf.Ui.Controls.TextBox { Text = t.MaxSubmitMB.ToString(), MaxLength = 3 });
        var files = new ObservableCollection<AttachedFile>(entry.Files.Select(f => AttachedFile.Open(f.Path, f.Name)));
        form.AddElement(Labelled("File gửi kèm", FileEditor(form, files)));
        form.Validate = () =>
        {
            if (title.Text.Trim().Length == 0) return "Hãy đặt tên bài mẫu.";
            if (library.FindTitle(title.Text) is { } same && same.Id != entry.Id) return $"Đã có bài mẫu \"{same.Template.Title}\".";
            if (minutes.Text.Trim().Length > 0 && AssignmentDue.After(minutes.Text, DateTimeOffset.Now).Error is not null) return $"Nhập số phút từ 1 đến {AssignmentDue.MaxMinutes}.";
            if (!int.TryParse(size.Text.Trim(), out int mb) || mb is < 1 or > AssignmentLimits.MaxSubmitMBLimit) return $"Dung lượng bài nộp từ 1 đến {AssignmentLimits.MaxSubmitMBLimit} MB.";
            return files.FirstOrDefault(f => f.Missing) is { } missing ? $"Không tìm thấy \"{missing.Name}\". Hãy bỏ file này hoặc thêm lại." : null;
        };
        if (form.ShowDialog() != true) return false;
        var content = new AssignmentTemplateContent(title.Text, instructions.Text, int.Parse(size.Text.Trim()), minutes.Text.Trim().Length == 0 ? null : int.Parse(minutes.Text.Trim()), grade.Text, subject.Text);
        var paths = files.Select(f => (f.Path, f.Name)).ToList();
        return await RunAsync(owner, "Sửa bài mẫu", () => library.Update(entry.Id, content, paths));
    }

    private static (ComboBox Grade, ComboBox Subject) AddGradeAndSubject(FormDialog form, IReadOnlyList<SchoolClass> classes, string? grade, string? subject)
    {
        static ComboBox Combo(IEnumerable<string> items, string? value)
        {
            var combo = new ComboBox { IsEditable = true };
            foreach (string item in items.Where(i => i.Length > 0).Distinct(StringComparer.CurrentCultureIgnoreCase)) combo.Items.Add(item);
            combo.Text = value ?? "";
            return combo;
        }
        return form.AddPair("Khối", Combo(classes.Select(c => c.Grade), grade), "Môn", Combo(classes.Select(c => c.Subject), subject));
    }

    private static StackPanel Labelled(string label, FrameworkElement element)
    {
        var panel = new StackPanel();
        var text = new TextBlock { Text = label };
        text.SetResourceReference(FrameworkElement.StyleProperty, "FieldLabel");
        System.Windows.Automation.AutomationProperties.SetName(element, label);
        panel.Children.Add(text);
        panel.Children.Add(element);
        return panel;
    }

    private static StackPanel FileEditor(Window owner, ObservableCollection<AttachedFile> files)
    {
        var rows = new StackPanel();
        var panel = new StackPanel();
        panel.Children.Add(new ScrollViewer { Content = rows, MaxHeight = 160, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var add = new Wpf.Ui.Controls.Button { Content = "Thêm file…", Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.Attach24) };
        add.Click += (_, _) =>
        {
            var dialog = new OpenFileDialog { Multiselect = true, Title = "Chọn file gửi kèm" };
            if (dialog.ShowDialog(owner) != true) return;
            foreach (string path in dialog.FileNames) // cùng tên thì thay: thường là bản mới của file đó
            {
                var file = AttachedFile.Open(path, Path.GetFileName(path));
                int same = files.ToList().FindIndex(f => string.Equals(f.Name, file.Name, StringComparison.OrdinalIgnoreCase));
                if (same >= 0) files[same] = file; else files.Add(file);
            }
        };
        panel.Children.Add(add);
        files.CollectionChanged += (_, _) => Render();
        Render();
        return panel;

        void Render()
        {
            rows.Children.Clear();
            foreach (var file in files)
            {
                var row = new DockPanel { Margin = new Thickness(0, 0, 14, 6) };
                var remove = new Wpf.Ui.Controls.Button { Icon = new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.Dismiss24), ToolTip = "Bỏ file này", Margin = new Thickness(8, 0, 0, 0) };
                System.Windows.Automation.AutomationProperties.SetName(remove, "Bỏ file " + file.Name);
                remove.Click += (_, _) => files.Remove(file);
                DockPanel.SetDock(remove, Dock.Right);
                row.Children.Add(remove);
                var text = new TextBlock { Text = $"{file.Name} ({file.SizeText})", TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = file.Name, VerticalAlignment = VerticalAlignment.Center };
                if (file.Missing) text.SetResourceReference(TextBlock.ForegroundProperty, "TagErrorTextBrush");
                row.Children.Add(text);
                rows.Children.Add(row);
            }
        }
    }

    /// <summary>Chép file ở luồng nền: bài mẫu có thể tới 500 MB.</summary>
    private static async Task<bool> RunAsync(Window? owner, string caption, Func<(string? Error, AssignmentTemplate? Template)> action)
    {
        string? error;
        System.Windows.Input.Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;
        try
        {
            error = (await Task.Run(action)).Error switch
            {
                null => null,
                "too-many" => $"Kho đã có {AssignmentTemplateLibrary.MaxCount} bài mẫu. Hãy xóa bớt.",
                "missing-files" => "Có file kèm không còn ở chỗ cũ.",
                "bad-file-name" => "File trùng tên hoặc có tên không hợp lệ.",
                "too-large" => $"Tổng file gửi kèm vượt {AssignmentLimits.MaxGiveBytes >> 20} MB.",
                "too-many-files" => $"Tối đa {AssignmentLimits.MaxFiles} file. Hãy nén lại thành một file .zip.",
                "unknown-template" => "Bài mẫu này không còn trong kho.",
                var code => $"Không lưu được bài mẫu ({code}).",
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { error = "Không ghi được vào kho bài mẫu. Hãy đóng file của bài mẫu này nếu đang mở rồi thử lại.\n\n" + ex.Message; }
        finally { System.Windows.Input.Mouse.OverrideCursor = null; }
        if (error is not null) FluentMessageBox.Show(owner, error, caption, MessageBoxButton.OK, MessageBoxImage.Warning);
        return error is null;
    }
}
