// SPDX-License-Identifier: GPL-3.0-or-later
using System.Globalization;

namespace Oriel.Core.Adb;

/// <summary>Runs adb with some arguments. Separate from <see cref="AdbClient"/> so tests can script the answers.</summary>
public interface ICommandRunner
{
    Task<CommandResult> RunAsync(IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct);
}

public sealed class AdbProcessRunner(string adbPath) : ICommandRunner
{
    public Task<CommandResult> RunAsync(IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct) =>
        ProcessRunner.RunAsync(adbPath, args, timeout, ct);
}

/// <summary>
/// The adb CLI, the same calls the Phase 0 scripts make. (IDEA.md considered AdvancedSharpAdbClient; the CLI
/// is AOT-safe and already proven by the scripts, so it stays until there's a reason to switch.)
/// </summary>
public sealed class AdbClient(ICommandRunner runner)
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    public Task<CommandResult> RunAsync(IReadOnlyList<string> args, TimeSpan? timeout = null, CancellationToken ct = default) =>
        runner.RunAsync(args, timeout ?? DefaultTimeout, ct);

    public Task<CommandResult> ShellAsync(string serial, string command, TimeSpan? timeout = null, CancellationToken ct = default) =>
        RunAsync(["-s", serial, "shell", command], timeout, ct);

    public async Task<IReadOnlyList<AdbDevice>> GetDevicesAsync(CancellationToken ct = default) =>
        AdbParsers.ParseDevices((await RunAsync(["devices"], ct: ct).ConfigureAwait(false)).Output);

    public async Task<IReadOnlyList<MdnsService>> GetMdnsServicesAsync(CancellationToken ct = default) =>
        AdbParsers.ParseMdnsServices((await RunAsync(["mdns", "services"], ct: ct).ConfigureAwait(false)).Output);

    /// <summary><c>adb connect</c>, then checks the device really answers.</summary>
    public async Task<bool> ConnectAsync(string address, CancellationToken ct = default)
    {
        try
        {
            var r = await RunAsync(["connect", address], TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
            // Also matches "already connected to"; failures say "failed to connect to" / "cannot connect to".
            if (!r.Output.Contains("connected to", StringComparison.OrdinalIgnoreCase)) return false;
            var s = await RunAsync(["-s", address, "get-state"], TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
            return s.Output == "device";
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>adb keeps listing a vanished phone as "device" for a while, so ask it something.</summary>
    public async Task<bool> IsAliveAsync(string serial, CancellationToken ct = default)
    {
        try
        {
            return (await ShellAsync(serial, "echo ok", TimeSpan.FromSeconds(4), ct).ConfigureAwait(false)).Output == "ok";
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return false;
        }
    }

    public Task DisconnectAsync(string? serial = null, CancellationToken ct = default) =>
        RunAsync(serial is null ? ["disconnect"] : ["disconnect", serial], ct: ct);

    public Task SwitchToTcpipAsync(string serial, int port, CancellationToken ct = default) =>
        RunAsync(["-s", serial, "tcpip", port.ToString(CultureInfo.InvariantCulture)], ct: ct);

    public async Task<string?> GetPhoneIpAsync(string serial, CancellationToken ct = default)
    {
        try
        {
            var r = await ShellAsync(serial, "ip -4 -o addr show wlan0", TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
            return AdbParsers.ParseIpv4(r.Output);
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    public async Task<string> GetPropAsync(string serial, string name, CancellationToken ct = default) =>
        (await ShellAsync(serial, $"getprop {name}", TimeSpan.FromSeconds(5), ct).ConfigureAwait(false)).Output.Trim();

    /// <summary>The name from About phone ("Galaxy S23 Ultra"); null when unset or unreadable.</summary>
    public async Task<string?> GetDeviceNameAsync(string serial, CancellationToken ct = default)
    {
        var r = await ShellAsync(serial, "settings get global device_name", TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
        var name = r.Output.Trim();
        return r.ExitCode == 0 && name.Length > 0 && name != "null" && !name.Contains('\n') ? name : null;
    }

    /// <summary>KEYCODE_WAKEUP never toggles (unlike POWER), so it is safe to send when already awake.</summary>
    public Task WakeAsync(string serial, CancellationToken ct = default) =>
        ShellAsync(serial, "input keyevent KEYCODE_WAKEUP", ct: ct);

    public Task SleepAsync(string serial, CancellationToken ct = default) =>
        ShellAsync(serial, "input keyevent KEYCODE_SLEEP", TimeSpan.FromSeconds(5), ct);

    public async Task<bool> IsKeyguardShowingAsync(string serial, CancellationToken ct = default) =>
        (await ShellAsync(serial, "dumpsys window | grep -m1 isKeyguardShowing", TimeSpan.FromSeconds(5), ct).ConfigureAwait(false))
            .Output.Contains("isKeyguardShowing=true", StringComparison.Ordinal);
}
