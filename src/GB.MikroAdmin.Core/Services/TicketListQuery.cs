using GB.MikroAdmin.Core.Models;

namespace GB.MikroAdmin.Core.Services;

/// <summary>Orden aplicado a la lista de tickets de la pantalla principal.</summary>
public enum TicketSortOrder
{
    NameAscending,
    NameDescending,
    ProfileAscending,
    RemainingAscending,
    RemainingDescending,
    State
}

/// <summary>Filtros combinables de la lista de tickets.</summary>
public sealed record TicketListFilter(
    string? Search = null,
    TicketState? State = null,
    string? Profile = null);

/// <summary>
/// Filtrado y ordenado puros de la lista de tickets, para poder probarlos sin MAUI. El orden de
/// los empates es siempre el código del ticket, de modo que la lista no baila entre refrescos.
/// </summary>
public static class TicketListQuery
{
    public static IReadOnlyList<HotspotUser> Apply(
        IEnumerable<HotspotUser> users,
        TicketListFilter filter,
        TicketSortOrder sort)
    {
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(filter);

        var query = users;

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var text = filter.Search.Trim();
            query = query.Where(user =>
                user.Name.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                user.Profile.Contains(text, StringComparison.OrdinalIgnoreCase));
        }

        if (filter.State is { } state)
            query = query.Where(user => user.State == state);

        if (!string.IsNullOrWhiteSpace(filter.Profile))
        {
            var profile = filter.Profile.Trim();
            query = query.Where(user => user.Profile.Equals(profile, StringComparison.OrdinalIgnoreCase));
        }

        query = sort switch
        {
            TicketSortOrder.NameDescending => query
                .OrderByDescending(user => user.Name, StringComparer.OrdinalIgnoreCase),
            TicketSortOrder.ProfileAscending => query
                .OrderBy(user => user.Profile, StringComparer.OrdinalIgnoreCase)
                .ThenBy(user => user.Name, StringComparer.OrdinalIgnoreCase),
            TicketSortOrder.RemainingAscending => query
                .OrderBy(user => user.Remaining is null ? 1 : 0)
                .ThenBy(user => user.Remaining ?? TimeSpan.MaxValue)
                .ThenBy(user => user.Name, StringComparer.OrdinalIgnoreCase),
            TicketSortOrder.RemainingDescending => query
                .OrderBy(user => user.Remaining is null ? 1 : 0)
                .ThenByDescending(user => user.Remaining ?? TimeSpan.Zero)
                .ThenBy(user => user.Name, StringComparer.OrdinalIgnoreCase),
            TicketSortOrder.State => query
                .OrderBy(user => StatePriority(user.State))
                .ThenBy(user => user.Name, StringComparer.OrdinalIgnoreCase),
            _ => query.OrderBy(user => user.Name, StringComparer.OrdinalIgnoreCase)
        };

        return query.ToList();
    }

    private static int StatePriority(TicketState state) => state switch
    {
        TicketState.Online => 0,
        TicketState.Paused => 1,
        TicketState.Available => 2,
        TicketState.Expired => 3,
        TicketState.Unlimited => 4,
        _ => 5
    };
}
