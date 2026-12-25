using GB.MikroAdmin.Core.Services;
using Xunit;

namespace GB.MikroAdmin.Tests;

public sealed class TicketExpiryMarkerTests
{
    [Fact]
    public void Format_roundtrips_batch_and_expiry()
    {
        var expiresAt = new DateTimeOffset(2026, 12, 25, 19, 5, 9, TimeSpan.Zero);
        var comment = TicketExpiryMarker.Format("abc123", expiresAt);

        Assert.True(TicketExpiryMarker.TryParse(comment, out var batchId, out var parsed));
        Assert.Equal("abc123", batchId);
        Assert.Equal(expiresAt, parsed);
        Assert.True(TicketExpiryMarker.MatchesBatch(comment, "abc123"));
        Assert.False(TicketExpiryMarker.MatchesBatch(comment, "otro"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("un comentario cualquiera")]
    [InlineData("GBEXP:abc")]
    [InlineData("GBEXP::1900000000")]
    [InlineData("GBEXP:abc:no-es-numero")]
    public void TryParse_rejects_values_without_a_valid_marker(string? comment)
    {
        Assert.False(TicketExpiryMarker.TryParse(comment, out _, out _));
    }

    [Fact]
    public void Routeros_6_date_is_lowercase_month_name_with_slashes()
    {
        var date = new DateTime(2026, 12, 25, 13, 5, 9);

        Assert.Equal("dec/25/2026", RouterOsExpiryScript.FormatDate(date));
        Assert.Equal("13:05:09", RouterOsExpiryScript.FormatTime(date));
    }

    [Fact]
    public void Disable_script_targets_the_batch_and_removes_its_scheduler()
    {
        var script = RouterOsExpiryScript.BuildDisableScript("abc123");

        Assert.Contains("find where comment~\"GBEXP:abc123:\"", script);
        Assert.Contains("disabled=yes", script);
        Assert.Contains("/ip hotspot active remove", script);
        Assert.Contains("find where name=\"gbexp-abc123\"", script);
    }

    [Theory]
    [InlineData("")]
    [InlineData("con espacios")]
    [InlineData("con\"comillas")]
    public void Scheduler_name_rejects_unsafe_batch_ids(string batchId)
    {
        Assert.Throws<ArgumentException>(() => RouterOsExpiryScript.SchedulerName(batchId));
    }
}
