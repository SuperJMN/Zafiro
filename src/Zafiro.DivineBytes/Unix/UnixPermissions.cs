namespace Zafiro.DivineBytes.Unix;

/// <summary>
/// The nine permission bits of a Unix mode as flags: mode <c>0755</c> is
/// <c>OwnerAll | GroupRead | GroupExec | OtherRead | OtherExec</c>. Setuid, setgid and sticky bits are not modelled.
/// </summary>
/// <remarks>
/// The values are not the bits of a numeric mode: <see cref="OwnerRead"/> is <c>1</c>, where a mode has
/// <c>0400</c>, and <see cref="OtherExec"/> is <c>256</c>, where a mode has <c>0001</c>. Convert flag by flag, never
/// by casting a mode to or from this type.
/// </remarks>
[Flags]
public enum Permission
{
    /// <summary>No permission (<c>0000</c> in a mode).</summary>
    None = 0,

    /// <summary>The owner can read (<c>0400</c> in a mode).</summary>
    OwnerRead = 1 << 0,

    /// <summary>The owner can write (<c>0200</c> in a mode).</summary>
    OwnerWrite = 1 << 1,

    /// <summary>The owner can execute a file or enter a directory (<c>0100</c> in a mode).</summary>
    OwnerExec = 1 << 2,

    /// <summary>The group can read (<c>0040</c> in a mode).</summary>
    GroupRead = 1 << 3,

    /// <summary>The group can write (<c>0020</c> in a mode).</summary>
    GroupWrite = 1 << 4,

    /// <summary>The group can execute a file or enter a directory (<c>0010</c> in a mode).</summary>
    GroupExec = 1 << 5,

    /// <summary>Others can read (<c>0004</c> in a mode).</summary>
    OtherRead = 1 << 6,

    /// <summary>Others can write (<c>0002</c> in a mode).</summary>
    OtherWrite = 1 << 7,

    /// <summary>Others can execute a file or enter a directory (<c>0001</c> in a mode).</summary>
    OtherExec = 1 << 8,

    /// <summary>The owner can read, write and execute (<c>0700</c> in a mode).</summary>
    OwnerAll = OwnerRead | OwnerWrite | OwnerExec,

    /// <summary>The group can read, write and execute (<c>0070</c> in a mode).</summary>
    GroupAll = GroupRead | GroupWrite | GroupExec,

    /// <summary>Others can read, write and execute (<c>0007</c> in a mode).</summary>
    OtherAll = OtherRead | OtherWrite | OtherExec,

    /// <summary>Everyone can read (<c>0444</c> in a mode).</summary>
    AllRead = OwnerRead | GroupRead | OtherRead,

    /// <summary>Everyone can write (<c>0222</c> in a mode).</summary>
    AllWrite = OwnerWrite | GroupWrite | OtherWrite,

    /// <summary>Everyone can execute (<c>0111</c> in a mode).</summary>
    AllExec = OwnerExec | GroupExec | OtherExec,

    /// <summary>Everyone can read, write and execute (<c>0777</c> in a mode).</summary>
    All = OwnerAll | GroupAll | OtherAll
}

/// <summary>
/// The read, write and execute permissions of the owner, the group and others, one flag each. It converts to and
/// from <see cref="Permission"/> implicitly; <c>default</c> grants nothing.
/// </summary>
public struct UnixPermissions
{
    /// <summary>Whether the owner can read.</summary>
    public bool OwnerRead { get; }

    /// <summary>Whether the owner can write.</summary>
    public bool OwnerWrite { get; }

    /// <summary>Whether the owner can execute a file or enter a directory.</summary>
    public bool OwnerExec { get; }

    /// <summary>Whether the group can read.</summary>
    public bool GroupRead { get; }

    /// <summary>Whether the group can write.</summary>
    public bool GroupWrite { get; }

    /// <summary>Whether the group can execute a file or enter a directory.</summary>
    public bool GroupExec { get; }

    /// <summary>Whether others can read.</summary>
    public bool OtherRead { get; }

    /// <summary>Whether others can write.</summary>
    public bool OtherWrite { get; }

    /// <summary>Whether others can execute a file or enter a directory.</summary>
    public bool OtherExec { get; }

    /// <summary>Creates the permissions from one flag each, in the order of a mode: owner, group, others.</summary>
    public UnixPermissions(bool ownerRead, bool ownerWrite, bool ownerExec,
        bool groupRead, bool groupWrite, bool groupExec,
        bool otherRead, bool otherWrite, bool otherExec)
    {
        OwnerRead = ownerRead;
        OwnerWrite = ownerWrite;
        OwnerExec = ownerExec;
        GroupRead = groupRead;
        GroupWrite = groupWrite;
        GroupExec = groupExec;
        OtherRead = otherRead;
        OtherWrite = otherWrite;
        OtherExec = otherExec;
    }

    /// <summary>Creates the permissions from <see cref="Permission"/> flags.</summary>
    public UnixPermissions(Permission permissions)
    {
        OwnerRead = permissions.HasFlag(Permission.OwnerRead);
        OwnerWrite = permissions.HasFlag(Permission.OwnerWrite);
        OwnerExec = permissions.HasFlag(Permission.OwnerExec);
        GroupRead = permissions.HasFlag(Permission.GroupRead);
        GroupWrite = permissions.HasFlag(Permission.GroupWrite);
        GroupExec = permissions.HasFlag(Permission.GroupExec);
        OtherRead = permissions.HasFlag(Permission.OtherRead);
        OtherWrite = permissions.HasFlag(Permission.OtherWrite);
        OtherExec = permissions.HasFlag(Permission.OtherExec);
    }

    /// <summary>The permissions as <see cref="Permission"/> flags.</summary>
    public Permission ToPermission()
    {
        Permission result = Permission.None;

        if (OwnerRead) result |= Permission.OwnerRead;
        if (OwnerWrite) result |= Permission.OwnerWrite;
        if (OwnerExec) result |= Permission.OwnerExec;
        if (GroupRead) result |= Permission.GroupRead;
        if (GroupWrite) result |= Permission.GroupWrite;
        if (GroupExec) result |= Permission.GroupExec;
        if (OtherRead) result |= Permission.OtherRead;
        if (OtherWrite) result |= Permission.OtherWrite;
        if (OtherExec) result |= Permission.OtherExec;

        return result;
    }

    /// <summary>Creates the permissions from <see cref="Permission"/> flags.</summary>
    public static implicit operator UnixPermissions(Permission permissions)
    {
        return new UnixPermissions(permissions);
    }

    /// <summary>The permissions as <see cref="Permission"/> flags, as <see cref="ToPermission"/> gives them.</summary>
    public static implicit operator Permission(UnixPermissions permissions)
    {
        return permissions.ToPermission();
    }
}