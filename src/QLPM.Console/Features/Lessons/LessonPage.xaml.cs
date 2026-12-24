using QLPM.Ui;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using QLPM.Core.Admin;
using QLPM.Core.Classroom;
using QLPM.Core.Protocol;
using QLPM.Console.Common;
using QLPM.Console.Features.Ai;
using QLPM.Console.Shell;
using QLPM.Core.Ai;

namespace QLPM.Console.Features.Lessons;

public partial class LessonPage : HostedPage
{
    public interface IHost
    {
        IReadOnlyList<string> QuizTargets();
        Task<int> OpenLessonAsync(LessonArgs args, string path, IReadOnlyList<string> machines);
        Task CloseLessonAsync(LessonArgs args);
    }

    private readonly LessonBoard _board;
    private readonly IHost _host;
    private readonly AiService _ai;
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromSeconds(1) };
    private string? _path, _hash;
    private long _size;
    private bool _dirty = true;

    public sealed record Row(string Machine, string Student, string At, int Count, string Data);

    public LessonPage(LessonBoard board, IHost host, AiService ai)
    {
        InitializeComponent();
        _board = board;
        _host = host;
        _ai = ai;
        OpenButton.Allow(false, "Chọn gói bài giảng trước.");
        Reload(null);
        _board.ReportReceived += OnReport;
        _refresh.Tick += (_, _) => { if (_dirty) Refresh(); };
        _refresh.Start();
        Closed += (_, _) => { _board.ReportReceived -= OnReport; _refresh.Stop(); };
    }

    private void OnReport(string lessonId, string machine) => _dirty = true;

    private async void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Bài giảng (*.html;*.htm;*.zip)|*.html;*.htm;*.zip" };
        if (dialog.ShowDialog(OwnerWindow) != true) return;
        await LoadFileAsync(dialog.FileName, null);
    }

    /// <summary>AI soạn bài giảng HTML từ tài liệu; bấm "Dùng bài này" thì nạp như chọn file.</summary>
    private async void GenerateAi_Click(object sender, RoutedEventArgs e)
    {
        IAiClient client;
        string model;
        try { (client, model) = _ai.CreateReady(); }
        catch (AiException ex)
        {
            FluentMessageBox.Show(OwnerWindow!, ex.Message, "Trợ lý AI", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var window = new LessonAiWindow(client, model, _ai.Describe()) { Owner = OwnerWindow };
        if (window.ShowDialog() == true && window.ResultPath is { } path) await LoadFileAsync(path, window.LessonTitle);
    }

    private async Task LoadFileAsync(string path, string? title)
    {
        PathInput.Text = path;
        if (title is not null) TitleInput.Text = title;
        OpenButton.IsEnabled = false;
        ErrorText.Text = "";
        try
        {
            _size = new FileInfo(path).Length;
            _hash = await Task.Run(() => DeployArgs.HashFile(path));
            _path = path;
            if (string.IsNullOrWhiteSpace(TitleInput.Text)) TitleInput.Text = Path.GetFileNameWithoutExtension(path);
            OpenButton.Allow(true, "Chọn gói bài giảng trước.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ErrorText.Text = ex.Message; }
    }

    private async void Open_Click(object sender, RoutedEventArgs e)
    {
        if (_path is null || _hash is null) return;
        var args = new LessonArgs(StreamIds.New(), TitleInput.Text.Trim(),
            new AssignmentFile(StreamIds.New(), AssignmentLimits.SafeFolderName(Path.GetFileName(_path), "lesson" + Path.GetExtension(_path)), _size, _hash),
            string.IsNullOrWhiteSpace(EntryInput.Text) ? "index.html" : EntryInput.Text.Trim(), FullscreenCheck.IsChecked == true);
        string? error = args.Validate();
        if (error is not null)
        {
            ErrorText.Text = error switch
            {
                "bad-title" => "Hãy đặt tên.",
                "too-large" => "Gói lớn hơn 300 MB.",
                "bad-entry" => "Trang mở đầu không hợp lệ.",
                _ => error,
            };
            return;
        }
        var machines = _host.QuizTargets();
        if (machines.Count == 0) { ErrorText.Text = "Không có máy nào trực tuyến."; return; }
        OpenButton.IsEnabled = false;
        try
        {
            int ok = await _host.OpenLessonAsync(args, _path, machines);
            ErrorText.Text = ok < machines.Count ? $"{machines.Count - ok}/{machines.Count} máy không mở được (xem nhật ký)." : "";
            Reload(args.Id);
        }
        finally { OpenButton.IsEnabled = true; }
    }

    private sealed record Item(LessonArgs Args, string Text) { public override string ToString() => Text; }

    private void Reload(string? select)
    {
        LessonBox.Items.Clear();
        foreach (var (args, opened) in _board.All) LessonBox.Items.Add(new Item(args, $"{args.Title} — {opened.ToLocalTime():HH:mm}"));
        int index = select is null ? 0 : _board.All.ToList().FindIndex(l => l.Args.Id == select);
        if (LessonBox.Items.Count > 0) LessonBox.SelectedIndex = Math.Max(0, index);
        CloseButton.Allow(LessonBox.Items.Count > 0, "Chưa mở bài giảng nào.");
    }

    private void Lesson_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e) => Refresh();

    private void Refresh()
    {
        _dirty = false;
        if (LessonBox.SelectedItem is not Item item) { Grid.ItemsSource = null; return; }
        Grid.ItemsSource = _board.Rows(item.Args.Id)
            .Select(r => new Row(r.Machine, r.Student, r.At?.ToLocalTime().ToString("HH:mm:ss") ?? "", r.Count, Readable(r.Data))).ToList();
    }

    private async void Close_Click(object sender, RoutedEventArgs e)
    {
        if (LessonBox.SelectedItem is not Item item) return;
        CloseButton.IsEnabled = false;
        try { await _host.CloseLessonAsync(item.Args); }
        finally { CloseButton.IsEnabled = true; }
    }

    /// <summary>Dữ liệu trang gửi về, dạng dễ đọc: {"diem":8,"ten":"An"} thành "diem: 8 · ten: An" (chữ có dấu không còn ở dạng mã \uXXXX).</summary>
    internal static string Readable(string json)
    {
        if (json.Length == 0) return "";
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object) return json;
            return string.Join("  ·  ", doc.RootElement.EnumerateObject().Select(p => p.Name + ": " +
                (p.Value.ValueKind == System.Text.Json.JsonValueKind.String ? p.Value.GetString() : p.Value.GetRawText())));
        }
        catch (System.Text.Json.JsonException) { return json; }
    }
}
