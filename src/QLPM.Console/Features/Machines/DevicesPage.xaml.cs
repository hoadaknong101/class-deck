using System.Diagnostics;
using System.IO;
using System.Text;
using System.Net.Http;
using System.Windows;
using QLPM.Core.Admin;
using QLPM.Core.Config;
using QLPM.Reports;
using QLPM.Console.Shell;

namespace QLPM.Console.Features.Machines;

/// <summary>Trang Thiết bị: chạy agent.inventory trên các máy, xem cấu hình/mạng và cảnh báo, xuất Excel.</summary>
public partial class DevicesPage : HostedPage
{
    private readonly InventoryStore _store;
    private readonly Func<IReadOnlyList<string>?, Task<(int Ok, int Total)>> _check;
    private readonly Action<IReadOnlyList<string>> _openRepair;
    private readonly string _room;
    private readonly Func<IReadOnlyList<RepairEntry>> _repairs;
    private readonly TeacherSettings _settings;
    private List<DeviceRow> _rows = [];
    private IReadOnlyList<Advice> _advice = [];
    private static readonly HttpClient ModelHttp = new() { Timeout = TimeSpan.FromMinutes(3) };

    public sealed record DeviceRow(string Machine, string State, bool HasWarning, string Cpu, string Ram, string Disk, string Gpu, string Screen,
        string Ip, string Link, string Gateway, string Dns, string Internet, string Os, string Checked, string Details, string Search,
        string Temp = "");

    /// <param name="check">Kiểm tra các máy (null = cả phòng); trả về số máy trả lời được / số máy đã gửi.</param>
    public DevicesPage(string room, InventoryStore store, Func<IReadOnlyList<string>?, Task<(int Ok, int Total)>> check,
        Action<IReadOnlyList<string>> openRepair, Func<IReadOnlyList<RepairEntry>> repairs, TeacherSettings settings)
    {
        InitializeComponent();
        _room = room;
        _repairs = repairs;
        _settings = settings;
        _store = store;
        _check = check;
        _openRepair = openRepair;
        store.Changed += OnChanged;
        Closed += (_, _) => store.Changed -= OnChanged;
        Reload();
    }

    private void OnChanged(InventoryReport _) => Dispatcher.BeginInvoke(Reload);

    private void Reload()
    {
        var selected = SelectedMachines().ToHashSet(StringComparer.OrdinalIgnoreCase);
        _rows = _store.All.Select(ToRow).ToList();
        ApplyFilter();
        RefreshAdvice();
        foreach (var row in Grid.Items.OfType<DeviceRow>().Where(r => selected.Contains(r.Machine))) Grid.SelectedItems.Add(row);
    }

    private static string Uptime(long seconds) => seconds >= 86400 ? $"{seconds / 86400} ngày {seconds % 86400 / 3600} giờ"
        : seconds >= 3600 ? $"{seconds / 3600} giờ {seconds % 3600 / 60} phút" : $"{seconds / 60} phút";

    private static string Ms(int? ms) => ms is { } v ? $"{v} ms" : "✗";

