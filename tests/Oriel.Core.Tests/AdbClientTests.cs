// SPDX-License-Identifier: GPL-3.0-or-later
using Oriel.Core.Adb;

namespace Oriel.Core.Tests;

public class AdbClientTests
{
    /// <summary>Answers every command with the same output, records the command lines.</summary>
    private sealed class CannedAdb(string output) : ICommandRunner
    {
        public List<string> Calls { get; } = [];

        public Task<CommandResult> RunAsync(IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct)
        {
            Calls.Add(string.Join(' ', args));
            return Task.FromResult(new CommandResult(0, output));
        }
    }

    [Theory]
    // dumpsys complains when grep -q closes the pipe early; that must not confuse the result.
    [InlineData("Failed to write while dumping service power: Broken pipe\noriel:woke\n", true)]
    [InlineData("oriel:awake\n", false)]
    [InlineData("", false)]
    public async Task WakeIfAsleep_reports_whether_it_woke_the_phone(string output, bool expected)
    {
        var adb = new CannedAdb(output);
        Assert.Equal(expected, await new AdbClient(adb).WakeIfAsleepAsync("phone:5555", keepPanelOff: false));
    }

    [Fact]
    public async Task WakeIfAsleep_switches_the_panel_off_only_when_asked_and_only_after_the_wake()
    {
        var plain = new CannedAdb("oriel:woke");
        await new AdbClient(plain).WakeIfAsleepAsync("phone:5555", keepPanelOff: false);
        Assert.DoesNotContain("power-off", plain.Calls.Single());

        var dark = new CannedAdb("oriel:woke");
        await new AdbClient(dark).WakeIfAsleepAsync("phone:5555", keepPanelOff: true);
        var command = dark.Calls.Single();
        Assert.StartsWith("-s phone:5555 shell if dumpsys power | grep -q mWakefulness=Awake;", command);
        Assert.Contains("input keyevent KEYCODE_WAKEUP; sleep 0.5; cmd display power-off 0", command);
    }
}
