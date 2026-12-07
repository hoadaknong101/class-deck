using System.Windows;
using QLPM.Core.Admin;
using QLPM.Console.Shell;

namespace QLPM.Console.Features.Machines;

public partial class NetConfigPage : HostedPage
{
    private readonly bool _single;

    /// <param name="machines">Các máy sẽ đổi. IP tĩnh chỉ cho phép khi đổi đúng một máy.</param>
    /// <param name="currentAddress">Địa chỉ đang thấy của máy (một máy) để gợi ý.</param>
    public NetConfigPage(IReadOnlyList<string> machines, string? currentAddress)
    {
        InitializeComponent();
        _single = machines.Count == 1;
        TargetText.Text = _single ? $"Máy {machines[0]}" : $"{machines.Count} máy: {string.Join(", ", machines.Take(6))}{(machines.Count > 6 ? "…" : "")}";
        CurrentText.Text = _single && !string.IsNullOrEmpty(currentAddress) ? $"Đang kết nối từ {currentAddress}" :
            _single ? "" : "Nhiều máy: chỉ đổi được DHCP hoặc DNS (IP tĩnh phải đặt từng máy).";
        IpStatic.IsEnabled = _single;
        if (_single) AddressInput.Text = currentAddress ?? "";
        UpdateEnabled();
    }

    public NetConfigArgs? Result { get; private set; }

    private void Mode_Checked(object sender, RoutedEventArgs e) => UpdateEnabled();

    private void UpdateEnabled()
    {
        if (StaticPanel is null || DnsInput is null) return; // đang dựng XAML
        StaticPanel.IsEnabled = IpStatic.IsChecked == true;
        DnsInput.IsEnabled = DnsStatic.IsChecked == true;
    }

    private static string Mode(bool dhcp, bool isStatic) => isStatic ? AddressModes.Static : dhcp ? AddressModes.Dhcp : AddressModes.Keep;

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        string ipMode = Mode(IpDhcp.IsChecked == true, IpStatic.IsChecked == true);
        string dnsMode = Mode(DnsDhcp.IsChecked == true, DnsStatic.IsChecked == true);
        int prefix = int.TryParse(PrefixInput.Text.Trim(), out int p) ? p : -1;
        var dns = DnsInput.Text.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries).ToList();
        string? gateway = string.IsNullOrWhiteSpace(GatewayInput.Text) ? null : GatewayInput.Text.Trim();
        var args = new NetConfigArgs(ipMode, AddressInput.Text.Trim(), prefix, gateway, dnsMode, dns);
        string? error = args.Validate();
        if (error is not null)
        {
            ErrorText.Text = error switch
            {
                "nothing-to-change" => "Chọn ít nhất một thay đổi.",
                "bad-address" => "Địa chỉ IPv4 không hợp lệ.",
                "bad-prefix" => "Prefix phải từ 8 đến 30 (24 = 255.255.255.0).",
                "bad-gateway" => "Gateway không hợp lệ.",
                "gateway-not-in-subnet" => "Gateway không cùng mạng với địa chỉ.",
                "bad-dns" => "DNS: 1–4 địa chỉ IPv4.",
                _ => error,
            };
            return;
        }
        if (ipMode != AddressModes.Static) args = args with { Address = null, Gateway = null };
        Result = args;
        Finish(true);
    }
}
