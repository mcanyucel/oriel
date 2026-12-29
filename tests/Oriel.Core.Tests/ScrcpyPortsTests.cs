// SPDX-License-Identifier: GPL-3.0-or-later
using Oriel.Core.Sessions;

namespace Oriel.Core.Tests;

public class ScrcpyPortsTests
{
    [Fact]
    public void Keeps_the_default_range_while_any_of_its_ports_is_free() =>
        Assert.Null(ScrcpyPorts.FindArgument(port => port == 27199));

    [Fact]
    public void Moves_out_of_a_range_reserved_by_wsl() =>
        Assert.Equal("--port=31283:31299", ScrcpyPorts.FindArgument(port => port is < 26875 or > 30970));

    [Fact]
    public void Skips_fallback_ranges_that_are_blocked_too() =>
        Assert.Equal("--port=35383:35399", ScrcpyPorts.FindArgument(port => port is < 27183 or > 31299));

    [Fact]
    public void Leaves_scrcpy_alone_when_nothing_is_free() =>
        Assert.Null(ScrcpyPorts.FindArgument(_ => false));
}
