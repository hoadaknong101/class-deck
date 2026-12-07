using ClosedXML.Excel;
using QLPM.Core.Admin;
using QLPM.Core.Audit;
using QLPM.Reports;

namespace QLPM.Tests;

public class RoomRecordsTests
{
    [Fact]
    public void Repair_Book_Add_Update_Fix_And_Reload()
    {
        using var dir = new TempDir();
        string path = dir.File("PHONG.repairs.json");
        var book = new RepairBook(path);
        var a = book.Add("PC03", "Chuột không nhận", "Màn hình / chuột / bàn phím", "GV Lan");
        book.Add("PC07", "Không vào mạng", "Mạng");
        Assert.Equal(["PC03", "PC07"], book.MachinesWithOpenIssues().Order());
        var fixedEntry = book.Update(a.Id, e => e with { Status = RepairStatus.Fixed, Action = "Thay chuột mới" })!;
        Assert.NotNull(fixedEntry.FixedAt);
        Assert.Empty(book.OpenFor("PC03"));
        Assert.Throws<ArgumentException>(() => book.Add("PC01", "  ", RepairCategories.Hardware));

        var reloaded = new RepairBook(path);
        Assert.Equal(2, reloaded.All.Count);
        Assert.Equal("PC07", reloaded.All[0].Machine); // lỗi chưa sửa lên đầu
        Assert.Equal("Thay chuột mới", reloaded.All.Single(e => e.Id == a.Id).Action);
        Assert.True(reloaded.Remove(a.Id));
        Assert.Single(new RepairBook(path).All);
    }

