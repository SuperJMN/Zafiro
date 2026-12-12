# Zafiro.DivineBytes

Lazy, composable byte sources for .NET. An `IByteSource` is an
`IObservable<byte[]>` of chunks plus an optional known length: nothing is read
until someone subscribes, reads or writes it, and the high-level operations
return `Result` instead of throwing.

```
dotnet add package Zafiro.DivineBytes
```

Depends on `Zafiro` (CSharpFunctionalExtensions, System.Reactive) and
`System.IO.Hashing`. It does not depend on ReactiveUI. Targets `net8.0`.

## The model

| Type | What it is |
| --- | --- |
| `IByteSource` | `IObservable<byte[]>` with `Bytes` (the chunks), `Chunks` (the same chunks, pulled) and `Maybe<long> Length` (known size, if any). |
| `ByteSource` | The default implementation and the factory methods (`FromString`, `FromBytes`, `FromStreamFactory`…). |
| `INamedByteSource`, `Resource` | A byte source with a `Name`: a file, without a file system. |
| `IContainer`, `RootContainer` | A tree of named byte sources and its root, which has no name. |
| `INamedContainer`, `Container` | A named tree: a directory, without a file system. Its name is never empty. |
| `Path` | A `/`-separated, immutable path value (`Zafiro.DivineBytes.Path`, not `System.IO.Path`). |

## Create a source

```csharp
using CSharpFunctionalExtensions;
using Zafiro.DivineBytes;

IByteSource text  = ByteSource.FromString("Hello, world");          // UTF-8, length known
IByteSource bytes = ByteSource.FromBytes(new byte[] { 1, 2, 3 });
IByteSource file  = ByteSource.FromStreamFactory(() => File.OpenRead(path)); // opens the file on each read
IByteSource both  = ByteSource.Concat(text, file);

// From a URL, with the application's HttpClient: creating it sends nothing, and each read sends
// its own request and returns a failed download as its Result
IByteSource download = ByteSource.FromUri(new Uri(url), httpClient);
// From a string: the Result reports only a string that is not an absolute URI
Result<IByteSource> parsed = ByteSource.FromUri(url, httpClient);
```

A source also has `Chunks`, an `IAsyncEnumerable<ReadOnlyMemory<byte>>` that is
pulled: every `await foreach` over it is one read, and the next chunk is
produced when the loop asks for it. These factories build sources on it, which
have released what a read acquired when the loop ends:

```csharp
IByteSource none     = ByteSource.Empty;
IByteSource failed   = ByteSource.Failed("no such release");
IByteSource archive  = ByteSource.FromWriter(async (stream, ct) =>      // what a writer writes to a stream
{
    await stream.WriteAsync(new byte[] { 1, 2, 3 }, ct);
    return Result.Success();
});
IByteSource deferred = ByteSource.Defer(ct => Task.FromResult(Result.Success(text)));   // decided at each read
IByteSource leased   = ByteSource.Using(                                // a resource per read, disposed when it ends
    ct => Task.FromResult(Result.Success(new MemoryStream(new byte[] { 1, 2, 3 }))),
    stream => ByteSource.FromStreamFactory(() => new MemoryStream(stream.ToArray())));
```

`ByteSource.FromChunks` builds a source from such a sequence, for whoever writes
an operator. `ByteSource.FromObservable` builds one from a cold
`IObservable<ReadOnlyMemory<byte>>`: each read subscribes once and disposes the
subscription when it ends. An observable cannot be slowed, so a read queues what
it pushes ahead of the reader, without a limit, and drops the queue when it ends.
`ByteSource.FromLines(lines, encoding, newLine)` builds one from an
`IAsyncEnumerable<string>`: each read enumerates the lines again and yields each
one, followed by `newLine` (`"\n"` by default), as a chunk.

`Resource`, `ResourceWithPath` and `UnixFile` read the source they wrap through
its `Chunks`. A decorator of your own forwards it too
(`public IAsyncEnumerable<ReadOnlyMemory<byte>> Chunks => inner.Chunks;`):
otherwise its `Chunks` reads its `Bytes`, and a source built on `Chunks` behind
it reads ahead of the reader and releases what it acquired later.

