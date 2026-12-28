using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using QLPM.Console.Common;
using QLPM.Console.Shell;
using QLPM.Core.Classroom;
using QLPM.Core.Protocol;
using QLPM.Core.Teacher;
using QLPM.Ui;

namespace QLPM.Console.Features.Assignments;

/// <summary>
/// Màn hình Giao bài: soạn, giao, theo dõi, nhắc, thu, đóng. Luật nằm ở <see cref="AssignmentBook"/>, <see cref="AssignmentStatus"/> và
/// <see cref="AssignmentDispatcher"/>; trang chỉ hiển thị và hỏi lại GV. Đặc tả: specs/001-giao-bai.
/// </summary>
public partial class AssignmentsPage : HostedPage
{
    /// <summary>Phần của cửa sổ chính mà trang cần.</summary>
    public interface IHost
    {
        /// <summary>Phòng đang mở, null khi chưa mở phòng.</summary>
        string? CurrentRoomId { get; }
        IReadOnlyList<string> OnlineMachines();
        /// <summary>Máy đang chọn ở Phòng máy, chỉ máy trực tuyến.</summary>
        IReadOnlyList<string> SelectedMachines();
        IReadOnlyList<SchoolClass> Classes();
        string DefaultClassName { get; }
        string DefaultTitle { get; }
        /// <summary>Máy vào, ra, đổi máy đang chọn, mở hoặc dừng phòng.</summary>
        event Action? MachinesChanged;
        /// <summary>Các máy trực tuyến trong danh sách chưa có khả năng này (bản Học sinh cũ).</summary>
        IReadOnlyList<string> MachinesWithout(IEnumerable<string> machines, string cap);
        /// <summary>Chuyển bài giữa các thư mục, dùng chung với thẻ trong Cài đặt.</summary>
        SubmissionMoves Moves { get; }
        /// <summary>Mở Cài đặt tại thẻ Thư mục bài nộp.</summary>
        void OpenSubmissionFolderSettings();
        /// <summary>Máy đang làm bài thi: không hiện gì che đề.</summary>
        bool IsInExam(string machine);
    }

