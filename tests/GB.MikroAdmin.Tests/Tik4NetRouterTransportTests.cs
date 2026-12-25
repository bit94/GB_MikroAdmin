using GB.MikroAdmin.Core.Models;
using GB.MikroAdmin.Core.Services;
using Xunit;

namespace GB.MikroAdmin.Tests;

public sealed class Tik4NetRouterTransportTests
{
    private static RouterSettings RealSettings => new("192.168.88.1", 8729, "admin", "secret", UseTls: true, Simulated: false);

    [Fact]
    public async Task RemoveUsers_resolves_ids_and_sends_a_single_batched_remove()
    {
        var session = new FakeSession
        {
            Rows =
            {
                ["/ip/hotspot/user/print"] =
                [
                    Row((".id", "*1A"), ("name", "111111")),
                    Row((".id", "*1B"), ("name", "222222"))
                ]
            }
        };

        await using var transport = await ConnectAsync(session);
        var removed = await transport.RemoveUsersAsync(["111111", "222222"], CancellationToken.None);

        Assert.Equal(2, removed);
        var call = Assert.Single(session.Executions);
        Assert.Equal("/ip/hotspot/user/remove", call.Command);
        // Pasar nombres en "numbers" fallaba contra un equipo real: RouterOS espera índice o rango.
        Assert.Equal("*1A,*1B", call.Parameters["numbers"]);
    }

    [Fact]
    public async Task RemoveUsers_with_a_single_name_removes_just_that_user()
    {
        var session = new FakeSession
        {
            Rows =
            {
                ["/ip/hotspot/user/print"] =
                [
                    Row((".id", "*1A"), ("name", "111111")),
                    Row((".id", "*1B"), ("name", "222222"))
                ]
            }
        };

        await using var transport = await ConnectAsync(session);
        var removed = await transport.RemoveUsersAsync(["222222"], CancellationToken.None);

        Assert.Equal(1, removed);
        var call = Assert.Single(session.Executions);
        Assert.Equal("*1B", call.Parameters["numbers"]);
    }

    [Fact]
    public async Task RemoveUsers_ignores_names_that_no_longer_exist()
    {
        var session = new FakeSession
        {
            Rows = { ["/ip/hotspot/user/print"] = [Row((".id", "*1A"), ("name", "111111"))] }
        };

        await using var transport = await ConnectAsync(session);
        var removed = await transport.RemoveUsersAsync(["999999"], CancellationToken.None);

        Assert.Equal(0, removed);
        Assert.Empty(session.Executions);
    }

    [Fact]
    public async Task AddUser_sends_the_limit_in_routeros_notation()
    {
        var session = new FakeSession();
        await using var transport = await ConnectAsync(session);

        await transport.AddUserAsync("123456", string.Empty, "limitado", TimeSpan.FromDays(7), CancellationToken.None);

        var call = Assert.Single(session.Executions);
        Assert.Equal("/ip/hotspot/user/add", call.Command);
        Assert.Equal("1w", call.Parameters["limit-uptime"]);
        Assert.Equal(string.Empty, call.Parameters["password"]);
    }

    [Fact]
    public async Task AddProfile_stores_the_duration_in_session_timeout()
    {
        var session = new FakeSession();
        await using var transport = await ConnectAsync(session);

        await transport.AddProfileAsync("plan", "2M/2M", TimeSpan.FromHours(3), CancellationToken.None);

        var call = Assert.Single(session.Executions);
        Assert.Equal("/ip/hotspot/user/profile/add", call.Command);
        Assert.Equal("3h", call.Parameters["session-timeout"]);
        // RouterOS no admite el campo comment en /ip/hotspot/user/profile.
        Assert.False(call.Parameters.ContainsKey("comment"));
    }

    [Fact]
    public async Task UpdateProfile_resolves_the_id_and_sets_session_timeout()
    {
        var session = new FakeSession
        {
            Rows =
            {
                ["/ip/hotspot/user/profile/print"] =
                [
                    Row((".id", "*5"), ("name", "plan"), ("session-timeout", "1h"))
                ]
            }
        };

        await using var transport = await ConnectAsync(session);
        await transport.UpdateProfileAsync("plan", "4M/4M", TimeSpan.FromHours(2), CancellationToken.None);

        var call = Assert.Single(session.Executions);
        Assert.Equal("/ip/hotspot/user/profile/set", call.Command);
        Assert.Equal("*5", call.Parameters["numbers"]);
        Assert.Equal("4M/4M", call.Parameters["rate-limit"]);
        Assert.Equal("2h", call.Parameters["session-timeout"]);
        Assert.False(call.Parameters.ContainsKey("comment"));
    }

