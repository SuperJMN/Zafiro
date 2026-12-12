# Zafiro.DivineBytes

Lazy, composable byte sources for .NET. An `IByteSource` is bytes that can be
read, in chunks, any number of times: creating one reads nothing, every read
starts from the first byte, and what a read opens is closed when it ends. The
terminals that read it return a `Result` instead of throwing.

```
dotnet add package Zafiro.DivineBytes
```

Depends on `Zafiro` (CSharpFunctionalExtensions, System.Reactive) and
`System.IO.Hashing`. It does not depend on ReactiveUI. Targets `net8.0`.

Version 48 replaced the Rx core with a pull-based one: see
[Migrating from the Rx-based API](#migrating-from-the-rx-based-api). The
reasons for each decision are in the design record,
[`docs/DivineBytes-pull-core.md`](https://github.com/SuperJMN/Zafiro/blob/master/docs/DivineBytes-pull-core.md).

## The model

| Type | What it is |
| --- | --- |
| `IByteSource` | `Chunks`, an `IAsyncEnumerable<ReadOnlyMemory<byte>>` where each enumeration is one read, and `Maybe<long> Length`, the size when it is known without reading. |
| `ByteSource` | The factories: `FromString`, `FromBytes`, `FromStreamFactory`, `FromUri`… |
| `ByteSourceExtensions` | The operators (`Take`, `Compressed`, `Progress`…), which return a source, and the terminals (`ReadAll`, `WriteTo`, `Sha256`…), which read it. |
| `Pipe`, `Sink<T>`, `Sink` | A reusable transformation and a reusable consumer of a source, as values. |
| `INamedByteSource`, `Resource` | A byte source with a `Name`: a file, without a file system. |
| `IContainer`, `RootContainer` | A tree of named byte sources and its root, which has no name. |
| `INamedContainer`, `Container` | A named tree: a directory, without a file system. Its name is never empty. |
| `Path` | A `/`-separated, immutable path value (`Zafiro.DivineBytes.Path`, not `System.IO.Path`). |

## Contract

Every `IByteSource` keeps these seven clauses, and every consumer may rely on
them. The XML documentation of `IByteSource` states them in full.

1. **Cold.** Creating a source does no I/O and acquires nothing: no file is
   opened and no request is sent. The work starts at the first `MoveNextAsync`
   of an enumeration of `Chunks`.
2. **Re-readable.** Every enumeration yields the complete byte sequence from its
   first byte. Enumerations are independent, also when they overlap, so a source
   can be measured, hashed and then written.
3. **Scoped resources.** Whatever a read acquires is released when that read
   completes, fails or its enumerator is disposed. A source that is never read
   holds nothing.
4. **Length.** `Length` is known without I/O or is empty. When it has a value,
   it is the number of bytes each read yields.
5. **Chunks are immutable.** A chunk is never written again once it is yielded,
   by anyone, so a consumer may keep it without copying it first.
6. **Errors.** A failed read throws from `MoveNextAsync`. Creating a source
   throws only for an invalid argument, such as a null delegate. The operations
   that return a `Result`, such as `ReadAll` and `WriteTo`, turn a failed read
   into a failure. A failure that did not begin as an exception (a failed
   `Result` given to a factory, or a rule of the library that the read broke,
   such as a stated length or a `Timeout`) throws a `ByteSourceException`,
   which holds the error as a value in `Error`: those operations fail with
   that error, told by the type of the exception and never by its message.
   Any other exception, such as an `IOException` of a stream, crosses the
   source as it is, and those operations fail with its message.
7. **Release timing.** `DisposeAsync` of the enumerator completes when what the
   read acquired is released, so leaving an `await foreach` means released. The
   operations that return a `Result` deliver it, also on failure or
   cancellation, after that release: their caller can delete, move or reopen a
   file as soon as it has the result.

A source can be written without keeping them (a decorator of your own, a
hand-written enumerator): see [Writing a source or an operator](#writing-a-source-or-an-operator).

## Create a source

```csharp
using CSharpFunctionalExtensions;
using Zafiro.DivineBytes;

var path = "data.bin";

IByteSource text  = ByteSource.FromString("Hello, world");           // UTF-8, length known
IByteSource bytes = ByteSource.FromBytes(new byte[] { 1, 2, 3 });     // not copied
IByteSource file  = ByteSource.FromStreamFactory(() => File.OpenRead(path));   // opens the file on each read
IByteSource sized = ByteSource.FromStreamFactory(() => File.OpenRead(path), new FileInfo(path).Length);
IByteSource both  = ByteSource.Concat(text, file);                    // or text.Append(file)
IByteSource none  = ByteSource.Empty;
IByteSource fails = ByteSource.Failed("no such release");             // every read fails with this error
```

**A stream: give a factory, never the stream.** An open `Stream` can be read
once, and a source is read any number of times (clause 2) and opens nothing
until it is read (clause 1). So `FromStreamFactory(Func<Stream>)` and
`FromAsyncStreamFactory(Func<CancellationToken, Task<Stream>>)` take a function
that opens a new stream at the start of the content: each read calls it, reads
the stream to its end and disposes it when the read ends by any path. Use the
asynchronous one when opening takes I/O, such as the body of a request: it gets
the token of the read. Both take an optional `length`, which every read checks
(a read that yields another number of bytes fails), and a `chunkSize`, 64 KiB
(`ByteSource.DefaultChunkSize`) by default.

When the content is decided only at the time of the read, or needs a resource
per read, these factories pass the token of the read and turn a failed `Result`
into a failed read, which throws a `ByteSourceException` with the error of that
`Result`:

```csharp
using CSharpFunctionalExtensions;
using Zafiro.DivineBytes;

IByteSource text = ByteSource.FromString("decided when read");

// What a writer, such as an archive writer, writes to a stream; one chunk is in flight
IByteSource written = ByteSource.FromWriter(async (stream, ct) =>
{
    await stream.WriteAsync(new byte[] { 1, 2, 3 }, ct);
    return Result.Success();
});

// A source chosen at each read
IByteSource deferred = ByteSource.Defer(ct => Task.FromResult(Result.Success(text)));

// A resource acquired per read and disposed once the read has ended
IByteSource leased = ByteSource.Using(
    ct => Task.FromResult(Result.Success(new MemoryStream(new byte[] { 1, 2, 3 }))),
    stream => ByteSource.FromBytes(stream.ToArray()));
```

`ByteSource.FromLines(lines, encoding, newLine)` builds a source from an
`IAsyncEnumerable<string>`: each read enumerates the lines again and yields
each one followed by `newLine` (`"\n"` by default).

## URIs

`ByteSource.FromUri` is the one way to build a source from a URI. It takes the
application's `HttpClient`, with its handlers, proxy and pooling, and does not
dispose it.

```csharp
using CSharpFunctionalExtensions;
using Zafiro.DivineBytes;

using var httpClient = new HttpClient();

// Creating it sends nothing; each read sends its own GET
IByteSource download = ByteSource.FromUri(new Uri("https://example.com/data.bin"), httpClient);

// From a string: the Result fails only for a string that is not an absolute URI
Result<IByteSource> parsed = ByteSource.FromUri("https://example.com/data.bin", httpClient);
```

A failed request and a status that is not a success fail the read, with a
message that names the URI; a URI that is not HTTP or HTTPS fails it without a
request. The source has no `Length`, since it is known only once a request is
answered. The token of the read cancels the request in flight.

## Operators

An operator returns a new source and reads nothing; each read of the result is
a read of its source. Operators count **bytes**, not chunks.

| Operator | What a read gives | `Length` |
| --- | --- | --- |
| `Append(next)`, `ByteSource.Concat(parts)` | the parts one after the other; a part is opened only once the one before is released | the sum, when every part has one |
| `Take(bytes)` | the first `bytes`; then it releases the source without reading further | the smaller of the two, when known |
| `Skip(bytes)` | all but the first `bytes`, which are read and dropped (a source cannot seek) | what is left, when known |
| `Rechunk(size)` | chunks of exactly `size` bytes, the last one shorter | kept |
| `Compressed(level)` | raw deflate (`Through(Pipe.Deflate(level))`) | none |
| `Sha256(out hash)`, `Crc32(out crc)`, `Count(out bytes)` | the same bytes; the task has the value of the first read that ends | kept |
| `Tee(sink, out result)` | the same bytes, fed to a sink as they pass: the general form of the three above | kept |
| `Progress(observer)`, `Progress(out observable)` | the same bytes, reporting the bytes read so far, from 0 on each read | kept |
| `Finally(action)` | the same bytes; `action` runs once per read when it ends by any path, after the source is released | kept |
| `Timeout(perChunk)` | fails a read whose next chunk takes longer than `perChunk` | kept |
| `Retry(times, delay)` | when a read fails, reads again and goes on at the byte where it failed | kept |
| `Throttle(bytesPerSecond)` | the same bytes, no faster than the rate | kept |
| `WithLength(length)` | states a `Length`; a read that yields another number of bytes fails | `length` |
| `Through(pipe)` | the source through a `Pipe` | the pipe's |

```csharp
using CSharpFunctionalExtensions;
using Zafiro.DivineBytes;

var path = "data.bin";
var source = ByteSource.FromStreamFactory(() => File.OpenRead(path));

IByteSource header  = source.Take(512);                  // bytes 0 to 511
IByteSource body    = source.Skip(512);                  // from byte 512 on
IByteSource records = source.Rechunk(4096);              // 4 KiB chunks
IByteSource cleaned = source.Finally(() => File.Delete(path));   // runs after the file is closed

IByteSource hashed = source.Compressed().Sha256(out Task<Result<byte[]>> hash);
Result written = await hashed.WriteTo("data.deflate");
Result<byte[]> sha256 = await hash;                      // the hash of the compressed bytes
```

- **The pass-through tasks** (`Sha256(out)`, `Crc32(out)`, `Count(out)`,
  `Tee`) belong to the first read that ends: a complete read gives the value, a
  failed or abandoned one a failure, and later reads do not change it. For a
  value per read, run a sink instead ([Pipes and sinks](#pipes-and-sinks)). A
  sink that fails fails the read.
- **`Progress`** calls `OnNext` with the running total after each chunk, and
  never `OnCompleted` nor `OnError`, so one observer serves any number of reads.
  The observable of `Progress(out ...)` is hot and shared by the reads of that
  source; subscribing to it reads nothing.
- **`Finally`**: an action that throws fails the read, unless the read had
  already failed. A read disposed before it started runs nothing.
- **`Timeout`** counts the time from the moment the read asks for a chunk until
  it arrives, so the time a reader keeps a chunk does not count. When it runs
  out, it cancels the source's pending read, waits for the release and then
  fails the read. `Timeout`, `Retry` and `Throttle` take an optional
  `TimeProvider`.
- **`Retry`** relies on the source being re-readable, and does not retry a
  cancellation.

## Read and write

The terminals read the source once and return a `Result`: a failed read, a
timeout and a cancellation are a failed `Result`, delivered after the source is
released (clause 7). They never throw for those.

```csharp
using CSharpFunctionalExtensions;
using Zafiro.DivineBytes;

var source = ByteSource.FromString("Hello, world");
using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(1));
var ct = cts.Token;
using var output = new MemoryStream();

Result<byte[]> all   = await source.ReadAll(ct);
Result<string> text  = await source.ReadAllText(cancellationToken: ct);   // UTF-8 unless you pass an Encoding
Result         saved = await source.WriteTo("out/data.bin", ct);
Result         sent  = await source.WriteTo(output, ct);
Result<long>   size  = await source.Count(ct);          // Length when known, without reading
Result<byte[]> hash  = await source.Sha256(ct);
Result<uint>   crc   = await source.Crc32(ct);

// A timeout is an operator in front of the terminal
Result guarded = await source.Timeout(TimeSpan.FromSeconds(30)).WriteTo(output, ct);
```

| Terminal | Memory | On failure, timeout or cancellation |
| --- | --- | --- |
| `WriteTo(Stream)` | one chunk: it awaits each write before it asks for the next chunk | stops; nothing is written after the failure. The stream is neither flushed nor disposed. |
| `WriteTo(path)`, `WriteTo(path, temporaryDirectory)`, `WriteTo(IFileInfo)` | one chunk | the destination is as it was: the bytes go to a temporary file, moved over the destination only once the read is whole. |
| `ReadAll`, `ReadAllText` | the whole content, in one array sized from `Length` when known | no value. |
| `Count`, `Sha256`, `Crc32` | one chunk (`Count` reads nothing when `Length` is known) | no value. |

`WriteTo(path)` creates the missing parent directories. Its temporary file is
`.<random>.tmp` beside the destination; `WriteTo(path, temporaryDirectory)`
puts it in a directory you give, which should be on the destination's volume so
that the final move is a rename. `WriteTo(IFileInfo)` writes on the
`System.IO.Abstractions` file system the `IFileInfo` belongs to, such as a
`MockFileSystem`.

Two bridges read the source without a `Result`, so they report a failed read in
their own idiom:

```csharp
using Zafiro.DivineBytes;

var source = ByteSource.FromString("first\nsecond\n");

await using (Stream stream = source.ToStream())           // read-only, not seekable, no length
{
    using var reader = new StreamReader(stream);
    Console.WriteLine(await reader.ReadToEndAsync());
}

await foreach (string line in source.Lines())              // UTF-8 unless you pass an Encoding
{
    Console.WriteLine(line);
}
```

- **`ToStream()`** reads the source only as the stream is read, one chunk ahead
  at most, and disposing it ends the read and releases the source. `ReadAsync`
  does not block; `Read` blocks the caller, and does not deadlock on a thread
  with a synchronization context, such as a UI thread. A failed read throws
  from the read of the stream that reaches it, and from every read after it:
  what the read threw, or, for a `ByteSourceException`, an `IOException` that
  has it as its `InnerException`, as the reader of a stream expects; so does
  a disposal whose release of the source fails. A source that reads such a
  stream (`FromStreamFactory(() => other.ToStream())`) throws that
  `IOException` from its reads, and the terminals still fail with the error.
  The token of a `ReadAsync` cancels the read of the source while it waits for
  a chunk: the stream cannot be read after that, and every later read throws.
  A `Timeout` in front of it fails the read the same way. There is no seekable
  stream: for one, `new MemoryStream(bytes)` over the value of `ReadAll()`.
- **`Lines()`** splits as `StreamReader` does (`\n`, `\r\n` or a lone `\r`),
  reading the source as the lines are asked for. A failed read throws from the
  `await foreach` what the read threw, a `ByteSourceException` for a failure of
  the library, and the token of the enumeration (`WithCancellation`)
  cancels the read; either way, and when the loop stops early, the source is
  released before the loop ends.

## Pipes and sinks

A `Pipe` turns a source into another and a `Sink<T>` consumes one read into a
`T`. Both are values that hold no state of a read, so one instance serves any
number of sources and reads. `source.Run(sink)` is what reads, and every
terminal above that reads is one: `ReadAll()` is `Run(Sink.ToArray)`.

```csharp
using CSharpFunctionalExtensions;
using Zafiro.DivineBytes;

var source = ByteSource.FromString("Hello, world");
var ct = CancellationToken.None;
Pipe gzip = Pipe.GZip();

IByteSource compressed = source.Through(gzip);                          // nothing is read yet
Result<long> size = await compressed.Run(Sink.Count, ct);               // one read
Result<(long, long)> sizes = await source.Run(Sink.Count.Zip(gzip.Into(Sink.Count)), ct);   // one read feeds both sinks
Result<(long, byte[])> both = await source.Broadcast(Sink.Count, Sink.Sha256, ct);           // the same
IByteSource restored = compressed.Through(Pipe.GUnzip());               // the original bytes again
```

- **Pipes**: `Pipe.Deflate` and `Pipe.GZip` compress, `Pipe.Inflate` and
  `Pipe.GUnzip` undo them, and `Pipe.Encode` and `Pipe.Decode` wrap any other
  codec stream, such as `BrotliStream`. `Pipe.Take`, `Skip`, `Rechunk`,
  `Throttle` and `Timeout` are the pipes behind the operators of the same name.
  `Then` joins two pipes, `Into` puts a pipe in front of a sink, and
  `Pipe.Create` wraps a function of sources.
- **Sinks**: `Sink.Sha256`, `Sink.Crc32` and `Sink.Count` hash and count,
  `Sink.ToArray` collects, `Sink.To(stream)` writes to a stream and
  `Sink.ToFile(path)` replaces a file once the read is whole. `Sink.Fold` and
  `Sink.FromReader` make sinks of your own.
- **`Broadcast`** and **`Zip`** read the source once and offer each chunk to
  every sink in turn: at most one chunk is held, and the slowest sink sets the
  pace. The first failure cancels the read and the other sinks.

## Rx at the edges

The core is pull-based; Rx is an adapter at either side. These are the only
members that take or return an observable.

```csharp
using System.Reactive.Linq;
using Zafiro.DivineBytes;

var source = ByteSource.FromString("Hello, world");

// From a source to Rx: each subscription is one read, and disposing it cancels the read
IObservable<ReadOnlyMemory<byte>> chunks = source.ToObservable();
long total = await chunks.Sum(chunk => (long)chunk.Length);

// From Rx to a source: each read subscribes once and disposes the subscription when it ends
IObservable<byte[]> pushed = Observable.Return(new byte[] { 1, 2, 3 });
IByteSource fromRx = ByteSource.FromObservable(pushed.Select(chunk => (ReadOnlyMemory<byte>)chunk));

// Progress as an observable of the bytes read so far
IByteSource reported = source.Progress(out IObservable<long> bytesRead);
using var subscription = bytesRead.Subscribe(read => Console.WriteLine($"{read} bytes"));
await reported.WriteTo(Stream.Null);
```

- **`ToObservable()`** is cold. It asks for the next chunk when `OnNext`
  returns, so a synchronous observer sets the pace. A failed read is an
  `OnError` with what the read threw (a `ByteSourceException` for a failure of
  the library), which arrives once the read has released what it acquired;
  disposing the subscription does not wait for that release. The read runs on
  the thread pool.
- **`ByteSource.FromObservable`** takes a cold observable whose every
  subscription yields the whole content. An observable cannot be slowed, so a
  read queues what it pushes ahead of the reader **without a limit**: the bound
  of what it holds is the content, and an observable that never waits is held
  whole. The queue is dropped when the read ends. Use it only for content that
  exists only as an observable.
- **Progress**: `Progress(out IObservable<long>)` or `Progress(IObserver<long>)`
  (see [Operators](#operators)).

## Writing a source or an operator

`IByteSource.Chunks` is for whoever writes a source or an operator; a user
composes with the operators and reads with the terminals. One enumeration is
one read: `GetAsyncEnumerator` does no work, the token of the enumeration
(`WithCancellation`) cancels the read, and the enumerator is always disposed.

- `ByteSource.FromChunks(ct => ...)` builds a source over an async iterator,
  which gets the clauses of the contract from `await using` and `finally`.
- To fail a read with an error, throw `new ByteSourceException(error)` from
  the iterator: the terminals return that error as it is (clause 6).
- `Pipe.Create(source => ...)` and `Sink.Fold` or `Sink.FromReader` make a pipe
  and a sink of your own.
- A decorator forwards `Chunks` and `Length` to the source it wraps, as
  `Resource`, `ResourceWithPath` and `UnixFile` do:

```csharp
using CSharpFunctionalExtensions;
using Zafiro.DivineBytes;

IByteSource labelled = new Labelled("greeting", ByteSource.FromString("Hello"));
Result<string> text = await labelled.ReadAllText();     // Hello

public sealed class Labelled(string label, IByteSource inner) : IByteSource
{
    public string Label { get; } = label;
    public IAsyncEnumerable<ReadOnlyMemory<byte>> Chunks => inner.Chunks;
    public Maybe<long> Length => inner.Length;
}
```

## Containers: directory trees in memory

```csharp
using CSharpFunctionalExtensions;
using Zafiro.DivineBytes;

var root = new Container("site",
    new Resource("index.html", ByteSource.FromString("<h1>Hi</h1>")),
    new Container("css", new Resource("site.css", ByteSource.FromString("body{}"))));

foreach (var resource in root.ResourcesWithPathsRecursive())
    Console.WriteLine(resource.FullPath());          // index.html, css/site.css

Result written = await root.WriteTo("out/site");     // writes the whole tree to disk

// Or build a tree from "a/b/c.txt"-style keys
Result<RootContainer> tree = new Dictionary<string, IByteSource>
{
    ["docs/readme.txt"] = ByteSource.FromString("read me"),
}.ToDirectoryTree();
```

A `RootContainer` is the root of a tree and has no name; `WithName` turns it
into a `Container` and `AsRoot` drops a container's name. `new Container`
and `WithName` throw `ArgumentException` for an empty or whitespace name.

`WriteTo(directory)` checks the whole tree first: a name that would land
outside the directory (`..`, an absolute path) makes it fail, naming every
such resource, and nothing is written.

`Zafiro.DivineBytes.System.IO.DirectoryContainer` exposes a real directory
(through System.IO.Abstractions) as an `INamedContainer`, read lazily.

**Unix metadata** (`Zafiro.DivineBytes.Unix`: `ToUnixDirectory`,
`UnixPermissions`) adds owners and permissions to a container tree. They are
metadata: a `UnixFile` has the bytes and length of the source it wraps. Without
an `IMetadataResolver`, directories are `0755`, files `0644` and the owner id
is `0`; pass a resolver for executables or other modes.

## Paths

```csharp
using CSharpFunctionalExtensions;
using Zafiro.DivineBytes;
using Path = Zafiro.DivineBytes.Path;

var userInput = "settings/ui/theme.json";

Path path = "settings/ui/theme.json";       // implicit from string
Maybe<Path> parent = path.Parent();          // settings/ui
string name = path.Name();                   // theme.json
Result<Path> checkedPath = Path.Create(userInput);
```

A path is relative and its fragments are never empty: the string forms drop
empty segments (`""` and `"/"` are `Path.Empty`, `"/a//b/"` is `a/b`), the
constructor that takes fragments throws `ArgumentException` for an empty one or
one holding `/`, and `Path.Create` fails on blank input or any empty segment.

`Path` clashes with `System.IO.Path`, which implicit usings import; most
consumers add `global using Path = Zafiro.DivineBytes.Path;`.

## Migrating from the Rx-based API

Version 48 removed the Rx core. The compiler finds most of what changed; the
first table says what to write instead, the second lists the calls it does not
find. The full list, with the other packages, is in the "Breaking changes" of
[#220](https://github.com/SuperJMN/Zafiro/pull/220).

| Before | Now |
| --- | --- |
| `IByteSource : IObservable<byte[]>`, `IByteSource.Bytes`, `Subscribe` | `Chunks` (`IAsyncEnumerable<ReadOnlyMemory<byte>>`). Raw Rx: `source.ToObservable()`. An implementer implements `Chunks` and drops `Bytes` and `Subscribe`. |
| `new ByteSource(IObservable<byte[]> chunks, length)`, `ByteSource.FromByteObservable(chunks, …)` | `ByteSource` is static: `ByteSource.FromObservable(chunks.Select(chunk => (ReadOnlyMemory<byte>)chunk), length)`. |
| `new ByteSource(IObservable<IEnumerable<byte>> chunks, length)`, `ByteSource.FromByteChunks(chunks, …)` | `ByteSource.FromObservable(chunks.Select(chunk => (ReadOnlyMemory<byte>)chunk.ToArray()), length)`. |
| `ByteSource.FromBytes(bytes, bufferSize)` | `FromBytes(bytes)`, which does not copy; a chunk size is `.Rechunk(size)`. |
| `ByteSource.FromString(text, encoding, bufferSize)` | `FromString(text, encoding)`. |
| `ByteSource.FromStreamFactory(open, …)` | Kept; the size parameter is `chunkSize`, 64 KiB by default instead of 1 MiB, and a stated length is checked. |
| `ByteSource.FromAsyncStreamFactory(Func<Task<Stream>>, …)` | The factory takes the token of the read: `FromAsyncStreamFactory(_ => Open())`. A stated length is checked. |
| `ByteSource.FromStream(stream)` | `FromStreamFactory(() => …)`. |
| `ByteSource.FromDisposableAsync` | `ByteSource.Using`; a transform that can fail goes inside it as `ByteSource.Defer`. |
| `ByteSource.FromUri` without an `HttpClient`, `ByteSourceUriFactoryMethods`, `ByteSourceUriExtensions`, `StringUriExtensions`, `IUriContentProvider`, `HttpUriContentProvider` | `ByteSource.FromUri(uri, httpClient)`. |
| `ToStreamSeekable()` | `new MemoryStream(bytes)` over the value of `ReadAll()`. |
| `ToResultSequence()` | `ToObservable()`. |
| `WriteToChunked`, `WriteToChunkedSafe`, `WriteToSafe` | `WriteTo`, with `Progress` for what the chunked form reported. |
| `WriteTo(destination, chunkReadTimeout, scheduler, cancellationToken)` | `WriteTo(destination, cancellationToken)`; a timeout is `.Timeout(perChunk)` before it. |
| `Sha256()`, `Crc32()` returning an observable | `Task<Result<byte[]>>`, `Task<Result<uint>>`. |
| `GetSize()` | `Count()`. |
| `Array()` | `ReadAll()`. |
| `Array`, `GetSize`, `Sha256`, `Crc32` on an observable of byte arrays; `Sha256Accumulator` | The terminals on `ByteSource.FromObservable(...)`; `Sink.Sha256`. |
| `ToByteStream` | `ByteSource.FromBytes`, `FromString`. |
| `Resource`, `ResourceWithPath`, `UnixFile` | Their `Bytes` and `Subscribe` are gone; `Chunks` forwards to the inner source. |
| `NamedByteSource`, `NamedContainer` | `Resource`, `Container`. |
| `UnixDirectory.Children` | `Subdirectories` and `Files`. |
| `ToDirectoryTree(pairs, rootName)` | `ToDirectoryTree().Map(root => root.WithName(rootName))`. |
| The byte helpers of `Zafiro.Reactive` over observables of bytes (`WriteTo`, `WriteToSafe`, `WriteToZeroCopy`, `ToStream`, `ToStreamSeekable`, `AsSeekableStream`) | `ByteSource.FromObservable(...)` and its `WriteTo` or `ToStream()`. |
| The stream readers of `Zafiro.Reactive` (`ToObservable(stream)`, `ToObservableMemory`) and its asynchronous `Using` factory | `ByteSource.FromStreamFactory` (and `ToObservable()` for raw Rx), `ByteSource.Using`. |
| `Flatten` over an observable of byte arrays | `Take`, `Rechunk` or `ReadAll` on the source. |
| `ProgressDo` | `Progress`. |

### Calls that keep compiling and change meaning

A source was an `IObservable<byte[]>`, so Rx's operators applied to it. Most Rx
calls on a source stop compiling (`Select`, `Buffer`, `Subscribe`,
`Concat(other)`), which is what a migration wants. These may compile on both
sides, when the chain ends in a member that both have (`ToStream()`, an awaited
`WriteTo(stream)`, an awaited `Sha256()`, `Crc32()` or `Count()` into a `var`):

| Call on a source | Before (Rx) | Now |
| --- | --- | --- |
| `Take(n)`, `Skip(n)` | `n` **chunks** | `n` **bytes** |
| `Count()` | the number of chunks, as an observable of `int` | the number of bytes, as a `Task<Result<long>>` |
| `Retry(n)` | subscribes again and emits the bytes from the start a second time | reads again and goes on at the byte where it failed |
| `Finally(action)` | may run before the source is released | runs after the release |
| `Timeout(time)` | the failure is an `OnError` | the failure is a failed `Result` at the terminal |
| `FromStreamFactory(open, length)`, `FromAsyncStreamFactory(open, length)` with a wrong length | believed: a wrong `Length` | the read fails |

Search for them in the files that use `Zafiro.DivineBytes`:
`git grep -n -E "\.(Take|Skip|Count|Retry|Finally|Timeout)\("`.