    [Fact]
    public void Inventory_Store_Keeps_Latest_Per_Machine()
    {
        using var dir = new TempDir();
        string path = dir.File("PHONG.inventory.json");
        var store = new InventoryStore(path);
        var report = new InventoryReport("PC01", null, "Windows 11", "CPU", 4, 8L << 30, [new DiskInfo("C:\\", 100L << 30, 50L << 30)], "GPU", "1920×1080",
            [new NicInfo("Ethernet", "AA-BB", ["10.0.0.5"], "10.0.0.1", 1000, false, ["10.0.0.1"])], 100, "Dell", "OptiPlex", new NetCheck(1, 10, 20, "www.google.com"), DateTimeOffset.UtcNow);
        store.Put(report);
        store.Put(report with { Os = "Windows 11 24H2" });
        var loaded = new InventoryStore(path).Get("pc01");
        Assert.NotNull(loaded);
        Assert.Equal("Windows 11 24H2", loaded!.Os);
        Assert.Equal(50L << 30, loaded.SystemDisk!.Free);
        Assert.Equal("10.0.0.5", loaded.MainNic!.Ipv4[0]);
        Assert.DoesNotContain("systemDisk", File.ReadAllText(path), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Student_List_Lookup_And_Auto_Assign()
    {
        using var dir = new TempDir();
        var list = new StudentList(dir.File("PHONG.students.json"));
        list.ReplaceAll([
            new("  Nguyễn   Văn An ", "HS1", "10A1", "PC01", 1),
            new("Trần Thị Bình", null, "10A1", null, 2),
            new("Lê Cường", null, "10A2", "PC01", 1),
            new("", null, "10A2"),
        ]);
        Assert.Equal(3, list.All.Count);
        Assert.Equal("Nguyễn Văn An", list.StudentAt("PC01", "10A1")!.FullName);
        Assert.Equal("Lê Cường", list.StudentAt("pc01", "10a2")!.FullName);
        Assert.Null(list.StudentAt("PC01", null)); // hai lớp cùng ngồi PC01: không đoán
        Assert.Equal(["10A1", "10A2"], list.Classes);

        var assigned = StudentList.AutoAssign(list.All, ["PC01", "PC02", "PC03"]);
        Assert.Equal("PC02", assigned.Single(s => s.FullName == "Trần Thị Bình").Machine);
    }

    [Fact]
    public void Excel_Import_School_List_With_Title_Rows_And_Split_Name()
    {
        using var dir = new TempDir();
        string path = dir.File("ds-lop.xlsx");
        using (var wb = new XLWorkbook())
        {
            var ws = wb.AddWorksheet("Lớp 10A1");
            ws.Cell(1, 1).Value = "TRƯỜNG THPT ABC";
            ws.Cell(2, 1).Value = "DANH SÁCH HỌC SINH LỚP 10A1";
            ws.Cell(4, 1).Value = "STT";
            ws.Cell(4, 2).Value = "Mã định danh";
            ws.Cell(4, 3).Value = "Họ đệm";
            ws.Cell(4, 4).Value = "Tên";
            ws.Cell(4, 5).Value = "Máy số";
            ws.Range(4, 3, 4, 3).Merge();
            object[][] rows = [[1, "0011", "Nguyễn Văn", "An", "PC01"], [2, "0012", "Trần Thị", "Bình", ""], [3, "0013", "Lê", "Cường", "PC03"]];
            for (int r = 0; r < rows.Length; r++)
                for (int c = 0; c < rows[r].Length; c++)
                    ws.Cell(5 + r, c + 1).Value = rows[r][c] is int i ? i : rows[r][c].ToString();
            ws.Cell(9, 1).Value = "Tổng số: 3";
            ws.Cell(11, 3).Value = "Giáo viên chủ nhiệm";
            wb.SaveAs(path);
        }
        var result = StudentExcel.Import(path, "10A1");
        Assert.Null(result.Error);
        Assert.Equal(3, result.Students.Count);
        Assert.Equal(new StudentEntry("Nguyễn Văn An", "0011", "10A1", "PC01", 1), result.Students[0]);
        Assert.Null(result.Students[1].Machine);

        // Xuất rồi nhập lại được nguyên danh sách
        string export = dir.File("xuat.xlsx");
        StudentExcel.Export(export, result.Students);
        var again = StudentExcel.Import(export);
        Assert.Equal(result.Students, again.Students);
    }

    [Fact]
    public void Excel_Import_Rejects_Missing_Header_And_Bad_File()
    {
        using var dir = new TempDir();
        string path = dir.File("rac.xlsx");
        using (var wb = new XLWorkbook())
        {
            wb.AddWorksheet("A").Cell(1, 1).Value = "Không có tiêu đề";
            wb.SaveAs(path);
        }
        Assert.NotNull(StudentExcel.Import(path).Error);
        string notExcel = dir.File("x.xlsx");
        File.WriteAllText(notExcel, "không phải excel");
        Assert.NotNull(StudentExcel.Import(notExcel).Error);
        Assert.Equal("ho va ten", StudentExcel.Normalize(" Họ và tên: "));
        Assert.Equal("ma dinh danh", StudentExcel.Normalize("Mã định danh"));
    }

    [Fact]
    public void Report_Workbook_Has_All_Sheets()
    {
        using var dir = new TempDir();
        var repairs = new RepairBook(dir.File("r.json"));
        repairs.Add("PC02", "Hỏng ổ cứng", RepairCategories.Hardware);
        var audit = new AuditLog(dir.File("audit.jsonl"));
        audit.Append("screen.blank", new { machines = new[] { "PC01" }, note = "Khóa màn hình" });
        var now = DateTimeOffset.Now;
        var data = new ReportData("PHONG-1", "GV", now, now.Date.AddDays(-7), now.Date.AddDays(1),
            [new MachineReportRow("PC01", "Trực tuyến", "HS\\a", "Nguyễn Văn An", "10.0.0.5", "AA-BB", "0.1.0", now)],
            [], repairs.All, [new StudentEntry("Nguyễn Văn An", null, "10A1", "PC01", 1)], [], [],
            AuditLog.ReadAll(audit.FilePath));
        string path = dir.File("bao-cao.xlsx");
        ReportWorkbook.Write(path, data);
        using var wb = new XLWorkbook(path);
        Assert.Equal(["Tổng quan", "Máy", "Cấu hình", "Sửa chữa", "Học sinh", "Bài nộp", "Thi", "Nhật ký"], wb.Worksheets.Select(w => w.Name));
        Assert.Equal("Hỏng ổ cứng", wb.Worksheet("Sửa chữa").Cell(2, 3).GetString());
        Assert.Contains("Khóa màn hình", wb.Worksheet("Nhật ký").Cell(2, 3).GetString());
    }
}
