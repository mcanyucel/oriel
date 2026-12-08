// SPDX-License-Identifier: GPL-3.0-or-later
using Oriel.Core.Adb;
using Oriel.Core.Config;

namespace Oriel.Core.Phone;

public enum ConnectionKind
{
    /// <summary><c>ip:5555</c> from the config (after <c>adb tcpip</c>).</summary>
    FixedPort,
    /// <summary>The fixed port, but at an address mDNS reported because the phone's IP changed.</summary>
    FixedPortViaMdns,
    /// <summary>The wireless debugging (TLS) connection, whose port changes every time it is toggled.</summary>
    WirelessDebugging,
}

/// <param name="Serial">What to pass to <c>adb -s</c> / <c>scrcpy --serial</c>.</param>
/// <param name="PhoneIp">The phone's current Wi-Fi address, when known.</param>
public sealed record ConnectResult(string Serial, ConnectionKind Kind, string? PhoneIp);

public sealed class PhoneNotReachableException(string message) : Exception(message);

/// <summary>
/// Port of Connect-Phone from scripts/Common.ps1. Order: fixed port → fixed port at an mDNS address (IP changed)
/// → wireless debugging, switched to the fixed port when autoTcpip is on (needed after every phone reboot).
/// Calls are serialized, so sessions and the background monitor never race each other's adb connect/disconnect.
/// </summary>
public sealed class PhoneConnector(AdbClient adb, OrielLog log, Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    public const string NotReachableHelp =
        "Phone not reachable.\n\n" +
        "- Is the phone on the same Wi-Fi?\n" +
        "- Is 'Wireless debugging' on? (Settings > Developer options)\n" +
        "- After a reboot it may be off; turn it on and try again.";

    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Raised after every successful connect, whoever asked for it.</summary>
    public event Action<ConnectResult>? Connected;

    /// <exception cref="PhoneNotReachableException"/>
    public async Task<ConnectResult> ConnectAsync(DeviceConfig device, CancellationToken ct = default)
    {
        if (!device.IsConfigured) throw new PhoneNotReachableException("No phone set up yet.");
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        ConnectResult result;
        try
        {
            result = await ConnectCoreAsync(device, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
        Connected?.Invoke(result);
        return result;
    }

    private async Task<ConnectResult> ConnectCoreAsync(DeviceConfig device, CancellationToken ct)
    {
        var hwSerial = device.Serial!.Trim();
        var port = device.EffectivePort;
        var ip = string.IsNullOrWhiteSpace(device.Ip) ? null : device.Ip.Trim();
        var target = ip is null ? null : $"{ip}:{port}";

        // 1. Fixed port, already connected or reconnectable.
        if (target is not null)
        {
            var hit = (await adb.GetDevicesAsync(ct).ConfigureAwait(false)).FirstOrDefault(d => d.Serial == target);
            if (hit is { IsOnline: true } && await adb.IsAliveAsync(target, ct).ConfigureAwait(false))
                return new ConnectResult(target, ConnectionKind.FixedPort, ip);
            if (hit is not null)
            {
                log.Info($"Dropping stale '{hit.State}' entry for {target}");
                await adb.DisconnectAsync(target, ct).ConfigureAwait(false);
            }
            if (await adb.ConnectAsync(target, ct).ConfigureAwait(false))
            {
                log.Info($"Connected to {target}");
                return new ConnectResult(target, ConnectionKind.FixedPort, ip);
            }
        }

        var prefix = $"adb-{hwSerial}-";
        var services = (await adb.GetMdnsServicesAsync(ct).ConfigureAwait(false))
            .Where(s => s.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .ToList();

        // 2. Fixed port at a different IP (DHCP gave the phone a new address).
        var plain = services.FirstOrDefault(s => s.Type == AdbParsers.PlainService);
        if (plain is not null && plain.Address != target && await adb.ConnectAsync(plain.Address, ct).ConfigureAwait(false))
        {
            log.Info($"Phone found at {plain.Address} via mDNS");
            return new ConnectResult(plain.Address, ConnectionKind.FixedPortViaMdns, AdbParsers.HostOf(plain.Address));
        }

        // 3. Wireless debugging (TLS) connection.
        var tls = (await adb.GetDevicesAsync(ct).ConfigureAwait(false))
            .FirstOrDefault(d => d.IsOnline && d.Serial.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))?.Serial;
        if (tls is null)
        {
            var svc = services.FirstOrDefault(s => s.Type == AdbParsers.TlsConnectService);
            if (svc is not null && await adb.ConnectAsync(svc.Address, ct).ConfigureAwait(false)) tls = svc.Address;
        }
        if (tls is null) throw new PhoneNotReachableException(NotReachableHelp);

        var phoneIp = await adb.GetPhoneIpAsync(tls, ct).ConfigureAwait(false);
        if (!device.EffectiveAutoTcpip)
        {
            log.Info($"Using wireless debugging connection {tls}");
            return new ConnectResult(tls, ConnectionKind.WirelessDebugging, phoneIp);
        }
        if (phoneIp is null)
        {
            log.Info($"Could not read phone IP; staying on {tls}");
            return new ConnectResult(tls, ConnectionKind.WirelessDebugging, null);
        }

        log.Info($"Switching phone to fixed port {port} (via {tls})");
        await adb.SwitchToTcpipAsync(tls, port, ct).ConfigureAwait(false);
        var newTarget = $"{phoneIp}:{port}";
        for (var i = 0; i < 10; i++)
        {
            await _delay(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
            if (await adb.ConnectAsync(newTarget, ct).ConfigureAwait(false))
            {
                log.Info($"Connected to {newTarget}");
                return new ConnectResult(newTarget, ConnectionKind.FixedPort, phoneIp);
            }
        }
        log.Info($"Fixed port did not come up; falling back to {tls}");
        return new ConnectResult(tls, ConnectionKind.WirelessDebugging, phoneIp);
    }

    /// <summary>
    /// First-run setup: finds a phone adb already knows (USB or wireless) or the first wireless debugging service
    /// on the network, and reads what the config needs from it. The phone must have been paired with this PC.
    /// </summary>
    public async Task<DeviceConfig> DetectAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var serial = (await adb.GetDevicesAsync(ct).ConfigureAwait(false)).FirstOrDefault(d => d.IsOnline)?.Serial;
            if (serial is null)
            {
                var svc = (await adb.GetMdnsServicesAsync(ct).ConfigureAwait(false))
                    .FirstOrDefault(s => s.Type == AdbParsers.TlsConnectService);
                if (svc is not null && await adb.ConnectAsync(svc.Address, ct).ConfigureAwait(false)) serial = svc.Address;
            }
            if (serial is null)
                throw new PhoneNotReachableException(
                    "No phone found.\n\n" +
                    "- Turn on Settings > Developer options > Wireless debugging.\n" +
                    "- Pair this PC once: 'Pair device with pairing code', then run\n" +
                    "  adb pair <ip>:<port> <code>\n" +
                    "- Or plug the phone in with USB and allow debugging.");

            var hw = await adb.GetPropAsync(serial, "ro.serialno", ct).ConfigureAwait(false);
            var model = await adb.GetPropAsync(serial, "ro.product.model", ct).ConfigureAwait(false);
            var ip = await adb.GetPhoneIpAsync(serial, ct).ConfigureAwait(false);
            log.Info($"Detected {model} ({hw}) at {ip ?? "unknown IP"}");
            return new DeviceConfig { Name = model, Serial = hw, Ip = ip, Port = 5555, AutoTcpip = true };
        }
        finally
        {
            _gate.Release();
        }
    }
}
