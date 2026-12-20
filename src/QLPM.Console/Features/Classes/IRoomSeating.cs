using QLPM.Core.Admin;

namespace QLPM.Console.Features.Classes;

/// <summary>Phòng máy đang mở, để trang Quản lý lớp học xếp máy cho học sinh (thay trang Học sinh cũ).</summary>
public interface IRoomSeating
{
    string RoomId { get; }

    /// <summary>Tên các máy của phòng (đã sắp xếp).</summary>
    IReadOnlyList<string> Machines { get; }

    /// <summary>Danh sách HS của phòng (rooms\{phòng}.students.json): ai ngồi máy nào, theo từng lớp.</summary>
    IReadOnlyList<StudentEntry> Entries { get; }

    void Save(IReadOnlyList<StudentEntry> entries);

    /// <summary>Lớp đang dạy (ô Lớp ở trang Phòng máy): tên HS của lớp này hiện trên ô máy.</summary>
    string TeachingClass { get; }

    void SetTeachingClass(string className);
}
