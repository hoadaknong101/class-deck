using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using QLPM.Core;
using QLPM.Core.Admin;
using QLPM.Core.Backup;
using QLPM.Core.Classroom;

namespace QLPM.Tests;

public class BackupTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 8, 15, 0, TimeSpan.Zero);

    /// <summary>Một máy GV giả: hai thư mục gốc có đủ loại dữ liệu.</summary>
    private sealed class Pc : IDisposable
    {
        private readonly TempDir _dir = new();
        public Pc() => Roots = new BackupRoots(_dir.File("data"), _dir.File("files"));
        public BackupRoots Roots { get; }
        public string File(string name) => _dir.File(name);
        public string Archive => _dir.File("sao-luu" + BackupArchive.Extension);

        public void Write(string path, string text)
        {
            string full = Roots.Resolve(path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            System.IO.File.WriteAllText(full, text);
        }

        public Pc Fill(string mark)
        {
            var book = new ClassBook(Roots.Resolve("data/classes/classes.json"));
            book.SaveClass(new SchoolClass { Name = "6A1", Grade = "6", SchoolYear = "2026-2027", Note = mark, Students = [new() { FullName = "Học sinh " + mark }] });
            Write("data/assignments/a1.json", mark);
            Write("data/assignments/files/a1/đề bài.docx", mark);
            Write($"data/quizzes/{mark}.json", mark);
            Write("data/rooms/PHONG-1.json", mark);
            Write("data/teacher.json", mark);
            Write($"files/Đề thi/Đề {mark}.qlpmexam", mark);
            Write("files/Đề thi/Đã xóa/cũ.qlpmexam", mark);
            Write("files/Bài mẫu/Bài 1 (abc123)/bai-mau.json", mark);
            Write($"files/Bài nộp/6A1/Bài 1/{mark}/bai.docx", mark);
            // những thứ không được đưa vào file, cũng không được đụng tới khi khôi phục
            Write("data/teacher-identity.bin", "KHOA-" + mark);
            Write("data/bedrock-key.bin", "API-" + mark);
            Write("data/audit/console-audit.jsonl", "NHATKY-" + mark);
            return this;
        }

        /// <summary>Mọi file dữ liệu (không kể chỗ làm việc và bản tự lưu) → nội dung.</summary>
        public SortedDictionary<string, string> Snapshot(bool submissions = true, bool secrets = true)
        {
            var all = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var (root, prefix) in new[] { (Roots.DataDir, "data/"), (Roots.FilesDir, "files/") })
                foreach (string f in Directory.Exists(root) ? Directory.GetFiles(root, "*", SearchOption.AllDirectories) : [])
                {
                    string path = prefix + Path.GetRelativePath(root, f).Replace('\\', '/');
                    if (path.StartsWith("data/backups/")) continue;
                    if (!submissions && path.StartsWith(BackupArchive.SubmissionsUnit)) continue;
                    if (!secrets && !BackupArchive.ReplacedUnits.Append(BackupArchive.SubmissionsUnit).Any(u => path == u || path.StartsWith(u + "/"))) continue;
                    all[path] = Convert.ToHexString(System.IO.File.ReadAllBytes(f));
                }
            return all;
        }

        public BackupResult Save(bool submissions = true) => BackupArchive.Create(Archive, Roots, submissions, Now);
        public RestoreJob Job() => new(Roots, new FakeTime(Now)) { MoveAttempts = 1 };
        public void Dispose() => _dir.Dispose();
    }

    // ───────────── Sao lưu ─────────────

    [Fact]
    public void Units_Match_Where_The_App_Stores_Data()
    {
        var roots = BackupRoots.Default;
        Assert.Equal(ClassBook.DefaultPath, Path.Combine(roots.Resolve("data/classes"), "classes.json"));
        Assert.Equal(QLPM.Core.Config.TeacherSettings.DefaultPath, roots.Resolve(BackupArchive.SettingsUnit));
        Assert.Equal(Path.GetDirectoryName(RoomFiles.PathFor("P", "x")), roots.Resolve("data/rooms"));
        Assert.Equal(ExamLibrary.DefaultFolder, roots.Resolve("files/Đề thi"));
        Assert.Equal(QlpmPaths.TemplatesDir, roots.Resolve("files/Bài mẫu"));
        Assert.Equal(QlpmPaths.AiLessonsDir, roots.Resolve("files/Bài giảng AI"));
        Assert.Equal(SubmissionFolders.Load().Current, roots.Resolve(BackupArchive.SubmissionsUnit));
    }

    [Fact]
    public void Backup_And_Restore_On_A_New_Pc_Gives_Identical_Files()
    {
        using var old = new Pc().Fill("cu");
        using var fresh = new Pc();
        var result = old.Save();
        Assert.Empty(result.Skipped);
        Assert.Equal(new BackupCounts(1, 1, 1, 1, 1), result.Manifest.Counts);

        fresh.Job().Prepare(old.Archive);
        var outcome = fresh.Job().Apply()!;
        Assert.Null(outcome.Error);
        Assert.Equal(1, outcome.SubmissionsAdded);
        Assert.Equal(old.Snapshot(secrets: false), fresh.Snapshot());
        Assert.False(Directory.Exists(Path.Combine(fresh.Roots.FilesDir, ".khoi-phuc")));
        Assert.Null(fresh.Job().Apply());
    }

    [Fact]
    public void Backup_Has_No_Keys_Or_Audit_Log()
    {
        using var pc = new Pc().Fill("cu");
        pc.Write("data/classes/classes.json.tmp", "dở");
        pc.Write("data/assignments/files/a1/~$đề bài.docx", "khóa Word");
        pc.Save();
        using var zip = ZipFile.OpenRead(pc.Archive);
        Assert.All(zip.Entries, e =>
        {
            using var reader = new StreamReader(e.Open());
            Assert.DoesNotMatch("KHOA-|API-|NHATKY-|khóa Word|dở", reader.ReadToEnd());
        });
    }

    [Fact]
    public void Submissions_Are_Optional()
    {
        using var pc = new Pc().Fill("cu");
        var manifest = pc.Save(submissions: false).Manifest;
        Assert.False(manifest.HasSubmissions);
        Assert.DoesNotContain(manifest.Files, f => f.Path.StartsWith(BackupArchive.SubmissionsUnit));
    }

    [Fact]
    public void Cancelled_Backup_Keeps_The_Previous_File()
    {
        using var pc = new Pc().Fill("cu");
        File.WriteAllText(pc.Archive, "bản cũ");
        using var cancel = new CancellationTokenSource();
        var progress = new Immediate(p => { if (p.Done == 3) cancel.Cancel(); });
        Assert.ThrowsAny<OperationCanceledException>(() => BackupArchive.Create(pc.Archive, pc.Roots, true, Now, progress, cancel.Token));
        Assert.Equal("bản cũ", File.ReadAllText(pc.Archive));
        Assert.False(File.Exists(pc.Archive + ".tmp"));
    }

    [Fact]
    public void Linked_Folder_Is_Reported_As_Skipped()
    {
        if (OperatingSystem.IsWindows()) return; // tạo liên kết trên Windows cần quyền Admin
        using var pc = new Pc().Fill("cu");
        Directory.CreateSymbolicLink(pc.Roots.Resolve("files/Bài mẫu/liên kết"), Path.GetTempPath());
        Assert.Contains("liên kết", Assert.Single(pc.Save().Skipped));
    }

    private sealed class Immediate(Action<BackupProgress> report) : IProgress<BackupProgress>
    {
        public void Report(BackupProgress value) => report(value);
    }

    // ───────────── File hỏng, file giả ─────────────

    [Fact]
    public void Changed_Content_Is_Rejected_And_Nothing_Is_Touched()
    {
        using var pc = new Pc().Fill("cu");
        pc.Save();
        var before = pc.Snapshot();
        using (var zip = ZipFile.Open(pc.Archive, ZipArchiveMode.Update))
        {
            zip.GetEntry("data/quizzes/cu.json")!.Delete();
            using var w = new StreamWriter(zip.CreateEntry("data/quizzes/cu.json").Open());
            w.Write("10"); // cùng dung lượng, khác nội dung
        }
        var error = Assert.Throws<BackupException>(() => pc.Job().Prepare(pc.Archive));
        Assert.Contains("hỏng hoặc đã bị sửa", error.Message);
        Assert.False(pc.Job().IsPending);
        Assert.Equal(before, pc.Snapshot());
    }

    [Fact]
    public void Truncated_Or_Foreign_File_Is_Rejected()
    {
        using var pc = new Pc().Fill("cu");
        pc.Save();
        byte[] all = File.ReadAllBytes(pc.Archive);
        File.WriteAllBytes(pc.Archive, all[..(all.Length / 2)]);
        Assert.Throws<BackupException>(() => BackupArchive.ReadManifest(pc.Archive));
        File.Delete(pc.Archive);
        using (var zip = ZipFile.Open(pc.Archive, ZipArchiveMode.Create)) zip.CreateEntry("a.txt");
        Assert.Contains("không phải file sao lưu", Assert.Throws<BackupException>(() => BackupArchive.ReadManifest(pc.Archive)).Message);
    }

    [Theory]
    [InlineData("data/classes/../../../ngoai.txt")]
    [InlineData("data/classes/..\\ngoai.txt")]
    [InlineData("data/classes/C:/ngoai.txt")]
    [InlineData("data/classes//a.txt")]
    [InlineData("data/classes/NUL.txt")]
    [InlineData("data/classes/a.txt.")]
    [InlineData("data/teacher-identity.bin")]
    [InlineData("data/audit/console-audit.jsonl")]
    [InlineData("data/teacher.json/x")]
    [InlineData("/etc/passwd")]
    public void Bad_Path_Is_Rejected(string path)
    {
        using var pc = new Pc();
        WriteArchive(pc.Archive, m => m, (path, "x"));
        Assert.Throws<BackupException>(() => pc.Job().Prepare(pc.Archive));
        Assert.False(pc.Job().IsPending);
    }

    [Fact]
    public void Unknown_Unit_And_Newer_Version_Are_Rejected()
    {
        using var pc = new Pc();
        WriteArchive(pc.Archive, m => m with { Units = [.. m.Units, "data/audit"] });
        Assert.Throws<BackupException>(() => BackupArchive.ReadManifest(pc.Archive));
        WriteArchive(pc.Archive, m => m with { AppVersion = "99.0.0" });
        Assert.Contains("mới hơn", Assert.Throws<BackupException>(() => BackupArchive.ReadManifest(pc.Archive)).Message);
        WriteArchive(pc.Archive, m => m with { Format = 2 });
        Assert.Contains("mới hơn", Assert.Throws<BackupException>(() => BackupArchive.ReadManifest(pc.Archive)).Message);
        WriteArchive(pc.Archive, m => m, ("data/classes/a.json", "x")); // file tự dựng mà đúng dạng thì nhận
        Assert.Single(BackupArchive.Verify(pc.Archive).Files);
    }

    private static void WriteArchive(string path, Func<BackupManifest, BackupManifest> change, params (string Path, string Text)[] files)
    {
        File.Delete(path);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, text) in files)
            using (var w = new StreamWriter(zip.CreateEntry(name).Open())) w.Write(text);
        var manifest = change(new BackupManifest
        {
            Format = 1, AppVersion = QlpmPaths.ProductVersion, CreatedAt = Now, Units = [.. BackupArchive.ReplacedUnits],
            Files = files.Select(f => new BackupFile(f.Path, Encoding.UTF8.GetByteCount(f.Text), Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(f.Text))))).ToList(),
        });
        using var stream = zip.CreateEntry("manifest.json").Open();
        JsonSerializer.Serialize(stream, manifest, RoomFiles.Json);
    }

    // ───────────── Khôi phục ─────────────

    [Fact]
    public void Restore_Replaces_Data_Keeps_Submissions_And_Keys_And_Can_Be_Undone()
    {
        using var old = new Pc().Fill("cu");
        using var pc = new Pc().Fill("moi");
        old.Save();
        var before = pc.Snapshot();
        pc.Job().Prepare(old.Archive);
        Assert.Equal(before, WithoutWork(pc)); // chuẩn bị chưa đổi gì

        var outcome = pc.Job().Apply()!;
        Assert.Null(outcome.Error);
        var after = pc.Snapshot();
        foreach (var (path, content) in old.Snapshot(secrets: false)) Assert.Equal(content, after[path]);
        Assert.False(after.ContainsKey("data/quizzes/moi.json"));                       // dữ liệu mới hơn đã được thay
        Assert.True(after.ContainsKey("files/Bài nộp/6A1/Bài 1/moi/bai.docx"));          // bài nộp thì không mất
        Assert.Equal("KHOA-moi", File.ReadAllText(pc.Roots.Resolve("data/teacher-identity.bin")));
        Assert.Equal("NHATKY-moi", File.ReadAllText(pc.Roots.Resolve("data/audit/console-audit.jsonl")));

        pc.Job().Prepare(outcome.SafetyFile!);
        Assert.Null(pc.Job().Apply()!.Error);
        var undone = pc.Snapshot();
        Assert.True(undone.Remove("files/Bài nộp/6A1/Bài 1/cu/bai.docx"));
        Assert.Equal(before, undone);
    }

    private static SortedDictionary<string, string> WithoutWork(Pc pc)
    {
        var all = pc.Snapshot();
        foreach (string key in all.Keys.Where(k => k.StartsWith("data/restore/") || k.StartsWith("files/.khoi-phuc/")).ToList()) all.Remove(key);
        return all;
    }

    [Fact]
    public void Existing_Submission_Is_Never_Overwritten()
    {
        using var old = new Pc().Fill("cu");
        using var pc = new Pc().Fill("moi");
        old.Write("files/Bài nộp/6A1/chung.docx", "bản trong file sao lưu");
        old.Write("files/Bài nộp/6A1/giống.docx", "giống nhau");
        pc.Write("files/Bài nộp/6A1/chung.docx", "bản đang có trên máy");
        pc.Write("files/Bài nộp/6A1/giống.docx", "giống nhau");
        old.Save();
        pc.Job().Prepare(old.Archive);
        var outcome = pc.Job().Apply()!;
        Assert.Equal((1, 1, 0), (outcome.SubmissionsAdded, outcome.SubmissionsKept, outcome.SubmissionsFailed));
        Assert.Equal("bản đang có trên máy", File.ReadAllText(pc.Roots.Resolve("files/Bài nộp/6A1/chung.docx")));
    }

    [Fact]
    public void Item_Empty_In_Backup_Becomes_Empty()
    {
        using var empty = new Pc();
        using var pc = new Pc().Fill("moi");
        empty.Save();
        pc.Job().Prepare(empty.Archive);
        Assert.Null(pc.Job().Apply()!.Error);
        Assert.Empty(new ClassBook(pc.Roots.Resolve("data/classes/classes.json")).Classes);
        Assert.Equal("moi", File.ReadAllText(pc.Roots.Resolve("data/teacher.json"))); // bản sao lưu không có thiết lập thì giữ
    }

    private sealed class PowerCut : Exception;

    /// <summary>Mất điện trước lần đổi tên thứ n, với mọi n: lần mở sau phải ra dữ liệu mới trọn vẹn.</summary>
    [Fact]
    public void Power_Cut_At_Any_Step_Finishes_On_Next_Start()
    {
        using var old = new Pc().Fill("cu");
        old.Save();
        int cuts = 0;
        for (int n = 1; ; n++)
        {
            using var pc = new Pc().Fill("moi");
            pc.Job().Prepare(old.Archive);
            int moves = 0;
            var job = pc.Job();
            job.BeforeMove = _ => { if (++moves == n) throw new PowerCut(); };
            try { job.Apply(); break; }
            catch (PowerCut) { cuts++; }

            var outcome = new RestoreJob(pc.Roots, new FakeTime(Now.AddDays(3))) { MoveAttempts = 1 }.Apply()!;
            Assert.Null(outcome.Error);
            Assert.True(File.Exists(outcome.SafetyFile));
            var after = pc.Snapshot();
            foreach (var (path, content) in old.Snapshot(secrets: false)) Assert.Equal(content, after[path]);
            Assert.False(after.ContainsKey("data/quizzes/moi.json"));
        }
        Assert.True(cuts >= 14, $"chỉ thử được {cuts} chỗ ngắt");
    }

    /// <summary>Một thư mục bị khóa ở bước thứ n: lùi về đúng dữ liệu cũ.</summary>
    [Fact]
    public void Locked_Folder_At_Any_Step_Rolls_Back()
    {
        using var old = new Pc().Fill("cu");
        old.Save();
        for (int n = 1; ; n++)
        {
            using var pc = new Pc().Fill("moi");
            var before = pc.Snapshot();
            pc.Job().Prepare(old.Archive);
            int moves = 0;
            var job = pc.Job();
            job.BeforeMove = _ => { if (++moves == n) throw new IOException("đang bị khóa"); };
            var outcome = job.Apply()!;
            if (outcome.Error is null) { Assert.True(n > 14); break; }
            Assert.False(outcome.Unfinished);
            Assert.Equal(before, pc.Snapshot());
            Assert.Null(pc.Job().Apply());
        }
    }

    [Fact]
    public void Cannot_Roll_Back_Then_Next_Start_Finishes()
    {
        using var old = new Pc().Fill("cu");
        using var pc = new Pc().Fill("moi");
        old.Save();
        pc.Job().Prepare(old.Archive);
        int moves = 0;
        var job = pc.Job();
        job.BeforeMove = _ => { if (++moves >= 6) throw new IOException("đang bị khóa"); };
        Assert.True(job.Apply()!.Unfinished);
        Assert.Throws<BackupException>(() => pc.Job().Prepare(old.Archive)); // không cho bắt đầu lần khác đè lên
        pc.Job().Discard();
        Assert.True(pc.Job().IsPending);
        Assert.Null(pc.Job().Apply()!.Error);
        var after = pc.Snapshot();
        foreach (var (path, content) in old.Snapshot(secrets: false)) Assert.Equal(content, after[path]);
    }

    [Fact]
    public void Stale_Prepared_Restore_Is_Dropped()
    {
        using var old = new Pc().Fill("cu");
        using var pc = new Pc().Fill("moi");
        old.Save();
        var before = pc.Snapshot();
        pc.Job().Prepare(old.Archive);
        var outcome = new RestoreJob(pc.Roots, new FakeTime(Now.AddHours(1))).Apply()!;
        Assert.NotNull(outcome.Error);
        Assert.False(outcome.Unfinished);
        Assert.Equal(before, pc.Snapshot());
    }
}
