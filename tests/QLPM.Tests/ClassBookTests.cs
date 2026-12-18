using QLPM.Core.Classroom;
using QLPM.Reports;

namespace QLPM.Tests;

/// <summary>Quản lý lớp học: lưu lớp, khối, gộp hồ sơ trùng, thêm nhanh, nhập file vnEdu (dữ liệu giả).</summary>
public class ClassBookTests : IDisposable
{
    private readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    private static SchoolClass Class7() => new()
    {
        Name = "7", Grade = "7", Subject = "Tin học", SchoolYear = "2026-2027", Teacher = "Cô Giáo Mẫu",
        Students =
        [
            new() { Code = "HS001", FullName = "Nguyễn  Văn An", BirthDate = "5/9/2014", Gender = "nam" },
            new() { Code = "HS002", FullName = "Trần Thị Bình", BirthDate = "21/01/2014", Gender = "Nữ" },
        ],
    };

    [Fact]
    public void Saves_Classes_Grades_And_Rejects_Duplicates()
    {
        string path = _dir.File("classes.json");
        var book = new ClassBook(path);
        var c = Class7();
        Assert.Null(book.SaveClass(c));
        Assert.NotNull(book.SaveClass(new SchoolClass { Name = "7", Grade = "7", Subject = "tin học", SchoolYear = "2026-2027" }));
        Assert.Null(book.SaveClass(new SchoolClass { Name = "7", Grade = "7", Subject = "Toán", SchoolYear = "2026-2027" }));
        Assert.Contains("Năm học", book.SaveClass(new SchoolClass { Name = "8", Grade = "8", SchoolYear = "2026" }));
        Assert.Null(book.AddGrade("Lớp chuyên"));
        Assert.NotNull(book.AddGrade("7"));

        var reloaded = new ClassBook(path);
        Assert.Equal(2, reloaded.Classes.Count);
        Assert.Equal(["6", "7", "8", "9", "10", "11", "12", "Lớp chuyên"], reloaded.Grades);
        var s = reloaded.Classes.First(x => x.Subject == "Tin học").Students;
        Assert.Equal("Nguyễn Văn An", s[0].FullName);
        Assert.Equal("05/09/2014", s[0].BirthDate);
        Assert.Equal("Nam", s[0].Gender);
        Assert.True(reloaded.DeleteClass(c.Id));
        Assert.Single(new ClassBook(path).Classes);
    }

    [Fact]
    public void Merges_Imports_And_Duplicate_Records()
    {
        var c = Class7();
        var (added, updated) = ClassBook.Merge(c, [new() { Code = "HS002", FullName = "Trần Thị Bình", Gender = "Nữ", Note = "lớp trưởng" },
                                                   new() { FullName = "Lê Văn Cường", BirthDate = "2014" }], replace: false);
        Assert.Equal((1, 1), (added, updated));
        Assert.Equal("21/01/2014", c.Students[1].BirthDate); // giữ ngày sinh cũ khi file mới để trống
        c.Students.Add(new() { FullName = "lê văn cường", BirthDate = "2014", Gender = "Nam" });
        c.Students.Add(new() { Code = "hs001", FullName = "Nguyễn Văn An" });
        Assert.Equal(2, ClassBook.FindDuplicates(c).Count);
        Assert.Equal(2, ClassBook.MergeDuplicates(c));
        Assert.Equal(3, c.Students.Count);
        Assert.Equal("Nam", c.Students.Single(x => x.FullName == "Lê Văn Cường").Gender);
        Assert.Equal(2, ClassBook.Merge(c, [new() { FullName = "A B" }, new() { FullName = "C D" }], replace: true).Added);
        Assert.Equal(2, c.Students.Count);
    }

