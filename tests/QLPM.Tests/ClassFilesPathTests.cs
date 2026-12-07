using QLPM.Core;

namespace QLPM.Tests;

/// <summary>
/// Thư mục tệp lớp học không được nằm trong Documents/Desktop/OneDrive: Controlled Folder Access chặn Agent ghi vào đó
/// ("Protected folder access blocked") và HS không có quyền bấm Cho phép.
/// </summary>
public class ClassFilesPathTests
{
    [Fact]
    public void Default_Class_Folders_Are_Outside_Protected_Folders()
    {
        if (Environment.GetEnvironmentVariable("QLPM_DATA_DIR") is { Length: > 0 }) return; // máy dev ghi đè đường dẫn
        string root = Path.GetPathRoot(Environment.SystemDirectory)!;
        Assert.Equal(Path.Combine(root, "QLPM"), QlpmPaths.ClassFilesDir);
        foreach (string dir in new[] { QlpmPaths.AssignmentsDir, QlpmPaths.TeacherFilesDir, QlpmPaths.SubmissionsDir })
        {
            Assert.StartsWith(QlpmPaths.ClassFilesDir + Path.DirectorySeparatorChar, dir);
            Assert.False(QlpmPaths.IsInProtectedFolder(dir), dir);
        }
    }

    [Theory]
    [InlineData(Environment.SpecialFolder.MyDocuments)]
    [InlineData(Environment.SpecialFolder.DesktopDirectory)]
    [InlineData(Environment.SpecialFolder.MyPictures)]
    [InlineData(Environment.SpecialFolder.CommonDocuments)]
    public void Documents_And_Desktop_Count_As_Protected(Environment.SpecialFolder folder)
    {
        string path = Environment.GetFolderPath(folder);
        if (path.Length == 0) return;
        Assert.True(QlpmPaths.IsInProtectedFolder(path));
        Assert.True(QlpmPaths.IsInProtectedFolder(Path.Combine(path, "QLPM", "Bài tập")));
    }

    [Fact]
    public void Sibling_With_Same_Prefix_Is_Not_Protected()
    {
        // C:\Users\Public\Documents2: cùng tiền tố với Public\Documents nhưng là thư mục khác
        string docs = Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments);
        if (docs.Length == 0) return;
        Assert.True(QlpmPaths.IsInProtectedFolder(docs));
        Assert.False(QlpmPaths.IsInProtectedFolder(docs + "2"));
    }

    [Fact]
    public void OneDrive_Folder_Counts_As_Protected()
    {
        string? oneDrive = Environment.GetEnvironmentVariable("OneDrive");
        if (string.IsNullOrEmpty(oneDrive)) return;
        Assert.True(QlpmPaths.IsInProtectedFolder(Path.Combine(oneDrive, "Documents", "QLPM")));
    }

    [Fact]
    public void Program_Files_Is_Not_Protected()
    {
        Assert.False(QlpmPaths.IsInProtectedFolder(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)));
    }
}
