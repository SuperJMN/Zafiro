using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes.Unix;

/// <summary>
/// A named byte source with the Unix permissions and owner to record for it in an image or archive.
/// The permissions and owner are metadata: they never change the bytes or the length, which are those of the wrapped source.
/// </summary>
public class UnixFile : INamedByteSource, IPermissioned, IOwned
{
    private readonly INamedByteSource inner;
    public string Name => inner.Name;
    public UnixPermissions Permissions { get; }

    public UnixFile(INamedByteSource inner, UnixPermissions perms, int ownerId)
    {
        this.inner = inner;
        Permissions = perms;
        OwnerId = ownerId;
    }

    public IObservable<byte[]> Bytes => inner.Bytes;

    public IAsyncEnumerable<ReadOnlyMemory<byte>> Chunks => inner.Chunks;

    public Maybe<long> Length => inner.Length;

    public IDisposable Subscribe(IObserver<byte[]> observer)
    {
        return Bytes.Subscribe(observer);
    }

    public int OwnerId { get; }
}