    [Fact]
    public void Quick_List_Recognises_Columns_By_Shape()
    {
        var (students, errors) = ClassBook.ParseQuickList("1\tPhạm Minh Khang\t13/03/2014\tNam\t2006000123\nHoàng Lan; Nữ; 2014-05-02\n\n;;\n" + new string('x', 120));
        Assert.Equal(2, students.Count);
        Assert.Equal(("Phạm Minh Khang", "13/03/2014", "Nam", "2006000123"), (students[0].FullName, students[0].BirthDate, students[0].Gender, students[0].Code));
        Assert.Equal(("Nữ", "02/05/2014"), (students[1].Gender, students[1].BirthDate));
        Assert.Single(errors);
    }

    [Fact]
    public void Helpers()
    {
        Assert.Equal("2026-2027", ClassBook.CurrentSchoolYear(new DateTime(2026, 12, 19)));
        Assert.Equal("2026-2027", ClassBook.CurrentSchoolYear(new DateTime(2027, 5, 1)));
        Assert.Equal("10", ClassBook.GradeFromClassName("10A1"));
        Assert.Equal("6", ClassBook.GradeFromClassName("6/2"));
        Assert.Null(ClassBook.GradeFromClassName("A1"));
        Assert.True(ClassBook.NaturalCompare("6A2", "6A10") < 0);
    }

    /// <summary>Bố cục file xuất từ vnEdu (dữ liệu giả): tiêu đề trường, "Lớp: … - GVCN: …", bảng ở dòng 7, cột thừa.</summary>
    [Fact]
    public void Imports_VnEdu_Layout()
    {
        var rows = new List<string[]>
        {
            new[] { "ỦY BAN NHÂN DÂN XÃ MẪU", "", "", "", "", "CỘNG HÒA XÃ HỘI CHỦ NGHĨA VIỆT NAM" },
            new[] { "THCS MẪU", "", "", "", "", "Độc lập - Tự do - Hạnh phúc" },
            new[] { "DANH SÁCH HỌC SINH" },
            new[] { "Lớp: 7 - GVCN: Cô Giáo Mẫu" },
            new[] { "" },
            new[] { "" },
            new[] { "STT", "Mã học sinh", "Mã PMIS", "Họ và tên", "Ngày sinh", "Giới tính", "Chỗ ở hiện nay", "Điện thoại DĐ" },
            new[] { "1", "2006000001", "", "Học Sinh Một", "21/06/2014", "Nữ", "Địa chỉ giả", "0900000000" },
            new[] { "2", "2006000002", "", "Học Sinh Hai", "07/07/2014", "Nam", "Địa chỉ giả", "0900000001" },
            new[] { "3", "2006000003", "", "Học Sinh Ba", "41800", "Nam", "", "" },
            new[] { "" },
            new[] { "", "", "", "Người lập biểu" },
        };
        var r = ClassExcel.Import([new SheetReader.Sheet("Sheet1", rows)]);
        Assert.Null(r.Error);
        var c = Assert.Single(r.Classes);
        Assert.Equal(("7", "Cô Giáo Mẫu"), (c.Name, c.Teacher));
        Assert.Equal(3, c.Students.Count);
        Assert.Equal(("2006000001", "Học Sinh Một", "21/06/2014", "Nữ"), (c.Students[0].Code, c.Students[0].FullName, c.Students[0].BirthDate, c.Students[0].Gender));
        Assert.Equal("10/06/2014", c.Students[2].BirthDate); // ô ngày dạng số
        Assert.Null(c.Students[0].Note); // không lấy địa chỉ, điện thoại

        // file xuất ra nhập lại được
        string path = _dir.File("lop.xlsx");
        var cls = Class7();
        ClassExcel.Export(path, cls);
        var back = ClassExcel.Import(path);
        Assert.Null(back.Error);
        Assert.Equal(("7", "Cô Giáo Mẫu", "2026-2027"), (back.Classes[0].Name, back.Classes[0].Teacher, back.Classes[0].SchoolYear));
        Assert.Equal(["HS001", "HS002"], back.Classes[0].Students.Select(s => s.Code));
        ClassExcel.Export(_dir.File("mau.xlsx"), null);
        Assert.Equal(2, ClassExcel.Import(_dir.File("mau.xlsx")).Classes[0].Students.Count);
    }
}