    [Fact]
    public async Task UpdateProfile_fails_when_the_profile_no_longer_exists()
    {
        var session = new FakeSession();
        await using var transport = await ConnectAsync(session);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => transport.UpdateProfileAsync("plan", "4M/4M", TimeSpan.FromHours(2), CancellationToken.None));
        Assert.Empty(session.Executions);
    }

    [Fact]
    public async Task RemoveProfile_resolves_the_id_and_sends_a_remove()
    {
        var session = new FakeSession
        {
            Rows =
            {
                ["/ip/hotspot/user/profile/print"] =
                [
                    Row((".id", "*5"), ("name", "plan")),
                    Row((".id", "*6"), ("name", "otro"))
                ]
            }
        };

        await using var transport = await ConnectAsync(session);
        var removed = await transport.RemoveProfileAsync("plan", CancellationToken.None);

        Assert.Equal(1, removed);
        var call = Assert.Single(session.Executions);
        Assert.Equal("/ip/hotspot/user/profile/remove", call.Command);
        Assert.Equal("*5", call.Parameters["numbers"]);
    }

    [Fact]
    public async Task RemoveProfile_ignores_a_profile_that_no_longer_exists()
    {
        var session = new FakeSession();
        await using var transport = await ConnectAsync(session);

        var removed = await transport.RemoveProfileAsync("plan", CancellationToken.None);

        Assert.Equal(0, removed);
        Assert.Empty(session.Executions);
    }

    [Fact]
    public async Task Users_reads_limit_uptime_and_active_session()
    {
        var session = new FakeSession
        {
            Rows =
            {
                ["/ip/hotspot/user/print"] =
                [
                    Row(("name", "123456"), ("profile", "limitado"), ("limit-uptime", "1h"), ("uptime", "30m"))
                ],
                ["/ip/hotspot/active/print"] =
                [
                    Row(("user", "123456"), ("address", "192.168.88.50"))
                ]
            }
        };

        await using var transport = await ConnectAsync(session);
        var user = Assert.Single(await transport.UsersAsync(CancellationToken.None));

        Assert.Equal(TimeSpan.FromHours(1), user.LimitUptime);
        Assert.Equal(TimeSpan.FromMinutes(30), user.Uptime);
        Assert.True(user.IsOnline);
        Assert.Equal(TicketState.Online, user.State);
    }

    [Fact]
    public async Task Users_without_an_active_session_are_paused()
    {
        var session = new FakeSession
        {
            Rows =
            {
                ["/ip/hotspot/user/print"] =
                [
                    Row(("name", "123456"), ("profile", "limitado"), ("limit-uptime", "1h"), ("uptime", "30m"))
                ],
                // Una sesión de otro código no debe marcar en línea a este ticket.
                ["/ip/hotspot/active/print"] =
                [
                    Row(("user", "999999"), ("address", "192.168.88.51"))
                ]
            }
        };

        await using var transport = await ConnectAsync(session);
        var user = Assert.Single(await transport.UsersAsync(CancellationToken.None));

        Assert.False(user.IsOnline);
        Assert.Equal(TicketState.Paused, user.State);
    }

    [Fact]
    public async Task Profiles_reads_the_ticket_duration_from_session_timeout()
    {
        var session = new FakeSession
        {
            Rows =
            {
                ["/ip/hotspot/user/profile/print"] =
                [
                    Row(("name", "limitado"), ("rate-limit", "2M/2M"), ("shared-users", "1"),
                        ("session-timeout", "2h30m"))
                ]
            }
        };

        await using var transport = await ConnectAsync(session);
        var profile = Assert.Single(await transport.ProfilesAsync(CancellationToken.None));

        Assert.Equal(TimeSpan.FromMinutes(150), profile.TicketDuration);
        Assert.Equal(1, profile.SharedUsers);
    }

    [Fact]
    public async Task Profiles_treats_none_session_timeout_as_no_duration()
    {
        var session = new FakeSession
        {
            Rows =
            {
                ["/ip/hotspot/user/profile/print"] =
                [
                    Row(("name", "default"), ("session-timeout", "none"))
                ]
            }
        };

        await using var transport = await ConnectAsync(session);
        var profile = Assert.Single(await transport.ProfilesAsync(CancellationToken.None));

        Assert.Null(profile.TicketDuration);
    }

    [Fact]
    public async Task Profiles_falls_back_to_the_legacy_comment_marker()
    {
        var session = new FakeSession
        {
            Rows =
            {
                ["/ip/hotspot/user/profile/print"] =
                [
                    Row(("name", "antiguo"), ("comment", "GBM:voucher-duration=45m"))
                ]
            }
        };

        await using var transport = await ConnectAsync(session);
        var profile = Assert.Single(await transport.ProfilesAsync(CancellationToken.None));

        Assert.Equal(TimeSpan.FromMinutes(45), profile.TicketDuration);
    }

    [Fact]
    public async Task AddUser_includes_the_expiry_marker_comment_when_provided()
    {
        var session = new FakeSession();
        await using var transport = await ConnectAsync(session);

        await transport.AddUserAsync(
            "123456", string.Empty, "limitado", TimeSpan.FromMinutes(5), CancellationToken.None,
            comment: "GBEXP:abc:1900000000");

        var call = Assert.Single(session.Executions);
        Assert.Equal("GBEXP:abc:1900000000", call.Parameters["comment"]);
    }

    [Fact]
    public async Task ScheduleUserExpiry_creates_a_single_shot_scheduler_for_routeros_6()
    {
        var session = new FakeSession();
        await using var transport = await ConnectAsync(session);
        var deadline = new DateTimeOffset(2026, 12, 25, 13, 5, 9, TimeSpan.FromHours(-6));

        await transport.ScheduleUserExpiryAsync("abc123", deadline, CancellationToken.None);

        var call = Assert.Single(session.Executions);
        Assert.Equal("/system/scheduler/add", call.Command);
        Assert.Equal("gbexp-abc123", call.Parameters["name"]);
        Assert.Equal("dec/25/2026", call.Parameters["start-date"]);
        Assert.Equal("13:05:09", call.Parameters["start-time"]);
        Assert.Equal("0s", call.Parameters["interval"]);
        Assert.Contains("find where comment~\"GBEXP:abc123:\"", call.Parameters["on-event"]);
        Assert.Contains("disabled=yes", call.Parameters["on-event"]);
        Assert.Contains("/system scheduler remove", call.Parameters["on-event"]);
    }

    [Fact]
    public async Task Users_reads_disabled_state_and_clock_expiry_from_the_comment()
    {
        var expiresAt = DateTimeOffset.FromUnixTimeSeconds(1_900_000_000);
        var session = new FakeSession
        {
            Rows =
            {
                ["/ip/hotspot/user/print"] =
                [
                    Row(("name", "123456"), ("profile", "limitado"), ("limit-uptime", "1h"),
                        ("uptime", "0s"), ("disabled", "true"),
                        ("comment", TicketExpiryMarker.Format("abc123", expiresAt)))
                ]
            }
        };

        await using var transport = await ConnectAsync(session);
        var user = Assert.Single(await transport.UsersAsync(CancellationToken.None));

        Assert.True(user.IsDisabled);
        Assert.Equal(expiresAt, user.ExpiresAt);
        Assert.Equal(TicketState.Expired, user.State);
    }

    [Fact]
    public async Task Connect_rejects_a_non_tls_endpoint()
    {
        await using var transport = new Tik4NetRouterTransport(new FakeSessionFactory());

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => transport.ConnectAsync(RealSettings with { UseTls = false }, CancellationToken.None));
    }

    [Fact]
    public async Task Connect_opens_the_session_with_the_requested_settings()
    {
        var factory = new FakeSessionFactory();
        await using var transport = new Tik4NetRouterTransport(factory);

        await transport.ConnectAsync(RealSettings, CancellationToken.None);

        Assert.True(factory.Opened);
        Assert.Equal(RealSettings, factory.Settings);
    }

    [Fact]
    public async Task Operations_require_an_active_connection()
    {
        await using var transport = new Tik4NetRouterTransport(new FakeSessionFactory());

        await Assert.ThrowsAsync<RouterConnectionException>(
            () => transport.UsersAsync(CancellationToken.None));
    }



    private static async Task<IRouterTransport> ConnectAsync(ITikSession session)
    {
        var transport = new Tik4NetRouterTransport(new FakeSessionFactory(session));
        await transport.ConnectAsync(RealSettings, CancellationToken.None);
        return transport;
    }

    private static ITikRow Row(params (string Field, string Value)[] fields) => new FakeRow(fields);

    private sealed class FakeRow(params (string Field, string Value)[] fields) : ITikRow
    {
        private readonly Dictionary<string, string> _fields =
            fields.ToDictionary(f => f.Field, f => f.Value, StringComparer.OrdinalIgnoreCase);

        public string GetString(string field) => GetStringOrNull(field) ?? string.Empty;

        public string? GetStringOrNull(string field) => _fields.TryGetValue(field, out var value) ? value : null;

        public bool GetBool(string field) => string.Equals(GetStringOrNull(field), "true", StringComparison.OrdinalIgnoreCase);

        public int GetInt(string field, int fallback) => int.TryParse(GetStringOrNull(field), out var v) ? v : fallback;
    }

    private sealed class FakeSession : ITikSession
    {
        public Dictionary<string, List<ITikRow>> Rows { get; } = new(StringComparer.OrdinalIgnoreCase);

        public List<(string Command, IReadOnlyDictionary<string, string> Parameters)> Executions { get; } = [];

        public Task<IReadOnlyList<ITikRow>> ListAsync(string command, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<ITikRow>>(
                Rows.TryGetValue(command, out var rows) ? rows : []);

        public Task ExecuteAsync(string command, IReadOnlyDictionary<string, string> parameters, CancellationToken cancellationToken)
        {
            Executions.Add((command, parameters));
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeSessionFactory(ITikSession? session = null) : ITikSessionFactory
    {
        public bool Opened { get; private set; }

        public RouterSettings? Settings { get; private set; }

        public Task<ITikSession> OpenAsync(RouterSettings settings, CancellationToken cancellationToken)
        {
            Opened = true;
            Settings = settings;
            return Task.FromResult(session ?? new FakeSession());
        }
    }
}
