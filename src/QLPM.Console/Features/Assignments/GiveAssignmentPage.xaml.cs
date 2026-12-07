using System.IO;
using System.Windows;
using Microsoft.Win32;
using QLPM.Core.Admin;
using QLPM.Core.Classroom;
using QLPM.Core.Protocol;
using QLPM.Console.Shell;

namespace QLPM.Console.Features.Assignments;

/// <summary>Bài cần giao: args (TransferId trong Files chỉ là chỗ giữ, mỗi máy sẽ có id riêng) và đường dẫn file trên máy GV.</summary>
public sealed record GiveRequest(AssignmentArgs Args, IReadOnlyList<string> Paths);

public partial class GiveAssignmentPage : HostedPage
{
    public GiveAssignmentPage(IReadOnlyList<string> machines, string? code = null, string? className = null)
    {
        InitializeComponent();
        TargetText.Text = (machines.Count == 1 ? $"Giao cho máy {machines[0]}"
            : $"Giao cho {machines.Count} máy: {string.Join(", ", machines.Take(6))}{(machines.Count > 6 ? "…" : "")}") +
            (string.IsNullOrWhiteSpace(className) ? "" : $" · lớp {className}");
        TitleInput.Text = string.IsNullOrWhiteSpace(code) ? $"Bài {DateTime.Now:dd/MM HH'h'mm}" : code;
        Loaded += (_, _) => { TitleInput.Focus(); TitleInput.SelectAll(); };
    }

    public GiveRequest? Result { get; private set; }

    private void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Multiselect = true, Title = "Chọn file gửi kèm" };
        if (dialog.ShowDialog(OwnerWindow) != true) return;
        foreach (var f in dialog.FileNames)
            if (!FileList.Items.Contains(f)) FileList.Items.Add(f);
        UpdateSize();
    }

    private void RemoveFiles_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in FileList.SelectedItems.Cast<object>().ToList()) FileList.Items.Remove(item);
        UpdateSize();
    }

    private void UpdateSize()
    {
        long total = FileList.Items.Cast<string>().Sum(f => new FileInfo(f).Length);
        SizeText.Text = FileList.Items.Count == 0 ? "" : $"{FileList.Items.Count} file, {total / 1024.0 / 1024.0:0.0} MB";
    }

    private async void Give_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Text = "";
        int maxMb = int.TryParse(MaxSubmitInput.Text.Trim(), out int m) ? m : -1;
        DateTimeOffset? due = null;
        if (!string.IsNullOrWhiteSpace(DueInput.Text))
        {
            if (!int.TryParse(DueInput.Text.Trim(), out int minutes) || minutes is < 1 or > 1440) { ErrorText.Text = "Hạn nộp: 1–1440 phút."; return; }
            due = DateTimeOffset.UtcNow.AddMinutes(minutes);
        }
        var paths = FileList.Items.Cast<string>().ToList();
        GiveButton.IsEnabled = false;
        try
        {
            var files = await Task.Run(() => paths.Select(p => new AssignmentFile(StreamIds.New(), Path.GetFileName(p), new FileInfo(p).Length, DeployArgs.HashFile(p))).ToList());
            var args = new AssignmentArgs(StreamIds.New(), TitleInput.Text.Trim(), string.IsNullOrWhiteSpace(InstructionsInput.Text) ? null : InstructionsInput.Text.Trim(),
                files, due, maxMb);
            string? error = args.Validate();
            if (error is not null)
            {
                ErrorText.Text = error switch
                {
                    "bad-title" => "Hãy đặt tên bài (tối đa 100 ký tự).",
                    "bad-max-submit" => $"Dung lượng nộp tối đa: 1–{AssignmentLimits.MaxSubmitMBLimit} MB.",
                    "bad-file-name" => "Có file trùng tên hoặc tên không hợp lệ.",
                    "too-many-files" => $"Tối đa {AssignmentLimits.MaxFiles} file; hãy nén lại.",
                    "too-large" => "Tổng file gửi kèm vượt 500 MB.",
                    _ => error,
                };
                return;
            }
            Result = new GiveRequest(args, paths);
            Finish(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorText.Text = "Không đọc được file: " + ex.Message;
        }
        finally { GiveButton.IsEnabled = true; }
    }
}
