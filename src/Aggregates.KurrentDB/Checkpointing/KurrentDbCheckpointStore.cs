using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Text;
using Aggregates.Subscriptions;
using KurrentDB.Client;

namespace Aggregates.KurrentDB.Internal;

/// <summary>
/// Persists subscription checkpoints in KurrentDB. Each subscription gets a dedicated stream
/// named <c>checkpoint-{subscriptionId}</c>; every call to <see cref="StoreAsync"/> appends
/// a new event containing the position as a little-endian <see cref="ulong"/>, with content type
/// <c>application/octet-stream</c>. The event's metadata repeats the position as JSON
/// (<c>{"position":42}</c>), so it is readable in the KurrentDB UI.
/// <see cref="GetAsync"/> reads the position from the data of the last event in that stream.
/// </summary>
/// <remarks>
/// <para>
/// Internal infrastructure of the Aggregates packages. Public only so that those packages can use it;
/// it is not covered by semantic versioning and may change in any release.
/// </para>
/// <para>
/// Checkpoint events use the <c>$aggregates-checkpoint</c> event type. Events whose type starts
/// with <c>$</c> are never delivered to subscriptions, so storing a checkpoint does not feed
/// back into the subscriptions that produce them.
/// </para>
/// <para>
/// The first <see cref="StoreAsync"/> per subscription in this process sets <c>$maxCount</c> to 1
/// on the checkpoint stream, so only the latest checkpoint is retained.
/// </para>
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class KurrentDbCheckpointStore(KurrentDBClient client) : ICheckpointStore {
    const string CheckpointEventType = "$aggregates-checkpoint";
    const string CheckpointContentType = "application/octet-stream";
    static readonly StreamMetadata CheckpointStreamMetadata = new(maxCount: 1);

    // Streams whose metadata has been set by this instance. Setting it is idempotent, so a
    // restart or another instance setting it again is harmless.
    readonly ConcurrentDictionary<string, byte> _streamsWithMetadata = new();

    /// <inheritdoc/>
    public async ValueTask<ulong?> GetAsync(string subscriptionId, CancellationToken cancellationToken = default) {
        var result = client.ReadStreamAsync(
            Direction.Backwards,
            StreamName(subscriptionId),
            StreamPosition.End,
            maxCount: 1,
            cancellationToken: cancellationToken);

        if (await result.ReadState == ReadState.StreamNotFound)
            return null;

        await foreach (var resolvedEvent in result.WithCancellation(cancellationToken))
            return BinaryPrimitives.ReadUInt64LittleEndian(resolvedEvent.OriginalEvent.Data.Span);

        return null;
    }

    /// <inheritdoc/>
    public async ValueTask StoreAsync(string subscriptionId, ulong position, CancellationToken cancellationToken = default) {
        Span<byte> data = stackalloc byte[sizeof(ulong)];
        BinaryPrimitives.WriteUInt64LittleEndian(data, position);

        var metadata = Encoding.UTF8.GetBytes($$"""{"position":{{position}}}""");

        var eventData = new EventData(Uuid.NewUuid(), CheckpointEventType, data.ToArray(), metadata, CheckpointContentType);
        var streamName = StreamName(subscriptionId);

        if (!_streamsWithMetadata.ContainsKey(streamName)) {
            await client.SetStreamMetadataAsync(streamName, StreamState.Any, CheckpointStreamMetadata, cancellationToken: cancellationToken);
            _streamsWithMetadata.TryAdd(streamName, 0);
        }

        await client.AppendToStreamAsync(streamName, StreamState.Any, [eventData], cancellationToken: cancellationToken);
    }

    static string StreamName(string subscriptionId) => $"checkpoint-{subscriptionId}";
}
