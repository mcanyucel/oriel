// SPDX-License-Identifier: GPL-3.0-or-later
using System.Net;
using System.Net.Sockets;

namespace Oriel.Core.Sessions;

/// <summary>
/// Picks the local ports scrcpy listens on. Its default range can be blocked as a whole: WSL with mirrored networking
/// reserves 4096 consecutive ports, at a different place each time it starts, and Windows doesn't list them as excluded.
/// </summary>
public static class ScrcpyPorts
{
    private const int DefaultFirst = 27183;
    private const int Count = 17;   // scrcpy's default range is 27183:27199

    // At least 4096 apart, so one WSL reservation can't block two of them.
    private static readonly int[] FallbackFirsts = [31283, 35383, 39483, 43583, 47683, 23083, 18983, 14883];

    /// <summary>The <c>--port</c> argument to add, or null when scrcpy's default range works (or nothing does).</summary>
    public static string? FindArgument(Func<int, bool>? canBind = null)
    {
        canBind ??= CanBind;
        if (HasFreePort(DefaultFirst)) return null;
        foreach (var first in FallbackFirsts)
            if (HasFreePort(first)) return $"--port={first}:{first + Count - 1}";
        return null;

        bool HasFreePort(int first) => Enumerable.Range(first, Count).Any(canBind);
    }

    private static bool CanBind(int port)
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            socket.Bind(new IPEndPoint(IPAddress.Loopback, port));
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }
}
