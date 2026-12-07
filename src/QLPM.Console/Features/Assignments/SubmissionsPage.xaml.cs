using System.Diagnostics;
using System.IO;
using System.Windows;
using QLPM.Core.Classroom;
using QLPM.Console.Shell;

namespace QLPM.Console.Features.Assignments;

/// <summary>Danh sách bài nộp theo bài: máy nào đã nộp (lần cuối), máy nào chưa; thu bài; mở thư mục.</summary>
public partial class SubmissionsPage : HostedPage
{
    private readonly AssignmentBook _book;
    private readonly Func<AssignmentRecord, Task> _collect;

    public sealed record Row(string Machine, string Student, string Status, string Files, string Receipt, string? Folder);

    public SubmissionsPage(AssignmentBook book, Func<AssignmentRecord, Task> collect, string? selectId)
    {
        InitializeComponent();
        _book = book;
        _collect = collect;
        var all = book.All;
        foreach (var a in all) AssignmentBox.Items.Add(new Item(a.Args.Id, $"{(a.ClassName is { } c ? c + " · " : "")}{a.Args.Title} — giao {a.GivenAt.ToLocalTime():HH:mm dd/MM}, {a.Machines.Count} máy"));
        int index = all.ToList().FindIndex(a => a.Args.Id == selectId);
        if (AssignmentBox.Items.Count > 0) AssignmentBox.SelectedIndex = Math.Max(0, index);
        book.SubmissionAdded += OnSubmission;
        Closed += (_, _) => book.SubmissionAdded -= OnSubmission;
        CollectButton.IsEnabled = AssignmentBox.Items.Count > 0;
    }

    private sealed record Item(string Id, string Text) { public override string ToString() => Text; }

    private AssignmentRecord? Current => AssignmentBox.SelectedItem is Item item ? _book.Get(item.Id) : null;

    private void OnSubmission(AssignmentRecord record, SubmissionRecord _) =>
        Dispatcher.BeginInvoke(() => { if (Current?.Args.Id == record.Args.Id) Refresh(); });

    private void Assignment_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e) => Refresh();

    private void Refresh()
    {
        var record = Current;
        if (record is null) { Grid.ItemsSource = null; return; }
        var latest = record.Submissions.GroupBy(s => s.Machine, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderBy(s => s.ReceivedAt).ToList(), StringComparer.OrdinalIgnoreCase);
        var machines = record.Machines.Concat(latest.Keys).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(m => m, StringComparer.OrdinalIgnoreCase);
        var rows = machines.Select(m =>
        {
            if (!latest.TryGetValue(m, out var subs)) return new Row(m, "", "✗ chưa nộp", "", "", null);
            var last = subs[^1];
            string status = $"{(last.Collected ? "📥 GV thu" : "✔ đã nộp")} {last.ReceivedAt.ToLocalTime():HH:mm}" +
                            (subs.Count > 1 ? $" (lần {subs.Count})" : "") +
                            (record.Args.Due is { } due && last.ReceivedAt > due && !last.Collected ? " · trễ hạn" : "");
            return new Row(m, last.StudentName, status, string.Join(", ", last.Files), last.Receipt, last.Folder);
        }).ToList();
        Grid.ItemsSource = rows;
        int done = rows.Count(r => r.Folder is not null);
        SummaryText.Text = $"{done}/{rows.Count} máy đã nộp" + (record.Args.Due is { } d ? $" · hạn {d.ToLocalTime():HH:mm dd/MM}" : "") +
                           " · nhấp đúp một dòng để mở thư mục bài của máy đó";
    }

    private async void Collect_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } record) return;
        CollectButton.IsEnabled = false;
        try { await _collect(record); }
        finally { CollectButton.IsEnabled = true; }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        string folder = Current is { } r ? _book.FolderOf(r) : _book.SubmissionsRoot;
        Directory.CreateDirectory(folder);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }

    private void Grid_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (Grid.SelectedItem is Row { Folder: { } folder } && Directory.Exists(folder))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }
}
