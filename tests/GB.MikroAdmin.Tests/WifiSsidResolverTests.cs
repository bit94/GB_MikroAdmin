using GB.MikroAdmin.Core.Services;
using Xunit;

namespace GB.MikroAdmin.Tests;

public sealed class WifiSsidResolverTests
{
    [Theory]
    [InlineData("\"GB_nextGen_PA01\"", "GB_nextGen")]
    [InlineData("GB_nextGen_pa01", "GB_nextGen")]
    [InlineData("  Mi Red  ", "Mi Red")]
    public void Normalize_accepts_real_ssids_and_removes_android_quotes_and_the_pa01_suffix(string raw, string expected)
    {
        Assert.Equal(expected, WifiSsidResolver.Normalize(raw));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("<unknown ssid>")]
    [InlineData("0x")]
    [InlineData("\"\"")]
    public void Normalize_rejects_unknown_or_empty_values(string? raw)
    {
        Assert.Null(WifiSsidResolver.Normalize(raw));
    }

    [Fact]
    public void Resolve_prefers_the_detected_network()
    {
        Assert.Equal("Red actual", WifiSsidResolver.Resolve("\"Red actual\"", "Red anterior"));
    }

    [Fact]
    public void Resolve_keeps_the_previous_network_when_detection_fails()
    {
        Assert.Equal("Red anterior", WifiSsidResolver.Resolve("<unknown ssid>", "Red anterior"));
    }

    [Fact]
    public void Resolve_falls_back_to_the_example_network()
    {
        Assert.Equal("GB_nextGen", WifiSsidResolver.Resolve(null, null));
        Assert.Equal("GB_nextGen", WifiSsidResolver.Resolve("<unknown ssid>", "  "));
    }
}
