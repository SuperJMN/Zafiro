using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Reactive;
using System.Text;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes.Pull.Tests;

/// <summary>
/// The contract of <see cref="IByteSource"/> on the pull carrier, <see cref="IByteSource.Chunks"/>, checked for
/// each pull factory and operator. A later factory or operator adds a case to <see cref="AllFactories"/>.
/// </summary>
public class ByteSourceContractTests
{
    private const string DefaultText = "The quick brown fox jumps over the lazy dog";

    /// <summary>Lines of 7 characters, so that each line with its terminator is one chunk of <see cref="Probe.ChunkSize"/> bytes.</summary>
    private const string LinesText = "line 01\nline 02\nline 03\nline 04\nline 05\n";
    private static readonly Uri Address = new("http://example.com/content");
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    public static TheoryData<Factory> Factories => new(AllFactories);

    public static TheoryData<Factory> FactoriesOverAResource => new(AllFactories.Where(factory => factory.OpensPerRead > 0));

    public static TheoryData<Factory> FactoriesThatReleaseAStoppedRead => new(AllFactories.Where(factory => factory.OpensPerRead > 0 && factory.ReleasesAStoppedRead));

    public static TheoryData<Factory> FactoriesWithALength => new(AllFactories.Where(factory => factory.KnowsItsLength));

    public static TheoryData<Factory> FactoriesThatOpenInATask => new(AllFactories.Where(factory => factory.OpensInATask));

    public static TheoryData<FailingSource> SourcesThatFail => new(AllSourcesThatFail);

    public static TheoryData<StatedLength, int> StatedLengthsOneByteOff
    {
        get
        {
            var data = new TheoryData<StatedLength, int>();
            foreach (var stated in AllStatedLengths)
            {
                data.Add(stated, -1);
                data.Add(stated, 1);
            }

            return data;
        }
    }

