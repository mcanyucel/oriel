// SPDX-License-Identifier: GPL-3.0-or-later
using Oriel.Core.Adb;
using Oriel.Core.Config;
using Oriel.Core.Phone;

namespace Oriel.Core.Tests;

/// <summary>A scripted adb: answers by exact command line, records every call.</summary>
internal sealed class FakeAdb : ICommandRunner
{
    private readonly Dictionary<string, Func<string>> _answers = [];
    public List<string> Calls { get; } = [];

    public FakeAdb On(string command, string output) => On(command, () => output);

    public FakeAdb On(string command, Func<string> output)
    {
        _answers[command] = output;
        return this;
    }

    public Task<CommandResult> RunAsync(IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct)
    {
        var line = string.Join(' ', args);
        Calls.Add(line);
        return _answers.TryGetValue(line, out var answer)
            ? Task.FromResult(new CommandResult(0, answer()))
            : Task.FromResult(new CommandResult(1, $"error: unscripted '{line}'"));
    }
}

public class PhoneConnectorTests
{
    private const string Hw = "R5CW000XXXX";
    private const string Tls = $"adb-{Hw}-aB12cD._adb-tls-connect._tcp";

    private static readonly DeviceConfig Device = new() { Serial = Hw, Ip = "192.168.1.50", Port = 5555 };

    private static (PhoneConnector, FakeAdb) Create(Action<FakeAdb> script)
    {
        var fake = new FakeAdb();
        script(fake);
        var log = new OrielLog(Path.Combine(Path.GetTempPath(), "oriel-tests"));
        return (new PhoneConnector(new AdbClient(fake), log, delay: (_, _) => Task.CompletedTask), fake);
    }

    [Fact]
    public async Task Uses_the_fixed_port_when_it_answers()
    {
        var (connector, fake) = Create(a => a
            .On("devices", "List of devices attached\n192.168.1.50:5555\tdevice\n")
            .On("-s 192.168.1.50:5555 shell echo ok", "ok"));

        var r = await connector.ConnectAsync(Device);

        Assert.Equal(new ConnectResult("192.168.1.50:5555", ConnectionKind.FixedPort, "192.168.1.50"), r);
        Assert.Equal(["devices", "-s 192.168.1.50:5555 shell echo ok"], fake.Calls);
    }

    [Fact]
    public async Task Drops_a_stale_offline_entry_before_reconnecting()
    {
        var (connector, fake) = Create(a => a
            .On("devices", "List of devices attached\n192.168.1.50:5555\toffline\n")
            .On("disconnect 192.168.1.50:5555", "disconnected 192.168.1.50:5555")
            .On("connect 192.168.1.50:5555", "connected to 192.168.1.50:5555")
            .On("-s 192.168.1.50:5555 get-state", "device"));

        var r = await connector.ConnectAsync(Device);

        Assert.Equal("192.168.1.50:5555", r.Serial);
        Assert.Equal(["devices", "disconnect 192.168.1.50:5555", "connect 192.168.1.50:5555", "-s 192.168.1.50:5555 get-state"], fake.Calls);
    }

    [Fact]
    public async Task Finds_the_fixed_port_at_a_new_ip_via_mdns()
    {
        var (connector, _) = Create(a => a
            .On("devices", "List of devices attached\n")
            .On("connect 192.168.1.50:5555", "failed to connect to '192.168.1.50:5555': No route to host")
            .On("mdns services", $"List of discovered mdns services\nadb-{Hw}-aB12cD\t_adb._tcp\t192.168.1.60:5555\nadb-OTHER-x\t_adb._tcp\t192.168.1.50:5555\n")
            .On("connect 192.168.1.60:5555", "connected to 192.168.1.60:5555")
            .On("-s 192.168.1.60:5555 get-state", "device"));

        var r = await connector.ConnectAsync(Device);

        Assert.Equal(new ConnectResult("192.168.1.60:5555", ConnectionKind.FixedPortViaMdns, "192.168.1.60"), r);
    }

    [Fact]
    public async Task After_a_reboot_switches_wireless_debugging_to_the_fixed_port()
    {
        var connectAttempts = 0;
        var (connector, fake) = Create(a => a
            .On("devices", $"List of devices attached\n{Tls}\tdevice\n")
            .On("connect 192.168.1.50:5555", "failed to connect to '192.168.1.50:5555'")
            .On("mdns services", $"List of discovered mdns services\nadb-{Hw}-aB12cD\t_adb-tls-connect._tcp\t192.168.1.60:41233\n")
            .On($"-s {Tls} shell ip -4 -o addr show wlan0", "33: wlan0    inet 192.168.1.60/24 brd 192.168.1.255 scope global wlan0")
            .On($"-s {Tls} tcpip 5555", "restarting in TCP mode port: 5555")
            // The phone's adbd needs a moment to restart on the new port.
            .On("connect 192.168.1.60:5555", () => ++connectAttempts < 3 ? "failed to connect" : "connected to 192.168.1.60:5555")
            .On("-s 192.168.1.60:5555 get-state", "device"));

        var r = await connector.ConnectAsync(Device);

        Assert.Equal(new ConnectResult("192.168.1.60:5555", ConnectionKind.FixedPort, "192.168.1.60"), r);
        Assert.Contains($"-s {Tls} tcpip 5555", fake.Calls);
        Assert.Equal(3, connectAttempts);
    }

