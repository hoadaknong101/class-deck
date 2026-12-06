using System.Text.Json;

namespace QLPM.Core.Protocol;

public static class QlpmJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        AllowOutOfOrderMetadataProperties = true,
    };

    public static readonly JsonSerializerOptions Pretty = new(Options) { WriteIndented = true };
}