Over `Chunks`, a transformation and a consumer are values too. A `Pipe` turns a
source into another, a `Sink<T>` consumes one read into a `T`, and
`source.Run(sink)` is what reads: it returns a `Result` once the source is
released, also when the read fails or is cancelled.

```csharp
static readonly Pipe GZip = Pipe.GZip();

IByteSource compressed = source.Through(GZip);                          // a source: nothing is read yet
Result<long> size = await compressed.Run(Sink.Count, ct);               // one read
Result<(long, long)> sizes = await source.Run(Sink.Count.Zip(GZip.Into(Sink.Count)), ct);   // one read feeds both sinks
Result<(long, byte[])> both = await source.Broadcast(Sink.Count, Sink.Sha256, ct);   // the same: the slowest sink sets the pace
IByteSource hashed = compressed.Tee(Sink.Sha256, out Task<Result<byte[]>> hash);  // the bytes go on, and the sink sees them
IByteSource restored = compressed.Through(Pipe.GUnzip());               // the original bytes again
```

`Pipe.Deflate` and `Pipe.GZip` compress, `Pipe.Inflate` and `Pipe.GUnzip` undo
them, and `Pipe.Encode` and `Pipe.Decode` wrap any other codec stream.
`Sink.Sha256`, `Sink.Crc32` and `Sink.Count` hash and count a read,
`Sink.ToArray` collects it, `Sink.To(stream)` writes it to a stream it neither
flushes nor disposes, `Sink.ToFile(path)` replaces a file only once the read is
whole, and `Sink.Fold` makes a sink of your own.

A pipe and a sink hold no state of a read, so one instance serves any number of
sources and reads. `Pipe.Create` and `Sink.FromReader` wrap a function of your
own. The task of `Tee` belongs to the first read that ends: it has the value of
the sink when that read reached the end, and a failure when it failed or
stopped early.

The pipes of the library count bytes, not chunks: `Pipe.Take(bytes)` gives the
first bytes, `Pipe.Skip(bytes)` drops them, `Pipe.Rechunk(size)` gives chunks of
exactly `size` bytes (the last one shorter), `Pipe.Throttle(bytesPerSecond)` passes
them on no faster than a rate, and `Pipe.Timeout(perChunk)` fails a read whose
next chunk takes longer. Over a source built on `Chunks` (`FromChunks`,
`FromWriter`, and `Defer` or `Using` over one of them), `Take` releases the source without reading
further and `Timeout` fails once the source is released; over the other
factories, which are still built on `Bytes`, the release comes later.

Prefer the factories that take a `Func<Stream>` or `Func<Task<Stream>>`
(`FromStreamFactory`, `FromAsyncStreamFactory`): they open a fresh stream for
each subscription. `FromStream(stream)` is obsolete: it wraps a single stream
and disposes it when the first read ends, so a second read fails with an error
that says the source is single-use, and its `Length` is empty from the first
read on.

## Read and write

```csharp
Result<byte[]> all   = await source.ReadAll();
Result<string> body  = await source.ReadAllText();               // UTF-8 unless you pass an Encoding
Result         saved = await source.WriteTo("/tmp/out/data.bin", cancellationToken: ct);
Result         sent  = await source.WriteTo(outputStream, cancellationToken: ct);
```

`WriteTo` takes a timeout per chunk and a scheduler before the cancellation
token, so pass the token by name. It stops at the first failure, and returns a
failed write, an error of the source, the timeout and cancellation as a failed
`Result`: it never throws. `WriteTo(path)` writes to a temporary file beside
the destination and moves it over the destination only once the whole source is
written: on failure or cancellation the destination is as it was before.
`WriteTo(IFileInfo)` does the same on the `System.IO.Abstractions` file system
the `IFileInfo` belongs to, such as a `MockFileSystem`.
`WriteTo(path, temporaryDirectory)` keeps the temporary file in the directory
you give instead, for a caller that keeps writes in flight apart from its own
files; give one on the destination's volume, so the final move is a rename.

For large data, process chunks as they arrive without buffering everything:

```csharp
source.ToResultSequence()                // IObservable<Result<byte[]>>, never calls OnError
    .Subscribe(chunk => chunk
        .Tap(bytes => Process(bytes))
        .TapError(error => logger.Error(error)));
```

## Hashes and size

```csharp
using System.Reactive.Linq;               // to await an observable

uint   crc    = await source.Crc32();     // IObservable<uint>
byte[] sha256 = await source.Sha256();    // IObservable<byte[]>
long   size   = await source.GetSize();   // uses Length when it is known
```

Each subscription computes its hash from a fresh state, so the same observable
can be awaited twice.

## Containers: directory trees in memory

```csharp
var root = new Container("site",
    new Resource("index.html", ByteSource.FromString("<h1>Hi</h1>")),
    new Container("css", new Resource("site.css", ByteSource.FromString("body{}"))));

foreach (var resource in root.ResourcesWithPathsRecursive())
    Console.WriteLine(resource.FullPath());          // index.html, css/site.css

Result written = await root.WriteTo("/tmp/site");    // writes the whole tree to disk

// Or build a tree from "a/b/c.txt"-style keys
Result<RootContainer> tree = new Dictionary<string, IByteSource>
{
    ["docs/readme.txt"] = ByteSource.FromString("read me"),
}.ToDirectoryTree();
```

A `RootContainer` is the root of a tree and has no name; `WithName` turns it
into a `Container` and `AsRoot` drops a container's name. `new Container`
and `WithName` throw `ArgumentException` for an empty or whitespace name.
`NamedContainer`, `NamedByteSource` and `UnixDirectory.Children` are obsolete:
use `Container`, `Resource`, and `Subdirectories` and `Files`.

`WriteTo(directory)` checks the whole tree first: a name that would land
outside the directory (`..`, an absolute path) makes it fail, naming every
such resource, and nothing is written.

`Zafiro.DivineBytes.System.IO.DirectoryContainer` exposes a real directory
(through System.IO.Abstractions) as an `INamedContainer`, read lazily.

## Paths

```csharp
Path path = "settings/ui/theme.json";       // implicit from string
Maybe<Path> parent = path.Parent();          // settings/ui
string name = path.Name();                   // theme.json
Result<Path> checkedPath = Path.Create(userInput);
```

A path is relative and its fragments are never empty: the string forms drop
empty segments (`""` and `"/"` are `Path.Empty`, `"/a//b/"` is `a/b`), the
constructor that takes fragments throws `ArgumentException` for an empty one or
one holding `/`, and `Path.Create` fails on blank input or any empty segment.

`Path` clashes with `System.IO.Path`; most consumers add
`global using Path = Zafiro.DivineBytes.Path;`.

## What to expect

- **Lazy and cold.** Factories defer all work to subscription. Except for
  `FromStream`, every source can be read many times, and each read starts from
  the beginning.
- **Errors as values.** `ReadAll`, `ReadAllText`, `WriteTo*` and
  `ToResultSequence` turn I/O errors into `Result` failures (the failure keeps
  the exception's message, not its type). Subscribing to `Bytes` directly, or
  using `ToStream`, still delivers errors through `OnError`. Factories throw
  `ArgumentException`s for invalid arguments, such as a null stream.
- **Memory.** `ReadAll` and `ReadAllText` buffer the whole content. Chunks are
  1 MiB by default.
- **Blocking helpers.** `Array()` and `ToStreamSeekable()` block the calling
  thread; avoid them on a UI thread or inside Rx pipelines.
- **Zero-copy writes.** `WriteTo` and `WriteToChunked` write chunks as they
  are: the consumer owns every array a source emits, and a producer never
  touches one again after `OnNext`. The copying variants, `WriteToSafe` and
  `WriteToChunkedSafe`, are obsolete.
- **Unix metadata** (`Zafiro.DivineBytes.Unix`: `ToUnixDirectory`,
  `UnixPermissions`) adds owners and permissions to a container tree. The owners
  and permissions are metadata: a `UnixFile` always has the bytes and length of the source it
  wraps. Without an `IMetadataResolver`, directories are `0755`, files `0644`
  and the owner id is `0`; pass a resolver for executables or other modes.