    internal static DeviceRow ToRow(InventoryReport r)
    {
        var warnings = InventoryHealth.Warnings(r);
        var disk = r.SystemDisk;
        var nic = r.MainNic;
        string state = warnings.Count == 0 ? "✔ Bình thường" : "⚠ " + string.Join("; ", warnings);
        var details = new StringBuilder();
        details.AppendLine($"{r.Machine}  ·  {string.Join(" ", new[] { r.Manufacturer, r.Model }.Where(x => !string.IsNullOrWhiteSpace(x)))}");
        details.AppendLine($"{r.Os}  ·  chạy liên tục {Uptime(r.UptimeSeconds)}  ·  người dùng {r.User}");
        details.AppendLine($"CPU {r.Cpu} ({r.Cores} luồng)  ·  RAM {InventoryHealth.Gb(r.RamBytes)}  ·  {r.Gpu}  ·  màn hình {r.Screen}");
        foreach (var d in r.Disks)
            details.AppendLine($"Ổ {d.Name.TrimEnd('\\', ':')}{(d.Label is null ? "" : $" ({d.Label})")}: trống {InventoryHealth.Gb(d.Free)} / {InventoryHealth.Gb(d.Total)} ({d.FreePercent:0}%)");
        foreach (var n in r.Nics)
            details.AppendLine($"{(n.Wireless ? "Wi-Fi" : "Mạng")} {n.Name}: {string.Join(", ", n.Ipv4)}  MAC {n.Mac}  cổng {n.Gateway ?? "—"}  DNS {string.Join(", ", n.Dns)}  {(n.SpeedMbps > 0 ? n.SpeedMbps + " Mbps" : "")}");
        details.Append($"Ping cổng mạng {Ms(r.Net.GatewayPingMs)}  ·  phân giải {r.Net.DnsName} {Ms(r.Net.DnsMs)}  ·  ra Internet {Ms(r.Net.InternetMs)}");
        if (r.Temperatures is { Count: > 0 } temps)
            details.Append("\nNhiệt độ (vùng ACPI, không phải nhân CPU): " + string.Join(", ", temps.Select(t => $"{t.Zone} {t.Celsius:0} °C")));
        if (warnings.Count > 0) details.Append("\nCảnh báo: " + string.Join("; ", warnings));
        string ip = nic is null ? "" : string.Join(", ", nic.Ipv4);
        return new DeviceRow(r.Machine, state, warnings.Count > 0, r.Cpu, InventoryHealth.Gb(r.RamBytes),
            disk is null ? "" : $"{InventoryHealth.Gb(disk.Free)} / {InventoryHealth.Gb(disk.Total)}", r.Gpu ?? "", r.Screen ?? "", ip,
            nic is null ? "Không có" : nic.SpeedMbps > 0 ? (nic.SpeedMbps >= 1000 ? $"{nic.SpeedMbps / 1000.0:0.#} Gbps" : $"{nic.SpeedMbps} Mbps") + (nic.Wireless ? " Wi-Fi" : "") : "?",
            Ms(r.Net.GatewayPingMs), Ms(r.Net.DnsMs), Ms(r.Net.InternetMs), r.Os, r.CheckedAt.ToLocalTime().ToString("HH:mm dd/MM"),
            details.ToString(), $"{r.Machine} {r.Cpu} {r.Gpu} {ip} {nic?.Mac} {r.Os} {state}",
            r.MaxCelsius is { } c ? $"{c:0} °C" : "—");
    }

    private void RefreshAdvice()
    {
        _advice = RoomAdvisor.Analyze(_store.All, _repairs(), DateTimeOffset.UtcNow);
        AdviceText.Text = RoomAdvisor.ToText(_advice);
        int important = _advice.Count(a => a.Level >= AdviceLevel.Warning);
        AdviceExpander.Header = _advice.Count == 0 ? "Gợi ý xử lý: không có" : $"Gợi ý xử lý: {_advice.Count} mục" + (important > 0 ? $" ({important} nên làm sớm)" : "");
        if (important > 0 && _store.All.Count > 0 && !_adviceShown) { AdviceExpander.IsExpanded = true; _adviceShown = true; }
        bool configured = !string.IsNullOrWhiteSpace(_settings.AdviceModelUrl);
        ModelButton.IsEnabled = configured && _advice.Count > 0;
        ModelHint.Text = configured ? $"{_settings.AdviceModel} tại {_settings.AdviceModelUrl}"
            : "Muốn dùng: cài một máy chủ mô hình chạy trên máy này (vd. Ollama) rồi đặt AdviceModelUrl trong teacher.json.";
    }

    private bool _adviceShown;

    private void CopyAdvice_Click(object sender, RoutedEventArgs e) => Clipboard.SetText(AdviceText.Text);

    private async void AskModel_Click(object sender, RoutedEventArgs e)
    {
        var advisor = LocalModelAdvisor.Create(_settings.AdviceModelUrl, _settings.AdviceModel, ModelHttp, out string? error);
        ModelText.Visibility = Visibility.Visible;
        if (advisor is null)
        {
            ModelText.Text = error == "not-local"
                ? "Chỉ dùng mô hình chạy trên chính máy này (127.0.0.1/localhost) để số liệu phòng máy không ra ngoài."
                : $"Thiết lập mô hình chưa đúng ({error}).";
            return;
        }
        ModelButton.IsEnabled = false;
        ModelText.Text = "Mô hình đang viết… (máy không có GPU có thể mất một vài phút)";
        try
        {
            string text = await advisor.ExplainAsync(LocalModelAdvisor.BuildPrompt(_room, _store.All.Count, _advice), CancellationToken.None);
            ModelText.Text = text + "\n\n(Do mô hình viết lại từ các gợi ý ở trên, có thể diễn đạt sai: đối chiếu với danh sách gốc.)";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidDataException or System.Text.Json.JsonException)
        {
            ModelText.Text = "Không gọi được mô hình cục bộ: " + ex.Message;
        }
        finally
        {
            ModelButton.IsEnabled = true;
        }
    }