    private static Factory[] AllFactories =>
    [
        new("Empty", 0, true, _ => ByteSource.Empty, Text: ""),
        new("FromBytes", 0, true, probe => ByteSource.FromBytes(probe.Content)),
        new("FromBytes of a memory", 0, true, probe => ByteSource.FromBytes(probe.Content.AsMemory())),
        new("FromString", 0, true, probe => ByteSource.FromString(probe.Text)),
        new("FromStreamFactory", 1, false, probe => ByteSource.FromStreamFactory(probe.OpenStream, chunkSize: Probe.ChunkSize)),
        new("FromStreamFactory with a length", 1, true, probe => ByteSource.FromStreamFactory(probe.OpenStream, probe.Content.LongLength, Probe.ChunkSize)),
        new("FromAsyncStreamFactory", 1, false, probe => ByteSource.FromAsyncStreamFactory(probe.OpenStreamAsync, chunkSize: Probe.ChunkSize), OpensInATask: true),
        new("FromAsyncStreamFactory with a length", 1, true, probe => ByteSource.FromAsyncStreamFactory(probe.OpenStreamAsync, probe.Content.LongLength, Probe.ChunkSize), OpensInATask: true),
        new("FromUri", 1, false, probe => DivineBytes.ByteSource.FromUri(Address, new HttpClient(new Server(probe))), OpensInATask: true),
        new("FromUri of a string", 1, false, probe => DivineBytes.ByteSource.FromUri(Address.ToString(), new HttpClient(new Server(probe))).Value, OpensInATask: true),
        new("FromWriter", 1, false, probe => ByteSource.FromWriter(probe.Write), OpensInATask: true),
        new("FromWriter with synchronous writes", 1, false, probe => ByteSource.FromWriter(probe.WriteSynchronously), OpensInATask: true),
        new("FromWriter with a length", 1, true, probe => ByteSource.FromWriter(probe.Write, probe.Content.LongLength), OpensInATask: true),
        new("Defer", 1, false, probe => ByteSource.Defer(_ => Task.FromResult(Result.Success(StreamSource(probe))))),
        new("Defer with a length", 1, true, probe => ByteSource.Defer(_ => Task.FromResult(Result.Success(StreamSource(probe))), probe.Content.LongLength)),
        new("Using", 1, false, probe => ByteSource.Using(probe.OpenLeaseAsync, lease => lease.Content), OpensInATask: true),
        new("Using with a length", 1, true, probe => ByteSource.Using(probe.OpenLeaseAsync, lease => lease.Content, probe.Content.LongLength), OpensInATask: true),
        new("Using over a Defer", 1, false, probe => ByteSource.Using(
            probe.OpenLeaseAsync,
            lease => ByteSource.Defer(_ => Task.FromResult(Result.Success(lease.Content)))), OpensInATask: true),
        new("FromChunks", 1, false, probe => ByteSource.FromChunks(probe.ReadChunks), OpensInATask: true),
        new("FromChunks with a length", 1, true, probe => ByteSource.FromChunks(probe.ReadChunks, probe.Content.LongLength), OpensInATask: true),
        new("WithLength", 1, true, probe => StreamSource(probe).WithLength(probe.Content.LongLength)),
        new("Through the identity", 1, false, probe => StreamSource(probe).Through(Pipe.Identity)),
        new("Through an encoder", 1, false, probe => StreamSource(probe).Through(Pipe.Encode(destination => destination))),
        new("Through a pipe then another", 1, false, probe => StreamSource(probe).Through(Pipe.Encode(destination => destination).Then(Pipe.Identity))),
        new("Tee into a sink of chunks", 1, false, probe => StreamSource(probe).Tee(Pipelines.Collect, out _)),
        new("Tee into a sink that reads", 1, false, probe => StreamSource(probe).Tee(Pipelines.Reader, out _)),
        new("Tee into a pipe into a sink", 1, false, probe => StreamSource(probe).Tee(Pipelines.Upper.Into(Pipelines.Collect), out _)),
        new("Tee with a length", 1, true, probe => ByteSource.FromStreamFactory(probe.OpenStream, probe.Content.LongLength, Probe.ChunkSize).Tee(Pipelines.Collect, out _)),
        new("Concat", 2, false, probe => ByteSource.Concat(PartSource(probe, ..12), PartSource(probe, 12..))),
        new("Concat with lengths", 2, true, probe => ByteSource.Concat(PartSource(probe, ..12, 12), PartSource(probe, 12.., probe.Content.LongLength - 12))),
        new("Append", 2, false, probe => PartSource(probe, ..12).Append(PartSource(probe, 12..))),
        new("Append with lengths", 2, true, probe => PartSource(probe, ..12, 12).Append(PartSource(probe, 12.., probe.Content.LongLength - 12))),
        new("Take", 1, false, probe => StreamSource(probe).Append(ByteSource.FromString(" and more")).Take(probe.Content.LongLength)),
        new("Take with a length", 1, true, probe => LengthSource(probe).Append(ByteSource.FromString(" and more")).Take(probe.Content.LongLength)),
        new("Skip", 1, false, probe => ByteSource.FromString("ahead").Append(StreamSource(probe)).Skip(5)),
        new("Skip with a length", 1, true, probe => ByteSource.FromString("ahead").Append(LengthSource(probe)).Skip(5)),
        new("Rechunk", 1, false, probe => ByteSource.FromStreamFactory(probe.OpenStream, chunkSize: 3).Rechunk(Probe.ChunkSize)),
        new("Rechunk with a length", 1, true, probe => ByteSource.FromStreamFactory(probe.OpenStream, probe.Content.LongLength, 3).Rechunk(Probe.ChunkSize)),
        new("Finally", 1, false, probe => StreamSource(probe).Finally(() => { })),
        new("Finally of a task", 1, false, probe => StreamSource(probe).Finally(() => ValueTask.CompletedTask)),
        new("Finally with a length", 1, true, probe => LengthSource(probe).Finally(() => { })),
        new("Timeout", 1, false, probe => StreamSource(probe).Timeout(Guard)),
        new("Timeout with a length", 1, true, probe => LengthSource(probe).Timeout(Guard)),
        new("Throttle", 1, false, probe => StreamSource(probe).Throttle(1, new InstantTime())),
        new("Throttle with a length", 1, true, probe => LengthSource(probe).Throttle(1, new InstantTime())),
        new("Retry", 1, false, probe => StreamSource(probe).Retry(2), OpensOfAFailingRead: 3),
        new("Retry with a length", 1, true, probe => LengthSource(probe).Retry(2), OpensOfAFailingRead: 3),
        new("Through the pipes of the operators", 1, false, probe => StreamSource(probe).Through(
            Pipe.Skip(0).Then(Pipe.Take(long.MaxValue)).Then(Pipe.Rechunk(Probe.ChunkSize)).Then(Pipe.Timeout(Guard)).Then(Pipe.Throttle(long.MaxValue)))),
        new("Compressed, then decoded", 1, false, probe => StreamSource(probe).Compressed().Through(
            Pipe.Decode(input => new DeflateStream(input, CompressionMode.Decompress), Probe.ChunkSize))),
        new("Through GZip, then decoded", 1, false, probe => StreamSource(probe).Through(
            Pipe.GZip().Then(Pipe.Decode(input => new GZipStream(input, CompressionMode.Decompress), Probe.ChunkSize)))),
        new("Sha256 passing through", 1, false, probe => StreamSource(probe).Sha256(out _)),
        new("Crc32 passing through", 1, false, probe => StreamSource(probe).Crc32(out _)),
        new("Count passing through", 1, false, probe => StreamSource(probe).Count(out _)),
        new("Count passing through with a length", 1, true, probe => LengthSource(probe).Count(out _)),
        new("Progress", 1, false, probe => StreamSource(probe).Progress(Observer.Create<long>(_ => { }))),
        new("Progress to an observable", 1, false, probe => StreamSource(probe).Progress(out _)),
        new("Progress with a length", 1, true, probe => LengthSource(probe).Progress(out _)),
        new("FromObservable of ToObservable", 1, false, probe => RoundTrip(StreamSource(probe)), ReleasesAStoppedRead: false),
        new("FromObservable of ToObservable with a length", 1, true, probe => RoundTrip(LengthSource(probe)), ReleasesAStoppedRead: false),
        new("FromLines of Lines", 1, false, probe => DivineBytes.ByteSource.FromLines(StreamSource(probe).Lines()), Text: LinesText),
    ];

