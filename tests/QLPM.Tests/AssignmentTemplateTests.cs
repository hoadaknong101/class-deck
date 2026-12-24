using System.Text.Json;
using QLPM.Core.Classroom;
using QLPM.Core.Protocol;

namespace QLPM.Tests;

/// <summary>Bản nháp và kho bài mẫu (specs/001-giao-bai, đợt E). Tên trong file này đều là tên giả.</summary>
public sealed class AssignmentTemplateTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly FakeTime _time = new(new DateTimeOffset(2026, 12, 23, 1, 0, 0, TimeSpan.Zero));

    public void Dispose() => _dir.Dispose();

    // ───────────── Bản nháp ─────────────

    private AssignmentDraft Draft(string title = "Bài 3") => new(StreamIds.New(), _time.Now, title, "10A1", null, "Làm câu 1", [new DraftFile(@"E:\de.docx", "de.docx")], DueKinds.At, null, _time.Now, true, 50);

    private AssignmentDraftStore Drafts() => new(_dir.File("drafts"));

    [Fact]
    public void Drafts_Survive_Restart_And_Broken_Files()
    {
        var store = Drafts();
        Assert.Empty(store.All);
        var first = Draft();
        Assert.Null(store.Save(first));
        _time.Now += TimeSpan.FromMinutes(1);
        var second = Draft("") with { SavedAt = _time.Now, DueKind = DueKinds.After, MaxSubmitMB = 0 }; // giá trị chưa hợp lệ vẫn lưu được
        Assert.Null(store.Save(second));
        Assert.Null(store.Save(first with { Title = "Bài 3 sửa" }));

        File.WriteAllText(Path.Combine(_dir.File("drafts"), "hong.json"), "{ không phải json");
        File.WriteAllText(Path.Combine(_dir.File("drafts"), first.Id + ".json.tmp"), "{ đang ghi dở");
        var again = Drafts();
        Assert.Equal([second.Id, first.Id], again.All.Select(d => d.Id));
        Assert.Equal("Bài 3 sửa", again.Get(first.Id)!.Title);
        Assert.Equal(first.Files, again.Get(first.Id)!.Files);
        Assert.Equal(["hong.json"], again.BrokenFiles);
        again.Delete(first.Id);
        Assert.Equal([second.Id], Drafts().All.Select(d => d.Id));
    }

    [Fact]
    public void Draft_101_Is_Refused_But_Old_Ones_Can_Change()
    {
        var store = Drafts();
        var one = Draft();
        store.Save(one);
        for (int i = 1; i < AssignmentDraftStore.MaxCount; i++) Assert.Null(store.Save(Draft()));
        Assert.Equal("too-many", store.Save(Draft()));
        Assert.Null(store.Save(one with { Title = "vẫn sửa được" }));
        store.Delete(one.Id);
        Assert.Null(store.Save(Draft()));
    }

    [Fact]
    public void Auto_Save_Waits_For_A_Pause_But_Never_Past_Three_Seconds()
    {
        var timer = new AutoSaveTimer("");
        var start = _time.Now;
        Assert.False(timer.Tick("", start));
        Assert.False(timer.Tick("a", start));
        Assert.False(timer.Tick("a", start.AddSeconds(0.5)));
        Assert.True(timer.Tick("a", start.AddSeconds(1)));
        timer.Saved("a");
        Assert.False(timer.Tick("a", start.AddSeconds(9)));

        double? savedAfter = null; // gõ liên tục, nửa giây kiểm một lần
        for (int i = 0; i <= 8 && savedAfter is null; i++)
            if (timer.Tick("a" + i, start.AddSeconds(10 + i * 0.5))) savedAfter = i * 0.5;
        Assert.InRange(savedAfter!.Value, 1, 2.5);
        Assert.False(timer.Tick("a", start.AddSeconds(20))); // quay về đúng nội dung đã lưu
    }

    // ───────────── Bài mẫu ─────────────

    private string Root => _dir.File("Bài mẫu");
    private AssignmentTemplateLibrary Library() => new(Root, _time);
    private static AssignmentTemplateContent Content(string title) => new(title, "Làm câu 1", 50, 40, "10", "Tin học");

    private (string, string) FileOf(string name, string text = "đề bài")
    {
        string path = _dir.File(Guid.NewGuid().ToString("N"));
        File.WriteAllText(path, text);
        return (path, name);
    }

    [Fact]
    public void Template_From_Assignment_Has_No_Class_Machine_Or_Student()
    {
        var book = new AssignmentBook(_dir.File("state"), _dir.File("nop"), _time);
        string id = StreamIds.New();
        var file = FileOf("de.docx");
        var paths = book.SaveFiles(id, [file]);
        book.Add(new AssignmentArgs(id, "Bài 3", "Làm câu 1", [new AssignmentFile(StreamIds.New(), "de.docx", new FileInfo(paths[0]).Length, new string('A', 64))], _time.Now.AddMinutes(45)),
            ["MAY-GIA-07"], "LOP-GIA", "PHONG-GIA", roster: AssignmentRoster.Snapshot([new ClassStudent { FullName = "TEN-GIA-AN" }]));
        book.SetGrade(id, "hs:1", 9, "NHAN-XET-GIA");
        var record = book.Get(id)!;
        var (error, template) = Library().Save(AssignmentTemplateLibrary.ContentOf(record, "Bài 3", "10", null), book.FilePaths(record)!.Zip(record.Args.Files, (p, f) => (p, f.Name)).ToList());
        Assert.Null(error);
        Assert.Equal((45, "10", null), (template!.DueMinutes, template.Grade, template.Subject));
        var entry = Assert.Single(Library().All);
        Assert.Null(entry.Problem);
        Assert.Equal("đề bài", File.ReadAllText(entry.FilePath(0)));
        string json = File.ReadAllText(Path.Combine(entry.Folder, "bai-mau.json"));
        foreach (string secret in new[] { "MAY-GIA-07", "LOP-GIA", "PHONG-GIA", "TEN-GIA-AN", "NHAN-XET-GIA" }) Assert.DoesNotContain(secret, System.Text.RegularExpressions.Regex.Unescape(json));
    }

    [Fact]
    public void Same_Title_Can_Replace_Or_Stand_Apart()
    {
        var library = Library();
        var first = library.Save(Content("Bài: 3?"), [FileOf("de.docx", "cũ")]).Template!;
        Assert.Equal(first.Id, library.FindTitle(" bài: 3? ")!.Id);
        Assert.Equal("Bài: 3? (2)", library.UniqueTitle("Bài: 3?"));
        var apart = library.Save(Content(library.UniqueTitle("Bài: 3?")), []).Template!;
        var replaced = library.Save(Content("Bài: 3?"), [FileOf("de.docx", "mới")], replaceId: first.Id).Template!;
        Assert.Equal(new[] { apart.Id, replaced.Id }.Order(), library.All.Select(e => e.Id).Order());
        Assert.Equal(first.Id, Assert.Single(library.Deleted).Id);
        Assert.Equal("cũ", File.ReadAllText(library.Deleted[0].FilePath(0)));
        Assert.All(library.All, e => Assert.True(AssignmentLimits.IsSafeName(Path.GetFileName(e.Folder))));
        Assert.True(library.UniqueTitle(new string('a', 100)).Length <= 100);
    }

    [Fact]
    public void Edit_Delete_And_Restore()
    {
        var library = Library();
        var t = library.Save(Content("Bài 1"), [FileOf("a.txt", "A"), FileOf("b.txt", "B")]).Template!;
        var entry = library.Get(t.Id)!;
        Assert.Null(library.Update(t.Id, Content("Bài 1 sửa"), [entry.Files[1], FileOf("c.txt", "C")]).Error); // lấy lại file từ chính bản đang sửa
        entry = Assert.Single(library.All);
        Assert.Equal((t.Id, "Bài 1 sửa"), (entry.Id, entry.Template.Title));
        Assert.Equal(["B", "C"], entry.Files.Select(f => File.ReadAllText(f.Path)));
        Assert.Null(library.Verify(t.Id)!.Problem);

        Assert.Null(library.Delete(t.Id));
        Assert.Empty(library.All);
        Assert.Single(library.Deleted);
        Assert.Null(library.Restore(t.Id));
        Assert.Equal(["B", "C"], Assert.Single(Library().All).Files.Select(f => File.ReadAllText(f.Path)));
        Assert.Equal("unknown-template", library.Restore(t.Id));
    }

    [Fact]
    public void Broken_Templates_Are_Marked_And_Do_Not_Hide_Others()
    {
        var library = Library();
        var missing = library.Save(Content("Thiếu"), [FileOf("de.docx")]).Template!;
        var changed = library.Save(Content("Đổi"), [FileOf("de.docx", "12345")]).Template!;
        var fine = library.Save(Content("Tốt"), []).Template!;
        File.Delete(library.Get(missing.Id)!.FilePath(0));
        File.WriteAllText(library.Get(changed.Id)!.FilePath(0), "54321"); // cùng cỡ, chỉ SHA-256 mới biết
        Directory.CreateDirectory(Path.Combine(Root, "Hỏng (abc)"));
        File.WriteAllText(Path.Combine(Root, "Hỏng (abc)", "bai-mau.json"), "{");
        Directory.CreateDirectory(Path.Combine(Root, "Thư mục khác"));

        Assert.Equal("Thiếu file: de.docx", library.Get(missing.Id)!.Problem);
        Assert.Equal("File bị thay đổi: de.docx", library.Verify(changed.Id)!.Problem);
        Assert.Equal("File bị thay đổi: de.docx", library.Get(changed.Id)!.Problem);
        Assert.Null(library.Get(fine.Id)!.Problem);
        var broken = Assert.Single(library.All, e => !e.Readable);
        Assert.Equal(4, library.All.Count);
        Assert.Null(library.Delete(broken.Id)); // vẫn xóa được
        Assert.Null(library.Update(missing.Id, Content("Thiếu"), []).Error); // bỏ file thiếu là dùng được lại
        Assert.Null(library.Get(missing.Id)!.Problem);
    }

    [Fact]
    public void Failed_Save_Leaves_Nothing_Behind()
    {
        var library = Library();
        var t = library.Save(Content("Bài 1"), [FileOf("a.txt", "A")]).Template!;
        Assert.Equal("missing-files", library.Save(Content("Bài 2"), [(_dir.File("không-có"), "x.txt")]).Error);
        Assert.Equal("bad-title", library.Save(Content("  "), []).Error);
        var good = FileOf("a.txt");
        Assert.Equal("bad-file-name", library.Save(Content("Bài 2"), [good, (good.Item1, "A.TXT")]).Error);
        Assert.Single(library.All);
        Assert.DoesNotContain(Directory.GetDirectories(Root), d => Path.GetFileName(d).StartsWith('.'));

        // Console tắt giữa lúc sửa: bản cũ đã dời, bản mới chưa vào
        var entry = library.Get(t.Id)!;
        Directory.Move(entry.Folder, Path.Combine(Root, ".cu-" + t.Id));
        Directory.CreateDirectory(Path.Combine(Root, ".tam-" + t.Id));
        Assert.Equal(t.Id, Assert.Single(Library().All).Id);
        Assert.DoesNotContain(Directory.GetDirectories(Root), d => Path.GetFileName(d).StartsWith('.'));
    }

    [Fact]
    public void Copy_Error_Midway_Is_Cleaned_Up()
    {
        var library = Library();
        var good = FileOf("a.txt");
        var locked = FileOf("b.txt");
        using var hold = new FileStream(locked.Item1, FileMode.Open, FileAccess.ReadWrite, FileShare.None); // file đang bị chương trình khác khóa
        Assert.ThrowsAny<IOException>(() => library.Save(Content("Bài 2"), [good, locked]));
        Assert.Empty(library.All);
        Assert.Empty(Directory.GetDirectories(Root));
    }
}