    [Fact]
    public async Task Stays_on_wireless_debugging_when_autoTcpip_is_off()
    {
        var device = new DeviceConfig { Serial = Hw, AutoTcpip = false };   // no IP either
        var (connector, fake) = Create(a => a
            .On("devices", $"List of devices attached\n{Tls}\tdevice\n")
            .On("mdns services", "List of discovered mdns services\n"));

        var r = await connector.ConnectAsync(device);

        Assert.Equal(ConnectionKind.WirelessDebugging, r.Kind);
        Assert.Equal(Tls, r.Serial);
        Assert.DoesNotContain(fake.Calls, c => c.Contains("tcpip"));
    }

    private const string Paired = $"Successfully paired to 192.168.1.50:37099 [guid=adb-{Hw}-aB12cD]";

    private static FakeAdb PhoneAnswers(FakeAdb a, string serial) => a
        .On($"-s {serial} shell getprop ro.serialno", Hw)
        .On($"-s {serial} shell getprop ro.product.model", "SM-S918B")
        .On($"-s {serial} shell settings get global device_name", "Galaxy S23 Ultra")
        .On($"-s {serial} shell ip -4 -o addr show wlan0", "33: wlan0    inet 192.168.1.50/24 brd 192.168.1.255");

    [Fact]
    public async Task Pairs_and_uses_the_connection_adb_made_by_itself()
    {
        var (connector, fake) = Create(a => PhoneAnswers(a, Tls)
            .On("pair 192.168.1.50:37099 123456", Paired)
            .On("devices", $"List of devices attached\n{Tls}\tdevice\n"));

        var d = await connector.PairAsync("192.168.1.50", 37099, "123456");

        Assert.Equal((Hw, "192.168.1.50", "Galaxy S23 Ultra", 5555), (d.Serial, d.Ip, d.Name, d.Port));
        Assert.DoesNotContain(fake.Calls, c => c.StartsWith("connect", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Pairs_then_connects_to_the_advertised_port()
    {
        var (connector, fake) = Create(a => PhoneAnswers(a, "192.168.1.50:41233")
            .On("pair 192.168.1.50:37099 123456", Paired)
            .On("devices", "List of devices attached\n")
            .On("mdns services", $"List of discovered mdns services\nadb-{Hw}-aB12cD\t_adb-tls-connect._tcp\t192.168.1.50:41233\n")
            .On("connect 192.168.1.50:41233", "connected to 192.168.1.50:41233")
            .On("-s 192.168.1.50:41233 get-state", "device"));

        var d = await connector.PairAsync("192.168.1.50", 37099, "123456");

        Assert.Equal(Hw, d.Serial);
        Assert.Contains("connect 192.168.1.50:41233", fake.Calls);
    }

    [Fact]
    public async Task Pairing_with_a_wrong_code_says_so()
    {
        var (connector, _) = Create(a => a.On("pair 192.168.1.50:37099 000000", "Failed: Wrong password or connection was dropped."));

        var e = await Assert.ThrowsAsync<PairingException>(() => connector.PairAsync("192.168.1.50", 37099, "000000"));

        Assert.False(e.Paired);
        Assert.Contains("Wrong pairing code", e.Message);
    }

    [Fact]
    public async Task Paired_but_not_found_asks_for_the_connection_port()
    {
        var (connector, fake) = Create(a => a
            .On("pair 192.168.1.50:37099 123456", Paired)
            .On("devices", "List of devices attached\n")
            .On("mdns services", "List of discovered mdns services\n"));

        var e = await Assert.ThrowsAsync<PairingException>(() => connector.PairAsync("192.168.1.50", 37099, "123456"));

        Assert.True(e.Paired);
        Assert.Equal(PhoneConnector.PairSearchAttempts, fake.Calls.Count(c => c == "mdns services"));
    }

    [Fact]
    public async Task Connects_a_new_phone_by_address()
    {
        var (connector, _) = Create(a => PhoneAnswers(a, "192.168.1.50:41233")
            .On("connect 192.168.1.50:41233", "connected to 192.168.1.50:41233")
            .On("-s 192.168.1.50:41233 get-state", "device"));

        var d = await connector.ConnectNewAsync("192.168.1.50", 41233);

        Assert.Equal((Hw, "192.168.1.50"), (d.Serial, d.Ip));
    }

    [Fact]
    public async Task Falls_back_to_the_model_when_the_phone_has_no_name()
    {
        var (connector, _) = Create(a => PhoneAnswers(a, "192.168.1.50:41233")
            .On("-s 192.168.1.50:41233 shell settings get global device_name", "null")
            .On("connect 192.168.1.50:41233", "connected to 192.168.1.50:41233")
            .On("-s 192.168.1.50:41233 get-state", "device"));

        var d = await connector.ConnectNewAsync("192.168.1.50", 41233);

        Assert.Equal("SM-S918B", d.Name);
    }

    [Fact]
    public async Task Explains_what_to_check_when_the_phone_is_gone()
    {
        var (connector, _) = Create(a => a
            .On("devices", "List of devices attached\n")
            .On("connect 192.168.1.50:5555", "failed to connect")
            .On("mdns services", "List of discovered mdns services\n"));

        var e = await Assert.ThrowsAsync<PhoneNotReachableException>(() => connector.ConnectAsync(Device));
        Assert.Contains("Wireless debugging", e.Message);
    }

    [Fact]
    public async Task Raises_Connected_for_every_caller()
    {
        var (connector, _) = Create(a => a
            .On("devices", "List of devices attached\n192.168.1.50:5555\tdevice\n")
            .On("-s 192.168.1.50:5555 shell echo ok", "ok"));
        ConnectResult? seen = null;
        connector.Connected += r => seen = r;

        await connector.ConnectAsync(Device);

        Assert.Equal("192.168.1.50:5555", seen?.Serial);
    }
}