    private static FailingSource[] AllSourcesThatFail =>
    [
        new("Failed", 0, _ => ByteSource.Failed(Probe.Failure)),
        new("Defer of a failed result", 0, _ => ByteSource.Defer(_ => Task.FromResult(Result.Failure<IByteSource>(Probe.Failure)))),
        new("Defer whose factory throws", 0, _ => ByteSource.Defer(_ => throw new IOException(Probe.Failure))),
        new("Using whose acquisition fails", 0, _ => ByteSource.Using(
            _ => Task.FromResult(Result.Failure<Probe.Lease>(Probe.Failure)),
            lease => lease.Content)),
        new("Using whose acquisition throws", 0, _ => ByteSource.Using<Probe.Lease>(
            _ => throw new IOException(Probe.Failure),
            lease => lease.Content)),
        new("Using whose use throws", 1, probe => ByteSource.Using(
            probe.OpenLeaseAsync,
            _ => throw new IOException(Probe.Failure))),
        new("Using over a Defer of a failed result", 1, probe => ByteSource.Using(
            probe.OpenLeaseAsync,
            _ => ByteSource.Defer(_ => Task.FromResult(Result.Failure<IByteSource>(Probe.Failure))))),
        new("Using over a Defer whose factory throws", 1, probe => ByteSource.Using(
            probe.OpenLeaseAsync,
            _ => ByteSource.Defer(_ => throw new IOException(Probe.Failure)))),
        new("FromWriter whose writer returns a failure", 0, _ => ByteSource.FromWriter(async (destination, cancellationToken) =>
        {
            await destination.WriteAsync(new byte[] { 1 }, cancellationToken);
            return Result.Failure(Probe.Failure);
        })),
        new("FromWriter whose writer throws", 0, _ => ByteSource.FromWriter(async (destination, cancellationToken) =>
        {
            await destination.WriteAsync(new byte[] { 1 }, cancellationToken);
            throw new IOException(Probe.Failure);
        })),
        new("Through an encoder that cannot be created", 0, probe => StreamSource(probe).Through(Pipe.Encode(_ => throw new IOException(Probe.Failure)))),
        new("Through an encoder that fails", 1, probe => StreamSource(probe).Through(Pipe.Encode(_ => new FailingEncoder()))),
        new("Tee into a sink that fails", 1, probe => StreamSource(probe).Tee(Sink.Fold<int>(() => 0, (_, _) => throw new IOException(Probe.Failure)), out _)),
        new("Tee into a sink that reads and fails", 1, probe => StreamSource(probe).Tee(Sink.FromReader<int>((_, _) => Task.FromResult(Result.Failure<int>(Probe.Failure))), out _)),
        new("Concat with a part that fails", 1, probe => ByteSource.Concat(StreamSource(probe), ByteSource.Failed(Probe.Failure))),
        new("Append of a source that fails", 1, probe => StreamSource(probe).Append(ByteSource.Failed(Probe.Failure))),
        new("Take of a source that fails", 0, _ => ByteSource.Failed(Probe.Failure).Take(4)),
        new("Skip of a source that fails", 0, _ => ByteSource.Failed(Probe.Failure).Skip(4)),
        new("Rechunk of a source that fails", 0, _ => ByteSource.Failed(Probe.Failure).Rechunk(4)),
        new("Finally whose action throws", 1, probe => StreamSource(probe).Finally(new Action(() => throw new IOException(Probe.Failure)))),
        new("Timeout of a source that fails", 0, _ => ByteSource.Failed(Probe.Failure).Timeout(Guard)),
        new("Throttle of a source that fails", 0, _ => ByteSource.Failed(Probe.Failure).Throttle(1, new InstantTime())),
        new("Retry of a source that fails", 0, _ => ByteSource.Failed(Probe.Failure).Retry(2)),
        new("Compressed of a source that fails", 0, _ => ByteSource.Failed(Probe.Failure).Compressed()),
        new("Through a decoder of a source that fails", 0, _ => ByteSource.Failed(Probe.Failure).Through(Pipe.Inflate())),
        new("Through a decoder that cannot be created", 0, probe => StreamSource(probe).Through(Pipe.Decode(_ => throw new IOException(Probe.Failure)))),
        new("Through a decoder that fails", 1, probe => StreamSource(probe).Through(Pipe.Decode(input => new FailingDecoder(input)))),
        new("Sha256 passing through a source that fails", 0, probe => ByteSource.Failed(Probe.Failure).Sha256(out _)),
        new("Crc32 passing through a source that fails", 0, probe => ByteSource.Failed(Probe.Failure).Crc32(out _)),
        new("Count passing through a source that fails", 0, probe => ByteSource.Failed(Probe.Failure).Count(out _)),
        new("Progress of a source that fails", 0, probe => ByteSource.Failed(Probe.Failure).Progress(out _)),
        new("Progress whose observer throws", 1, probe => StreamSource(probe).Progress(Observer.Create<long>(_ => throw new IOException(Probe.Failure)))),
        new("FromObservable of an observable that fails", 0, _ => DivineBytes.ByteSource.FromObservable(global::System.Reactive.Linq.Observable.Throw<ReadOnlyMemory<byte>>(new IOException(Probe.Failure)))),
        new("FromObservable of ToObservable of a source that fails", 1, probe => RoundTrip(StreamSource(probe).Append(ByteSource.Failed(Probe.Failure)))),
        new("FromLines of Lines of a source that fails", 1, probe => DivineBytes.ByteSource.FromLines(StreamSource(probe).Append(ByteSource.Failed(Probe.Failure)).Lines())),
    ];