    private const double NarrowWidth = 900;
    private const double GradingFullWidth = 1560; // đủ chỗ cho cả danh sách bài, bảng và khung chấm
    private readonly AssignmentBook _book;
    private readonly AssignmentDispatcher _dispatcher;
    private readonly ReturnDispatcher _returns;
    private readonly AssignmentDraftStore _drafts;
    private readonly AssignmentTemplateLibrary _templates;
    private readonly IHost _host;
    private readonly ILogger _log;
    private readonly ObservableCollection<AssignmentItem> _items = [];
    private readonly ObservableCollection<DetailItem> _rows = [];
    private bool _byStudent;
    private readonly ICollectionView _view;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) }; // nộp muộn, quá hạn, tự đóng, thu quá giờ đổi theo thời gian
    private string? _currentId;
    private string? _roomId;
    private string _note = "";
    private AssignmentComposer? _composer;
    private bool _composing, _syncing, _ready;
    private AssignmentGroups _group;
    private int _queued;

    public AssignmentsPage(AssignmentBook book, AssignmentDispatcher dispatcher, ReturnDispatcher returns, AssignmentDraftStore drafts, AssignmentTemplateLibrary templates, IHost host, ILogger log)
    {
        InitializeComponent();
        (_book, _dispatcher, _returns, _drafts, _templates, _host, _log) = (book, dispatcher, returns, drafts, templates, host, log);
        _grading = new GradePanel(book, dispatcher);
        _grading.Navigate += GoToRow;
        _grading.CloseRequested += () => ShowGrading(false);
        GradeHost.Content = _grading;
        AssignmentList.ItemsSource = _items;
        _view = new ListCollectionView(_rows) { Filter = r => InGroup((DetailItem)r) };
        Grid.ItemsSource = _view;
        _roomId = host.CurrentRoomId;
        RoomFilter.SelectedIndex = _roomId is null ? 1 : 0;
        _ready = true;

        var visible = Visible();
        ShowAssignment((visible.FirstOrDefault(r => !r.IsClosed(DateTimeOffset.UtcNow)) ?? visible.FirstOrDefault())?.Args.Id);

        book.Changed += Book_Changed;
        book.SubmissionAdded += Book_SubmissionAdded;
        dispatcher.Changed += Book_Changed;
        returns.SessionChanged += QueueRefresh;
        host.MachinesChanged += QueueRefresh;
        book.Folders.Changed += QueueFolderBar;
        host.Moves.Changed += QueueFolderBar;
        QueueFolderBar();
        _timer.Tick += (_, _) => { if (IsVisible) RefreshAll(); };
        IsVisibleChanged += (_, _) => { if (IsVisible) RefreshAll(); else SaveAll(); };
        RoutedEventHandler? first = null;
        first = (_, _) => { Loaded -= first; if (OwnerWindow is { } window) window.Closing += (_, _) => SaveAll(); }; // tắt Console khi đang gõ điểm hoặc soạn bài
        Loaded += first;
        _timer.Start();
        Closed += (_, _) =>
        {
            _timer.Stop();
            book.Changed -= Book_Changed;
            book.SubmissionAdded -= Book_SubmissionAdded;
            dispatcher.Changed -= Book_Changed;
            returns.SessionChanged -= QueueRefresh;
            SaveAll();
            _composer?.Detach();
            host.MachinesChanged -= QueueRefresh;
            book.Folders.Changed -= QueueFolderBar;
            host.Moves.Changed -= QueueFolderBar;
        };
    }

    // ───────────── Làm mới ─────────────

    private void Book_Changed(string id) => QueueRefresh();

    private void Book_SubmissionAdded(AssignmentRecord record, SubmissionRecord submission) => QueueRefresh();

    /// <summary>Gọi từ luồng bất kỳ. Cả lớp nộp cùng lúc thì gộp thành vài lần làm mới.</summary>
    private void QueueRefresh()
    {
        if (Interlocked.Exchange(ref _queued, 1) == 1) return;
        Dispatcher.BeginInvoke(async () =>
        {
            await Task.Delay(200);
            Interlocked.Exchange(ref _queued, 0);
            if (IsVisible) RefreshAll();
        });
    }

    private void RefreshAll()
    {
        if (!_ready) return;
        if (_host.CurrentRoomId != _roomId) // vừa mở, dừng hoặc đổi phòng
        {
            _roomId = _host.CurrentRoomId;
            _ready = false;
            RoomFilter.SelectedIndex = _roomId is null ? 1 : 0;
            _ready = true;
        }
        _composer?.UpdateTargets(_dispatcher.IsGiving);
        RefreshList();
        RefreshDetail();
    }

    private bool InRoom(AssignmentRecord record) => AssignmentBook.InRoom(record, _roomId);

    private List<AssignmentRecord> Visible()
    {
        string search = SearchInput.Text.Trim();
        var now = DateTimeOffset.UtcNow;
        return _book.All.OrderByDescending(r => r.GivenAt).Where(r =>
            (search.Length == 0 || r.Args.Title.Contains(search, StringComparison.CurrentCultureIgnoreCase) || r.ClassName?.Contains(search, StringComparison.CurrentCultureIgnoreCase) == true)
            && (StateFilter.SelectedIndex <= 0 || r.IsClosed(now) == (StateFilter.SelectedIndex == 2))
            && (RoomFilter.SelectedIndex == 1 || InRoom(r))).ToList();
    }

    private void RefreshList()
    {
        var records = Visible();
        var now = DateTimeOffset.UtcNow;
        _syncing = true;
        try
        {
            if (ShowsDrafts) { RefreshDrafts(); return; }
            if (!records.Select(r => r.Args.Id).SequenceEqual(_items.Select(i => i.Id)))
            {
                var old = _items.ToDictionary(i => i.Id);
                _items.Clear();
                foreach (var r in records) _items.Add(old.GetValueOrDefault(r.Args.Id) ?? new AssignmentItem(r.Args.Id));
            }
            for (int i = 0; i < records.Count; i++) _items[i].Update(records[i], now, _dispatcher.GivingId == records[i].Args.Id, showRoom: RoomFilter.SelectedIndex == 1);
            // Đang soạn thì không tô bài nào, để bấm lại đúng bài đang xem vẫn mở được nó
            AssignmentList.SelectedItem = _composing || _browsing ? null : _items.FirstOrDefault(i => i.Id == _currentId);
        }
        finally { _syncing = false; ShowListState(); }
    }

    private void ShowListState()
    {
        UpdateDraftCount();
        bool filtered = SearchInput.Text.Trim().Length > 0 || StateFilter.SelectedIndex > 0 || RoomFilter.SelectedIndex == 0;
        NoMatchPanel.Visibility = _items.Count == 0 && filtered && _book.All.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ComposeButton.Content = _composer is not null && !_composing ? "Tiếp tục soạn" : "Soạn bài mới";
        ComposeButton.IsEnabled = !_composing;
        TemplatesButton.IsEnabled = _composing || !_browsing;
    }

    private AssignmentRecord? Current => _currentId is { } id ? _book.Get(id) : null;

    private void RefreshDetail()
    {
        var record = _composing || _browsing ? null : Current;
        TemplatesHost.Visibility = _browsing && !_composing ? Visibility.Visible : Visibility.Collapsed;
        ComposerHost.Visibility = _composing ? Visibility.Visible : Visibility.Collapsed;
        DetailPanel.Visibility = record is not null ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Visibility = record is null && !_composing && !_browsing ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = _book.All.Count == 0 ? "Chưa giao bài nào. Bấm Soạn bài mới để bắt đầu." : "Chọn một bài ở danh sách bên trái.";
        if (record is null) return;

        var now = DateTimeOffset.UtcNow;
        bool giving = _dispatcher.GivingId == record.Args.Id, inRoom = InRoom(record);
        var online = Online(record);
        var header = new AssignmentItem(record.Args.Id);
        header.Update(record, now, giving, showRoom: false);
        StateTag.DataContext = header;
        TitleText.Text = record.Args.Title;
        TitleText.ToolTip = record.Args.Title;
        InfoText.Text = Describe(record, now);

        var rows = AssignmentStatus.Rows(record, now, _dispatcher.SendingMachines(record.Args.Id));
        var students = _byStudent ? AssignmentStatus.StudentRows(record, now) : [];
        SyncRows(_byStudent ? students.Select(r => r.Key).ToList() : rows.Select(r => r.Machine).ToList());
        bool regroup = false;
        // Bài có danh sách lớp thì chấm theo em, nên cách xem theo máy không có cột chấm
        bool canGrade = _byStudent || record.Roster.Count == 0;
        ScoreColumn.Visibility = GradeColumn.Visibility = GradeFilter.Visibility = canGrade ? Visibility.Visible : Visibility.Collapsed;
        var targets = canGrade || _isGrading ? AssignmentGrading.Targets(record, now) : [];
        for (int i = 0; i < _rows.Count; i++)
        {
            var before = _rows[i].Groups;
            if (_byStudent) _rows[i].Update(i, students[i], off: inRoom && !online.Contains(students[i].Machine), now);
            else _rows[i].Update(i, rows[i], off: inRoom && !online.Contains(rows[i].Machine), now);
            string beforeGrade = _rows[i].GradeState + _rows[i].HasNewerWork;
            UpdateGrade(record, targets, _rows[i], _byStudent ? AssignmentGrading.KeyOf(record, students[i]) : AssignmentGrading.MachineKey(rows[i].Machine));
            regroup |= before != _rows[i].Groups || beforeGrade != _rows[i].GradeState + _rows[i].HasNewerWork;
        }
        if (regroup && (_group != AssignmentGroups.None || GradeFilter.SelectedIndex > 0)) _view.Refresh();
        if (_isGrading && _grading.TargetKey is { } key && targets.FirstOrDefault(t => t.Key == key) is { } target) _grading.Show(record, target);
        NoRowsText.Visibility = _view.IsEmpty ? Visibility.Visible : Visibility.Collapsed;

        ViewPanel.Visibility = record.Roster.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        // Nhận bài và lỗi là chuyện của máy, nên hai số này luôn đếm máy
        var machines = AssignmentStatus.Count(rows);
        var c = _byStudent ? AssignmentStatus.Count(students) : machines;
        StatAll.Content = $"Tất cả {c.Total}";
        StatReceived.Content = $"Đã nhận {machines.Received}/{machines.Total}{(_byStudent ? " máy" : "")}";
        int outside = students.Count(r => r.Kind != StudentRowKind.Roster);
        StatSubmitted.Content = $"Đã nộp {c.Submitted}" + (outside > 0 ? $" ({outside} ngoài danh sách)" : "");
        StatLate.Content = $"Nộp muộn {c.Late}";
        StatMissing.Content = $"Chưa nộp {c.NotSubmitted}";
        StatError.Content = $"Có lỗi {machines.Error}{(_byStudent ? " máy" : "")}";
        int oldAgents = inRoom ? _host.MachinesWithout(rows.Select(r => r.Machine).Where(online.Contains), AgentCaps.Assignments2).Count : 0;
        OldAgentText.Visibility = oldAgents > 0 ? Visibility.Visible : Visibility.Collapsed;
        OldAgentText.Text = $"{oldAgents} máy chạy bản Học sinh cũ: bài trùng tên có thể lẫn thư mục. Cài bản mới cho các máy này.";
        RefreshActions(record, online, now);
    }

    /// <summary>Dòng mới chen vào đúng chỗ, dòng cũ giữ nguyên đối tượng nên không mất dòng đang chọn.</summary>
    private void SyncRows(List<string> keys)
    {
        if (keys.SequenceEqual(_rows.Select(r => r.Key), StringComparer.OrdinalIgnoreCase)) return;
        var wanted = keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var gone in _rows.Where(r => !wanted.Contains(r.Key)).ToList()) _rows.Remove(gone);
        for (int i = 0; i < keys.Count; i++)
        {
            int at = -1;
            for (int j = i; j < _rows.Count && at < 0; j++) if (string.Equals(_rows[j].Key, keys[i], StringComparison.OrdinalIgnoreCase)) at = j;
            if (at < 0) _rows.Insert(i, new DetailItem(keys[i]));
            else if (at != i) _rows.Move(at, i);
        }
    }

    private void SetView(bool byStudent)
    {
        _byStudent = byStudent;
        NumberColumn.Visibility = byStudent ? Visibility.Visible : Visibility.Collapsed;
        MachineColumn.DisplayIndex = byStudent ? 2 : 0;
        MachineColumn.Width = byStudent ? 150 : 110;
        Grid.FrozenColumnCount = byStudent ? 2 : 1;
        foreach (var column in Grid.Columns) column.SortDirection = null;
        _view.SortDescriptions.Clear(); // khóa sắp xếp của cách xem kia không còn nghĩa
        _rows.Clear();
    }

    private void View_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready || _byStudent == (sender == ByStudentOption)) return;
        if (sender == ByMachineOption && Current?.Roster.Count > 0)
        {
            _ready = false;
            GradeFilter.SelectedIndex = 0;
            _ready = true;
            ShowGrading(false);
        }
        SetView(sender == ByStudentOption);
        RefreshDetail();
    }

    private static string Describe(AssignmentRecord record, DateTimeOffset now)
    {
        var parts = new List<string>();
        if (record.ClassName is { Length: > 0 } name) parts.Add(name.StartsWith("Lớp", StringComparison.CurrentCultureIgnoreCase) ? name : "Lớp " + name);
        parts.Add($"giao {record.GivenAt.ToLocalTime():HH:mm dd/MM}");
        parts.Add(record.Args.Due is { } due ? $"hạn {AssignmentItem.When(due, now)}" : "không hạn");
        if (record.CloseAtDue && !record.IsClosed(now)) parts.Add("tự đóng khi hết hạn");
        if (record.Args.Files.Count > 0) parts.Add($"{record.Args.Files.Count} file kèm");
        return string.Join(" · ", parts);
    }

    private HashSet<string> Online(AssignmentRecord record) => InRoom(record) ? _host.OnlineMachines().ToHashSet(StringComparer.OrdinalIgnoreCase) : [];

    private List<string> SelectedRowMachines() =>
        Grid.SelectedItems.Cast<DetailItem>().Select(r => r.Machine).Where(m => m.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>FR-040: có chọn dòng thì các máy đó, không thì mọi máy đã nhận mà chưa nộp. Skipped là máy phải bỏ qua vì không trực tuyến.</summary>
    private (List<string> Targets, int Skipped) CollectTargets(AssignmentRecord record, HashSet<string> online)
    {
        var selected = SelectedRowMachines();
        var wanted = Grid.SelectedItems.Count > 0 ? selected.Where(m => AssignmentStatus.HasAssignment(record, m)).ToList()
            : record.Recipients.Select(r => r.Machine).Where(m => AssignmentStatus.NeedsSubmission(record, m)).ToList();
        var targets = wanted.Where(online.Contains).ToList();
        return (targets, wanted.Count - targets.Count);
    }

    private static List<string> RemindTargets(AssignmentRecord record, IEnumerable<string> online) => online.Where(m => AssignmentStatus.NeedsSubmission(record, m)).ToList();

    private void RefreshActions(AssignmentRecord record, HashSet<string> online, DateTimeOffset now)
    {
        bool inRoom = InRoom(record), closed = record.IsClosed(now);
        string? wrongRoom = inRoom ? null : _roomId is null ? "Chưa mở phòng." : $"Bài này của phòng {record.RoomId}.";
        int selected = Grid.SelectedItems.Count;

        int collect = CollectTargets(record, online).Targets.Count;
        CollectButton.Content = selected > 0 && collect > 0 ? $"Thu bài {collect} máy" : "Thu bài";
        CollectButton.IsEnabled = collect > 0;
        CollectButton.ToolTip = collect > 0 ? "Máy học sinh nén thư mục bài và gửi về" : wrongRoom ?? "Không có máy trực tuyến nào để thu.";

        int remind = RemindTargets(record, online).Count;
        RemindButton.IsEnabled = remind > 0;
        RemindButton.ToolTip = remind > 0 ? $"Gửi tin nhắn tới {remind} máy chưa nộp" : wrongRoom ?? "Không có máy trực tuyến nào chưa nộp.";

        RefreshReturnActions(record, online, wrongRoom);

        int resend = AssignmentStatus.ResendTargets(record, online).Count;
        ResendButton.Content = resend > 0 ? $"Giao tiếp cho {resend} máy" : "Giao tiếp";
        ResendButton.IsEnabled = resend > 0 && !closed && !_dispatcher.IsGiving;
        ResendButton.ToolTip = wrongRoom ?? (closed ? "Mở lại nhận bài để giao tiếp."
            : _dispatcher.IsGiving ? "Đang giao bài, chờ xong rồi giao tiếp."
            : resend == 0 ? "Mọi máy trực tuyến đã nhận bài."
            : "Gửi cho máy trực tuyến chưa nhận được, không gửi lại máy đã nhận");

        CloseButton.Content = closed ? "Mở lại nhận bài" : "Đóng nhận bài";
        CloseButton.ToolTip = closed ? "Học sinh nộp được trở lại" : "Học sinh không tự nộp được nữa, giáo viên vẫn thu bài được";

        NoteText.Text = !inRoom ? _roomId is null ? "Chưa mở phòng. Mở phòng để thu bài hoặc giao tiếp." : $"Bài này của phòng {record.RoomId}. Mở phòng đó để thu bài hoặc giao tiếp."
            : selected > 0 ? $"Đang chọn {selected} {(_byStudent ? "em" : "máy")}." + NoMachineText() + " Bấm Esc để bỏ chọn."
            : _note.Length > 0 ? _note
            : "Bấm vào số liệu để lọc. Nhấp đúp một dòng để mở thư mục bài nộp.";
    }

    /// <summary>Em chưa chọn tên thì không biết ngồi máy nào, nên không thu hay nhắc riêng được.</summary>
    private string NoMachineText()
    {
        int none = Grid.SelectedItems.Cast<DetailItem>().Count(r => r.Machine.Length == 0);
        return none == 0 ? "" : $" {none} em chưa chọn tên trên máy nào nên không thu hay nhắc riêng được.";
    }

    // ───────────── Danh sách và khung ─────────────

    private void Page_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateLayoutWidths();

    private void UpdateLayoutWidths()
    {
        bool narrow = ActualWidth < NarrowWidth;
        bool hideList = _isGrading && ActualWidth < GradingFullWidth;
        ListCard.Visibility = hideList ? Visibility.Collapsed : Visibility.Visible;
        GapColumn.Width = new GridLength(hideList ? 0 : 10);
        ListColumn.Width = new GridLength(hideList ? 0 : narrow ? 240 : 300);
        FilterPanel.Columns = narrow ? 1 : 2;
    }

    private void Page_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.N || Keyboard.Modifiers != ModifierKeys.Control) return;
        e.Handled = true;
        if (!_composing) Compose_Click(sender, e);
    }

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        e.Handled = true; // không để SelectionChanged nổi lên TabControl
        if (_ready) RefreshList();
    }

    private void ClearFilter_Click(object sender, RoutedEventArgs e) => ClearFilter();

    private void ClearFilter()
    {
        _ready = false;
        SearchInput.Text = "";
        StateFilter.SelectedIndex = 0;
        RoomFilter.SelectedIndex = 1;
        _ready = true;
        RefreshList();
    }

    private void AssignmentList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        e.Handled = true;
        if (_syncing || AssignmentList.SelectedItem is not AssignmentItem item) return;
        if (item.IsDraft) OpenDraft(item.Id);
        else ShowAssignment(item.Id);
    }

    private void ShowAssignment(string? id)
    {
        if (id != _currentId)
        {
            if (!_grading.Save()) { RefreshList(); return; } // điểm sai: ở lại để GV sửa
            ShowGrading(false);
            _currentId = id;
            _note = "";
            _rows.Clear();
            StatAll.IsChecked = true;
            bool byStudent = id is not null && _book.Get(id)?.Roster.Count > 0;
            _ready = false;
            GradeFilter.SelectedIndex = 0;
            (byStudent ? ByStudentOption : ByMachineOption).IsChecked = true;
            _ready = true;
            if (byStudent != _byStudent) SetView(byStudent);
        }
        _composing = _browsing = false;
        RefreshAll();
    }

    private void Stat_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready || sender is not RadioButton { Tag: string tag }) return;
        _group = Enum.Parse<AssignmentGroups>(tag);
        if (_byStudent && _group is (AssignmentGroups.Received or AssignmentGroups.Error)) ByMachineOption.IsChecked = true; // hai nhóm này chỉ có theo máy
        _view.Refresh();
        RefreshDetail();
    }

    private void Note(string text)
    {
        _note = text;
        RefreshDetail();
    }

    // ───────────── Soạn và giao ─────────────

    private void Compose_Click(object sender, RoutedEventArgs e)
    {
        if (_composer is null) OpenComposer(new AssignmentComposer(_book, _drafts, _templates, _host));
        else { _composing = true; RefreshAll(); }
    }

    private void OpenComposer(AssignmentComposer composer)
    {
        _composer?.Detach();
        _composer = composer;
        _composer.Submitted += Composer_Submitted;
        _composer.Cancelled += () => { CloseComposer(); ShowAssignment(_currentId); };
        _composer.DraftCreated += RefreshList;
        ComposerHost.Content = _composer;
        _composing = true;
        _ = _book.Folders.CheckAsync(); // báo trước khi giao, đừng đợi tới lúc học sinh nộp
        RefreshAll();
    }

    private async void Composer_Submitted(ComposeResult result)
    {
        string id = result.Args.Id;
        if (_host.CurrentRoomId is not { } room)
        {
            _book.DiscardFiles(id);
            _composer?.ShowGeneralError("Chưa mở phòng.");
            return;
        }
        try { _book.Add(result.Args, result.Machines, result.ClassName, room, result.CloseAtDue, result.ClassId, result.Roster); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _book.DiscardFiles(id);
            _composer?.ShowGeneralError("Không lưu được bài: " + ex.Message);
            return;
        }
        if (_composer?.DraftId is { } draft) // bài đã nằm trong sổ, bản nháp không còn cần
            try { _drafts.Delete(draft); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log.LogWarning("Không xóa được bản nháp đã giao: {Error}", ex.Message); }
        CloseComposer();
        if (SearchInput.Text.Length > 0 || StateFilter.SelectedIndex > 0) // bài vừa giao phải thấy được trong danh sách
        {
            _ready = false;
            SearchInput.Text = "";
            StateFilter.SelectedIndex = 0;
            _ready = true;
        }
        ShowAssignment(id);
        await GiveAsync(id, result.Machines, resend: false);
    }

    private async Task GiveAsync(string id, IReadOnlyList<string> machines, bool resend)
    {
        try
        {
            var (ok, total) = await _dispatcher.GiveAsync(id, machines, resend);
            if (total == 0) return;
            string text = ok == total ? $"{ok} máy đã nhận bài lúc {DateTime.Now:HH:mm}." : $"{ok}/{total} máy nhận được bài. Bấm Giao tiếp để gửi lại cho máy còn thiếu.";
            if (id == _currentId) Note(text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Fail("Giao bài", ex); }
    }

    private void Fail(string caption, Exception ex)
    {
        _log.LogError("{Action}: không ghi được dữ liệu bài: {Error}", caption, ex.Message);
        FluentMessageBox.Show(OwnerWindow, "Không ghi được dữ liệu bài xuống đĩa.\n\n" + ex.Message, caption, MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private async void Resend_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } record) return;
        var targets = AssignmentStatus.ResendTargets(record, Online(record));
        var newcomers = targets.Where(m => record.Recipient(m) is null).Order(StringComparer.OrdinalIgnoreCase).ToList();
        var missing = targets.Except(newcomers).ToList();
        if (newcomers.Count > 0 && missing.Count > 0)
        {
            bool? all = FluentMessageBox.Choose(OwnerWindow, "Giao tiếp", $"{missing.Count} máy chưa nhận được bài và {newcomers.Count} máy mới vào phòng.", "Giao tất cả", "Chỉ máy chưa nhận", newcomers);
            if (all is null) return;
            if (all == false) targets = missing;
        }
        else if (newcomers.Count > 0 && !FluentMessageBox.Confirm(OwnerWindow, "Giao tiếp", $"Giao bài \"{record.Args.Title}\" cho {newcomers.Count} máy mới vào phòng?",
                     $"Giao cho {newcomers.Count} máy", details: newcomers, enterConfirms: false)) return;
        await GiveAsync(record.Args.Id, targets, resend: true);
    }

    // ───────────── Thu và nhắc ─────────────

    private async void Collect_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } record) return;
        var (targets, skipped) = CollectTargets(record, Online(record));
        if (targets.Count == 0) return;
        string text = $"Thu bài \"{record.Args.Title}\" từ {targets.Count} máy?\n\nMáy học sinh nén cả thư mục bài và gửi về. Học sinh thấy thông báo đã thu bài."
                      + (skipped > 0 ? $"\n\n{skipped} máy không trực tuyến sẽ không thu được." : "");
        if (!FluentMessageBox.Confirm(OwnerWindow, "Thu bài", text, "Thu bài", enterConfirms: false)) return;
        try
        {
            await _dispatcher.CollectAsync(record.Args.Id, targets);
            if (record.Args.Id == _currentId) Note($"Đã yêu cầu thu bài từ {targets.Count} máy lúc {DateTime.Now:HH:mm}. Xem cột Trạng thái để biết máy nào đã gửi về.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Fail("Thu bài", ex); }
    }

    private void Remind_Click(object sender, RoutedEventArgs e)
    {
        if (Current is { } record) Remind(record, RemindTargets(record, Online(record)));
    }

    private void RowRemind_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } record) return;
        var selected = SelectedRowMachines();
        Remind(record, RemindTargets(record, Online(record)).Where(m => selected.Contains(m, StringComparer.OrdinalIgnoreCase)).ToList());
    }

    private async void Remind(AssignmentRecord record, List<string> targets)
    {
        if (targets.Count == 0) return;
        var form = new FormDialog(OwnerWindow, "Nhắc nộp bài", $"Gửi cho {targets.Count} máy", 520, enterConfirms: false);
        string text = $"Các em nộp bài \"{record.Args.Title}\" nhé." + (record.Args.Due is { } due && due > DateTimeOffset.UtcNow ? $" Hạn nộp: {AssignmentItem.When(due, DateTimeOffset.UtcNow)}." : "");
        var box = form.AddTextBox("Nội dung", text, maxLength: 500);
        form.Validate = () => box.Text.Trim().Length == 0 ? "Hãy nhập nội dung nhắc." : null;
        if (form.ShowDialog() != true) return;
        int ok = await _dispatcher.RemindAsync(record.Args.Id, targets, box.Text.Trim());
        if (record.Args.Id == _currentId) Note(ok == targets.Count ? $"Đã nhắc {ok} máy lúc {DateTime.Now:HH:mm}." : $"Đã nhắc {ok}/{targets.Count} máy lúc {DateTime.Now:HH:mm}. Các máy còn lại không nhận được tin.");
    }

    // ───────────── Đóng, hạn, nhân bản, xóa ─────────────

    /// <summary>Chạy một thao tác đổi sổ, báo lỗi bằng chữ.</summary>
    private void Change(string caption, Func<string?> action)
    {
        try
        {
            string? text = action() switch
            {
                null => null,
                "unknown-assignment" => "Bài này không còn trong danh sách.",
                "assignment-closed" => "Bài đã đóng. Mở lại nhận bài rồi đặt hạn.",
                "unknown-submission" => "Lần nộp này không còn trong danh sách.",
                "bad-due" => "Giờ hết hạn phải sau giờ hiện tại.",
                "giving" => "Đang giao bài này. Chờ giao xong rồi xóa.",
                "collecting" => "Đang thu bài này. Chờ thu xong rồi xóa.",
                "nothing-graded" => "Chưa có em nào được chấm.",
                var code => $"Không làm được ({code}).",
            };
            if (text is not null) FluentMessageBox.Show(OwnerWindow, text, caption, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Fail(caption, ex); }
        RefreshAll();
    }

    private void CloseReopen_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } record) return;
        string id = record.Args.Id;
        if (record.IsClosed(DateTimeOffset.UtcNow)) { Change("Mở lại nhận bài", () => _dispatcher.Reopen(id)); return; }
        int missing = AssignmentStatus.Count(AssignmentStatus.Rows(record, DateTimeOffset.UtcNow)).NotSubmitted;
        string text = $"Đóng nhận bài \"{record.Args.Title}\"?\n\n" + (missing > 0 ? $"Còn {missing} máy chưa nộp. " : "") + "Học sinh sẽ không tự nộp được nữa, anh/chị vẫn thu bài được.";
        if (FluentMessageBox.Confirm(OwnerWindow, "Đóng nhận bài", text, "Đóng nhận bài", enterConfirms: false)) Change("Đóng nhận bài", () => _dispatcher.Close(id));
    }

    private void More_Click(object sender, RoutedEventArgs e)
    {
        if (MoreButton.ContextMenu is not { } menu) return;
        menu.PlacementTarget = MoreButton;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void More_Opened(object sender, RoutedEventArgs e)
    {
        bool closed = Current?.IsClosed(DateTimeOffset.UtcNow) == true;
        DueItem.IsEnabled = !closed;
        DueItem.ToolTip = closed ? "Mở lại nhận bài để đặt hạn." : null;
    }

    private void Due_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } record) return;
        var form = new FormDialog(OwnerWindow, "Đặt lại hạn nộp", "Lưu", 560);
        int old = _host.MachinesWithout(Online(record).Where(m => AssignmentStatus.HasAssignment(record, m)), AgentCaps.Assignments2).Count;
        if (old > 0) form.AddText($"{old} máy chạy bản Học sinh cũ nên vẫn hiện hạn cũ. Anh/chị nhắn cho các em ở máy đó biết.", hint: true);
        var editor = new DueEditor { Margin = new Thickness(0, old > 0 ? 12 : 0, 0, 0) };
        if (record.Args.Due is { } current && current > DateTimeOffset.UtcNow && current.ToLocalTime().Date == DateTime.Today) editor.Show(current);
        form.AddElement(editor);
        DateTimeOffset? due = null;
        form.Validate = () =>
        {
            (due, string? error) = editor.Read();
            if (error is not null) editor.FocusInput();
            return error;
        };
        if (form.ShowDialog() == true) Change("Đặt lại hạn nộp", () => _dispatcher.SetDue(record.Args.Id, due));
    }

    private void Duplicate_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } record) return;
        if (!PutAside()) return;
        var paths = _book.FilePaths(record);
        var content = new AssignmentDraft(StreamIds.New(), DateTimeOffset.UtcNow, record.Args.Title, null, null, record.Args.Instructions ?? "",
            paths?.Zip(record.Args.Files, (p, f) => new DraftFile(p, f.Name)).ToList() ?? [], DueKinds.None, null, null, false, record.Args.MaxSubmitMB);
        OpenComposer(new AssignmentComposer(_book, _drafts, _templates, _host, content, "Nhân bản bài"));
        if (paths is null) _composer!.ShowGeneralError("Không còn bản chép file kèm của bài này. Hãy thêm lại file.");
    }

    private void ShowInstructions_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } record) return;
        string text = string.IsNullOrWhiteSpace(record.Args.Instructions) ? "Bài này không có hướng dẫn." : record.Args.Instructions!;
        FluentMessageBox.ShowList(OwnerWindow, "Hướng dẫn và file kèm", $"{record.Args.Title}\n\n{text}" + (record.Args.Files.Count == 0 ? "\n\nKhông có file kèm." : ""),
            record.Args.Files.Select(f => $"{f.Name} ({AttachedFile.FormatSize(f.Size)})").ToList());
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (!_grading.Save() || Current is not { } record) return;
        int graded = record.Grades.Count(g => !g.IsEmpty);
        string text = $"Xóa bài \"{record.Args.Title}\" khỏi danh sách?\n\n"
            + (record.Submissions.Count > 0 ? $"{record.Submissions.Count} lần nộp trong thư mục bài nộp vẫn được giữ." : "Bài này chưa có lần nộp nào.")
            + (record.Args.Files.Count > 0 ? $" Bản chép file kèm ({AttachedFile.FormatSize(record.Args.Files.Sum(f => f.Size))}) sẽ bị xóa." : "")
            + (graded > 0 ? $"\n\nĐã có kết quả chấm của {graded} {(record.Roster.Count > 0 ? "em" : "máy")}. Điểm đi theo bài đã xóa, không còn xem được trong Console." : "");
        if (!FluentMessageBox.Confirm(OwnerWindow, "Xóa bài", text, "Xóa", FluentMessageBox.Kind.Danger)) return;
        Change("Xóa bài", () => _dispatcher.Delete(record.Args.Id));
        if (_book.Get(record.Args.Id) is not null) return;
        if (_returns.Session?.AssignmentId == record.Args.Id) _ = _returns.CloseAsync();
        ShowAssignment(Visible().FirstOrDefault()?.Args.Id);
    }

    // ───────────── Thư mục và bảng ─────────────

    private async void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } record) return;
        FolderButton.IsEnabled = false;
        try
        {
            var places = await Task.Run(() => _book.PlacesOf(record));
            if (places.Count > 1) // đổi thư mục giữa chừng, hoặc có bài đang lưu tạm
            {
                var menu = new ContextMenu { PlacementTarget = FolderButton, Placement = PlacementMode.Bottom };
                foreach (var (place, count) in places)
                {
                    var item = new MenuItem { Header = new TextBlock { Text = $"{place} · {count} lần nộp" } }; // TextBlock: dấu _ trong tên không thành phím tắt
                    item.Click += (_, _) => OpenFolder(OwnerWindow, place);
                    menu.Items.Add(item);
                }
                menu.IsOpen = true;
                return;
            }
            string folder = places.Count == 1 ? places[0].Folder : _book.FolderOf(record);
            await Task.Run(() => Directory.CreateDirectory(folder));
            OpenFolder(OwnerWindow, folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Fail("Mở thư mục", ex); }
        finally { FolderButton.IsEnabled = true; }
    }

    // ───────────── Cảnh báo thư mục bài nộp ─────────────

    private int _barQueued;

    /// <summary>Gọi từ luồng bất kỳ.</summary>
    private void QueueFolderBar()
    {
        if (Interlocked.Exchange(ref _barQueued, 1) == 1) return;
        Dispatcher.BeginInvoke(async () =>
        {
            await Task.Delay(200);
            Interlocked.Exchange(ref _barQueued, 0);
            var notice = await Task.Run(_book.Folders.Notice);
            string? progress = _host.Moves.ProgressText;
            FolderBar.Visibility = notice is null && progress is null ? Visibility.Collapsed : Visibility.Visible;
            FolderText.Text = progress ?? notice?.Text ?? "";
            FolderMoveButton.Content = progress is null ? "Chuyển vào thư mục bài nộp" : "Hủy";
            FolderMoveButton.Visibility = progress is not null || notice?.CanMove == true ? Visibility.Visible : Visibility.Collapsed;
            FolderRecheckButton.Visibility = progress is null && notice?.CanRecheck == true ? Visibility.Visible : Visibility.Collapsed;
            FolderChangeButton.Visibility = progress is null ? Visibility.Visible : Visibility.Collapsed;
        });
    }

    private async void FolderRecheck_Click(object sender, RoutedEventArgs e)
    {
        FolderRecheckButton.IsEnabled = false;
        try
        {
            if (await _book.Folders.CheckAsync() is null) _book.Folders.ClearRejected();
        }
        finally { FolderRecheckButton.IsEnabled = true; }
    }

    private void FolderChange_Click(object sender, RoutedEventArgs e) => _host.OpenSubmissionFolderSettings();

    private void FolderMove_Click(object sender, RoutedEventArgs e)
    {
        if (_host.Moves.ProgressText is not null) _host.Moves.Cancel();
        else _ = _host.Moves.RunAsync(OwnerWindow, [_book.Folders.Fallback]);
    }

    /// <summary>Mở thư mục của một lần nộp, tìm ở các nơi chứa bài nếu nó đã được chuyển.</summary>
    internal static async void OpenSubmission(Window? owner, SubmissionFolders folders, string recorded) =>
        OpenFolder(owner, await Task.Run(() => folders.Locate(recorded)) ?? recorded);

    internal static void OpenFolder(Window? owner, string folder)
    {
        if (Directory.Exists(folder)) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        else FluentMessageBox.Show(owner, "Không còn thư mục bài nộp này. Có thể nó đã bị xóa hoặc chuyển đi.", "Mở thư mục", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void OpenRowFolder(DetailItem? row)
    {
        if (row is null) return;
        if (row.Last is { } last) OpenSubmission(OwnerWindow, _book.Folders, last.Folder);
        else FluentMessageBox.Show(OwnerWindow, $"{(_byStudent ? row.Student : row.Machine)} chưa nộp bài nên chưa có thư mục.", "Mở thư mục", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        e.Handled = true;
        if (Current is not { } record) return;
        if (_isGrading && !_moving && Grid.SelectedItem is DetailItem { GradeKey.Length: > 0 } row && row.GradeKey != _grading.TargetKey) ShowTarget(record, row);
        RefreshActions(record, Online(record), DateTimeOffset.UtcNow);
    }

    private static DataGridRow? RowAt(object source)
    {
        var node = source as DependencyObject;
        while (node is not null and not DataGridRow) node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        return node as DataGridRow;
    }

    private void Grid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && RowAt(e.OriginalSource)?.Item is DetailItem row) OpenRowFolder(row);
    }

    private void Grid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Grid.SelectedItem is DetailItem row) OpenRowFolder(row);
        else if (e.Key == Key.Escape && Grid.SelectedItems.Count > 0) Grid.UnselectAll();
        else return;
        e.Handled = true;
    }

    // Chuột phải vào dòng chưa chọn thì chọn riêng dòng đó, để lệnh trong menu không chạy cho máy khác
    private void Grid_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (RowAt(e.OriginalSource) is not { IsSelected: false } row) return;
        Grid.UnselectAll();
        row.IsSelected = true;
        row.Focus();
    }

    private void Grid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (Current is not { } record || Grid.SelectedItem is not DetailItem row) { e.Handled = true; return; }
        var online = Online(record);
        var selected = SelectedRowMachines();
        bool single = Grid.SelectedItems.Count == 1 && row.Last is not null;
        RowFolderItem.IsEnabled = RowHistoryItem.IsEnabled = single;
        RowAssignItem.Visibility = record.Roster.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RowAssignItem.IsEnabled = single;
        string? holder = HolderOf(record, row);
        RowReleaseItem.Visibility = holder is null ? Visibility.Collapsed : Visibility.Visible;
        RowReleaseItem.Header = "Gỡ khỏi máy " + holder;
        RowCollectItem.IsEnabled = CollectTargets(record, online).Targets.Count > 0;
        RowRemindItem.IsEnabled = RemindTargets(record, online).Any(m => selected.Contains(m, StringComparer.OrdinalIgnoreCase));
    }

    private void RowFolder_Click(object sender, RoutedEventArgs e) => OpenRowFolder(Grid.SelectedItem as DetailItem);

    private void RowHistory_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } record || Grid.SelectedItem is not DetailItem row) return;
        new SubmissionHistoryWindow(_book.Folders, record, _byStudent ? row.Student : row.Machine, _byStudent && int.TryParse(row.Number, out int no)
            ? record.Submissions.Where(s => AssignmentRoster.Of(s).Any(p => p.No == no))
            : record.Submissions.Where(s => string.Equals(s.Machine, row.Machine, StringComparison.OrdinalIgnoreCase))) { Owner = OwnerWindow }.ShowDialog();
    }

    /// <summary>Gán lần nộp mới nhất của dòng cho một hoặc hai em trong danh sách lớp.</summary>
    private void RowAssign_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } record || Grid.SelectedItem is not DetailItem { Last: { } last }) return;
        const string none = "Không có";
        var names = record.Roster.Select(s => $"{s.No}. {s.FullName}").ToList();
        string? NameOf(int index) => AssignmentRoster.Of(last).Where(p => p.No is not null).ElementAtOrDefault(index) is { No: { } no } ? names.ElementAtOrDefault(no - 1) : null;
        var form = new FormDialog(OwnerWindow, "Gán cho học sinh", "Gán", 520);
        form.AddText($"Bài {(last.Collected ? "thu" : "nộp")} từ {last.Machine} lúc {last.ReceivedAt.ToLocalTime():HH:mm dd/MM}, đang ghi tên: {last.StudentName}.", hint: true);
        var first = form.AddCombo("Học sinh", names, NameOf(0), editable: false);
        if (NameOf(0) is null) first.SelectedIndex = -1; // không điền sẵn em đầu danh sách: dễ gán nhầm
        var second = form.AddCombo("Bạn nộp chung", names.Prepend(none), NameOf(1) ?? none, editable: false);
        form.Validate = () => first.SelectedIndex < 0 ? "Hãy chọn một học sinh."
            : second.SelectedIndex - 1 == first.SelectedIndex ? "Hai bạn phải khác nhau." : null;
        if (form.ShowDialog() != true) return;
        var nos = new List<int> { record.Roster[first.SelectedIndex].No };
        if (second.SelectedIndex > 0) nos.Add(record.Roster[second.SelectedIndex - 1].No);
        Change("Gán cho học sinh", () => _dispatcher.AssignStudents(record.Args.Id, last.SubmissionId, nos));
    }
}
