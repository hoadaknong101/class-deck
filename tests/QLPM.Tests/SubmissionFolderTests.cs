using System.Text.Json;
using QLPM.Core.Admin;
using QLPM.Core.Backup;
using QLPM.Core.Classroom;
using QLPM.Core.Protocol;

namespace QLPM.Tests;

/// <summary>specs/005-thu-muc-bai-nop. Nơi hỏng được giả bằng một file chiếm đúng chỗ thư mục: ghi vào đó lỗi trên mọi hệ điều hành, kể cả với admin.</summary>
public class SubmissionFolderTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 8, 0, 0, TimeSpan.Zero);
    private readonly TempDir _dir = new();
    private readonly FakeTime _time = new(Now);
    private int _temp;

    public void Dispose() => _dir.Dispose();

    private string SettingsFile => _dir.File("bai-nop.json");
    private SubmissionFolders Folders() => new(SettingsFile, _dir.File("mac-dinh"), _dir.File("tam"), _time);
    private AssignmentBook Book(SubmissionFolders folders) => new(_dir.File("state"), folders, _time);

    private static AssignmentArgs Args(string title = "Bài 1") => new(StreamIds.New(), title, null, [], null);

    private (SubmitMessage Message, string[] Paths) Submit(string id, params string[] contents)
    {
        var paths = contents.Select(c =>
        {
            string path = _dir.File($"nhan-{_temp++}.part");
            File.WriteAllText(path, c);
            return path;
        }).ToArray();
        return (new SubmitMessage(id, StreamIds.New(), "Nguyễn Văn An", contents.Select((c, i) => new AssignmentFile(StreamIds.New(), $"bai{i}.txt", c.Length, new string('a', 64))).ToList()), paths);
    }

    private SubmissionRecord Accept(AssignmentBook book, string id, string machine, params string[] contents)
    {
        var (message, paths) = Submit(id, contents);
        var (error, record) = book.Accept(machine, message, paths);
        Assert.Null(error);
        return record!;
    }

    private static List<string> Texts(string folder) => Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(File.ReadAllText).ToList();

    // ───────────── Thiết lập ─────────────

    [Fact]
    public void No_File_Means_Default_And_Changes_Are_Remembered()
    {
        var folders = Folders();
        Assert.Equal(_dir.File("mac-dinh"), folders.Current);
        Assert.False(folders.SettingsBroken);

        folders.Change(_dir.File("moi"));
        folders.Change(_dir.File("mac-dinh"));
        folders.Change(_dir.File("moi") + Path.DirectorySeparatorChar);
        var again = Folders();
        Assert.Equal(_dir.File("moi"), again.Current);
        Assert.Equal([_dir.File("mac-dinh")], again.Previous);

        again.Forget(_dir.File("mac-dinh"));
        Assert.Empty(Folders().Previous);
    }

    [Fact]
    public void Broken_Settings_Use_Default_And_Keep_The_File()
    {
        File.WriteAllText(SettingsFile, "{ hỏng");
        var folders = Folders();
        Assert.True(folders.SettingsBroken);
        Assert.Equal(_dir.File("mac-dinh"), folders.Current);
        Assert.Equal("{ hỏng", File.ReadAllText(SettingsFile));

        folders.Change(_dir.File("moi"));
        Assert.False(folders.SettingsBroken);
        Assert.Equal("{ hỏng", File.ReadAllText(Assert.Single(Directory.GetFiles(_dir.Path, "bai-nop.json.hong-*"))));
        Assert.Equal(_dir.File("moi"), Folders().Current);
    }

    /// <summary>File do trình cài (PowerShell 5) ghi có BOM.</summary>
    [Fact]
    public void Settings_Written_By_Setup_Are_Read()
    {
        string json = JsonSerializer.Serialize(new { format = 1, folder = _dir.File("Bài nộp lớp 10's"), previous = new[] { _dir.File("cu") }, changedAt = "2026-12-28T08:00:00Z", changedBy = "setup" });
        File.WriteAllText(SettingsFile, json, new System.Text.UTF8Encoding(true));
        var folders = Folders();
        Assert.Equal(_dir.File("Bài nộp lớp 10's"), folders.Current);
        Assert.Equal([_dir.File("cu")], folders.Previous);
    }

    [Fact]
    public void Bad_Folders_Are_Refused()
    {
        Assert.Equal(FolderCheck.NotAbsolute, FolderCheck.Refuse(""));
        Assert.Equal(FolderCheck.NotAbsolute, FolderCheck.Refuse("Bài nộp"));
        Assert.Equal(FolderCheck.TooLong, FolderCheck.Refuse(Path.Combine(Path.GetTempPath(), new string('a', 100))));
        Assert.Equal(FolderCheck.SystemFolder, FolderCheck.Refuse(_dir.File("cam/con"), forbidden: [_dir.File("cam")]));
        Assert.Equal(FolderCheck.SystemFolder, FolderCheck.Refuse(_dir.File("cam"), forbidden: [_dir.File("cam")]));
        Assert.Null(FolderCheck.Refuse(_dir.File("cam-khac"), forbidden: [_dir.File("cam")]));

        var folders = Folders();
        Assert.Equal(FolderCheck.Nested, folders.Refuse(_dir.File("mac-dinh/con")));
        Assert.Equal(FolderCheck.Nested, folders.Refuse(_dir.Path));
        Assert.Null(folders.Refuse(_dir.File("mac-dinh")));
        Assert.Throws<ArgumentException>(() => folders.Change(_dir.File("tam/con")));
        Assert.Equal(_dir.File("mac-dinh"), folders.Current);
    }

    [Fact]
    public void Link_Into_A_Forbidden_Folder_Is_Refused()
    {
        Directory.CreateDirectory(_dir.File("cam"));
        try { Directory.CreateSymbolicLink(_dir.File("vong"), _dir.File("cam")); }
        catch (IOException) when (OperatingSystem.IsWindows()) // tài khoản thường không tạo được symlink, junction thì được
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{_dir.File("vong")}\" \"{_dir.File("cam")}\"") { CreateNoWindow = true })!;
            p.WaitForExit();
        }
        Assert.True(Directory.Exists(_dir.File("vong")));
        Assert.Equal(FolderCheck.SystemFolder, FolderCheck.Refuse(_dir.File("vong/bai nop"), forbidden: [_dir.File("cam")]));
        Directory.Delete(_dir.File("vong"));
    }

    [Fact]
    public void Windows_Program_And_Qlpm_Folders_Are_Refused()
    {
        if (!OperatingSystem.IsWindows()) return;
        foreach (string path in new[] { @"C:\Windows\Temp\x", @"C:\Program Files\QLPM\bai", @"C:\QLPM", @"C:\QLPM\Đề thi", @"\\?\C:\Windows" })
            Assert.NotNull(FolderCheck.Refuse(path));
        Assert.Null(FolderCheck.Refuse(QLPM.Core.QlpmPaths.SubmissionsDir));
        Assert.Equal(@"D:\QLPM\Bài nộp", FolderCheck.Normalize(@" ""D:\"" "));
        Assert.Equal(@"D:\Bài nộp", FolderCheck.Normalize(@"D:\Bài nộp\"));
        Assert.Contains(FolderCheck.Network, FolderCheck.Warnings(@"\\may-chu\bai nop"));
        Assert.Contains(FolderCheck.PersonalFolder, FolderCheck.Warnings(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Bài nộp")));
    }

    [Fact]
    public async Task Write_Test_Leaves_Nothing_Behind()
    {
        Assert.Null(FolderCheck.TryWrite(_dir.File("a/b")));
        Assert.Empty(Directory.GetFileSystemEntries(_dir.File("a/b")));

        File.WriteAllText(_dir.File("chan"), "");
        Assert.Equal(FolderCheck.CannotCreate, FolderCheck.TryWrite(_dir.File("chan/con"))!.Code);

        var slow = await FolderCheck.TryWriteAsync(_dir.File("a"), TimeSpan.FromMilliseconds(50), _ => { Thread.Sleep(1000); return null; });
        Assert.Equal(new FolderProblem(FolderCheck.CannotWrite, "ổ đĩa không trả lời"), slow);
    }

    // ───────────── Nhận bài ─────────────

    [Fact]
    public void Change_Applies_To_The_Next_Submission_And_Old_Ones_Still_Open()
    {
        var folders = Folders();
        var book = Book(folders);
        var args = Args();
        book.Add(args, ["PC01", "PC02"], "10A1");
        var first = Accept(book, args.Id, "PC01", "một");
        folders.Change(_dir.File("moi"));
        var second = Accept(book, args.Id, "PC02", "hai");

        Assert.StartsWith(_dir.File("mac-dinh"), first.Folder);
        Assert.StartsWith(_dir.File("moi"), second.Folder);
        Assert.Equal(first.Folder, folders.Locate(first.Folder));
        Assert.Equal(2, book.PlacesOf(book.Get(args.Id)!).Count);
    }

    [Fact]
    public async Task Broken_Folder_Falls_Back_And_Recovers()
    {
        var folders = Folders();
        var book = Book(folders);
        var args = Args();
        book.Add(args, ["PC01"]);
        File.WriteAllText(_dir.File("mac-dinh"), "chiếm chỗ");

        var saved = Accept(book, args.Id, "PC01", "một", "hai", "ba");
        Assert.StartsWith(_dir.File("tam"), saved.Folder);
        Assert.Equal(["một", "hai", "ba"], Texts(saved.Folder));
        Assert.Equal(FolderCheck.CannotWrite, folders.Problem!.Code);
        Assert.Equal(1, folders.TemporaryCount());
        Assert.Contains("1 lần nộp đang lưu tạm", folders.Notice()!.Text);
        Assert.False(folders.Notice()!.CanMove);
        Assert.False(folders.RetryDue);
        _time.Now += SubmissionFolders.RetryAfter;
        Assert.True(folders.RetryDue);

        File.Delete(_dir.File("mac-dinh"));
        Assert.Null(await folders.CheckAsync());
        Assert.Null(folders.Problem);
        Assert.True(folders.Notice()!.CanMove);
        SubmissionMover.Move([folders.Fallback], folders.Current);
        Assert.Null(folders.Notice());
        Assert.StartsWith(_dir.File("mac-dinh"), folders.Locate(saved.Folder));
        Assert.StartsWith(_dir.File("mac-dinh"), Accept(book, args.Id, "PC01", "bốn").Folder);
    }

    /// <summary>Hỏng ở file thứ hai: nơi đang dùng không còn phần dở, nơi lưu tạm có đủ ba file.</summary>
    [Fact]
    public void Failure_In_The_Middle_Keeps_Every_File()
    {
        var folders = Folders();
        var book = Book(folders);
        var args = Args();
        book.Add(args, ["PC01"]);
        var (message, paths) = Submit(args.Id, "một", "hai", "ba");
        // Tên file thứ hai trùng file thứ nhất ở nơi đang dùng: chỉ thử được qua bản chép dở, nên chặn bằng thư mục đích của lần nộp
        string blocked = Path.Combine(folders.Current, SubmissionMover.PartPrefix + message.SubmissionId, message.Files[1].Name);
        Directory.CreateDirectory(blocked);

        Assert.Null(book.Accept("PC01", message, paths).Error);
        var saved = Assert.Single(book.Get(args.Id)!.Submissions);
        Assert.StartsWith(_dir.File("tam"), saved.Folder);
        Assert.Equal(["một", "hai", "ba"], Texts(saved.Folder));
        Assert.Empty(Directory.GetFileSystemEntries(folders.Current));
    }

    [Fact]
    public void Nowhere_To_Save_Rejects_And_Names_The_Machine()
    {
        File.WriteAllText(_dir.File("mac-dinh"), "");
        File.WriteAllText(_dir.File("tam"), "");
        var folders = Folders();
        var book = Book(folders);
        var args = Args();
        book.Add(args, ["PC01"]); // FR-036: thư mục hỏng vẫn giao được
        Assert.Single(book.All);
        var (message, paths) = Submit(args.Id, "một");
        Assert.ThrowsAny<IOException>(() => book.Accept("PC01", message, paths));
        Assert.Equal(["PC01"], folders.Rejected);
        Assert.Contains("PC01", folders.Notice()!.Text);
        Assert.Empty(book.Get(args.Id)!.Submissions);
        Assert.All(paths, p => Assert.True(File.Exists(p)));

        File.Delete(_dir.File("tam"));
        Accept(book, args.Id, "PC01", "một");
        Assert.Empty(folders.Rejected);
    }

    [Fact]
    public void Same_Submission_Is_Not_Saved_Twice_In_Another_Folder()
    {
        var folders = Folders();
        var book = Book(folders);
        var args = Args();
        book.Add(args, ["PC01"]);
        var (message, paths) = Submit(args.Id, "một");
        Assert.Null(book.Accept("PC01", message, paths).Error);
        folders.Change(_dir.File("moi"));
        Assert.Equal("bad-id", book.Accept("PC01", message, paths).Error);
        Assert.Single(book.Get(args.Id)!.Submissions);
        Assert.False(Directory.Exists(_dir.File("moi")));
    }

    [Fact]
    public void Teacher_Side_Error_Is_Not_Blamed_On_The_Student_Pc() =>
        Assert.Equal("máy giáo viên không ghi được bài", AssignmentStatus.ErrorText(AssignmentStatus.TeacherIo, 50));

    [Fact]
    public void Old_Leftovers_Are_Cleaned()
    {
        var folders = Folders();
        foreach (string name in new[] { "cu", "moi" }) Directory.CreateDirectory(Path.Combine(folders.Current, SubmissionMover.PartPrefix + name));
        Directory.SetLastWriteTimeUtc(Path.Combine(folders.Current, SubmissionMover.PartPrefix + "cu"), Now.UtcDateTime.AddDays(-2));
        Directory.SetLastWriteTimeUtc(Path.Combine(folders.Current, SubmissionMover.PartPrefix + "moi"), Now.UtcDateTime);
        folders.CleanLeftovers();
        Assert.EndsWith("moi", Assert.Single(Directory.GetDirectories(folders.Current)));
    }

    // ───────────── Tìm bài ─────────────

    [Theory]
    [InlineData("10A1")]
    [InlineData(null)]
    public void Hand_Copied_Or_Foreign_Folders_Are_Found(string? className)
    {
        var folders = Folders();
        var book = Book(folders);
        var args = Args();
        book.Add(args, ["PC01"], className);
        var saved = Accept(book, args.Id, "PC01", "một");
        folders.Change(_dir.File("moi"));
        Directory.Move(_dir.File("mac-dinh"), _dir.File("moi"));
        string found = folders.Locate(saved.Folder)!;
        Assert.StartsWith(_dir.File("moi"), found);
        Assert.Equal(["một"], Texts(found));
        // bản ghi khôi phục từ máy khác
        Assert.Equal(found, folders.Locate(@"E:\Khác\" + Path.GetRelativePath(_dir.File("moi"), found).Replace('/', '\\')));
        Assert.Null(folders.Locate(@"E:\Khác\Bài lạ\PC01"));
    }

    // ───────────── Sao lưu ─────────────

    [Fact]
    public void Backup_Has_Submissions_From_Every_Folder_And_Restore_Uses_The_Folder_Of_That_Pc()
    {
        var folders = Folders();
        var book = Book(folders);
        var args = Args();
        book.Add(args, ["PC01"]);
        Accept(book, args.Id, "PC01", "cũ");
        folders.Change(_dir.File("moi"));
        Accept(book, args.Id, "PC02", "mới");
        File.WriteAllText(_dir.File("chan"), "");
        folders.Change(_dir.File("hong"));
        File.WriteAllText(_dir.File("hong"), "");
        Accept(book, args.Id, "PC03", "tạm");
        Directory.CreateDirectory(Path.Combine(_dir.File("moi"), SubmissionMover.PartPrefix + "x"));
        File.WriteAllText(Path.Combine(_dir.File("moi"), SubmissionMover.PartPrefix + "x", "do.txt"), "dở");
        File.Delete(_dir.File("hong"));

        var roots = new BackupRoots(_dir.File("data"), _dir.File("files")) { SubmissionDirs = folders.All };
        string archive = _dir.File("a" + BackupArchive.Extension);
        var result = BackupArchive.Create(archive, roots, true, Now);
        Assert.Empty(result.Skipped);
        Assert.Equal(3, result.Manifest.Files.Count);

        var target = new BackupRoots(_dir.File("data2"), _dir.File("files2")) { SubmissionDirs = [_dir.File("o-d"), _dir.File("cu2")] };
        string existing = Path.Combine(_dir.File("cu2"), Path.GetRelativePath(_dir.File("mac-dinh"), Directory.GetFiles(_dir.File("mac-dinh"), "*", SearchOption.AllDirectories).Single()));
        Directory.CreateDirectory(Path.GetDirectoryName(existing)!);
        File.WriteAllText(existing, "cũ");
        new RestoreJob(target, _time).Prepare(archive);
        var outcome = new RestoreJob(target, _time).Apply()!;
        Assert.Null(outcome.Error);
        Assert.Equal((2, 0, 0), (outcome.SubmissionsAdded, outcome.SubmissionsKept, outcome.SubmissionsFailed));
        Assert.Equal(["mới", "tạm"], Texts(_dir.File("o-d")).Order(StringComparer.Ordinal).ToList());
        Assert.False(Directory.Exists(Path.Combine(_dir.File("files2"), "Bài nộp")));
    }

    [Fact]
    public void Same_Path_Different_Content_Is_Reported_Missing()
    {
        foreach (var (root, text) in new[] { ("a", "một"), ("b", "hai"), ("c", "một") })
        {
            Directory.CreateDirectory(_dir.File(root + "/Bài"));
            File.WriteAllText(_dir.File(root + "/Bài/x.txt"), text);
        }
        var roots = new BackupRoots(_dir.File("data"), _dir.File("files")) { SubmissionDirs = [_dir.File("a"), _dir.File("b"), _dir.File("c")] };
        var result = BackupArchive.Create(_dir.File("a" + BackupArchive.Extension), roots, true, Now);
        Assert.Single(result.Manifest.Files);
        Assert.Equal([Path.GetFullPath(_dir.File("b/Bài/x.txt"))], result.Skipped.Select(Path.GetFullPath));
    }

    [Fact]
    public void Restore_Stops_Before_Changing_Anything_When_Submissions_Cannot_Be_Written()
    {
        Directory.CreateDirectory(_dir.File("a"));
        File.WriteAllText(_dir.File("a/x.txt"), "một");
        string archive = _dir.File("a" + BackupArchive.Extension);
        BackupArchive.Create(archive, new BackupRoots(_dir.File("data"), _dir.File("files")) { SubmissionDirs = [_dir.File("a")] }, true, Now);
        File.WriteAllText(_dir.File("chan"), "");
        var job = new RestoreJob(new BackupRoots(_dir.File("data2"), _dir.File("files2")) { SubmissionDirs = [_dir.File("chan/con")] }, _time);
        Assert.Contains("thư mục bài nộp", Assert.Throws<BackupException>(() => job.Prepare(archive)).Message);
        Assert.False(job.IsPending);
    }

    // ───────────── Chuyển bài ─────────────

    private const string A = "10A1/Bài 1 (abc123)/PC01 - An - 20261228-080000", B = "Bài 2 (def456)/PC02 - Bình - 20261228-080100-1a2b3c4d";

    private void Put(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_dir.File(path))!);
        File.WriteAllText(_dir.File(path), text);
    }

    private void Fill()
    {
        Put($"cu/{A}/bai0.txt", "a0");
        Put($"cu/{A}/bai1.txt", "a1");
        Put($"cu/{A}/đã chấm/bai0.txt", "a2");
        Put($"cu/{B}/bai0.txt", "b0");
        Put("cu/10A1/ghi chú.txt", "n");
    }

    private SortedDictionary<string, string> Snapshot(string root)
    {
        var all = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (Directory.Exists(_dir.File(root)))
            foreach (string f in Directory.GetFiles(_dir.File(root), "*", SearchOption.AllDirectories)) all[Path.GetRelativePath(_dir.File(root), f)] = File.ReadAllText(f);
        return all;
    }

    [Fact]
    public void Move_Takes_Everything_And_Empties_The_Old_Folder()
    {
        Fill();
        var before = Snapshot("cu");
        Assert.Equal((5, 9L), SubmissionMover.Measure([_dir.File("cu")]));
        var result = SubmissionMover.Move([_dir.File("cu"), _dir.File("khong-co")], _dir.File("moi"));
        Assert.Equal((5, 0, 0, false), (result.Moved, result.Conflicts.Count, result.Failed.Count, result.Cancelled));
        Assert.Equal(before, Snapshot("moi"));
        Assert.False(SubmissionMover.HasFiles(_dir.File("cu")));
        Assert.Empty(Directory.GetFileSystemEntries(_dir.File("cu")));
    }

    [Fact]
    public void Move_Keeps_Both_Copies_When_Content_Differs()
    {
        Fill();
        Put($"moi/{A}/bai0.txt", "khác");
        Put($"moi/{B}/bai0.txt", "b0"); // trùng cả nội dung: lần chuyển trước dừng ngay trước khi xóa bản cũ
        var result = SubmissionMover.Move([_dir.File("cu")], _dir.File("moi"));
        Assert.Equal([Path.GetFullPath(_dir.File($"cu/{A}"))], result.Conflicts.Select(Path.GetFullPath));
        Assert.Equal(3, Directory.GetFiles(_dir.File($"cu/{A}"), "*", SearchOption.AllDirectories).Length);
        Assert.Equal("khác", File.ReadAllText(_dir.File($"moi/{A}/bai0.txt")));
        Assert.False(Directory.Exists(_dir.File($"cu/{B}")));
    }

    private sealed class PowerCut : Exception;

    /// <summary>SC-004: mất điện ở từng bước, chạy lại thì đủ file.</summary>
    [Fact]
    public void Move_Stopped_At_Any_Step_Then_Rerun_Loses_Nothing()
    {
        for (int stop = 1; ; stop++)
        {
            foreach (string d in new[] { "cu", "moi" }) if (Directory.Exists(_dir.File(d))) Directory.Delete(_dir.File(d), true);
            Fill();
            var before = Snapshot("cu");
            int n = 0;
            bool cut = false;
            try { SubmissionMover.Move([_dir.File("cu")], _dir.File("moi"), step: _ => { if (++n == stop) throw new PowerCut(); }); }
            catch (PowerCut) { cut = true; }
            var here = Snapshot("cu").Concat(Snapshot("moi")).Select(f => f.Value).ToHashSet();
            Assert.All(before.Values, v => Assert.Contains(v, here));
            Assert.Empty(SubmissionMover.Move([_dir.File("cu")], _dir.File("moi")).Conflicts);
            Assert.Equal(before, new(Snapshot("moi").Where(f => !f.Key.StartsWith('~') && !f.Key.Contains(".tmp-")).ToDictionary(), StringComparer.Ordinal));
            Assert.False(SubmissionMover.HasFiles(_dir.File("cu")));
            if (!cut) { Assert.True(stop > 10); return; }
        }
    }

    [Fact]
    public void Move_Can_Be_Cancelled_And_Continued()
    {
        Fill();
        var before = Snapshot("cu");
        using var cancel = new CancellationTokenSource();
        int n = 0;
        var result = SubmissionMover.Move([_dir.File("cu")], _dir.File("moi"), cancel: cancel.Token, step: _ => { if (++n == 2) cancel.Cancel(); });
        Assert.True(result.Cancelled);
        Assert.Equal(5, Snapshot("cu").Count + Snapshot("moi").Count);
        SubmissionMover.Move([_dir.File("cu")], _dir.File("moi"));
        Assert.Equal(before, Snapshot("moi"));
    }

    /// <summary>Windows: file đang mở trong Word không cho xóa. Cả lần nộp phải còn nguyên ở chỗ cũ, không có bản thứ hai.</summary>
    [Fact]
    public void Open_File_Leaves_The_Whole_Submission_In_Place()
    {
        if (!OperatingSystem.IsWindows()) return;
        Fill();
        using (new FileStream(_dir.File($"cu/{A}/bai1.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
        {
            var result = SubmissionMover.Move([_dir.File("cu")], _dir.File("moi"));
            Assert.Single(result.Failed);
            Assert.Equal(3, Directory.GetFiles(_dir.File($"cu/{A}"), "*", SearchOption.AllDirectories).Length);
            Assert.False(Directory.Exists(_dir.File($"moi/{A}")));
            Assert.True(Directory.Exists(_dir.File($"moi/{B}")));
        }
        Assert.Empty(SubmissionMover.Move([_dir.File("cu")], _dir.File("moi")).Failed);
    }
}
