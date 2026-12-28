using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using QLPM.Console.Common;
using QLPM.Core.Audit;
using QLPM.Core.Classroom;
using QLPM.Ui;

namespace QLPM.Console.Features.Assignments;

/// <summary>Thẻ Thư mục bài nộp trong Cài đặt. Luật nằm ở <see cref="SubmissionFolders"/> và <see cref="FolderCheck"/>.</summary>
public partial class SubmissionFolderCard : UserControl
{
    private const string Caption = "Thư mục bài nộp";
    private SubmissionFolders? _folders;
    private SubmissionMoves _moves = null!;
    private AuditLog _audit = null!;
    private ILogger _log = null!;
    private int _queued;
    private bool _changing;

    public SubmissionFolderCard() => InitializeComponent();

    private Window? OwnerWindow => Window.GetWindow(this);

    public void Attach(SubmissionFolders folders, SubmissionMoves moves, AuditLog audit, ILogger log)
    {
        (_folders, _moves, _audit, _log) = (folders, moves, audit, log);
        folders.Changed += Queue;
        moves.Changed += ShowMove;
        IsVisibleChanged += (_, _) => { if (IsVisible) _ = CheckAsync(); };
        Queue();
    }

    private async Task CheckAsync()
    {
        StateText.Text = "Đang kiểm tra…";
        await _folders!.CheckAsync();
        Queue();
    }

    /// <summary>Gọi từ luồng bất kỳ.</summary>
    private void Queue()
    {
        if (Interlocked.Exchange(ref _queued, 1) == 1) return;
        Dispatcher.BeginInvoke(async () =>
        {
            await Task.Delay(100);
            Interlocked.Exchange(ref _queued, 0);
            await RefreshAsync();
        });
    }

    private async Task RefreshAsync()
    {
        if (_folders is not { } folders) return;
        string current = folders.Current;
        PathText.Text = current;
        var problem = folders.Problem;
        ProblemText.Text = problem is null ? "" : FolderCheck.Text(problem, current);
        ProblemText.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
        DefaultButton.Allow(!FolderCheck.Same(current, folders.DefaultFolder), "Đang dùng thư mục mặc định.");
        DefaultButton.SetTip($"Về lại {folders.DefaultFolder}");
        var (free, old) = await Task.Run(() => (problem is null ? FolderCheck.FreeSpace(current) : null, folders.PreviousWithFiles()));
        if (!FolderCheck.Same(current, folders.Current)) return; // vừa đổi tiếp
        StateText.Text = problem is not null ? "Bài mới đang được lưu tạm trên máy này." : "Ghi được" + (free is { } f ? $" · còn {FolderCheck.Gb(f)} trống" : "");
        _old = old;
        OldText.Text = $"Còn bài ở {old.Count} thư mục cũ: {string.Join(", ", old)}";
        ShowMove();
    }

    private IReadOnlyList<string> _old = [];

    private void ShowMove()
    {
        bool running = _moves.ProgressText is not null;
        ProgressPanel.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        ProgressText.Text = _moves.ProgressText;
        Bar.IsIndeterminate = _moves.Progress is not { Total: > 0 };
        (Bar.Maximum, Bar.Value) = (Math.Max(1, _moves.Progress?.Total ?? 1), _moves.Progress?.Done ?? 0);
        OldPanel.Visibility = _old.Count > 0 && !running ? Visibility.Visible : Visibility.Collapsed;
        ChangeButton.Allow(!running && !_changing, running ? "Đang chuyển bài." : "Đang kiểm tra thư mục.");
        if (running) DefaultButton.Allow(false, "Đang chuyển bài.");
        else if (_folders is { } folders) DefaultButton.Allow(!_changing && !FolderCheck.Same(folders.Current, folders.DefaultFolder), "Đang dùng thư mục mặc định.");
    }

    private void Change_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Chọn thư mục lưu bài nộp" };
        if (Directory.Exists(_folders!.Current)) dialog.InitialDirectory = _folders.Current;
        if (dialog.ShowDialog(OwnerWindow) == true) _ = ChangeAsync(dialog.FolderName);
    }

    private void Default_Click(object sender, RoutedEventArgs e) => _ = ChangeAsync(_folders!.DefaultFolder);

    private async Task ChangeAsync(string chosen)
    {
        var folders = _folders!;
        string folder = FolderCheck.Normalize(chosen), old = folders.Current;
        if (FolderCheck.Same(folder, old) && !folders.SettingsBroken) { _ = CheckAsync(); return; }
        _changing = true;
        ShowMove();
        try
        {
            if (await Task.Run(() => folders.Refuse(folder)) is { } code) { Fail(FolderCheck.Text(new FolderProblem(code), folder)); return; }
            var warnings = await Task.Run(() => FolderCheck.Warnings(folder).Select(w => FolderCheck.Text(new FolderProblem(w), folder)).ToList());
            if (!FluentMessageBox.Confirm(OwnerWindow, Caption, $"Lưu bài nộp vào \"{folder}\"?\n\nBài nộp từ bây giờ sẽ vào thư mục này. Bài đã nộp vẫn ở chỗ cũ và vẫn mở được."
                    + (warnings.Count > 0 ? "\n\n" + string.Join("\n\n", warnings) : ""), "Đổi thư mục", image: warnings.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Question)) return;
            if (await FolderCheck.TryWriteAsync(folder) is { } problem) { Fail(FolderCheck.Text(problem, folder)); return; }
            await Task.Run(() => folders.Change(folder));
            _audit.Append("submissions.folder", new { from = old, to = folder });
            _log.LogInformation("Đổi thư mục bài nộp từ {Old} sang {New}.", old, folder);
        }
        catch (Exception ex) when (FolderCheck.IsWriteError(ex) || ex is ArgumentException)
        {
            _log.LogError(ex, "Không đổi được thư mục bài nộp");
            Fail($"Không lưu được thiết lập nên vẫn dùng thư mục cũ. Hãy chạy lại trình cài QLPM Giáo viên để đổi.\n\n{ex.Message}");
        }
        finally
        {
            _changing = false;
            ShowMove();
        }
    }

    private void Fail(string text) => FluentMessageBox.Show(OwnerWindow, text, Caption, MessageBoxButton.OK, MessageBoxImage.Warning);

    private async void Open_Click(object sender, RoutedEventArgs e)
    {
        string folder = _folders!.Current;
        try
        {
            await Task.Run(() => Directory.CreateDirectory(folder));
            AssignmentsPage.OpenFolder(OwnerWindow, folder);
        }
        catch (Exception ex) when (FolderCheck.IsWriteError(ex)) { Fail(FolderCheck.Text(new FolderProblem(FolderCheck.CannotCreate, FolderCheck.Explain(ex)), folder)); }
    }

    private async void Move_Click(object sender, RoutedEventArgs e)
    {
        var from = _old;
        string to = _folders!.Current;
        MoveButton.IsEnabled = false;
        try
        {
            var (files, bytes) = await Task.Run(() => SubmissionMover.Measure(from));
            if (!FluentMessageBox.Confirm(OwnerWindow, "Chuyển bài nộp", $"Chuyển {files} file ({AttachedFile.FormatSize(bytes)}) từ {string.Join(", ", from.Select(f => $"\"{f}\""))} sang \"{to}\"?\n\n"
                    + "Mỗi bài được chép và kiểm tra trước khi xóa bản cũ. Phòng máy vẫn dùng được trong lúc chuyển.", "Chuyển")) return;
        }
        finally { MoveButton.IsEnabled = true; }
        await _moves.RunAsync(OwnerWindow, from);
        Queue();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => _moves.Cancel();
}
