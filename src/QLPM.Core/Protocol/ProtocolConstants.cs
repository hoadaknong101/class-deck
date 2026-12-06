namespace QLPM.Core.Protocol;

public static class ProtocolConstants
{
    /// <summary>Phiên bản giao thức TLS Console↔Agent. Tăng khi đổi định dạng thông điệp.</summary>
    public const int Version = 1;
    public const int DefaultTlsPort = 7443;
    public const int DefaultDiscoveryPort = 7444;
    public const int DefaultHeartbeatSeconds = 5;
    /// <summary>Mất bấy nhiêu nhịp heartbeat liên tiếp thì coi như rớt kết nối.</summary>
    public const int MissedHeartbeatsBeforeDrop = 3;
    /// <summary>SNI cố định; danh tính GV được xác minh bằng vân tay khóa, không bằng tên miền.</summary>
    public const string TlsTargetHost = "qlpm-teacher";
    public static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(10);
}
