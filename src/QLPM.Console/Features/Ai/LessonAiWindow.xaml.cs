using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using QLPM.Core;
using QLPM.Core.Ai;

namespace QLPM.Console.Features.Ai;

/// <summary>
/// Tạo bài giảng HTML từ tài liệu bằng AI. Kết quả lưu vào C:\QLPM\Bài giảng AI; "Dùng bài này" trả đường dẫn cho trang
/// Bài giảng để mở trên máy HS như một gói bài giảng bình thường.
/// </summary>
public partial class LessonAiWindow : Wpf.Ui.Controls.FluentWindow
{
    private readonly IAiClient _client;
    private readonly string _model;
    private readonly ObservableCollection<AiAttachment> _files = [];
    private CancellationTokenSource? _busy;

    /// <summary>Tệp HTML đã tạo (khi đóng bằng "Dùng bài này").</summary>
    public string? ResultPath { get; private set; }
    public string LessonTitle => TitleInput.Text.Trim();

    public LessonAiWindow(IAiClient client, string model, string description)
    {
        InitializeComponent();
        _client = client;
        _model = model;
        ModelText.Text = "AI: " + description;
        PrivacyText.Text = client.SendsDataOffMachine
            ? "Tài liệu được gửi lên máy chủ AI bên ngoài. Không gửi tài liệu có thông tin cá nhân của học sinh."
            : "AI chạy trên máy này. Máy không có GPU có thể mất nhiều phút; mô hình nhỏ viết bài kém hơn mô hình lớn.";
        FileList.ItemsSource = _files;
        GradeBox.ItemsSource = Enumerable.Range(1, 12).Select(i => $"lớp {i}").ToList();
        Closed += (_, _) => _busy?.Cancel();
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        var picked = AttachmentPicker.Pick(this, out var errors);
        foreach (var a in picked)
        {
            if (_files.Count >= ChatSession.MaxAttachmentsPerTurn) { errors.Add($"Tối đa {ChatSession.MaxAttachmentsPerTurn} tài liệu."); break; }
            _files.Add(a);
        }
        if (string.IsNullOrWhiteSpace(TitleInput.Text) && _files.Count > 0) TitleInput.Text = Path.GetFileNameWithoutExtension(_files[0].FileName);
        WarningText.Text = string.Join("\n", errors.Distinct());
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (FileList.SelectedItem is AiAttachment a) _files.Remove(a);
    }

    private async void Generate_Click(object sender, RoutedEventArgs e)
    {
        var request = new LessonRequest(TitleInput.Text.Trim(), _files.ToList(), GradeBox.Text.Trim(), InstructionsInput.Text, InteractiveCheck.IsChecked == true);
        GenerateButton.IsEnabled = false;
        ResultPanel.Visibility = Visibility.Collapsed;
        WarningText.Text = "";
        var watch = Stopwatch.StartNew();
        StatusText.Text = "AI đang soạn bài giảng… (thường mất 1–5 phút)";
        _busy = new CancellationTokenSource();
        try
        {
            var result = await LessonGenerator.GenerateAsync(_client, _model, request, _busy.Token);
            Directory.CreateDirectory(QlpmPaths.AiLessonsDir);
            string path = UniquePath(Path.Combine(QlpmPaths.AiLessonsDir, LessonGenerator.FileName(request.Title)));
            await File.WriteAllTextAsync(path, result.Html);
            ResultPath = path;
            StatusText.Text = $"Xong sau {watch.Elapsed.TotalSeconds:0} giây: {path}";
            WarningText.Text = string.Join("\n", result.Warnings);
            ResultPanel.Visibility = Visibility.Visible;
        }
        catch (Exception ex) when (ex is AiException or IOException or UnauthorizedAccessException)
        {
            StatusText.Text = "";
            WarningText.Text = ex.Message;
        }
        catch (OperationCanceledException) { StatusText.Text = "Đã dừng."; }
        catch (Exception ex)
        {
            // async void: lỗi lạ cũng chỉ hiện ra, không làm sập Console.
            StatusText.Text = "";
            WarningText.Text = "Lỗi: " + ex.Message;
        }
        finally
        {
            _busy?.Dispose();
            _busy = null;
            GenerateButton.IsEnabled = true;
            GenerateButton.Content = ResultPath is null ? "Tạo bài giảng" : "Tạo lại";
        }
    }

    private static string UniquePath(string path)
    {
        if (!File.Exists(path)) return path;
        string dir = Path.GetDirectoryName(path)!, name = Path.GetFileNameWithoutExtension(path);
        for (int i = 2; ; i++)
        {
            string candidate = Path.Combine(dir, $"{name}-{i}.html");
            if (!File.Exists(candidate)) return candidate;
        }
    }

    private void Preview_Click(object sender, RoutedEventArgs e)
    {
        if (ResultPath is not null) Process.Start(new ProcessStartInfo(ResultPath) { UseShellExecute = true });
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (ResultPath is not null) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{ResultPath}\"") { UseShellExecute = true });
    }

    private void Use_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        _busy?.Cancel();
        DialogResult = false;
    }
}
