namespace Zafiro.DivineBytes;

/// <summary>
/// A byte source with a name, such as a file: the name is metadata and does not change the bytes or the length.
/// </summary>
public interface INamedByteSource : INamed, IByteSource;
