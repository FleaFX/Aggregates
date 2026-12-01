using System.Buffers.Binary;
using System.Text.Json;
using Aggregates.Testing;
using FluentAssertions;
using KurrentDB.Client;
using Microsoft.Extensions.DependencyInjection;

namespace Aggregates.Subscriptions;

[Trait("Category", "Integration")]
public class CheckpointStoreTests(ITestOutputHelper output) {
    [Theory, MemberData(nameof(Stores.All), MemberType = typeof(Stores))]
    public async Task GetAsync_ReturnsNull_ForUnknownSubscription(Transport transport) {
        await using var store = await Stores.StartAsync(transport);
        await using var host = await TestHost.StartAsync(store, output, o => o.Projections());
        var checkpoints = host.Services.GetRequiredService<ICheckpointStore>();

        (await checkpoints.GetAsync("unknown", TestContext.Current.CancellationToken)).Should().BeNull();
    }

    [Theory, MemberData(nameof(Stores.All), MemberType = typeof(Stores))]
    public async Task GetAsync_ReturnsLastStoredPosition(Transport transport) {
        await using var store = await Stores.StartAsync(transport);
        await using var host = await TestHost.StartAsync(store, output, o => o.Projections());
        var checkpoints = host.Services.GetRequiredService<ICheckpointStore>();

        await checkpoints.StoreAsync("subscription-1", 10, TestContext.Current.CancellationToken);
        await checkpoints.StoreAsync("subscription-1", 20, TestContext.Current.CancellationToken);

        (await checkpoints.GetAsync("subscription-1", TestContext.Current.CancellationToken)).Should().Be(20);
    }

    [Theory, MemberData(nameof(Stores.All), MemberType = typeof(Stores))]
    public async Task StoreAsync_StoresPositionAsLittleEndianULongInData(Transport transport) {
        await using var store = await Stores.StartAsync(transport);
        await using var host = await TestHost.StartAsync(store, output, o => o.Projections());
        var checkpoints = host.Services.GetRequiredService<ICheckpointStore>();

        await checkpoints.StoreAsync("subscription-1", 268437090, TestContext.Current.CancellationToken);

        var stored = (await store.ReadAllAsync()).Single(e => e.Stream == "checkpoint-subscription-1");
        stored.Data.ToArray().Should().Equal(0x62, 0x06, 0x00, 0x10, 0x00, 0x00, 0x00, 0x00);
    }

    [Theory, MemberData(nameof(Stores.All), MemberType = typeof(Stores))]
    public async Task StoreAsync_StoresPositionAsJsonInMetadata(Transport transport) {
        await using var store = await Stores.StartAsync(transport);
        await using var host = await TestHost.StartAsync(store, output, o => o.Projections());
        var checkpoints = host.Services.GetRequiredService<ICheckpointStore>();

        await checkpoints.StoreAsync("subscription-1", 268437090, TestContext.Current.CancellationToken);

        var stored = (await store.ReadAllAsync()).Single(e => e.Stream == "checkpoint-subscription-1");
        using var metadata = JsonDocument.Parse(stored.Metadata);
        metadata.RootElement.GetProperty("position").GetUInt64().Should().Be(268437090);
    }

    [Theory, MemberData(nameof(Stores.All), MemberType = typeof(Stores))]
    public async Task GetAsync_ReadsCheckpointWithoutMetadata(Transport transport) {
        await using var store = await Stores.StartAsync(transport);
        await using var host = await TestHost.StartAsync(store, output, o => o.Projections());
        var checkpoints = host.Services.GetRequiredService<ICheckpointStore>();
        var data = new byte[sizeof(ulong)];
        BinaryPrimitives.WriteUInt64LittleEndian(data, 268437090);

        await store.AppendRawAsync("checkpoint-subscription-1", "$aggregates-checkpoint", data);

        (await checkpoints.GetAsync("subscription-1", TestContext.Current.CancellationToken)).Should().Be(268437090);
    }

    [Fact]
    public async Task StoreAsync_StoresDataAsOctetStream_OnKurrentDB() {
        await using var store = await Stores.StartAsync(Transport.KurrentDB);
        await using var host = await TestHost.StartAsync(store, output, o => o.Projections());
        var checkpoints = host.Services.GetRequiredService<ICheckpointStore>();
        var client = host.Services.GetRequiredService<KurrentDBClient>();

        await checkpoints.StoreAsync("subscription-1", 10, TestContext.Current.CancellationToken);

        var stored = await client.ReadStreamAsync(Direction.Forwards, "checkpoint-subscription-1", StreamPosition.Start,
            cancellationToken: TestContext.Current.CancellationToken).SingleAsync(TestContext.Current.CancellationToken);
        stored.Event.ContentType.Should().Be("application/octet-stream");
    }

    [Fact]
    public async Task StoreAsync_RetainsOnlyLatestCheckpoint_OnKurrentDB() {
        await using var store = await Stores.StartAsync(Transport.KurrentDB);
        await using var host = await TestHost.StartAsync(store, output, o => o.Projections());
        var checkpoints = host.Services.GetRequiredService<ICheckpointStore>();
        var client = host.Services.GetRequiredService<KurrentDBClient>();

        await checkpoints.StoreAsync("subscription-1", 10, TestContext.Current.CancellationToken);
        await checkpoints.StoreAsync("subscription-1", 20, TestContext.Current.CancellationToken);

        var metadata = await client.GetStreamMetadataAsync("checkpoint-subscription-1", cancellationToken: TestContext.Current.CancellationToken);
        metadata.Metadata.MaxCount.Should().Be(1);
        var events = await client.ReadStreamAsync(Direction.Forwards, "checkpoint-subscription-1", StreamPosition.Start,
            cancellationToken: TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken);
        events.Should().ContainSingle();
    }
}
