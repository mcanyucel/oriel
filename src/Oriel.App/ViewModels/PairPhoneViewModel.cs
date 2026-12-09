// SPDX-License-Identifier: GPL-3.0-or-later
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oriel.Core.Config;
using Oriel.Core.Phone;

namespace Oriel.App.ViewModels;

/// <summary>
/// Set up phone: what `adb pair ip:port code` does, from the phone's "Pair device with pairing code" dialog, then
/// connects. If the phone can't be found over mDNS afterwards, asks for the connection port of the Wireless
/// debugging screen instead.
/// </summary>
public sealed partial class PairPhoneViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private readonly PhoneConnector _connector;
    private CancellationTokenSource? _cts;

    public PairPhoneViewModel(MainViewModel main, PhoneConnector connector, string? ip)
    {
        _main = main;
        _connector = connector;
        Host = ip?.Trim() ?? "";
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PairCommand), nameof(ConnectCommand))]
    public partial string Host { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PairCommand))]
    public partial string PairingPort { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PairCommand))]
    public partial string Code { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand))]
    public partial string ConnectPort { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PairCommand), nameof(ConnectCommand), nameof(DetectCommand))]
    public partial bool IsBusy { get; set; }

    [ObservableProperty] public partial string? Status { get; set; }
    [ObservableProperty] public partial string? Error { get; set; }

    /// <summary>Paired, but mDNS didn't turn up the phone: show the connection port field.</summary>
    [ObservableProperty] public partial bool NeedsConnectPort { get; set; }

    // Pasting "192.168.1.50:37099" from the phone's dialog into the IP box fills both boxes.
    partial void OnHostChanged(string value)
    {
        var i = value.LastIndexOf(':');
        if (i <= 0 || value.IndexOf(':') != i || ParsePort(value[(i + 1)..]) is null) return;
        PairingPort = value[(i + 1)..].Trim();
        Host = value[..i].Trim();
    }

    private string CleanHost => Host.Trim();
    private string CodeDigits => new(Code.Where(char.IsAsciiDigit).ToArray());

    private bool HostOk => CleanHost.Length > 0 && Uri.CheckHostName(CleanHost) != UriHostNameType.Unknown;

    private bool CanPair() => !IsBusy && HostOk && ParsePort(PairingPort) is not null && CodeDigits.Length == 6;

    private bool CanConnect() => !IsBusy && HostOk && ParsePort(ConnectPort) is not null;

    private bool CanDetect() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanPair))]
    private Task Pair() =>
        RunAsync("Pairing and connecting…", ct => _connector.PairAsync(CleanHost, ParsePort(PairingPort)!.Value, CodeDigits, ct));

    [RelayCommand(CanExecute = nameof(CanConnect))]
    private Task Connect() =>
        RunAsync("Connecting…", ct => _connector.ConnectNewAsync(CleanHost, ParsePort(ConnectPort)!.Value, ct));

    [RelayCommand(CanExecute = nameof(CanDetect))]
    private Task Detect() => RunAsync("Looking for a paired phone…", ct => _connector.DetectAsync(ct));

    [RelayCommand]
    private void Close()
    {
        _cts?.Cancel();
        _main.ClosePanel();
    }

    private async Task RunAsync(string status, Func<CancellationToken, Task<DeviceConfig>> action)
    {
        Error = null;
        Status = status;
        IsBusy = true;
        using var cts = _cts = new CancellationTokenSource();
        try
        {
            _main.UseNewPhone(await action(cts.Token));
        }
        catch (PairingException e)
        {
            Error = e.Message;
            if (e.Paired) NeedsConnectPort = true;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            // PhoneNotReachableException, or adb itself timing out / failing to start.
            Error = e.Message;
        }
        finally
        {
            _cts = null;
            IsBusy = false;
            Status = null;
        }
    }

    private static int? ParsePort(string text) =>
        int.TryParse(text.Trim(), out var port) && port is > 0 and <= 65535 ? port : null;
}
