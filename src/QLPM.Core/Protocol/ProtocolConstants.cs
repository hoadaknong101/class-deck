namespace QLPM.Core.Protocol;

public static class ProtocolConstants
{
    /// <summary>Phiên bản giao thức TLS Console↔Agent. Tăng khi đổi định dạng thông điệp.</summary>
    public const int Version = 1;
    /// <summary>
    /// Cổng mặc định của QLPM. Cố ý tránh 7443/7444/7445: phần mềm quản lý phòng máy khác (NetClass/PN.ClassControl)
    /// dùng TCP 7443, chạy song song thì hai bên tranh cổng. Dải 4774x không có trong danh sách cổng IANA/nmap
    /// và nằm dưới dải cổng động của Windows (49152–65535). Xem docs/protocol.md §0.
    /// </summary>
    public const int DefaultTlsPort = 47743;
    public const int DefaultDiscoveryPort = 47744;
    public const int DefaultMulticastPort = 47745;

    /// <summary>Cổng của bản 0.1.0 (trùng ứng dụng khác). Cấu hình cũ còn đúng bộ này được tự chuyển sang cổng mới.</summary>
    public const int LegacyTlsPort = 7443, LegacyDiscoveryPort = 7444, LegacyMulticastPort = 7445;
    public const int DefaultHeartbeatSeconds = 5;
    /// <summary>Mất bấy nhiêu nhịp heartbeat liên tiếp thì coi như rớt kết nối.</summary>
    public const int MissedHeartbeatsBeforeDrop = 3;
    /// <summary>SNI cố định; danh tính GV được xác minh bằng vân tay khóa, không bằng tên miền.</summary>
    public const string TlsTargetHost = "qlpm-teacher";
    public static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(10);
}
