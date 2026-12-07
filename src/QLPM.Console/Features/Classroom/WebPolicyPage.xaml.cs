using System.Windows;
using QLPM.Core.Admin;
using QLPM.Console.Shell;

namespace QLPM.Console.Features.Classroom;

public partial class WebPolicyPage : HostedPage
{
    public WebPolicyPage(WebPolicyArgs? current)
    {
        InitializeComponent();
        var mode = current?.Mode ?? WebModes.Off;
        (mode switch
        {
            WebModes.BlockAll => ModeBlockAll,
            WebModes.Blocklist => ModeBlocklist,
            WebModes.Allowlist => ModeAllowlist,
            _ => ModeOff,
        }).IsChecked = true;
        DomainsInput.Text = string.Join(Environment.NewLine, current?.Domains ?? []);
        UpdateDomainsEnabled();
    }

    public WebPolicyArgs? Result { get; private set; }

    private string SelectedMode =>
        ModeBlockAll.IsChecked == true ? WebModes.BlockAll :
        ModeBlocklist.IsChecked == true ? WebModes.Blocklist :
        ModeAllowlist.IsChecked == true ? WebModes.Allowlist : WebModes.Off;

    private void Mode_Checked(object sender, RoutedEventArgs e) => UpdateDomainsEnabled();

    private void UpdateDomainsEnabled()
    {
        if (DomainsInput is null) return; // đang dựng XAML
        DomainsInput.IsEnabled = SelectedMode is WebModes.Blocklist or WebModes.Allowlist;
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        var domains = DomainsInput.IsEnabled
            ? DomainsInput.Text.Split(['\r', '\n', ',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries).ToList()
            : [];
        var args = new WebPolicyArgs(SelectedMode, domains);
        string? error = args.Validate();
        if (error is not null)
        {
            ErrorText.Text = error switch
            {
                "no-domains" => "Nhập ít nhất một tên miền.",
                "too-many-domains" => $"Tối đa {WebPolicyArgs.MaxDomains} tên miền.",
                _ when error.StartsWith("bad-domain:") => "Tên miền không hợp lệ: " + error["bad-domain:".Length..],
                _ => error,
            };
            return;
        }
        Result = args with { Domains = args.NormalizedDomains };
        Finish(true);
    }
}