    private static StatedLength[] AllStatedLengths =>
    [
        new("FromStreamFactory", (probe, length) => ByteSource.FromStreamFactory(probe.OpenStream, length, Probe.ChunkSize)),
        new("FromAsyncStreamFactory", (probe, length) => ByteSource.FromAsyncStreamFactory(probe.OpenStreamAsync, length, Probe.ChunkSize)),
        new("FromWriter", (probe, length) => ByteSource.FromWriter(probe.Write, length)),
        new("Defer", (probe, length) => ByteSource.Defer(_ => Task.FromResult(Result.Success(StreamSource(probe))), length)),
        new("Using", (probe, length) => ByteSource.Using(probe.OpenLeaseAsync, lease => lease.Content, length)),
        new("FromChunks", (probe, length) => ByteSource.FromChunks(probe.ReadChunks, length)),
        new("FromObservable", (probe, length) => DivineBytes.ByteSource.FromObservable(
            global::System.Reactive.Linq.Observable.Using(
                () => (MemoryStream)probe.OpenStream(),
                stream => global::System.Reactive.Linq.Observable.Return<ReadOnlyMemory<byte>>(stream.ToArray())),
            length)),
    ];

    [Theory]
    [MemberData(nameof(FactoriesOverAResource))]
    public void Creating_a_source_opens_nothing(Factory factory)
    {
        var probe = factory.NewProbe();

        factory.Create(probe);

        Assert.Equal(0, probe.Opened);
    }

