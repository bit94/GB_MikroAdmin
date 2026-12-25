using GB.MikroAdmin.Core.Models;
using GB.MikroAdmin.Core.Services;
using Xunit;

namespace GB.MikroAdmin.Tests;

public sealed class TicketListQueryTests
{
    private static readonly HotspotUser[] Users =
    [
        new("300001", "dia", TimeSpan.FromHours(24), TimeSpan.FromHours(1), IsOnline: true),
        new("100002", "hora", TimeSpan.FromHours(1), TimeSpan.FromMinutes(10), IsOnline: false),
        new("200003", "dia", TimeSpan.FromHours(24), TimeSpan.FromHours(24), IsOnline: false),
        new("400004", "hora", TimeSpan.FromHours(1), TimeSpan.Zero, IsOnline: false),
        new("500005", "especial", null, TimeSpan.Zero, IsOnline: false)
    ];

    [Fact]
    public void Default_order_sorts_by_name_ascending()
    {
        var result = TicketListQuery.Apply(Users, new TicketListFilter(), TicketSortOrder.NameAscending);

        Assert.Equal(["100002", "200003", "300001", "400004", "500005"], result.Select(u => u.Name));
    }

    [Fact]
    public void Search_matches_code_or_profile_ignoring_case()
    {
        var byProfile = TicketListQuery.Apply(
            Users, new TicketListFilter(Search: "DIA"), TicketSortOrder.NameAscending);
        var byCode = TicketListQuery.Apply(
            Users, new TicketListFilter(Search: "2000"), TicketSortOrder.NameAscending);

        Assert.Equal(["200003", "300001"], byProfile.Select(u => u.Name));
        Assert.Equal(["200003"], byCode.Select(u => u.Name));
    }

    [Fact]
    public void State_filter_keeps_only_the_requested_state()
    {
        var online = TicketListQuery.Apply(
            Users, new TicketListFilter(State: TicketState.Online), TicketSortOrder.NameAscending);
        var expired = TicketListQuery.Apply(
            Users, new TicketListFilter(State: TicketState.Expired), TicketSortOrder.NameAscending);

        Assert.Equal(["300001"], online.Select(u => u.Name));
        Assert.Equal(["200003"], expired.Select(u => u.Name));
    }

    [Fact]
    public void Profile_filter_and_state_filter_combine()
    {
        var result = TicketListQuery.Apply(
            Users,
            new TicketListFilter(State: TicketState.Available, Profile: "hora"),
            TicketSortOrder.NameAscending);

        Assert.Equal(["400004"], result.Select(u => u.Name));
    }

    [Fact]
    public void Remaining_ascending_puts_unlimited_tickets_last()
    {
        var result = TicketListQuery.Apply(Users, new TicketListFilter(), TicketSortOrder.RemainingAscending);

        Assert.Equal(["200003", "100002", "400004", "300001", "500005"], result.Select(u => u.Name));
    }

    [Fact]
    public void Remaining_descending_puts_unlimited_tickets_last()
    {
        var result = TicketListQuery.Apply(Users, new TicketListFilter(), TicketSortOrder.RemainingDescending);

        Assert.Equal(["300001", "400004", "100002", "200003", "500005"], result.Select(u => u.Name));
    }

    [Fact]
    public void Profile_order_then_name_and_state_order_are_deterministic()
    {
        var byProfile = TicketListQuery.Apply(Users, new TicketListFilter(), TicketSortOrder.ProfileAscending);
        var byState = TicketListQuery.Apply(Users, new TicketListFilter(), TicketSortOrder.State);

        Assert.Equal(["200003", "300001", "500005", "100002", "400004"],
            byProfile.Select(u => u.Name));
        Assert.Equal(["300001", "100002", "400004", "200003", "500005"],
            byState.Select(u => u.Name));
    }
}
