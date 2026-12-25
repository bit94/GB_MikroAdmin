using GB.MikroAdmin.Core.Models;
using GB.MikroAdmin.Core.Services;
using Xunit;

namespace GB.MikroAdmin.Tests;

public sealed class RouterServiceTests
{
    [Fact]
    public async Task Concurrent_reads_are_serialized_on_the_transport()
    {
        var transport = new ConcurrencyProbeTransport();
        var service = new RouterService(new StubSettingsStore(), new RouterTransportFactory(_ => transport));
        await service.ConnectAsync();

        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => service.GetUsersAsync()));

        Assert.Equal(1, transport.MaxConcurrency);
    }

    [Fact]
    public async Task Connection_failure_marks_the_session_closed_and_notifies_once()
    {
        var transport = new ConnectionProbeTransport();
        var service = new RouterService(new StubSettingsStore(), new RouterTransportFactory(_ => transport));
        var notified = new List<string>();
        service.ConnectionLost += (_, detail) => notified.Add(detail);
        await service.ConnectAsync();

        await Assert.ThrowsAsync<RouterConnectionException>(() => service.GetUsersAsync());

        Assert.False(service.IsConnected);
        Assert.Null(service.ConnectedHost);
        Assert.Single(notified);
        Assert.True(transport.Disposed);
    }

    [Fact]
    public async Task Write_connection_failure_is_exposed_as_connection_lost()
    {
        var transport = new ConnectionProbeTransport();
        var service = new RouterService(new StubSettingsStore(), new RouterTransportFactory(_ => transport));
        var notified = new List<string>();
        service.ConnectionLost += (_, detail) => notified.Add(detail);
        await service.ConnectAsync();

        await Assert.ThrowsAsync<RouterConnectionException>(
            () => service.AddUserAsync("123456", "123456", "limitado", TimeSpan.FromHours(1)));

        Assert.False(service.IsConnected);
        Assert.Single(notified);
    }

    [Fact]
    public async Task Calling_a_router_operation_without_a_session_reports_connection_lost()
    {
        var service = new RouterService(
            new StubSettingsStore(),
            new RouterTransportFactory(_ => new ConnectionProbeTransport()));

        var exception = await Assert.ThrowsAsync<RouterConnectionException>(() => service.GetUsersAsync());

        Assert.Contains("conexión", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(service.IsConnected);
    }

    private sealed class ConnectionProbeTransport : IRouterTransport
    {
        public bool Disposed { get; private set; }

        public Task ConnectAsync(RouterSettings settings, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<IReadOnlyList<RouterInterface>> InterfacesAsync(CancellationToken cancellationToken) =>
            Task.FromException<IReadOnlyList<RouterInterface>>(new IOException("socket cerrado"));

        public Task<IReadOnlyList<HotspotUser>> UsersAsync(CancellationToken cancellationToken) =>
            Task.FromException<IReadOnlyList<HotspotUser>>(new IOException("socket cerrado"));

        public Task<IReadOnlyList<HotspotProfile>> ProfilesAsync(CancellationToken cancellationToken) =>
            Task.FromException<IReadOnlyList<HotspotProfile>>(new IOException("socket cerrado"));

        public Task AddUserAsync(string name, string password, string profile, TimeSpan limit, CancellationToken cancellationToken, string? comment = null) =>
            Task.FromException(new RouterWriteException(RouterWriteFailureKind.Connection, "Se perdió la conexión con el router."));

        public Task ScheduleUserExpiryAsync(string batchId, DateTimeOffset expiresAt, CancellationToken cancellationToken) =>
            Task.FromException(new RouterWriteException(RouterWriteFailureKind.Connection, "Se perdió la conexión con el router."));

        public Task AddProfileAsync(string name, string rateLimit, TimeSpan ticketDuration, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task UpdateProfileAsync(string name, string rateLimit, TimeSpan ticketDuration, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task<int> RemoveProfileAsync(string name, CancellationToken cancellationToken) => Task.FromResult(0);

        public Task<int> RemoveUsersAsync(IReadOnlyList<string> names, CancellationToken cancellationToken) =>
            Task.FromResult(0);

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class StubSettingsStore : IRouterSettingsStore
    {
        public Task SaveAsync(RouterSettings settings) => Task.CompletedTask;

        public Task<RouterSettings?> GetAsync() =>
            Task.FromResult<RouterSettings?>(new RouterSettings("192.168.88.1", 8729, "admin", string.Empty, false, false));

        public void Clear()
        {
        }
    }

    private sealed class ConcurrencyProbeTransport : IRouterTransport
    {
        private int _active;

        public int MaxConcurrency { get; private set; }

        public Task ConnectAsync(RouterSettings settings, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<IReadOnlyList<RouterInterface>> InterfacesAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<RouterInterface>>([]);

        public async Task<IReadOnlyList<HotspotUser>> UsersAsync(CancellationToken cancellationToken)
        {
            var active = Interlocked.Increment(ref _active);
            MaxConcurrency = Math.Max(MaxConcurrency, active);
            try
            {
                await Task.Delay(20, cancellationToken);
                return [];
            }
            finally
            {
                Interlocked.Decrement(ref _active);
            }
        }

        public Task<IReadOnlyList<HotspotProfile>> ProfilesAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<HotspotProfile>>([]);

        public Task AddUserAsync(string name, string password, string profile, TimeSpan limit, CancellationToken cancellationToken, string? comment = null) =>
            Task.CompletedTask;

        public Task ScheduleUserExpiryAsync(string batchId, DateTimeOffset expiresAt, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task AddProfileAsync(string name, string rateLimit, TimeSpan ticketDuration, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task UpdateProfileAsync(string name, string rateLimit, TimeSpan ticketDuration, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task<int> RemoveProfileAsync(string name, CancellationToken cancellationToken) => Task.FromResult(0);

        public Task<int> RemoveUsersAsync(IReadOnlyList<string> names, CancellationToken cancellationToken) => Task.FromResult(0);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