    private void Filter_Changed(object sender, RoutedEventArgs e) => ApplyFilter();

    private void ApplyFilter()
    {
        if (Grid is null || SearchBox is null) return;
        string q = SearchBox.Text.Trim();
        var shown = _rows.Where(r => (WarnOnly.IsChecked != true || r.HasWarning)
                                     && (q.Length == 0 || r.Search.Contains(q, StringComparison.OrdinalIgnoreCase))).ToList();
        Grid.ItemsSource = shown;
        int warn = _rows.Count(r => r.HasWarning);
        SummaryText.Text = _rows.Count == 0
            ? "Chưa kiểm tra máy nào. Bấm Kiểm tra cả phòng: mỗi máy đọc cấu hình (CPU, RAM, ổ đĩa, card đồ họa, card mạng) và đo ping cổng mạng, DNS, Internet."
            : $"{_rows.Count} máy đã kiểm tra · {warn} máy có cảnh báo" + (shown.Count != _rows.Count ? $" · đang hiện {shown.Count}" : "") +
              " · ngưỡng: ổ hệ thống trống dưới 5 GB hoặc 10%, RAM dưới 4 GB, mạng dưới 100 Mbps, ping cổng mạng trên 50 ms, chưa khởi động lại trên 7 ngày, nhiệt độ từ 80 °C.";
    }

    private IReadOnlyList<string> SelectedMachines() => Grid.SelectedItems.OfType<DeviceRow>().Select(r => r.Machine).ToList();

    private void Grid_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        var sel = Grid.SelectedItems.OfType<DeviceRow>().ToList();
        DetailText.Text = sel.Count switch
        {
            0 => "Chọn một máy để xem chi tiết ổ đĩa, card mạng.",
            1 => sel[0].Details,
            _ => $"Đang chọn {sel.Count} máy.",
        };
        RepairButton.IsEnabled = sel.Count > 0;
        CheckSelectedButton.IsEnabled = sel.Count > 0;
    }

    private async Task RunAsync(IReadOnlyList<string>? machines)
    {
        CheckAllButton.IsEnabled = CheckSelectedButton.IsEnabled = false;
        SummaryText.Text = "Đang kiểm tra… (mỗi máy mất vài giây để đo mạng)";
        try
        {
            var (ok, total) = await _check(machines);
            ApplyFilter();
            SummaryText.Text = (total == 0 ? "Không có máy nào đang trực tuyến để kiểm tra. " : $"Đã kiểm tra {ok}/{total} máy. ") + SummaryText.Text;
        }
        finally
        {
            CheckAllButton.IsEnabled = true;
            CheckSelectedButton.IsEnabled = Grid.SelectedItems.Count > 0;
        }
    }

    private async void CheckAll_Click(object sender, RoutedEventArgs e) => await RunAsync(null);

    private async void CheckSelected_Click(object sender, RoutedEventArgs e)
    {
        var machines = SelectedMachines();
        if (machines.Count > 0) await RunAsync(machines);
    }

    private void Repair_Click(object sender, RoutedEventArgs e)
    {
        var machines = SelectedMachines();
        if (machines.Count > 0) _openRepair(machines);
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "Excel (*.xlsx)|*.xlsx",
            FileName = $"Thiet-bi-{_room}-{DateTime.Now:yyyyMMdd}.xlsx",
        };
        if (dialog.ShowDialog(OwnerWindow) != true) return;
        try
        {
            ReportWorkbook.Write(dialog.FileName, new ReportData(_room, Environment.MachineName, DateTimeOffset.Now, null, null,
                null, _store.All, null, null, null, null, null));
            Process.Start(new ProcessStartInfo(dialog.FileName) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(OwnerWindow!, "Không ghi được file: " + ex.Message, "QLPM", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
