using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes.Unix;

/// <summary>
/// A named byte source with the Unix permissions and owner to record for it in an image or archive.
/// The permissions and owner are metadata: they never change the bytes or the length, which are those of the wrapped source.
/// </summary>
public class UnixFile : INamedByteSource, IPermissioned, IOwned
{
    private readonly INamedByteSource inner;

    /// <summary>The name of the wrapped source.</summary>
    public string Name => inner.Name;

    /// <inheritdoc />
    public UnixPermissions Permissions { get; }

    /// <summary>Gives a named byte source an owner and permissions.</summary>
    /// <param name="inner">The source whose name and bytes the file has.</param>
    /// <param name="perms">The file's permissions.</param>
    /// <param name="ownerId">The numeric user id of the file's owner.</param>
    public UnixFile(INamedByteSource inner, UnixPermissions perms, int ownerId)
    {
        this.inner = inner;
        Permissions = perms;
        OwnerId = ownerId;
    }

    /// <summary>The chunks of the wrapped source: enumerating them reads it.</summary>
    public IAsyncEnumerable<ReadOnlyMemory<byte>> Chunks => inner.Chunks;

    /// <summary>The length of the wrapped source.</summary>
    public Maybe<long> Length => inner.Length;

    /// <inheritdoc />
    public int OwnerId { get; }
}
