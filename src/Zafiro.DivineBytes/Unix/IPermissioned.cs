namespace Zafiro.DivineBytes.Unix;

/// <summary>
/// An entry of a Unix tree with permissions.
/// </summary>
public interface IPermissioned
{
    /// <summary>The read, write and execute permissions of the owner, the group and others.</summary>
    UnixPermissions Permissions { get; }
}
