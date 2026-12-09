// SPDX-License-Identifier: GPL-3.0-or-later
using System.Text.RegularExpressions;

namespace Oriel.Core.Adb;

public sealed record AdbDevice(string Serial, string State)
{
    public bool IsOnline => State == "device";
}

/// <summary>An <c>adb mdns services</c> entry, e.g. <c>adb-R5CW...-rRZ18M  _adb-tls-connect._tcp  192.168.1.114:41233</c>.</summary>
public sealed record MdnsService(string Name, string Type, string Address);

public static partial class AdbParsers
{
    public const string TlsConnectService = "_adb-tls-connect._tcp";
    public const string PlainService = "_adb._tcp";

    public static IReadOnlyList<AdbDevice> ParseDevices(string output) =>
        DeviceLine().Matches(output).Select(m => new AdbDevice(m.Groups[1].Value, m.Groups[2].Value)).ToList();

    public static IReadOnlyList<MdnsService> ParseMdnsServices(string output) =>
        MdnsLine().Matches(output)
            .Select(m => new MdnsService(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value))
            .ToList();

    /// <summary>The address from <c>ip -4 -o addr show wlan0</c>.</summary>
    public static string? ParseIpv4(string output)
    {
        var m = Inet().Match(output);
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>
    /// <c>adb pair</c> output. Success: <c>Successfully paired to 192.168.1.50:37099 [guid=adb-R5CW...-aB12cD]</c>;
    /// the guid is the name the phone then advertises its connection port under (mDNS).
    /// Failures start with <c>Failed:</c> or <c>error:</c>.
    /// </summary>
    public static (bool Paired, string? Guid) ParsePairResult(string output)
    {
        var m = Paired().Match(output);
        return m.Success ? (true, m.Groups[1].Success ? m.Groups[1].Value : null) : (false, null);
    }

    /// <summary>The host part of <c>ip:port</c>.</summary>
    public static string HostOf(string address)
    {
        var i = address.LastIndexOf(':');
        return i > 0 ? address[..i] : address;
    }

    [GeneratedRegex(@"^(\S+)\s+(device|offline|unauthorized|authorizing|connecting|recovery|sideload)\s*$", RegexOptions.Multiline)]
    private static partial Regex DeviceLine();

    [GeneratedRegex(@"^(\S+)\s+(_adb[\w-]*\._tcp)\.?\s+(\S+:\d+)\s*$", RegexOptions.Multiline)]
    private static partial Regex MdnsLine();

    [GeneratedRegex(@"^Successfully paired to \S+(?:\s+\[guid=([^\]\s]+)\])?", RegexOptions.Multiline)]
    private static partial Regex Paired();

    [GeneratedRegex(@"inet (\d+\.\d+\.\d+\.\d+)")]
    private static partial Regex Inet();
}
