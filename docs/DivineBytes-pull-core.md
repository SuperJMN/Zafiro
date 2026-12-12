# DivineBytes: the pull-based core

The design that roadmap #176 implements. It is built on the API sketch the
owner approved on #177
([sketch](https://github.com/SuperJMN/Zafiro/issues/177#issuecomment-7627941973),
[approval](https://github.com/SuperJMN/Zafiro/issues/177#issuecomment-7631534221)).
The issues of #176 implement it without deciding the surface again: a change
to a signature or to the meaning of a member here goes back to the owner on
#177.

Sections 1 to 8 state the surface **after the cut** (#185). Section 9 says
what existed before it and under which name. Section 10 gives the fate of
every member that existed before it.

**The cut is done** (#185): the library is what sections 1 to 8 say, and
sections 9 and 13 are the record of how it got there. "Today" in section 10
is the library before the cut.

Every `CancellationToken` parameter is named `cancellationToken`, as in
today's API (the sketch wrote `ct` for short): `ReadAll` and `ReadAllText`
keep their signatures, and a call that names the token keeps compiling. The
other parameter names are the sketch's.

## 1. Three kinds of value

| Value | What it is | Follows |
|---|---|---|
| `IByteSource` | Bytes that can be read, any number of times. | fs2 `Stream[F, Byte]`, Akka `Source[ByteString, _]` |
| `Pipe` | A reusable transformation of a source into a source. | fs2 `Pipe`, Akka `Flow`, ZIO `ZPipeline` |
| `Sink<T>` | A reusable way to consume one read into a `T`. | ZIO `ZSink`, Akka `Sink`, conduit `ZipSink` |

`source.Through(pipe)` is a source, `pipe.Then(pipe)` is a pipe,
`pipe.Into(sink)` is a sink, and `source.Run(sink)` is the only thing that
reads. Every named operator is one line over `Through`, and every terminal
one line over `Run`, so each has one implementation.

Users compose sources and never see a chunk. `IByteSource` is neither an
observable nor an enumerable, so no Rx or LINQ operator applies to it: the
only `Take` there is counts bytes.

## 2. `IByteSource`

```csharp
public interface IByteSource
{
    // The carrier, for operator authors. Every enumeration reads the source again.
    IAsyncEnumerable<ReadOnlyMemory<byte>> Chunks { get; }

    // Known without I/O, or empty. When present, the number of bytes of every read.
    Maybe<long> Length { get; }
}
```

One enumeration of `Chunks` is one read. Its rules, for whoever enumerates
it or implements it:

- Nothing happens until the first `MoveNextAsync`; `GetAsyncEnumerator` does
  no work.
- A read is sequential: `MoveNextAsync` is not called again before the
  previous call completes.
- The enumerator is always disposed (`await foreach` and `await using` do
  it). `DisposeAsync` completes when everything the read acquired is
  released.
- The sources and operators of the library never yield an empty chunk.
  `ByteSource.FromChunks` drops the empty chunks of the enumerable it is
  given, so that is the one place that enforces it.

### Chunk type: `ReadOnlyMemory<byte>`

`byte[]` was the alternative. The reasons for `ReadOnlyMemory<byte>`:

- A chunk can be a slice of a larger array, so `Take`, `Skip`, `Concat` and
  `FromBytes` hand slices on without copying. With `byte[]` each of them
  copies.
- The consumer cannot write a chunk, so the ownership clause of #138 becomes
  immutability, which needs no trust between producer and consumer (clause 5
  in section 8).
- `Stream.WriteAsync`, `IncrementalHash.AppendData` and `Crc32.Append` take
  a `ReadOnlyMemory<byte>` or its span, so no terminal converts.

What it means for pooled buffers: a consumer may keep a chunk after
`MoveNextAsync` returns, so **a pooled buffer never crosses `Chunks`**. A
source over a stream allocates a new array per chunk. Pooling is for the
inside of operators and terminals: the scratch buffer of `Compressed` and
`Rechunk`, the buffer of `ToStream`. This departs from `System.IO.Pipelines`,
which lends a buffer until `AdvanceTo`; lending would make "keep the chunk" a
bug that no type catches, and #138 decided against it.

### Async LINQ: none

The library uses no async LINQ operator and exposes none. Its operators are
loops over `Chunks` (`await foreach`), and no public member takes or returns
an async LINQ type. So there is no `System.Linq.Async` dependency: every
consumer would inherit it, and from .NET 10 its `System.Linq.AsyncEnumerable`
clashes with the BCL type of the same name. A user who wants `Where` or
`Select` over `Lines()` brings their own (the BCL's on .NET 10).

## 3. Sources: the factories of `ByteSource`

```csharp
public static class ByteSource
{
    public const int DefaultChunkSize = 64 * 1024;

    public static IByteSource Empty { get; }
    public static IByteSource FromBytes(byte[] bytes);
    public static IByteSource FromBytes(ReadOnlyMemory<byte> bytes);
    public static IByteSource FromString(string text, Encoding? encoding = null);
    public static IByteSource FromStreamFactory(Func<Stream> open, int chunkSize = DefaultChunkSize);
    public static IByteSource FromStreamFactory(Func<Stream> open, Maybe<long> length, int chunkSize = DefaultChunkSize);
    public static IByteSource FromAsyncStreamFactory(Func<CancellationToken, Task<Stream>> open, int chunkSize = DefaultChunkSize);
    public static IByteSource FromAsyncStreamFactory(Func<CancellationToken, Task<Stream>> open, Maybe<long> length, int chunkSize = DefaultChunkSize);
    public static IByteSource FromUri(Uri uri, HttpClient client);
    public static Result<IByteSource> FromUri(string uri, HttpClient client);

    public static IByteSource FromWriter(Func<Stream, CancellationToken, Task<Result>> write, Maybe<long> length = default);

    public static IByteSource Defer(Func<CancellationToken, Task<Result<IByteSource>>> factory, Maybe<long> length = default);
    public static IByteSource Using<T>(Func<CancellationToken, Task<Result<T>>> acquire, Func<T, IByteSource> use, Maybe<long> length = default) where T : IDisposable;
    public static IByteSource Failed(string error);

    public static IByteSource Concat(params IByteSource[] parts);
    public static IByteSource Concat(IEnumerable<IByteSource> parts);

    public static IByteSource FromChunks(Func<CancellationToken, IAsyncEnumerable<ReadOnlyMemory<byte>>> read, Maybe<long> length = default);

    public static IByteSource FromObservable(IObservable<ReadOnlyMemory<byte>> chunks, Maybe<long> length = default);
    public static IByteSource FromLines(IAsyncEnumerable<string> lines, Encoding? encoding = null, string newLine = "\n");
}
```

| Factory | What a read does | `Length` |
|---|---|---|
| `Empty` | Yields nothing. | 0 |
| `FromBytes` | Yields slices of the array, of at most `DefaultChunkSize`. No copy: a later change to the array shows up in later reads, as with `MemoryStream(byte[])` and `BinaryData`; the XML documentation says so. | the array's |
| `FromString` | Encodes the text chunk by chunk (UTF-8 by default, no preamble); the encoded payload is never held whole. | `encoding.GetByteCount(text)`, computed at creation as today |
| `FromStreamFactory`, `FromAsyncStreamFactory` | Calls `open`, reads the stream into a new array per chunk, and disposes it when the read ends by any path. The async factory gets the token of the read. | the `length` given |
| `FromUri` | Sends one GET per read with the caller's `HttpClient`, and reads the body. A failed request or an unsupported scheme fails the read, the second without a request. The `string` overload returns a `Result` that reports only a string that is not an absolute URI. This is the whole URI surface, as #148 decided: no token, no provider interface and no client of the library's own. | none |
| `FromWriter` | Runs `write` against a stream whose every `Write` waits until the reader asks for the next chunk: one chunk in flight. The bytes written are copied into the chunk, since the writer may reuse its buffer. When the reader stops early the writer's token is cancelled and its task awaited before the read's disposal completes. A failed `Result` from `write` fails the read. | the `length` given |
| `Defer` | Calls `factory` and reads the source it returns; a failed `Result` fails the read. fs2 `eval` + `flatten`, ZIO `unwrap`. | the `length` given |
| `Using` | Calls `acquire`, reads `use(resource)`, and disposes the resource after that read ends by any path, asynchronously when it is an `IAsyncDisposable`. A failed `acquire` fails the read and there is nothing to dispose. fs2 `bracket`, ZIO `acquireRelease`. | the `length` given |
| `Failed` | Fails. | none |
| `Concat` | Reads the parts in order; a part is opened only when the previous one ended and was released. Akka `concat`. | the sum, when every part has one |
| `FromChunks` | Enumerates `read(token)`, dropping empty chunks. For operator authors: the only factory that takes the carrier. `read` has to keep the contract of section 8. | the `length` given |
| `FromObservable` | Subscribes once per read and unsubscribes when the read ends by any path. The observable has to keep the contract of section 8: cold, and it never reuses a memory it has pushed. See section 6 for what it buffers. | the `length` given |
| `FromLines` | Encodes each line followed by `newLine`. Re-readable when `lines` is. | none |

A `length` given to a factory is checked: the factory returns its source
through `WithLength` (section 4), so a read that yields another number of
bytes fails, at the chunk that takes it over the length or at its end when
it yielded fewer. Clause 4 (section 8) holds by construction wherever a
caller states a length. The drawback is the one of the owner's approval
(#177, #176): a caller that states a wrong length today and gets away with
it starts failing (section 10, "Calls that keep compiling and change
meaning").

`FromStreamFactory` and `FromAsyncStreamFactory` have an overload with only
a `chunkSize`, as `FromStreamFactory` has today, and the `length` of the
other has no default. `FromStreamFactory(open, 4096)` binds to the chunk
size, since `int` to `int` is a better conversion than `int` to
`Maybe<long>`; a `long` or a `Maybe<long>` binds to the length. With one
signature and an optional length, that call would keep compiling at the cut
and state a length of 4096.

## 4. Operators and pipes

Extension methods on `IByteSource` that return an `IByteSource`. Creating one
does no work; every read of the result is a read of its source.

| Operator | Does | `Length` | Follows |
|---|---|---|---|
| `Append(IByteSource next)` | this, then `next`; the fluent `Concat` | the sum, when both have one | fs2 `++`, Akka `concat` |
| `Take(long bytes)` | the first bytes; stops reading and releases upstream once it has them | `min(Length, bytes)` when known, else none | fs2 `take` |
| `Skip(long bytes)` | all but the first bytes (read and dropped: a source cannot seek) | `max(0, Length - bytes)` when known, else none | fs2 `drop` |
| `Rechunk(int size)` | chunks of exactly `size` bytes, the last one shorter | kept | fs2 `chunkN`, ZIO `rechunk` |
| `Compressed(CompressionLevel level = CompressionLevel.Optimal)` | raw deflate; it is `Through(Pipe.Deflate(level))` | none | fs2 `Compression.deflate` |
| `Sha256(out Task<Result<byte[]>> hash)`, `Crc32(out Task<Result<uint>> crc)`, `Count(out Task<Result<long>> bytes)` | pass the bytes on and give the value of the read | kept | Akka `alsoToMat`, ZIO `tapSink` |
| `Tee<T>(Sink<T> sink, out Task<Result<T>> result)` | the general form of the three above | kept | the same |
| `Progress(IObserver<long> bytesRead)`, `Progress(out IObservable<long> bytesRead)` | reports the bytes read so far, from 0 on each read | kept | Rx at the edge |
| `Finally(Action action)`, `Finally(Func<ValueTask> action)` | runs once per read, when it ends by any path, **after** upstream is released and before the terminal returns | kept | fs2 `onFinalize`, ZIO `ensuring` |
| `Timeout(TimeSpan perChunk, TimeProvider? time = null)` | fails a read whose next chunk takes longer; cancels the pending read and waits for the release before failing | kept | fs2 `timeoutOnPull`, Akka `idleTimeout` |
| `Retry(int times, TimeSpan? delay = null, TimeProvider? time = null)` | when a read fails, reads the source again and goes on at the byte where it failed; after `times` retries the last failure stands | kept | fs2 `retry`, ZIO `retry` |
| `Throttle(long bytesPerSecond, TimeProvider? time = null)` | waits before it hands out the next chunk until the one before is due at the rate, counted from when it was handed out (the source's latency overlaps the wait), so that in any window the bytes handed out never exceed the rate times the window by more than one chunk: a consumer that pauses earns no burst | kept | Akka `throttle` with a cost per element and a `maximumBurst` of one chunk, ZIO `throttleShape` with a burst of one chunk |
| `WithLength(long length)` | states a `Length`; a read that yields another count fails (on the chunk that exceeds it, or at the end if short) | `length` | none |
| `Through(Pipe pipe)` | applies a pipe | the pipe's | fs2 `through`, Akka `via` |

Details that the issues build on:

- **The pass-through values** (`Sha256(out)`, `Crc32(out)`, `Count(out)`,
  `Tee`). The task belongs to the first read that ends: a complete read
  gives it the value, a failed or abandoned read completes it as a failure.
  Later reads do not change it. For a value per read, use a sink (`Run`,
  `Broadcast`). Every read feeds the sink, from a fresh state. A sink that
  fails fails the read with its error, as ZIO `tapSink` does, so a caller
  that discards the task still sees the failure; a sink that ends early with
  a value stops being offered chunks and the read goes on.
- **`Progress`** calls `OnNext` with the running total after each chunk and
  never `OnCompleted` or `OnError`: an observer can serve many reads. The
  observable of `Progress(out ...)` is hot, shared by the reads of that
  source, and subscribing to it reads nothing.
- **`Retry`** is correct because a source is re-readable (clause 2): the new
  read skips the bytes already handed on. A cancellation is not retried.
- **`Finally`**: an action that throws fails the read, unless the read had
  already failed (the first failure stands).

```csharp
public sealed class Pipe
{
    public Pipe Then(Pipe next);                       // fs2 `andThen`, Akka `via`
    public Sink<T> Into<T>(Sink<T> sink);              // Akka `Flow.toMat(Sink)`

    public static Pipe Identity { get; }
    public static Pipe Create(Func<IByteSource, IByteSource> apply);
    public static Pipe Deflate(CompressionLevel level = CompressionLevel.Optimal);
    public static Pipe Inflate();
    public static Pipe GZip(CompressionLevel level = CompressionLevel.Optimal);
    public static Pipe GUnzip();
    public static Pipe Encode(Func<Stream, Stream> encoder);   // dest => new BrotliStream(dest, level)
    public static Pipe Decode(Func<Stream, Stream> decoder, int chunkSize = ByteSource.DefaultChunkSize);   // input => new BrotliStream(input, CompressionMode.Decompress)
    public static Pipe Take(long bytes);
    public static Pipe Skip(long bytes);
    public static Pipe Rechunk(int size);
    public static Pipe Throttle(long bytesPerSecond, TimeProvider? time = null);
    public static Pipe Timeout(TimeSpan perChunk, TimeProvider? time = null);
}
```

A pipe holds no state of a read, so one instance serves any number of
sources and reads. There is no `Pipe.Sha256(out hash)`: a pipe is reusable
and one task is not. `Encode` wraps any write-through `Stream` codec; the
four compression pipes are written over it and its decoding counterpart,
`Decode`, which reads the codec's stream into chunks of `chunkSize` bytes at
most, as `FromStreamFactory` reads a stream (#180).

## 5. Sinks, terminals and synchronous bridges

```csharp
public abstract class Sink<T> { }                      // no public member; only the library derives from it

public delegate T Fold<T>(T state, ReadOnlySpan<byte> bytes);

public static class Sink
{
    public static Sink<byte[]> Sha256 { get; }
    public static Sink<uint> Crc32 { get; }
    public static Sink<long> Count { get; }
    public static Sink<byte[]> ToArray { get; }
    public static Sink<Unit> To(Stream destination);
    public static Sink<Unit> ToFile(string path);
    public static Sink<T> Fold<T>(Func<T> seed, Fold<T> step);
    public static Sink<T> FromReader<T>(Func<IByteSource, CancellationToken, Task<Result<T>>> read);
    public static Sink<(A, B)> Zip<A, B>(this Sink<A> first, Sink<B> second);   // ZIO `zipPar`, conduit `ZipSink`
}

// Extension methods on IByteSource
Task<Result<T>> Run<T>(Sink<T> sink, CancellationToken cancellationToken = default);
Task<Result> WriteTo(Stream destination, CancellationToken cancellationToken = default);
Task<Result> WriteTo(string path, CancellationToken cancellationToken = default);
Task<Result> WriteTo(string path, string temporaryDirectory, CancellationToken cancellationToken = default);
Task<Result> WriteTo(IFileInfo destination, CancellationToken cancellationToken = default);
Task<Result<byte[]>> ReadAll(CancellationToken cancellationToken = default);
Task<Result<string>> ReadAllText(Encoding? encoding = null, CancellationToken cancellationToken = default);
Task<Result<byte[]>> Sha256(CancellationToken cancellationToken = default);
Task<Result<uint>> Crc32(CancellationToken cancellationToken = default);
Task<Result<long>> Count(CancellationToken cancellationToken = default);
Task<Result<(A, B)>> Broadcast<A, B>(Sink<A> first, Sink<B> second, CancellationToken cancellationToken = default);
Task<Result<(A, B, C)>> Broadcast<A, B, C>(Sink<A> first, Sink<B> second, Sink<C> third, CancellationToken cancellationToken = default);
Stream ToStream();
```

- **A sink is a value.** Every `Run` starts from a fresh state (`seed()`, a
  new hash), so one sink serves any number of reads, also overlapping ones.
  `Unit` is `System.Reactive.Unit`, which the package already carries
  through `Zafiro`.
- **`Run` is the one place that reads and the one place that turns a failed
  read into a failed `Result`.** It enumerates `Chunks` with the token,
  feeds the sink, awaits the disposal of the enumerator and only then
  returns. It never throws for a failed read or a cancellation: both are
  failed results. Every terminal that reads is `Run(sink)` (`Count()`
  with a known `Length` reads nothing, and `ToStream()` is a bridge), and
  `Broadcast` is `Run(first.Zip(second))`.
- **Inside a sink** (internal, for #196). A sink opens a *run* that takes
  chunks one at a time, each awaited, and ends with a `Result<T>` or is
  abandoned. A reader opens it with the length of the source (#181), when
  the read yields its first chunk or reaches its end, so a read that fails
  or is cancelled before either opens none and a sink that acquires when it
  opens, such as `ToFile`, creates nothing. `Fold` and the named sinks
  implement it directly.
  `FromReader` and `pipe.Into(sink)` consume a source, so `Run` hands them
  the source itself, and `Zip` and `Tee` feed them through a hand-over that
  holds one chunk: the offer completes when the reader has asked for it. What
  such a sink is handed there is a source with the length of the one that is
  read, that can be read once.
- **`Broadcast` and `Zip`** read the source once and offer each chunk to
  every sink in turn, waiting for each. The bound: at most one chunk has
  been read from the source and not yet taken by every sink. The slowest
  sink sets the pace. The first failure cancels the read and the other
  sinks; a sink that ends early stops being offered chunks, and the read
  stops when none is left.
- **`WriteTo(Stream)`** awaits each write before it asks for the next chunk.
  It loses `chunkReadTimeout` and `scheduler`: a timeout is the operator
  `Timeout`, and a pull source has no scheduler. It does not dispose the
  destination.
- **`WriteTo(path)`**, its `temporaryDirectory` and `IFileInfo` forms and
  `Sink.ToFile` share one file sink: a temporary file, then a move, as today
  (#143).
- **`ReadAll`** copies the chunks into one buffer, sized from `Length` when
  it is known. `ReadAllText` decodes it (UTF-8 by default).
- **`Count()`** returns `Length` when it is known, without reading.
- **`ToStream()`** is the synchronous bridge: a read-only stream that is not
  seekable. It reads the source only as it is read, one chunk ahead at
  most; `Read` blocks the caller, `ReadAsync` does not; `Dispose` and
  `DisposeAsync` end the read and release the source. A failed read throws
  from `Read`. There is no seekable variant: today's `ToStreamSeekable()`
  loads the whole source into memory behind a blocking `Read`
  (`ResetableObservableStream`), which is `new MemoryStream(bytes)` over the
  value of `ReadAll()`, without the blocking.

## 6. Edges: Rx and records

```csharp
IObservable<ReadOnlyMemory<byte>> ToObservable(this IByteSource source);
IAsyncEnumerable<string> Lines(this IByteSource source, Encoding? encoding = null);
```

- **`ToObservable()`** is cold: each subscription is one read, and disposing
  it cancels the read. It calls `OnNext` and pulls the next chunk when that
  returns, so a synchronous observer sets the pace. A failed read is
  `OnError`.
- **`ByteSource.FromObservable`** is the one place where bytes can pile up:
  an observable cannot be slowed, and blocking inside `OnNext` would
  deadlock an observable that pushes on the reader's thread. It queues what
  the observable has pushed and the reader has not pulled yet. The bound is
  therefore the content: an observable that never waits is held whole.
  The queue is dropped, and the subscription disposed, when the read ends by
  any path. The documentation of the member says so. Only a source that
  exists only as an observable pays it.
- **Progress** is `Progress` (section 4); `ToObservable()` is for whoever
  wants raw Rx. `ToObservable`, `FromObservable` and the two `Progress` are
  the only members of the surface that take or return an observable.
- **`Lines()`** decodes with the encoding (UTF-8 by default) and splits
  lines as `StreamReader.ReadLineAsync` does, reading the source as it is
  enumerated. A failed read throws from the `await foreach`, as
  `File.ReadLinesAsync` does; stopping early releases the source before the
  loop ends. fs2 `text.utf8.decode` + `text.lines`, Akka
  `Framing.delimiter`.
- For fixed-size records, `Rechunk(n)` followed by `Chunks` is the step from
  bytes to records.

## 7. Cancellation and failures

**Cancellation.** A read is cancelled through the token of
`Chunks.GetAsyncEnumerator(token)` (`WithCancellation`), the mechanism of
`IAsyncEnumerable<T>`. Users pass the token to the terminal
(`Run(sink, token)`, `WriteTo(stream, token)`), which hands it down; an
operator hands the token it gets to its upstream. `FromAsyncStreamFactory`,
`Defer`, `Using` and `FromWriter` pass it to the user's delegate. Once the
token is cancelled, the next step of a read ends it as cancelled, also when
what that step waited for (a stream that ignores its token) returns a chunk:
every pull source checks it after each step, in one place (`ChunkSource`).
A cancelled terminal returns a failed `Result`, after the release.

**Failures.** Inside the carrier a failed read throws from `MoveNextAsync`.
Only operator authors see that; users get a `Result` from every terminal.

- A failed `Result` **enters** at four factories: `Defer`, `Using`,
  `FromWriter` and `Failed`. One internal helper turns it into the throw.
- A failure **leaves** at `Run`. One internal helper turns what a read threw
  into the failed `Result`.
- The edges that are not terminals show the failure in their own idiom:
  `ToStream().Read` and `Lines()` throw, `ToObservable()` calls `OnError`,
  and the pass-through tasks complete as failed results.

Between those two helpers the failure travels as a value (#187, option 2: one
error channel inside the carrier, lossless, converted at the edges). What
enters, and every rule of the library that a read breaks (a stated length, a
`Timeout`, a failing sink of `Tee`), throws the public `ByteSourceException`,
which holds the error in `Error`. Each edge tells it by its type, never by its
message: `Run` fails with that error; `Lines()` throws it; `ToObservable()`
gives it to `OnError`; `ToStream()` throws an `IOException` that has it as its
inner exception, and `Run` gives the same error when such a stream is read
back into a source. An exception the library did not create (I/O, a user's
delegate, a cancellation) crosses as it is and leaves at `Run` as its message,
the only datum it has. `Retry` leaves the last failure as the exception it was.

Creating a source or an operator throws only for an invalid argument (a null
delegate, a negative count), as today.

## 8. The contract of #138 on the pull carrier

"By construction" means the guarantee comes from `await foreach`,
`await using` and async iterators, not from code that an operator has to get
right. A test still pins each clause per factory (#178, #183), because a
source can be written without them (`FromWriter`'s producer, the hand-over
of `Zip`, a hand-written enumerator).

| # | Clause, restated | Holds by |
|---|---|---|
| 1 | **Cold.** Creating a source does no I/O and acquires nothing. Work starts at the first `MoveNextAsync`. | Construction for an async iterator, whose body does not run before. A test per factory stays: a factory can still do work before it builds the iterator. |
| 2 | **Re-readable.** Every enumeration yields the complete byte sequence; enumerations are independent, also when they overlap. | Tests: two reads in sequence and two overlapping. Nothing enforces that a delegate opens a new stream each time. |
| 3 | **Scoped resources.** What a read acquires is released when it completes, fails or its enumerator is disposed. | Construction (`await using`, `finally`) for iterators. Tests for `FromWriter`, `Using`, `Timeout` and the part `Concat` is opening when the read is cancelled (the case of #166). |
| 4 | **`Length`** is known without I/O or absent, and when present equals the bytes of a read. | Construction: a factory given a length returns its source through `WithLength`, which checks. Tests for the factories that are given a length, right and wrong, and for the computed ones (`Concat`, `Append`, `Take`, `Skip`). |
| 5 | **Chunks are immutable.** A chunk is never written again once it is yielded, by anyone; the consumer may keep it without copying. (Was: the consumer owns the array.) | The type on the consumer's side. A test on the producer's side: keep every chunk of a read, then compare. |
| 6 | **Errors.** A failed read throws from `MoveNextAsync`; the terminals turn it into a failed `Result`. Creating a source throws only for an invalid argument. | Construction for the terminals, which are all `Run`. Tests per factory that can fail. |
| 7 | **Release timing.** `DisposeAsync` of the enumerator completes when the release is done, so leaving an `await foreach` means released, and a terminal delivers its result after the release. (Was: disposing a subscription does not wait.) | Construction, for a pull source: `Run` awaits the disposal before it returns. The gated cases of `ReleaseTimingTests` are ported by #183, over pull sources. |

Clause 7 is where the pull carrier differs in kind: `PendingRelease` and the
subscription state machines of `src/Zafiro/Reactive` existed to approximate
on Rx what `await using` gives.

**Before the cut, clauses 3 and 7 hold in this form for pull sources only.**
A source of the Rx core seen through the bridged `Chunks` (section 9) keeps
today's clauses: disposing the enumerator disposes the subscription to
`Bytes`, and what it acquired is released eventually, not by the time
`DisposeAsync` completes. Nothing can wait for it there: `PendingRelease` is
internal to the `Zafiro` assembly and leaves at the cut. So the contract
tests of the pull carrier run over pull sources, and a `Run` over a source
of the Rx core may return its result before the release.

## 9. Coexistence until the cut

Every merge is a NuGet release, and consumers implement `IByteSource`
themselves. The owner's rule (the approval comment on #177): **what survives
the cut unchanged may be public before it; everything else is internal until
#185.** No public member is added that the cut deletes or renames, so there
is no provisional view such as `source.Pull()`.

### What is public before the cut

A member is public before the cut when both hold:

1. It survives the cut with the same name, signature and meaning.
2. No call that exists today can bind to it. For an extension method that
   means a required parameter of a type this roadmap adds (`Pipe`,
   `Sink<T>`); for a member of `ByteSource`, a name that `ByteSource` does
   not have today.

Rule 2 is wider than "clashes with Rx". A consumer may have its own
extension of the same name: DotnetPackaging has `WithLength(this
IByteSource, long)` (`src/DotnetPackaging/ByteSourceLengthExtensions.cs:22`)
and `Compressed(this IObservable<byte[]>)`. A public `WithLength` here would
make its calls ambiguous in a release that claims to break nothing, and a
public `Compressed` would win over its own without a warning.

| Member | Before the cut | After the cut |
|---|---|---|
| `IByteSource.Chunks` | public, a default interface member bridged from `Bytes` | public, abstract: the only carrier |
| `IByteSource.Bytes`, `IObservable<byte[]>` | public | removed |
| `Pipe`, `Sink<T>`, `Sink`, `Fold<T>` | public, in `Zafiro.DivineBytes` | the same |
| `Through`, `Run`, `Tee`, `Broadcast` | public, in `Zafiro.DivineBytes` | the same |
| `ByteSource.DefaultChunkSize`, `Empty`, `FromChunks`, `FromWriter`, `Defer`, `Using`, `Failed`, `FromObservable`, `FromLines`, `FromUri` | public members of today's `ByteSource` class, each a one-line forward to the pull factory in `Zafiro.DivineBytes.Pull.ByteSource`, from the issue that section 13 names (`FromUri`: internal from #178, public from #148) | public members of the static `ByteSource` |
| `ByteSource.FromBytes`, `FromString`, `FromStreamFactory`, `FromAsyncStreamFactory`, `Concat` over the pull core | internal, in `Zafiro.DivineBytes.Pull.ByteSource`; the public ones are still the Rx ones | public, in `Zafiro.DivineBytes.ByteSource` |
| Every other operator, terminal and edge: `Append`, `Take`, `Skip`, `Rechunk`, `Compressed`, `Sha256`, `Crc32`, `Count`, `Progress`, `Finally`, `Timeout`, `Retry`, `Throttle`, `WithLength`, `WriteTo`, `ReadAll`, `ReadAllText`, `ToStream`, `ToObservable`, `Lines` | internal extension methods, in `Zafiro.DivineBytes.Pull` | public, in `Zafiro.DivineBytes` |

Each additive member has one name, before and after. What changes at the cut
is the namespace (`Zafiro.DivineBytes.Pull` to `Zafiro.DivineBytes`) and the
visibility (internal to public) of the internal ones.

### How it works

- **`Chunks` on today's interface.** #178 adds
  `IAsyncEnumerable<ReadOnlyMemory<byte>> Chunks => ...` to `IByteSource` as
  a default interface member that reads `Bytes` through the adapter of
  `FromObservable` (one implementation; #182 makes it public under that
  name). No implementer breaks, and a consumer's decorator can already
  write `Chunks => inner.Chunks`, which compiles before and after the cut.
  A source that only has `Bytes` has neither backpressure nor the release
  timing of clause 7 behind `Chunks`: the adapter queues, as section 6
  says, and disposing its enumerator does not wait for the release
  (section 8).
- **Pull sources before the cut** implement today's interface: `Chunks` is
  theirs, and `Bytes` and `Subscribe` come from one internal base class that
  reads `Chunks` through the adapter of `ToObservable()`. It copies each
  chunk into a new array, because today's clause 5 lets a subscriber of
  `Bytes` change the array it gets, and a chunk may be a slice of the
  caller's data. The cut deletes that base class's Rx half.
- **The internal algebra lives in the namespace `Zafiro.DivineBytes.Pull`**,
  in static classes with their final names (`ByteSource`, and the extension
  classes), and holds every pull factory, the public ones included.
  `Zafiro.DivineBytes` reaches `Zafiro.DivineBytes.Tests` and the benchmarks
  through `InternalsVisibleTo`.
- **Code that uses it lives under that namespace** (the pull tests are in
  `Zafiro.DivineBytes.Pull.Tests`, folder `test/Zafiro.DivineBytes.Tests/Pull`).
  C# looks for an extension method from the innermost enclosing namespace
  outwards and stops at the first one that has a candidate, so there
  `source.WriteTo(stream)`, `source.ReadAll()` and `source.Take(4)` are the
  pull ones, `ByteSource` is the pull class, and the public `Through` and
  `Run` and Rx's own operators are still found further out. Measured with a
  build: inside `Zafiro.DivineBytes.Pull.Tests` every clashing name binds
  to the pull member, also under `using System.Reactive.Linq`.
- **Nothing imports `Zafiro.DivineBytes.Pull` with a `using`.** In a
  namespace that imports it beside `Zafiro.DivineBytes` and
  `System.Reactive.Linq`, some calls are compile errors (CS0121:
  `WriteTo(stream)`, `ReadAll()`, `Take(4)`) and others bind without a
  word: `Crc32()` and `Sha256()` to the Rx members, `Count()`, `Take(4L)`
  and `Timeout(time)` to the pull ones (measured). And under
  `Zafiro.DivineBytes.Pull` a call meant for the Rx core binds to the pull
  member. So code that needs both cores keeps each half in a type of its
  own: the pull half in a namespace under `Zafiro.DivineBytes.Pull`, the Rx
  half in one outside it. The benchmarks of #213 are that case: the pull
  scenarios of `PullVsRx` in `Zafiro.DivineBytes.Pull.Benchmarks`, the Rx
  ones in `Zafiro.DivineBytes.Benchmarks`, and the class that BenchmarkDotNet
  runs calls both by their type names. A test that compares the two cores
  does the same.
- **The cut (#185)** deletes the Rx core, moves the files of
  `Zafiro.DivineBytes.Pull` to `Zafiro.DivineBytes`, makes them public and
  removes the forwards. A pull test changes its namespace line and nothing
  else. The filter that line 6 of the done condition of #176 uses until
  then is `FullyQualifiedName~Zafiro.DivineBytes.Pull.Tests`.
- **No `InternalsVisibleTo` towards a published package.** The packages
  share a version but a consumer may combine a `Zafiro.FileSystem.Local`
  with a later `Zafiro.DivineBytes`; a call into an internal member that
  changed between them fails at run time with `MissingMethodException`.
  Internals are reached only by assemblies that are built and run with this
  one: its tests and benchmarks.

### What a consumer can do against a non-breaking release

Implement `Chunks` in its decorators; build sources with the new factories;
write pipelines with `Through`, `Run`, `Pipe` and `Sink`
(`source.Through(Pipe.Take(20)).Run(Sink.ToArray)`), which stay valid after
the cut. Such a pipeline counts bytes from the first release, but it has the
backpressure and the release timing of the pull carrier only over a pull
source: the public `FromBytes`, `FromStreamFactory`, `FromAsyncStreamFactory`
and `Concat` are still the Rx ones until the cut, so over them `Run` may
return before the file is closed.
The short forms (`source.Take(20).ReadAll()`) and the removal of `Bytes`
come with the major. The owner accepted that consumers migrate once, after
the cut.

### The other candidates

- **A provisional parallel type** that takes the name `IByteSource` at the
  cut (and the `source.Pull()` view of the sketch's preview). Rejected by
  the owner: its name ships in every release until #185 and then changes,
  so a consumer that adopts it migrates twice.
- **An internal pull core that the public Rx surface is rebuilt on.** It
  changes the behaviour of released members (timing, chunk sizes, the
  thread a subscriber is called on) in releases that claim to be additive;
  it builds adapters for every Rx factory and terminal that the cut then
  deletes; and it gives a consumer nothing to migrate against.
- **The default interface member alone**, with the whole algebra public
  from the first release. It does not compile for existing code
  (`source.Take(4)` under `using System.Reactive.Linq`) or changes its
  meaning (`source.Count()`, a consumer's own `WithLength`).

### #184 under this rule

#184 stays a separate step, with a narrower scope. Before the cut it can:

- give every implementer of `IByteSource` in the solution (`Resource`,
  `ResourceWithPath`, `FileResource`, `UnixFile`) its `Chunks`, forwarded to
  its inner source, so that the cut only deletes their Rx members and a pull
  source behind them keeps its backpressure;
- move the readers and builders of the other packages off `.Bytes`,
  `Subscribe` and `FromByteObservable` to what is public before the cut:
  `Chunks`, `Through`, `Run` with `Pipe` and `Sink`, and the new factories.

It cannot use the internal short forms from another package (no
`InternalsVisibleTo`, above), and it does not need to touch a call whose
signature survives (`ReadAll(cancellationToken)`, `ReadAllText`,
`ToStream()`, `ByteSource.Concat`, `FromBytes(bytes)`, `FromString(text)`):
those change core at the cut without an edit. A call that needs a member the
cut changes stays, and #184 lists it for #185: `WriteTo` with a
`chunkReadTimeout` or a `scheduler`, such as `File.SetContents` in
`Zafiro.FileSystem.Local`, and with it the `IScheduler? scheduler` parameter
of `IMutableFile.SetContents`, which has nothing to act on after the cut.

## 10. The fate of every current member

**Kept**: a positional call keeps compiling and means the same (parameter
names are the sketch's, so a call that names an argument other than the
token may not). **Changed**: same name, another signature or meaning.
**Replaced**: removed at the cut, with the member that takes its place.
**Removed**: gone at the cut, with what to write instead.

### `src/Zafiro.DivineBytes`: byte sources

| Member | Fate |
|---|---|
| `IByteSource : IObservable<byte[]>`, `Bytes` | Changed: no `IObservable<byte[]>`, no `Bytes`; `Chunks` is the carrier. Raw Rx: `ToObservable()`. Some Rx calls on a source keep compiling with another meaning: see "Calls that keep compiling and change meaning". |
| `IByteSource.Length` | Kept. |
| `ByteSource` (class) | Changed: a static class. |
| `new ByteSource(IObservable<byte[]>, Maybe<long>)`, `new ByteSource(IObservable<IEnumerable<byte>>, Maybe<long>)`, its `Bytes`, `Length`, `Subscribe` | Replaced by `ByteSource.FromObservable`. |
| `ByteSource.FromByteObservable` (2), `FromByteChunks` | Replaced by `ByteSource.FromObservable` over `ReadOnlyMemory<byte>` (`chunks.Select(chunk => (ReadOnlyMemory<byte>)chunk)`). |
| `ByteSource.FromBytes(byte[], int bufferSize = ...)` | Changed: `FromBytes(byte[])`. No `bufferSize` (`Rechunk` sets a chunk size) and no copy. |
| `ByteSource.FromString(string)` | Kept, as the call of `FromString(string, Encoding? = null)` without an encoding. |
| `ByteSource.FromString(string, Encoding?, int bufferSize = ...)` | Changed: `FromString(string, Encoding? = null)`. |
| `ByteSource.FromStreamFactory(Func<Stream>, Maybe<long>, int bufferSize = ...)` | Kept; the size parameter is `chunkSize` and its default 64 KiB instead of 1 MiB. The length is checked: a read that yields another number of bytes fails. |
| `ByteSource.FromStreamFactory(Func<Stream>, int bufferSize = ...)` | Kept, as `FromStreamFactory(Func<Stream>, int chunkSize = DefaultChunkSize)`; the default is 64 KiB instead of 1 MiB. |
| `ByteSource.FromAsyncStreamFactory(Func<Task<Stream>>, ...)` (2) | Changed: the factory takes the token of the read, `Func<CancellationToken, Task<Stream>>` (`_ => Open()`). The two signatures are the ones of `FromStreamFactory`, and the length is checked. |
| `ByteSource.FromStream(Stream, ...)` (2, obsolete) | Removed, with no pull counterpart: `FromStreamFactory`. |
| `ByteSource.FromDisposableAsync` (3) | Replaced by `ByteSource.Using`; a transform that can fail goes inside it as `ByteSource.Defer`. |
| `ByteSource.Concat` (2) | Kept; `Append` is the fluent form. |
| `ByteSourceExtensions.ToStream()` | Kept; it now reads only as it is read. |
| `ByteSourceExtensions.ToStreamSeekable()` | Removed: `new MemoryStream(bytes)` over `ReadAll()` (section 5). Used by Dotnet.Dmg, DotnetPackaging's tests and DotnetPackaging.Exe.Installer. |
| `ByteSourceExtensions.ReadAll`, `ReadAllText` | Kept. |
| `ByteSourceExtensions.ToResultSequence()` | Removed: `ToObservable()`. No consumer uses it. |
| `ByteSourceExtensions.WriteToChunked` | Removed: `WriteTo`, with `Progress` for what it reported. No consumer uses it. |
| `ByteSourceExtensions.WriteToChunkedSafe`, `WriteToSafe` (2, obsolete) | Removed: `WriteTo`. |
| `ByteSourceExtensions.WriteTo` (`Stream`; `string`; `string, string`; `IFileInfo`) | Changed: without `chunkReadTimeout` and `scheduler`. A timeout is `.Timeout(perChunk)`. |
| `ByteSourcePropertiesMixin.Crc32(this IByteSource)`, `Sha256(this IByteSource)` | Changed: they return `Task<Result<uint>>` and `Task<Result<byte[]>>` instead of an observable. |
| `ByteSourcePropertiesMixin.GetSize(this IByteSource)` | Replaced by `Count()`. |
| `ByteSourcePropertiesMixin.Array(this IByteSource)` | Removed: `ReadAll()`. It blocks the caller. Used by DotnetPackaging's tests. |
| `ByteSourcePropertiesMixin.Array`, `GetSize`, `Crc32`, `Sha256` on `IObservable<byte[]>` | Removed, with the byte-by-byte `Flatten` path of `Array`: the terminals on `IByteSource`, through `ByteSource.FromObservable`. |
| `ByteSourcePropertiesMixin.Sha256Accumulator` (obsolete) | Removed: `Sink.Sha256`. |
| `ByteStreamExtensions.ToByteStream` (2) | Removed: `ByteSource.FromBytes`, `FromString`. No consumer uses them. |
| `ByteSourceUriFactoryMethods.FromUri` (4), `ByteSourceUriExtensions`, `StringUriExtensions`, `IUriContentProvider`, `HttpUriContentProvider` | Removed: `ByteSource.FromUri(Uri, HttpClient)` and its `string` overload. Obsolete since #148, which kept none; with them go `HttpByteSource.Create`, the Rx source they return until then, and the shared `HttpClient` of the client-less ones. |

### `src/Zafiro.DivineBytes`: everything else

| Member | Fate |
|---|---|
| `Resource`, `ResourceWithPath`, `Unix.UnixFile`, and the internal `System.IO.FileResource` | Changed as implementers: `Bytes` and `Subscribe` go, `Chunks` forwards to the inner source. |
| `INamed`, `IHavePath`, `INamedWithPath`, `INamedByteSource`, `INamedByteSourceWithPath`, `IContainer`, `INamedContainer`, `Container`, `RootContainer`, `System.IO.DirectoryContainer`, `Path`, `PathMixin`, `NamedWithPathMixin`, `DirectoryContentsExtensions`, `ContainerExtensions` (`WriteTo(IContainer, string)` included), `DictionaryToContainerExtensions.ToDirectoryTree()`, and `Unix` (`UnixDirectory`, `UnixPermissions`, `Permission`, `Metadata`, `IMetadataResolver`, `DefaultMetadataResolver`, `UnixTreeBuilder`, `IOwned`, `IPermissioned`, `Extensions.ToUnixDirectory`) | Kept: none of them names the carrier. The body of `ContainerExtensions.WriteTo` moves to the pull `WriteTo`. |
| `NamedByteSource`, `NamedContainer`, `UnixDirectory.Children`, `ToDirectoryTree(pairs, rootName)` (obsolete, from #149) | Removed at the cut, as #185 already says: `Resource`, `Container`, `Subdirectories` and `Files`, `ToDirectoryTree().Map(root => root.WithName(rootName))`. |

### `src/Zafiro/Reactive`: the byte helpers

| Member | Fate |
|---|---|
| `StreamMixin.WriteTo(this IObservable<byte[]>, ...)`, `WriteToSafe`, `WriteToZeroCopy` | Removed: `ByteSource.FromObservable(...).WriteTo(...)`. |
| `StreamMixin.WriteTo(this IObservable<byte>, ...)` | Removed. One user outside byte sources; see below. |
| `StreamMixin.ReadToEnd(this Stream)`, `ReadBytesToEnd(this Stream)` | Kept: helpers of `Stream`, not of the carrier. |
| `ObservableMixin.ToStream(this IObservable<byte[]>)`, `ToStreamSeekable(this IObservable<byte[]>)`, `AsSeekableStream(this IObservable<byte>)` | Removed: `ByteSource.FromObservable(...).ToStream()`. |
| `ResetableObservableStream` | Removed with `ToStreamSeekable`, its only user. |
| `ObservableMixin.Flatten<T>(this IObservable<IEnumerable<T>>)` | Removed: it is the byte-by-byte path. Nothing in this repository calls it, and its callers in the consumers all flatten bytes, in DotnetPackaging: `MsixPackager.cs:103`, `Compressor.cs:114`, `LinuxElfInspector.cs:21` and `:76`, and the test `CompressionTests.cs:16`. Their migration writes `Take`, `Rechunk` or `ReadAll`. |
| `ObservableMixin.Flatten<T>(this IObservable<IObservable<T>>)` | Not a byte helper, and nothing calls it, here or in a consumer: left to the audit of #160. |
| `ReactiveData.ToObservable(Func<Stream>, int)`, `ToObservable(this Stream, int)`, `ToObservableMemory(this Stream, int)` | Removed: `ByteSource.FromStreamFactory`, and `ToObservable()` for raw Rx. |
| `ObservableFactory.UsingAsync` (3) | Removed: `ByteSource.Using`. Its only user is `ByteSource`. |
| `PendingRelease` (internal) | Removed. `ObservableExtensions.EndWithFailure` (internal, behind the generic `ToResult` helpers) keeps its order, dispose and then emit, without the wait for a pending release, which only byte sources registered. |
| `ProgressDoMixin.ProgressDo(this IObservable<byte>, ...)` (2) | Removed: `Progress`. Nothing uses them, here or in a consumer. |
| `ObservableStream` | Not a helper of the carrier (a `Stream` that reports its position) and nothing uses it: left to the audit of #160. |

### The other packages

What the cut changed outside `Zafiro.DivineBytes` and `src/Zafiro/Reactive`,
beside the unused API that the audit of #160 lists
([list](https://github.com/SuperJMN/Zafiro/issues/160#issuecomment-7639608437)).

| Member | Fate |
|---|---|
| `Zafiro.UI.IContentOpener.Open(IObservable<byte>, string)` and `OperatingSystemContentOpener.Open` | Changed: `Open(IByteSource contents, string name)`. |
| `Zafiro.FileSystem.Mutable.IMutableFile.SetContents(IByteSource, IScheduler? scheduler = null, CancellationToken)` and its implementations in `Zafiro.FileSystem.Local` and `Zafiro.FileSystem.SeaweedFS` | Changed: `SetContents(IByteSource data, CancellationToken cancellationToken = default)`. No `WriteTo` takes a scheduler, so the parameter had nothing to act on. An implementer removes the parameter; a call that passes a scheduler removes the argument. |
| `Zafiro.FileSystem.Core.DataMixin.Bytes(this IByteSource)` (obsolete) | Removed: `ReadAll()`. No consumer uses it. |
| `Zafiro.FileSystem.Local.File.Bytes`, `File.Length` | Removed: never assigned and never read. The content is `GetContents()`. |
| The `PackageReference`s of `Zafiro` to `Microsoft.Reactive.Testing` and `System.IO.Pipelines` | Removed with their only users, `Zafiro.Testing` and `ObservableMixin.ToStream`. A consumer that used either package through `Zafiro` references it itself. |
| The packages `Zafiro.FileSystem.Dynamic` and `Zafiro.FileSystem.Sftp` | No longer published; their code is removed (#160). |

### The names of line 3 of the done condition of #176

Searched in this repository and in Zafiro.Avalonia, Dotnet.Dmg,
DotnetPackaging, DotnetDeployer, DotnetPackaging.Exe.Installer,
DotnetDeployer.Fleet, FIFOCalculator and Pokemon.

| Name | Used outside byte sources |
|---|---|
| `ReactiveData` | `src/Zafiro.FileSystem.Sftp/SftpFileSystem.cs:36` (`stream.ToObservable()`). That project is not in `Zafiro.sln`: it is neither built nor released. No consumer. |
| `ObservableFactory.UsingAsync` | No. |
| `this IObservable<byte[]>` | `ObservableMixin.ToStream`: `src/Zafiro.FileSystem.Sftp/SftpFileSystem.cs:44`, the same project. In the consumers, every `IObservable<byte[]>` is the `Bytes` of a byte source or is built for one. |
| `this IObservable<byte>` | `StreamMixin.WriteTo`: `src/Zafiro.UI/OperatingSystemContentOpener.cs:24`, behind `IContentOpener.Open(IObservable<byte> contents, string name)`, a public member of the published `Zafiro.UI`. No consumer names `IContentOpener`. |
| `.Flatten()` in `src/Zafiro.DivineBytes` | Only `ByteSourcePropertiesMixin.Array`, and that one is `EnumerableMixin.Flatten` of `Zafiro.Mixins`, which stays; `Array` leaves. |

So one built user stands outside byte sources, `OperatingSystemContentOpener`,
and one unbuilt, `SftpFileSystem`. Both belong to the older
`IObservable<byte>` API (`IContentOpener`, `IZafiroFileSystem`), which no
repository of the owner uses. The owner is asked on #176 whether line 3
stays as it is, and #185 moves or removes these two users (the
recommendation: `IContentOpener.Open` takes an `IByteSource`, and
`SftpFileSystem` goes to the audit of #160), or the line is amended to leave
their paths out. The tables above assume the line stays.

The owner decided that the line stays
([#176](https://github.com/SuperJMN/Zafiro/issues/176#issuecomment-7635230126)):
the cut changed `IContentOpener.Open` and removed `SftpFileSystem` with the
audit of #160.

Line 3 searches all of `src`, so #185 also rewrites
`src/Zafiro/README.md:114`, which names `ReactiveData.ToObservable(Stream)`.

### Calls that keep compiling and change meaning

Today a source is an `IObservable<byte[]>`, so Rx's operators apply to it.
After the cut some of those names are byte operators. Most Rx calls on a
source stop compiling (`Select`, `Buffer`, `Subscribe`, `Concat(other)`,
`Throttle(time)`), which is the signal a migration wants. These do not
always:

| Call on a source | Today (Rx) | After the cut |
|---|---|---|
| `Take(n)`, `Skip(n)` | `n` chunks | `n` bytes |
| `Count()` | the number of chunks, as an observable of `int` | the number of bytes, as a `Task<Result<long>>` |
| `Retry(n)` | subscribes again and emits the bytes from the start, a second time | reads again and goes on at the byte where it failed |
| `Finally(action)` | may run before the source is released | runs after the release |
| `Timeout(time)` | the same limit per chunk; the failure is an `OnError` | the failure is a failed `Result` at the terminal |
| `ByteSource.FromStreamFactory(open, length)`, `FromAsyncStreamFactory(open, length)`, with a length that is not the content's | believed: a wrong `Length` | a read fails |

The result of such a call is an observable today and a source after the
cut, so the chain compiles on both sides when it ends in a member that both
have: `ToStream()`, an awaited `WriteTo(stream)`, or an awaited `Sha256()`,
`Crc32()` or `Count()` whose value goes to a `var`. The compiler does not
find those: each consumer migration searches for them, for instance
`git grep -n -E "\.(Take|Skip|Count|Retry|Finally|Timeout)\("` over the
files that use `Zafiro.DivineBytes`, and #185 puts this table in its "Breaking
changes".

## 11. Cost model

Per chunk, on the default 64 KiB chunks:

| Stage | Allocations | Async steps |
|---|---|---|
| Source over a stream | one array of the chunk size | one `ReadAsync`; synchronous for a `MemoryStream` or a cached file |
| Source over memory | none: slices | none |
| Source over a writer (`FromWriter`) | one array per `Write`, of the size written | one hand-over per `Write`, after which the reader resumes on the thread pool. A writer that writes field by field yields chunks of a few bytes; `Rechunk` merges them |
| Operator that passes chunks on (`Take`, `Skip`, `Progress`, the pass-through values, `Finally`, `Timeout`, `Throttle`, `WithLength`, `Retry`) | none | one `MoveNextAsync` returning a `ValueTask<bool>`: a call and a step of the state machine when upstream completes synchronously |
| Operator that builds chunks (`Compressed`, `Rechunk`, `Encode`, `Decode`) | one array per chunk it yields; the buffer `Encode` (and so `Compressed`) writes into is allocated once per read | none of its own |
| Terminal (`WriteTo`, `Run`) | none | one `WriteAsync` |
| `ReadAll` | the result, once, sized from `Length` when known | none |

Every source adds the iterator that checks the token after each step (section
7): one more `MoveNextAsync` per chunk and one more enumerator per read, at
each stage.

Per read: one enumerator per stage, a linked `CancellationTokenSource`
in `Timeout`, and a thread in `FromWriter`. The writer starts on a thread of
its own because a synchronous `Write` blocks until the reader asks: on the
thread pool, 64 concurrent reads of a writer that makes 20 synchronous
writes took 22 s on 32 cores, each blocked write holding a thread the
readers needed (measured in the review of #178). What a writer does after
its first `await` runs on the pool, where a synchronous write still holds a
thread.

A chain avoids a per-stage cost through `ValueTask` (a stage schedules
nothing unless the source really waits), slices instead of copies, and
pooled buffers inside stages. Fusion stays in reserve: the library's own
stages can lend chunks to each other and copy only where one crosses the
public `Chunks`; it changes no signature and is built only if the
benchmarks of #213 ask for it. The scenario expected nearest to the 10%
budget of line 10 of #176 is `Concat` of 1000 sources of 4 KiB, where the
fixed cost per read is all there is; the answer there is a hand-written
enumerator for memory-backed sources.

## 12. Departures from the references

| Reference | Departure | Why |
|---|---|---|
| fs2, ZIO Streams | Errors are not in the type of the stream: a read throws inside the carrier and the terminals return `Result`. | C# has no effect type to carry them; `Result` at the terminals is this repository's idiom. What crosses is a `ByteSourceException` that holds the error (section 7). |
| Akka Streams | No graph and no materializer. A side value is an `out Task<Result<T>>` (`Tee`) or the result of a sink. | A source is a value that is read directly; materialization would add a second step to every pipeline. |
| `IAsyncEnumerable<T>` | `Chunks` is a property, and the token arrives through `GetAsyncEnumerator`. | A property keeps a decorator to one line; the token mechanism is the standard one. |
| `System.IO.Pipelines`, `Stream.CopyToAsync` | No buffer is lent across `Chunks`. | Clause 5: a consumer may keep a chunk (section 2). |
| Rx | `FromObservable` queues without a limit. | An observable cannot be slowed without blocking its thread (section 6). |

## 13. Who implements what

| Part | Issue |
|---|---|
| `Chunks` on `IByteSource`, the two adapters, the base class, `InternalsVisibleTo`, the factories of section 3 except `Concat`, `FromObservable` and `FromLines`, `WithLength`. The HTTP source is among them, as the internal `Zafiro.DivineBytes.Pull.ByteSource.FromUri(Uri, HttpClient)` | #178 |
| `Pipe` (`Then`, `Identity`, `Create`, `Encode`), `Sink<T>`, `Sink.Fold`, `Zip`, `FromReader`, `Through`, `Into`, `Run`, `Tee` | #196 |
| `Concat`, `Append`, `Take`, `Skip`, `Rechunk`, `Finally`, `Timeout`, `Retry` and their pipes | #179 |
| `Compressed`, `Sha256`, `Crc32`, `Count`, `Progress`, the compression pipes, `Sink.Sha256`, `Sink.Crc32`, `Sink.Count` | #180 |
| `WriteTo`, `ReadAll`, `ReadAllText`, `ToStream`, `Sink.To`, `Sink.ToFile`, `Sink.ToArray` | #181 |
| `ToObservable`, `ByteSource.FromObservable` (public over the adapter of #178) | #182 |
| `Throttle`, `Broadcast` | #197 |
| `Lines`, `ByteSource.FromLines` | #198 |
| The public forward `ByteSource.FromUri` over the HTTP source of #178, and the fate of the old URI entry points | #148 |
| `Chunks` in the solution's implementers; the other packages off `.Bytes` | #184 |
| The move out of `Zafiro.DivineBytes.Pull`, the removals of section 10 | #185 |
