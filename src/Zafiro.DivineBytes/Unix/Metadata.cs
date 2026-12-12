namespace Zafiro.DivineBytes.Unix;

/// <summary>
/// What an <see cref="IMetadataResolver"/> gives for a directory or a file of a Unix tree.
/// </summary>
/// <param name="Permissions">The read, write and execute permissions of the owner, the group and others.</param>
/// <param name="OwnerId">The numeric user id of the owner, such as <c>0</c> for root.</param>
public record Metadata(UnixPermissions Permissions, int OwnerId);
