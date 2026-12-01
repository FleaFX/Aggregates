using System.Buffers.Binary;
using System.ComponentModel;
using System.Text;
using Aggregates.Subscriptions;
using MSSP;

namespace Aggregates.MSSP.Internal;

/// <summary>
/// An <see cref="ICheckpointStore"/> implementation that stores checkpoint positions in MSSP.
/// Each subscription gets its own stream in the format <c>checkpoint-{subscriptionId}</c>.
/// Every call to <see cref="StoreAsync"/> appends an event containing the position as a little-endian
/// <see cref="ulong"/>; its metadata repeats the position as JSON (<c>{"position":42}</c>).
/// <see cref="GetAsync"/> reads the position from the data of the last event in that stream.
/// </summary>
/// <remarks>
/// <para>
/// Internal infrastructure of the Aggregates packages. Public only so that those packages can use it;
/// it is not covered by semantic versioning and may change in any release.
/// </para>
/// Checkpoint events use the <c>$aggregates-checkpoint</c> event type. Events whose type starts
/// with <c>$</c> are never delivered to subscriptions, so storing a checkpoint does not feed
/// back into the subscriptions that produce them.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class MsspCheckpointStore(IMsspClient client) : ICheckpointStore {
    const string CheckpointEventType = "$aggregates-checkpoint";

    /// <inheritdoc />
    public async ValueTask<ulong?> GetAsync(string subscriptionId, CancellationToken cancellationToken = default) {
        var result = client.ReadAsync(
            StreamName(subscriptionId),
            direction: ReadDirection.Backwards,
            maxCount: 1,
            cancellationToken: cancellationToken
        );

        await foreach (var resolvedEvent in result.WithCancellation(cancellationToken))
            return BinaryPrimitives.ReadUInt64LittleEndian(resolvedEvent.Data.Span);

        return null;
    }

    /// <inheritdoc />
    public async ValueTask StoreAsync(string subscriptionId, ulong position, CancellationToken cancellationToken = default) {
        Span<byte> data = stackalloc byte[sizeof(ulong)];
        BinaryPrimitives.WriteUInt64LittleEndian(data, position);

        var metadata = Encoding.UTF8.GetBytes($$"""{"position":{{position}}}""");

        var eventData = new EventData(CheckpointEventType, data.ToArray(), metadata);
        await client.AppendAsync(StreamName(subscriptionId), StreamRevision.Any, [eventData], cancellationToken);
    }

    static string StreamName(string subscriptionId) => $"checkpoint-{subscriptionId}";
}
