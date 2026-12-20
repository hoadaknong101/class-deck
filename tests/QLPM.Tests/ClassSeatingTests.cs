using QLPM.Core.Admin;
using QLPM.Core.Classroom;

namespace QLPM.Tests;

/// <summary>Xếp máy cho lớp (thay trang Học sinh cũ), chuyển danh sách HS của phòng sang sổ lớp, tên khối (dữ liệu giả).</summary>
public class ClassSeatingTests
{
    private static SchoolClass Class(string name, params (string? Code, string Name)[] students) => new()
    {
        Name = name, Grade = "7", SchoolYear = "2026-2027",
        Students = students.Select(s => new ClassStudent { Code = s.Code, FullName = s.Name }).ToList(),
    };

    [Theory]
    [InlineData("Khối 7", "7")]
    [InlineData("khối 10", "10")]
    [InlineData("Khoi: 8", "8")]
    [InlineData("K9", "9")]
    [InlineData("  7 ", "7")]
    [InlineData("Lớp chuyên", "Lớp chuyên")]
    [InlineData("Khối", "")]
    public void NormalizeGrade_Drops_Khoi_Prefix(string input, string expected) =>
        Assert.Equal(expected, ClassBook.NormalizeGrade(input));

    [Fact]
    public void ClassBook_Fixes_Stored_Grade_Names()
    {
        using var dir = new TempDir();
        string path = dir.File("classes.json");
        var book = new ClassBook(path);
        Assert.NotNull(book.AddGrade("Khối 7")); // trùng khối 7 có sẵn
        Assert.Null(book.SaveClass(new SchoolClass { Name = "7A1", Grade = "Khối 7", SchoolYear = "2026-2027" }));
        var reloaded = new ClassBook(path);
        Assert.Equal("7", reloaded.Classes.Single().Grade);
        Assert.DoesNotContain(reloaded.Grades, g => g.StartsWith("Khối", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Seats_Match_By_Code_Then_Name_And_Ignore_Other_Classes()
    {
        var cls = Class("7A1", ("HS1", "An"), (null, "Bình"), ("HS3", "Chi"));
        var room = new List<StudentEntry>
        {
            new("An (tên cũ)", "HS1", "7A1", "PC03", 1),
            new("Bình", null, "7A1", "PC05", 2),
            new("Chi", "HS3", "8A1", "PC07", 1), // lớp khác
        };
        var seats = ClassSeating.SeatsOf(cls, room);
        Assert.Equal("PC03", seats[cls.Students[0].Id]);
        Assert.Equal("PC05", seats[cls.Students[1].Id]);
        Assert.False(seats.ContainsKey(cls.Students[2].Id));
    }

    [Fact]
    public void AutoAssign_Fills_Free_Machines_In_Natural_Order()
    {
        var cls = Class("7A1", ("1", "An"), ("2", "Bình"), ("3", "Chi"));
        var seats = new Dictionary<string, string> { [cls.Students[1].Id] = "PC1" };
        var next = ClassSeating.AutoAssign(cls, seats, ["PC10", "PC2", "PC1"]);
        Assert.Equal("PC2", next[cls.Students[0].Id]);
        Assert.Equal("PC1", next[cls.Students[1].Id]);
        Assert.Equal("PC10", next[cls.Students[2].Id]);
        var full = ClassSeating.AutoAssign(cls, new Dictionary<string, string>(), ["PC1"]);
        Assert.Single(full); // hết máy: em còn lại chưa có máy
    }

    [Fact]
    public void Move_Swaps_When_Machine_Taken_And_Clears()
    {
        var seats = new Dictionary<string, string> { ["a"] = "PC1", ["b"] = "PC2" };
        var swapped = ClassSeating.Move(seats, "a", "PC2");
        Assert.Equal("PC2", swapped["a"]);
        Assert.Equal("PC1", swapped["b"]);
        var taken = ClassSeating.Move(new Dictionary<string, string> { ["b"] = "PC2" }, "a", "PC2");
        Assert.False(taken.ContainsKey("b"));
        Assert.False(ClassSeating.Move(seats, "a", null).ContainsKey("a"));
    }

    [Fact]
    public void Replace_Keeps_Other_Classes_And_Renumbers()
    {
        var cls = Class("7A1", ("1", "An"), ("2", "Bình"));
        var room = new List<StudentEntry> { new("Cũ", "9", "7A1", "PC9", 1), new("Khác", "5", "8A1", "PC5", 1) };
        var result = ClassSeating.Replace(room, cls, new Dictionary<string, string> { [cls.Students[1].Id] = "PC2" });
        Assert.Equal(3, result.Count);
        Assert.Contains(result, e => e.ClassName == "8A1" && e.Machine == "PC5");
        Assert.Equal(new StudentEntry("Bình", "2", "7A1", "PC2", 2), result.Single(e => e.FullName == "Bình"));
        Assert.DoesNotContain(result, e => e.FullName == "Cũ");
    }

    [Fact]
    public void FromRoom_Creates_Missing_Classes_Only()
    {
        var room = new List<StudentEntry>
        {
            new("An", "1", "7A1", "PC1", 2),
            new("Bình", "2", "7A1", null, 1),
            new("Chi", "3", "8A1", "PC3", 1),
            new("Dũng", null, null, "PC4", 1),
        };
        var existing = new[] { new SchoolClass { Name = "8a1", Grade = "8", SchoolYear = "2026-2027" } };
        var made = ClassSeating.FromRoom(room, existing, "P1", "2026-2027");
        Assert.Equal(["7A1", "Phòng P1"], made.Select(c => c.Name));
        Assert.Equal(["Bình", "An"], made[0].Students.Select(s => s.FullName)); // theo STT
        Assert.Equal("7", made[0].Grade);
        Assert.Equal(ClassSeating.OtherGrade, made[1].Grade);
    }
}