    [Theory]
    [MemberData(nameof(FactoriesOverAResource))]
    public async Task Asking_for_an_enumerator_opens_nothing(Factory factory)
    {
        var probe = factory.NewProbe();
        var source = factory.Create(probe);

        await source.Chunks.GetAsyncEnumerator().DisposeAsync().AsTask().WaitAsync(Guard);

        Assert.Equal(0, probe.Opened);
    }

    [Theory]
    [MemberData(nameof(Factories))]
    public async Task Two_reads_in_sequence_return_the_same_bytes(Factory factory)
    {
        var probe = factory.NewProbe();
        var source = factory.Create(probe);

        var first = await Reads.All(source);
        var second = await Reads.All(source);

        Assert.Equal(probe.Content, first);
        Assert.Equal(probe.Content, second);
        Assert.Equal(2 * factory.OpensPerRead, probe.Opened);
    }

    [Theory]
    [MemberData(nameof(Factories))]
    public async Task Reads_that_overlap_return_the_same_bytes(Factory factory)
    {
        var probe = factory.NewProbe();
        var source = factory.Create(probe);
        var first = new List<ReadOnlyMemory<byte>>();
        var second = new List<ReadOnlyMemory<byte>>();

        await using (var one = source.Chunks.GetAsyncEnumerator())
        await using (var other = source.Chunks.GetAsyncEnumerator())
        {
            while (await one.MoveNextAsync().AsTask().WaitAsync(Guard))
            {
                first.Add(one.Current);
                Assert.True(await other.MoveNextAsync().AsTask().WaitAsync(Guard));
                second.Add(other.Current);
            }

            Assert.False(await other.MoveNextAsync().AsTask().WaitAsync(Guard));
        }

        Assert.Equal(probe.Content, Reads.Bytes(first));
        Assert.Equal(probe.Content, Reads.Bytes(second));
    }

    [Theory]
    [MemberData(nameof(Factories))]
    public async Task A_read_yields_no_empty_chunk(Factory factory)
    {
        var source = factory.Create(factory.NewProbe());

        var chunks = await Reads.Chunks(source);

        Assert.DoesNotContain(chunks, chunk => chunk.IsEmpty);
    }

    [Theory]
    [MemberData(nameof(Factories))]
    public async Task The_chunks_of_a_read_stay_as_they_were_yielded(Factory factory)
    {
        var probe = factory.NewProbe();
        var source = factory.Create(probe);

        var kept = await Reads.Chunks(source);
        await Reads.All(source);

        Assert.Equal(probe.Content, Reads.Bytes(kept));
    }

    [Theory]
    [MemberData(nameof(FactoriesWithALength))]
    public async Task Length_is_the_number_of_bytes_read(Factory factory)
    {
        var source = factory.Create(factory.NewProbe());

        var read = await Reads.All(source);

        Assert.Equal(read.LongLength, source.Length.Value);
    }

    [Theory]
    [MemberData(nameof(Factories))]
    public void Length_is_known_only_when_the_factory_is_given_it_or_holds_the_content(Factory factory)
    {
        var source = factory.Create(factory.NewProbe());

        Assert.Equal(factory.KnowsItsLength, source.Length.HasValue);
    }

    [Theory]
    [MemberData(nameof(FactoriesOverAResource))]
    public async Task What_a_complete_read_opened_is_released_when_its_await_returns(Factory factory)
    {
        var probe = factory.NewProbe();
        var source = factory.Create(probe);

        await Reads.All(source);

        Assert.Equal(factory.OpensPerRead, probe.Opened);
        Assert.Equal(factory.OpensPerRead, probe.Released);
    }

    [Theory]
    [MemberData(nameof(FactoriesOverAResource))]
    public async Task What_a_read_that_fails_opened_is_released_when_its_await_returns(Factory factory)
    {
        var probe = factory.NewProbe(failsAfterTheFirstChunk: true);
        var source = factory.Create(probe);

        var failure = await Reads.Failure(source);

        Assert.Contains(Probe.Failure, failure?.Message);
        Assert.Equal(factory.OpensOfAFailingRead, probe.Opened);
        Assert.Equal(factory.OpensOfAFailingRead, probe.Released);
    }

