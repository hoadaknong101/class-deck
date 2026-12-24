using QLPM.Core.Classroom;

namespace QLPM.Tests;

public class ClassPromotionTests
{
    private const string Year = "2026-2027";

    private static SchoolClass Class(string name, string? grade = null, string year = Year, string subject = "Tin học") => new()
    {
        Name = name, Grade = grade ?? ClassBook.GradeFromClassName(name) ?? "", SchoolYear = year, Subject = subject, Teacher = "GV Thử",
        Students = [new() { FullName = "Học sinh một", Code = "HS01" }, new() { FullName = "Học sinh hai" }],
    };

    [Theory]
    [InlineData("6A1", "6", "7A1", true)]
    [InlineData("10/2", "10", "11/2", true)]
    [InlineData("8", "8", "9", true)]
    [InlineData("A1", "6", "A1", true)]       // tên không có số: chỉ khối tăng
    [InlineData("9A1", "9", "10A1", false)]   // cuối cấp
    [InlineData("12A1", "12", "12A1", false)]
    [InlineData("7A1", "6", "7A1", false)]    // tên không khớp khối
    [InlineData("Chuyên", "Khác", "Chuyên", false)]
    public void Plan_Renames_By_Grade(string name, string grade, string expected, bool suggested)
    {
        var item = Assert.Single(ClassPromotion.Plan([Class(name, grade)], Year));
        Assert.Equal(expected, item.NewName);
        Assert.Equal(suggested, item.Suggested);
        Assert.Equal(suggested, item.Note is null);
    }

    [Fact]
    public void Promote_Creates_New_Class_And_Keeps_The_Old_One()
    {
        using var dir = new TempDir();
        var book = new ClassBook(dir.File("classes.json"));
        var old = Class("6A1");
        Assert.Null(book.SaveClass(old));
        string before = System.Text.Json.JsonSerializer.Serialize(book.Get(old.Id));

        var item = Assert.Single(ClassPromotion.Plan(book.Classes, Year));
        Assert.Null(book.AddClasses([ClassPromotion.Promote(item.Source, item.NewName)]));

        var reopened = new ClassBook(dir.File("classes.json"));
        Assert.Equal(before, System.Text.Json.JsonSerializer.Serialize(reopened.Get(old.Id)));
        var created = Assert.Single(reopened.Classes, c => c.SchoolYear == "2027-2028");
        Assert.NotEqual(old.Id, created.Id);
        Assert.Equal(("7A1", "7", "Tin học", "GV Thử"), (created.Name, created.Grade, created.Subject, created.Teacher));
        Assert.Equal(old.Students.Select(s => (s.Id, s.FullName, s.Code)), created.Students.Select(s => (s.Id, s.FullName, s.Code)));

        // chạy lần hai: đã có, không đánh dấu sẵn
        var again = Assert.Single(ClassPromotion.Plan(reopened.Classes, Year));
        Assert.False(again.Suggested);
        Assert.Contains("Đã có lớp 7A1", again.Note);
        Assert.NotNull(reopened.AddClasses([ClassPromotion.Promote(again.Source, again.NewName)]));
        Assert.Equal(2, reopened.Classes.Count);
    }

    [Fact]
    public void AddClasses_Is_All_Or_Nothing()
    {
        using var dir = new TempDir();
        var book = new ClassBook(dir.File("classes.json"));
        Assert.Contains("cùng tên", book.AddClasses([Class("7A1"), Class("8A1"), Class("7a1")]));
        Assert.NotNull(book.AddClasses([Class("7A1"), Class("", "7")]));
        Assert.Empty(book.Classes);
        Assert.Null(book.AddClasses([Class("7A1"), Class("7A1", subject: "Công nghệ")]));
        Assert.Equal(2, new ClassBook(dir.File("classes.json")).Classes.Count);
    }

    [Theory]
    [InlineData(2027, 8, "2026-2027")]  // đầu năm mới: năm trước, dù đã nhập lớp của năm mới
    [InlineData(2027, 6, "2026-2027")]
    [InlineData(2026, 12, "2027-2028")] // không có lớp năm trước: năm mới nhất
    public void SuggestYear_Prefers_The_Year_That_Just_Ended(int year, int month, string expected) =>
        Assert.Equal(expected, ClassPromotion.SuggestYear([Class("6A1"), Class("6A1", year: "2027-2028")], new DateTime(year, month, 15)));

    [Fact]
    public void SuggestYear_Skips_Years_Already_Promoted()
    {
        var classes = new[] { Class("6A1"), Class("7A1", year: "2027-2028") };
        Assert.Equal("2027-2028", ClassPromotion.SuggestYear(classes, new DateTime(2027, 9, 1)));
        Assert.Null(ClassPromotion.SuggestYear([], new DateTime(2027, 9, 1)));
    }
}
