using System.Net;
using System.Text;
using System.Text.Json;
using QLPM.Core.Admin;
using QLPM.Core.Agent;
using QLPM.Core.Net;
using QLPM.Core.Protocol;

namespace QLPM.Tests;

public sealed class WakeProxyAndAdviceTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-08T08:00:00Z");
    private static readonly IReadOnlyList<Ipv4Subnet> TeacherLan = [Ipv4Subnet.Of(IPAddress.Parse("10.0.1.10"), 24)];

    private static WakeTarget T(string name, string? address, int macs = 1) =>
        new(name, Enumerable.Range(0, macs).Select(i => $"02-00-00-{name.Length:X2}-{i / 256:X2}-{i % 256:X2}").ToList(), address);

    [Fact]
    public void Wake_Args_Are_Validated()
    {
        Assert.Null(new AgentWakeArgs(["AA:BB:CC:DD:EE:01"]).Validate());
        Assert.Equal("no-macs", new AgentWakeArgs([]).Validate());
        Assert.Equal("bad-mac", new AgentWakeArgs(["AA:BB:CC:DD:EE:01", "xyz"]).Validate());
        Assert.Equal("too-many-macs", new AgentWakeArgs(Enumerable.Range(0, 65).Select(i => $"02-00-00-00-00-{i:X2}").ToList()).Validate());
    }

    [Fact]
    public void Subnets_Parse_Contain_And_Broadcast()
    {
        var s = Ipv4Subnet.Of(IPAddress.Parse("10.0.2.77"), 24);
        Assert.Equal("10.0.2.0/24", s.ToString());
        Assert.Equal(IPAddress.Parse("10.0.2.255"), s.Broadcast);
        Assert.True(s.Contains(IPAddress.Parse("10.0.2.1")));
        Assert.False(s.Contains(IPAddress.Parse("10.0.3.1")));
        Assert.Equal(IPAddress.Parse("172.16.7.255"), Ipv4Subnet.Of(IPAddress.Parse("172.16.5.9"), 22).Broadcast);

        Assert.True(Ipv4Subnet.TryParseAddress("10.0.2.15:51234", out var ip));
        Assert.Equal(IPAddress.Parse("10.0.2.15"), ip);
        Assert.True(Ipv4Subnet.TryParseAddress("::ffff:10.0.2.15", out ip));
        Assert.Equal(IPAddress.Parse("10.0.2.15"), ip);
        Assert.False(Ipv4Subnet.TryParseAddress("127.0.0.1", out _));
        Assert.False(Ipv4Subnet.TryParseAddress("", out _));
        Assert.False(Ipv4Subnet.TryParseAddress("fe80::1", out _));
    }

    [Fact]
    public void Planner_Uses_Local_Broadcast_Relays_Per_Vlan_Or_Directed_Broadcast()
    {
        var plan = WakePlanner.Plan(
            [
                T("A", "10.0.1.20"),          // cùng mạng GV
                T("B", "10.0.2.30:50000"),    // VLAN 2
                T("C", "10.0.2.31"),
                T("D", "10.0.3.9"),           // VLAN 3: không máy nào đang bật
                T("E", null),                 // chưa từng thấy địa chỉ
                T("R3", "10.0.2.40"),         // đang tắt nên không thể là máy phát hộ dù có trong danh sách máy
            ],
            [
                new WakeRelayCandidate("R2", "10.0.2.6"),
                new WakeRelayCandidate("R1", "10.0.2.5"),
                new WakeRelayCandidate("R3", "10.0.2.40"),
                new WakeRelayCandidate("X", "không rõ"),
            ],
            TeacherLan);

        Assert.Equal(["A", "E"], plan.Local.Select(t => t.Machine));
        Assert.Equal(["R1", "R2"], plan.ByRelay.Keys.Order());
        // chia đều cho hai máy phát hộ (R3 đang tắt: là máy cần bật, không phải máy phát hộ)
        Assert.Equal(["B", "R3"], plan.ByRelay["R1"].Select(t => t.Machine));
        Assert.Equal(["C"], plan.ByRelay["R2"].Select(t => t.Machine));
        var directed = Assert.Single(plan.Directed);
        Assert.Equal("D", directed.Target.Machine);
        Assert.Equal(IPAddress.Parse("10.0.3.255"), directed.Broadcast);
    }

    [Fact]
    public void Planner_Respects_Per_Command_Limit_And_Prefix()
    {
        // 40 + 40 MAC: một máy phát hộ không nhận quá 64 MAC trong một lệnh
        var plan = WakePlanner.Plan([T("BIG1", "10.0.2.30", 40), T("BIG2", "10.0.2.31", 40)],
            [new WakeRelayCandidate("R1", "10.0.2.5")], TeacherLan);
        Assert.Single(plan.ByRelay["R1"]);
        Assert.Single(plan.Directed);

        // Mạng /16: máy 10.5.9.9 và máy phát hộ 10.5.200.1 cùng mạng
        var wide = WakePlanner.Plan([T("W", "10.5.9.9")], [new WakeRelayCandidate("R", "10.5.200.1")], TeacherLan, remotePrefix: 16);
        Assert.Single(wide.ByRelay["R"]);
        var narrow = WakePlanner.Plan([T("W", "10.5.9.9")], [new WakeRelayCandidate("R", "10.5.200.1")], TeacherLan, remotePrefix: 24);
        Assert.Empty(narrow.ByRelay);
    }

    [Fact]
    public void Local_Subnets_Of_This_Machine_Are_Readable()
    {
        foreach (var s in Ipv4Subnet.Local()) Assert.InRange(s.Prefix, 1, 32);
    }

    [Fact]
    public void Thermal_Values_Are_Converted_And_Filtered()
    {
        Assert.Equal(30.0, ThermalReader.ToCelsius(3031.5, 10));
        Assert.Equal(28, ThermalReader.ToCelsius(301, 1)!.Value, 0);
        Assert.Null(ThermalReader.ToCelsius(0, 10));          // 0 K: cảm biến không báo
        Assert.Null(ThermalReader.ToCelsius(65535, 10));      // 6280 °C: vô lý
        Assert.Null(ThermalReader.ToCelsius(double.NaN, 1));
        // Chạy thật trên máy này: có hoặc không có vùng nào, nhưng không lỗi và giá trị hợp lý
        foreach (var t in ThermalReader.Read()) Assert.InRange(t.Celsius, ThermalReader.MinValidCelsius, ThermalReader.MaxValidCelsius);
    }

    private static InventoryReport Report(string machine, string gateway = "10.0.1.1", int? ping = 1, long freeGb = 50, double? temp = null,
        string os = "Windows 11 Pro 24H2 (build 26100)", long speed = 1000, long ramGb = 8, long uptime = 3600, DateTimeOffset? checkedAt = null,
        bool dns = true, bool internet = true) =>
        new(machine, null, os, "CPU", 4, ramGb << 30, [new DiskInfo("C:\\", 200L << 30, freeGb << 30)], null, null,
            [new NicInfo("Ethernet", "AA-BB-CC-DD-EE-FF", ["10.0.1.50"], gateway, speed, false, [gateway])], uptime, null, null,
            new NetCheck(ping, dns ? 5 : null, internet ? 20 : null, "www.google.com"), checkedAt ?? Now,
            temp is null ? null : [new ThermalReading("_tz.tz00", temp.Value)]);

    [Fact]
    public void Old_Reports_Without_Temperature_Still_Load_And_Hot_Machines_Warn()
    {
        var old = Report("PC01");
        string json = JsonSerializer.Serialize(old, QlpmJson.Options);
        Assert.DoesNotContain("temperatures\":[", json);
        var back = JsonSerializer.Deserialize<InventoryReport>(json, QlpmJson.Options)!;
        Assert.Null(back.MaxCelsius);

        var hot = Report("PC02", temp: 86.4);
        Assert.Contains(InventoryHealth.Warnings(hot), w => w.StartsWith("Nóng (86"));
        Assert.Equal(86.4, JsonSerializer.Deserialize<InventoryReport>(JsonSerializer.Serialize(hot, QlpmJson.Options), QlpmJson.Options)!.MaxCelsius);
        Assert.DoesNotContain(InventoryHealth.Warnings(Report("PC03", temp: 55)), w => w.StartsWith("Nóng"));
    }

    [Fact]
    public void Advisor_Separates_Shared_Network_Faults_From_Single_Machines()
    {
        var reports = new List<InventoryReport>
        {
            Report("A1", "10.0.1.1", null), Report("A2", "10.0.1.1", 120), Report("A3", "10.0.1.1", 1), // switch phòng A hỏng
            Report("B1", "10.0.2.1", null), Report("B2", "10.0.2.1", 1), Report("B3", "10.0.2.1", 2), Report("B4", "10.0.2.1", 1),
        };
        var advice = RoomAdvisor.Analyze(reports, [], Now);
        var shared = Assert.Single(advice, a => a.Title.StartsWith("Mạng chung"));
        Assert.Equal(AdviceLevel.Urgent, shared.Level);
        Assert.Equal(["A1", "A2"], shared.Machines);
        var single = Assert.Single(advice, a => a.Title.StartsWith("Mạng chập chờn"));
        Assert.Equal(["B1"], single.Machines);
        Assert.Equal(AdviceLevel.Urgent, advice[0].Level); // khẩn lên đầu
    }

    [Fact]
    public void Advisor_Covers_Disk_Heat_Os_Dns_And_Repairs()
    {
        var reports = new List<InventoryReport>
        {
            Report("PC01", freeGb: 1, temp: 85),
            Report("PC02", temp: 65, speed: 10),
            Report("PC03", temp: 62, os: "Windows 11 Pro 23H2 (build 22631)", ramGb: 3, uptime: 30 * 86400),
            Report("PC04", temp: 40),
            Report("OLD", checkedAt: Now - TimeSpan.FromDays(45), freeGb: 1), // số liệu cũ: chỉ nhắc kiểm tra lại
        };
        var repairs = new List<RepairEntry>
        {
            new() { Id = "1", Machine = "PC02", Issue = "Mất nguồn", ReportedAt = Now - TimeSpan.FromDays(80), Status = RepairStatus.Fixed },
            new() { Id = "2", Machine = "PC02", Issue = "Mất nguồn", ReportedAt = Now - TimeSpan.FromDays(40), Status = RepairStatus.Fixed },
            new() { Id = "3", Machine = "PC02", Issue = "Treo", ReportedAt = Now - TimeSpan.FromDays(20) },
            new() { Id = "4", Machine = "PC04", Issue = "Hỏng chuột", ReportedAt = Now - TimeSpan.FromDays(2) },
        };
        var advice = RoomAdvisor.Analyze(reports, repairs, Now);
        Advice Find(string prefix) => Assert.Single(advice, a => a.Title.StartsWith(prefix));

        var disk = Find("Ổ hệ thống sắp đầy");
        Assert.Equal(AdviceLevel.Urgent, disk.Level);
        Assert.Equal(["PC01"], disk.Machines);
        Assert.Equal(["PC01"], Find("Máy nóng").Machines);
        Assert.Equal(["PC01", "PC02", "PC03"], Find("Cả phòng nóng").Machines);
        Assert.Equal(["PC02"], Find("Card mạng chỉ chạy 10 Mbps").Machines);
        Assert.Equal(["PC03"], Find("Windows cũ hơn").Machines);
        Assert.Equal(["PC03"], Find("RAM dưới 4 GB").Machines);
        Assert.Equal(["PC03"], Find("Lâu chưa khởi động lại").Machines);
        Assert.Equal(["PC02"], Find("Hỏng nhiều lần").Machines);
        Assert.Equal(["PC02"], Find("Lỗi báo hơn 2 tuần").Machines);
        Assert.Equal(["OLD"], Find("Kết quả kiểm tra đã cũ").Machines);
        Assert.DoesNotContain(advice, a => a.Title.StartsWith("Không đọc được nhiệt độ"));

        var dnsDown = RoomAdvisor.Analyze([Report("X1", dns: false, internet: false), Report("X2", dns: false, internet: false)], [], Now);
        Assert.Contains(dnsDown, a => a.Title.StartsWith("Không phân giải được tên miền"));
        var noInternet = RoomAdvisor.Analyze([Report("X1", internet: false), Report("X2", internet: false)], [], Now);
        Assert.Contains(noInternet, a => a.Title.StartsWith("Không máy nào ra được Internet"));
        Assert.Contains(noInternet, a => a.Title.StartsWith("Không đọc được nhiệt độ"));

        string text = RoomAdvisor.ToText(advice);
        Assert.Contains("[KHẨN] Ổ hệ thống sắp đầy", text);
        Assert.Equal("Không có gợi ý: các máy đã kiểm tra đều bình thường.", RoomAdvisor.ToText(RoomAdvisor.Analyze([Report("OK", temp: 40)], [], Now)));
    }

    private sealed class FakeModelHandler : HttpMessageHandler
    {
        public HttpRequestMessage? Request;
        public string? Body;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Request = request;
            Body = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"model":"m","response":"  1. Dọn ổ C máy PC01.\n","done":true}""", Encoding.UTF8, "application/json"),
            };
        }
    }

    [Fact]
    public async Task Local_Model_Only_Accepts_Loopback_And_Uses_Generate_Api()
    {
        var handler = new FakeModelHandler();
        using var http = new HttpClient(handler);
        Assert.Null(LocalModelAdvisor.Create("http://192.168.1.10:11434", "qwen2.5:3b", http, out string? error));
        Assert.Equal("not-local", error);
        Assert.Null(LocalModelAdvisor.Create("https://api.example.com", "m", http, out error));
        Assert.Equal("not-local", error);
        Assert.Null(LocalModelAdvisor.Create("", "m", http, out error));
        Assert.Equal("not-configured", error);
        Assert.Null(LocalModelAdvisor.Create("file:///c:/x", "m", http, out error));
        Assert.Equal("bad-url", error);
        Assert.Null(LocalModelAdvisor.Create("http://localhost:11434", " ", http, out error));
        Assert.Equal("bad-model", error);

        var advisor = LocalModelAdvisor.Create("http://localhost:11434", "qwen2.5:3b", http, out error)!;
        Assert.Null(error);
        var advice = RoomAdvisor.Analyze([Report("PC01", freeGb: 1)], [], Now);
        string prompt = LocalModelAdvisor.BuildPrompt("PHONG-1", 1, advice);
        Assert.Contains("PC01", prompt);
        Assert.Equal("1. Dọn ổ C máy PC01.", await advisor.ExplainAsync(prompt, CancellationToken.None));
        Assert.Equal("http://localhost:11434/api/generate", handler.Request!.RequestUri!.ToString());
        using var doc = JsonDocument.Parse(handler.Body!);
        Assert.Equal("qwen2.5:3b", doc.RootElement.GetProperty("model").GetString());
        Assert.False(doc.RootElement.GetProperty("stream").GetBoolean());
        Assert.Contains("Ổ hệ thống sắp đầy", doc.RootElement.GetProperty("prompt").GetString());
    }
}
