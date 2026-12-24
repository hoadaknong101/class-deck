using System.IO;
using System.Windows;
using System.Windows.Input;
using QLPM.Core.Classroom;
using QLPM.Core.Protocol;
using QLPM.Core.Admin;

namespace QLPM.Console.Features.Assignments;

/// <summary>GV chọn tệp, thư mục con (trong C:\QLPM\Tệp từ giáo viên) và lời nhắn; Console tính mã băm rồi gửi từng máy.</summary>
public partial class FilePushWindow : Wpf.Ui.Controls.FluentWindow
{
    private readonly List<string> _paths = [];

    public FilePushWindow(int selectedOnlineCount, IEnumerable<string>? initialPaths = null)
    {
        InitializeComponent();
        SelectedOnly.Content = $"Máy đang chọn ({selectedOnlineCount} máy trực tuyến)";
        SelectedOnly.IsEnabled = selectedOnlineCount > 0;
        (selectedOnlineCount > 0 ? SelectedOnly : AllMachines).IsChecked = true;
        if (initialPaths is not null) AddPaths(initialPaths);
        Refresh();
    }

    public FilePushArgs? Result { get; private set; }
    /// <summary>Đường dẫn trên máy GV, cùng thứ tự với Result.Files.</summary>
    public IReadOnlyList<string> Paths => _paths;
    public bool ToAll => AllMachines.IsChecked == true;

    private void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "Chọn file gửi cho học sinh" };
        if (dialog.ShowDialog(this) == true) AddPaths(dialog.FileNames);
        Refresh();
    }

    private void AddPaths(IEnumerable<string> paths)
    {
        foreach (var p in paths)
            if (File.Exists(p) && !_paths.Any(x => string.Equals(Path.GetFileName(x), Path.GetFileName(p), StringComparison.OrdinalIgnoreCase)))
                _paths.Add(p);
    }

    private void Files_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Files_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) { AddPaths(paths); Refresh(); }
    }

    private void FileList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete || FileList.SelectedIndex < 0) return;
        _paths.RemoveAt(FileList.SelectedIndex);
        Refresh();
    }

    private void UseFolder_Changed(object sender, RoutedEventArgs e)
    {
        if (FolderInput is not null) FolderInput.IsEnabled = UseFolder.IsChecked == true;
    }

    private void Refresh()
    {
        FileList.Items.Clear();
        long total = 0;
        foreach (var p in _paths)
        {
            long size = new FileInfo(p).Length;
            total += size;
            FileList.Items.Add($"{Path.GetFileName(p)}  ({FormatSize(size)})");
        }
        FilesHeader.Text = _paths.Count == 0 ? "File sẽ gửi" : $"File sẽ gửi: {_paths.Count} file, {FormatSize(total)}";
        SendButton.IsEnabled = _paths.Count > 0;
        EmptyText.Visibility = _paths.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    internal static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.#} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.#} MB",
        >= 1L << 10 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes} B",
    };

    private async void Send_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = "";
        string? folder = UseFolder.IsChecked == true && !string.IsNullOrWhiteSpace(FolderInput.Text) ? FolderInput.Text.Trim() : null;
        string? note = string.IsNullOrWhiteSpace(NoteInput.Text) ? null : NoteInput.Text.Trim();
        SendButton.IsEnabled = false;
        ErrorText.Text = "Đang tính mã kiểm tra file…";
        try
        {
            var paths = _paths.ToList();
            var files = await Task.Run(() => paths.Select(p => new AssignmentFile(StreamIds.New(), Path.GetFileName(p), new FileInfo(p).Length, DeployArgs.HashFile(p))).ToList());
            var args = new FilePushArgs(files, folder, note);
            string? error = args.Validate();
            if (error is not null)
            {
                ErrorText.Text = error switch
                {
                    "bad-folder" => "Tên thư mục không hợp lệ (không dùng các ký tự \\ / : * ? \" < > |).",
                    "bad-file-name" => "Có tên file không hợp lệ hoặc bị trùng.",
                    "too-large" => "Tổng dung lượng vượt 1 GB.",
                    "too-many-files" => "Quá nhiều file trong một lần gửi.",
                    _ => "Không gửi được: " + error,
                };
                return;
            }
            Result = args;
            DialogResult = true;
        }
        catch (IOException ex)
        {
            ErrorText.Text = "Không đọc được file: " + ex.Message;
        }
        finally
        {
            if (Result is null) SendButton.IsEnabled = _paths.Count > 0;
        }
    }
}
