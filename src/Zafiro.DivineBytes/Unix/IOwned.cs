namespace Zafiro.DivineBytes.Unix;

/// <summary>
/// An entry of a Unix tree with an owner.
/// </summary>
public interface IOwned
{
    /// <summary>The numeric user id of the owner, such as <c>0</c> for root.</summary>
    public int OwnerId { get; }
}