    [Theory]
    [MemberData(nameof(FactoriesThatReleaseAStoppedRead))]
    public async Task What_a_read_that_stops_early_opened_is_released_when_its_await_returns(Factory factory)
    {
        var probe = factory.NewProbe();
        var source = factory.Create(probe);

        var firstChunk = await Reads.FirstChunk(source);

        Assert.Equal(probe.Content[..Probe.ChunkSize], firstChunk);
        Assert.Equal(1, probe.Opened);
        Assert.Equal(1, probe.Released);
    }

    [Theory]
    [MemberData(nameof(FactoriesThatReleaseAStoppedRead))]
    public async Task What_a_read_cancelled_between_chunks_opened_is_released_when_its_await_returns(Factory factory)
    {
        var probe = factory.NewProbe();
        var source = factory.Create(probe);
        using var cancellation = new CancellationTokenSource();

        await using (var read = source.Chunks.GetAsyncEnumerator(cancellation.Token))
        {
            Assert.True(await read.MoveNextAsync().AsTask().WaitAsync(Guard));
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read.MoveNextAsync().AsTask().WaitAsync(Guard));
        }

        Assert.Equal(1, probe.Opened);
        Assert.Equal(1, probe.Released);
    }

    [Theory]
    [MemberData(nameof(FactoriesThatOpenInATask))]
    public async Task What_a_read_cancelled_while_the_factory_opens_then_opens_is_released_unread_when_its_await_returns(Factory factory)
    {
        var probe = factory.NewProbe(opensWhenLetOpen: true);
        var source = factory.Create(probe);
        using var cancellation = new CancellationTokenSource();

        var read = Reads.Failure(source, cancellation.Token);
        cancellation.Cancel();
        probe.LetOpen();
        var failure = await read;

        Assert.IsAssignableFrom<OperationCanceledException>(failure);
        Assert.Equal(1, probe.Opened);
        Assert.Equal(1, probe.Released);
        Assert.Equal(0, probe.Reads);
    }

    [Theory]
    [MemberData(nameof(SourcesThatFail))]
    public async Task A_source_that_fails_fails_every_read_with_its_error_and_releases_what_the_read_opened(FailingSource failing)
    {
        var probe = new Probe(DefaultText);
        var source = failing.Create(probe);

        var first = await Reads.Failure(source);
        var second = await Reads.Failure(source);

        Assert.Equal(Probe.Failure, first?.Message);
        Assert.Equal(Probe.Failure, second?.Message);
        Assert.Equal(2 * failing.OpensPerRead, probe.Opened);
        Assert.Equal(2 * failing.OpensPerRead, probe.Released);
    }

    [Theory]
    [MemberData(nameof(SourcesThatFail))]
    public void A_source_that_fails_has_no_length(FailingSource failing)
    {
        var source = failing.Create(new Probe(DefaultText));

        Assert.False(source.Length.HasValue);
    }

    [Theory]
    [MemberData(nameof(StatedLengthsOneByteOff))]
    public async Task A_read_whose_bytes_differ_from_the_stated_length_fails_at_the_terminal_and_releases_what_it_opened(StatedLength factory, int offset)
    {
        var probe = new Probe(DefaultText);
        var length = probe.Content.LongLength + offset;

        var result = await factory.Create(probe, length).ReadAll().WaitAsync(Guard);

        Assert.Contains($"{length}", result.Error);
        Assert.Equal(1, probe.Opened);
        Assert.Equal(1, probe.Released);
    }

    [Fact]
    public async Task FromUri_fails_the_read_when_the_request_fails_naming_the_uri()
    {
        var source = DivineBytes.ByteSource.FromUri(Address, new HttpClient(new Answer(HttpStatusCode.NotFound)));

        var failure = await Reads.Failure(source);

        Assert.Contains(Address.ToString(), failure?.Message);
    }

    [Theory]
    [InlineData("ftp://example.com/content")]
    [InlineData("file:///tmp/content")]
    [InlineData("/content")]
    public async Task FromUri_fails_the_read_of_a_uri_that_is_not_http_without_a_request(string uri)
    {
        var server = new Answer(HttpStatusCode.OK);
        var source = DivineBytes.ByteSource.FromUri(new Uri(uri, UriKind.RelativeOrAbsolute), new HttpClient(server));

        var failure = await Reads.Failure(source);

        Assert.Contains("Unsupported URI", failure?.Message);
        Assert.Equal(0, server.Requests);
    }

    [Fact]
    public async Task FromUri_of_a_string_with_another_scheme_fails_the_read_without_a_request()
    {
        var server = new Answer(HttpStatusCode.OK);
        var source = DivineBytes.ByteSource.FromUri("ftp://example.com/content", new HttpClient(server));

        var read = await source.Value.ReadAll().WaitAsync(Guard);

        Assert.Contains("Unsupported URI scheme", read.Error);
        Assert.Equal(0, server.Requests);
    }

    [Theory]
    [InlineData("not a uri")]
    [InlineData("relative/content")]
    [InlineData("")]
    public void FromUri_of_a_string_that_is_not_an_absolute_uri_is_a_failure_without_a_request(string uri)
    {
        var server = new Answer(HttpStatusCode.OK);

        var source = DivineBytes.ByteSource.FromUri(uri, new HttpClient(server));

        Assert.Contains("Invalid URI", source.Error);
        Assert.Equal(0, server.Requests);
    }

    private static IByteSource StreamSource(Probe probe) => ByteSource.FromStreamFactory(probe.OpenStream, chunkSize: Probe.ChunkSize);

    private static IByteSource LengthSource(Probe probe) => ByteSource.FromStreamFactory(probe.OpenStream, probe.Content.LongLength, Probe.ChunkSize);

    /// <summary>A source read through Rx and back, through the public <c>FromObservable</c>.</summary>
    private static IByteSource RoundTrip(IByteSource source) => DivineBytes.ByteSource.FromObservable(source.ToObservable(), source.Length);

    private static IByteSource PartSource(Probe probe, Range range, Maybe<long> length = default) => ByteSource.FromStreamFactory(() => probe.OpenStream(range), length, Probe.ChunkSize);

    /// <summary>
    /// A pull factory, the resources one read of its source opens, whether its source has a
    /// <see cref="IByteSource.Length"/>, whether it opens them in a task, which waits until the probe lets it
    /// open, the text its source yields, and the resources one read opens when the content fails after its first
    /// chunk every time it is read, and whether a read that stops before its end has released what it opened when
    /// its await returns: a source read through Rx releases it later, since disposing a subscription does not wait.
    /// </summary>
    public sealed record Factory(string Name, int OpensPerRead, bool KnowsItsLength, Func<Probe, IByteSource> Create, bool OpensInATask = false, string Text = DefaultText, int OpensOfAFailingRead = 1, bool ReleasesAStoppedRead = true)
    {
        public Probe NewProbe(bool failsAfterTheFirstChunk = false, bool opensWhenLetOpen = false) => new(Text, failsAfterTheFirstChunk, opensWhenLetOpen);

        public override string ToString() => Name;
    }

    /// <summary>A source whose every read fails with <see cref="Probe.Failure"/>, and the resources one read opens.</summary>
    public sealed record FailingSource(string Name, int OpensPerRead, Func<Probe, IByteSource> Create)
    {
        public override string ToString() => Name;
    }

    /// <summary>A pull factory given a length, which opens one resource per read.</summary>
    public sealed record StatedLength(string Name, Func<Probe, long, IByteSource> Create)
    {
        public override string ToString() => Name;
    }

    /// <summary>
    /// An HTTP server that answers every request with the content of the probe, once the probe lets it open,
    /// whatever the token of the request says.
    /// </summary>
    private sealed class Server(Probe probe) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(await probe.OpenPacketsAsync()) };
        }
    }

    /// <summary>An encoder whose every write fails with <see cref="Probe.Failure"/>.</summary>
    private sealed class FailingEncoder : MemoryStream
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            return ValueTask.FromException(new IOException(Probe.Failure));
        }
    }

    /// <summary>A decoder that reads its input once and then fails with <see cref="Probe.Failure"/>.</summary>
    private sealed class FailingDecoder(Stream input) : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await input.ReadAsync(buffer, cancellationToken);
            throw new IOException(Probe.Failure);
        }
    }

    /// <summary>An HTTP server that answers every request with a status and no content, and counts them.</summary>
    private sealed class Answer(HttpStatusCode status) : HttpMessageHandler
    {
        private int requests;

        public int Requests => Volatile.Read(ref requests);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref requests);
            return Task.FromResult(new HttpResponseMessage(status));
        }
    }
}
