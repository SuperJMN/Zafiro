using System.Net;
using System.Net.Http;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using System.Text;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes.Tests;

/// <summary>
/// The contract of <see cref="IByteSource"/>, checked for each factory of <see cref="ByteSource"/> that meets it.
/// </summary>
public class ByteSourceContractTests
{
    private const string Text = "The quick brown fox jumps over the lazy dog";
    private const int ChunkSize = 8;
    private const int Half = 20;
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    public static TheoryData<Factory> Factories => new(AllFactories);

    public static TheoryData<Factory> FactoriesOverAResource => new(AllFactories.Where(factory => factory.OpensPerRead > 0));

    public static TheoryData<Factory> FactoriesWithALength => new(AllFactories.Where(factory => factory.KnowsItsLength));

    private static Factory[] AllFactories =>
    [
        new("FromBytes", 0, true, probe => ByteSource.FromBytes(probe.Content, ChunkSize)),
        new("FromString", 0, true, probe => ByteSource.FromString(probe.Text, Encoding.UTF8, ChunkSize)),
        new("FromStreamFactory", 1, false, probe => ByteSource.FromStreamFactory(() => probe.OpenStream(), ChunkSize)),
        new("FromStreamFactory with a length", 1, true, probe => ByteSource.FromStreamFactory(() => probe.OpenStream(), Maybe.From(probe.Content.LongLength), ChunkSize)),
        new("FromAsyncStreamFactory", 1, false, probe => ByteSource.FromAsyncStreamFactory(probe.OpenStreamAsync, ChunkSize), OpensInATask: true),
        new("FromAsyncStreamFactory with a length", 1, true, probe => ByteSource.FromAsyncStreamFactory(probe.OpenStreamAsync, Maybe.From(probe.Content.LongLength), ChunkSize), OpensInATask: true),
        new("Concat of sources in memory", 0, true, probe => ByteSource.Concat(
            ByteSource.FromBytes(probe.Content[..Half], ChunkSize),
            ByteSource.FromString(probe.Text[Half..], Encoding.UTF8, ChunkSize))),
        new("Concat of sources over streams", 2, true, probe => ByteSource.Concat(
            ByteSource.FromStreamFactory(() => probe.OpenStream(..Half), Maybe.From((long)Half), ChunkSize),
            ByteSource.FromStreamFactory(() => probe.OpenStream(Half..), Maybe.From((long)probe.Content.Length - Half), ChunkSize))),
        new("FromDisposableAsync", 1, false, probe => ByteSource.FromDisposableAsync(
            probe.OpenLeaseAsync,
            lease => lease.Content), OpensInATask: true),
        new("FromDisposableAsync with a transform", 1, false, probe => ByteSource.FromDisposableAsync(
            probe.OpenLeaseAsync,
            lease => Result.Success(lease.Content)), OpensInATask: true),
        new("FromDisposableAsync with an asynchronous transform", 1, false, probe => ByteSource.FromDisposableAsync(
            probe.OpenLeaseAsync,
            lease => Task.FromResult(Result.Success(lease.Content))), OpensInATask: true),
        new("FromDisposableAsync with a length", 1, true, probe => ByteSource.FromDisposableAsync(
            probe.OpenLeaseAsync,
            lease => lease.Content,
            Maybe.From(probe.Content.LongLength)), OpensInATask: true),
#pragma warning disable CS0618 // The obsolete URI entry points keep working until they are removed
        new("HttpUriContentProvider", 1, false, probe => new HttpUriContentProvider(new HttpClient(new Server(probe)))
            .GetByteSourceAsync(new Uri("http://example.com/content")).GetAwaiter().GetResult().Value, OpensInATask: true),
#pragma warning restore CS0618
    ];

    public static TheoryData<Factory> FactoriesThatOpenInATask => new(AllFactories.Where(factory => factory.OpensInATask));

    [Theory]
    [MemberData(nameof(FactoriesOverAResource))]
    public void Creating_a_source_opens_nothing(Factory factory)
    {
        var probe = new Probe(Text);

        factory.Create(probe);

        Assert.Equal(0, probe.Opened);
    }

    [Theory]
    [MemberData(nameof(Factories))]
    public async Task Two_reads_in_sequence_return_the_same_bytes(Factory factory)
    {
        var probe = new Probe(Text);
        var source = factory.Create(probe);

        var first = await source.ReadAll().WaitAsync(Guard);
        var second = await source.ReadAll().WaitAsync(Guard);

        Assert.Equal(probe.Content, first.Value);
        Assert.Equal(probe.Content, second.Value);
        Assert.Equal(2 * factory.OpensPerRead, probe.Opened);
    }

    [Theory]
    [MemberData(nameof(Factories))]
    public async Task Reads_that_overlap_return_the_same_bytes(Factory factory)
    {
        var probe = new Probe(Text);
        var source = factory.Create(probe);
        var readsStartedDuringTheOuterRead = new List<Task<Result<byte[]>>>();
        var outerRead = ByteSource.FromByteObservable(source.Bytes.Do(_ => readsStartedDuringTheOuterRead.Add(source.ReadAll())));

        var outer = await outerRead.ReadAll().WaitAsync(Guard);
        var inner = await Task.WhenAll(readsStartedDuringTheOuterRead).WaitAsync(Guard);

        Assert.Equal(probe.Content, outer.Value);
        Assert.NotEmpty(inner);
        Assert.All(inner, read => Assert.Equal(probe.Content, read.Value));
    }

    [Theory]
    [MemberData(nameof(Factories))]
    public async Task A_consumer_owns_the_chunks_it_receives(Factory factory)
    {
        var probe = new Probe(Text);
        var source = factory.Create(probe);

        var chunks = await source.Bytes.ToList().ToTask().WaitAsync(Guard);
        var received = chunks.Select(chunk => chunk.ToArray()).ToList();
        chunks.ToList().ForEach(Array.Clear);
        var second = await source.ReadAll().WaitAsync(Guard);

        Assert.Equal(probe.Content, received.SelectMany(chunk => chunk));
        Assert.Equal(probe.Content, second.Value);
    }

    [Theory]
    [MemberData(nameof(FactoriesWithALength))]
    public async Task Length_is_the_number_of_bytes_read(Factory factory)
    {
        var source = factory.Create(new Probe(Text));

        var read = await source.ReadAll().WaitAsync(Guard);

        Assert.Equal(read.Value.LongLength, source.Length.Value);
    }

    [Theory]
    [MemberData(nameof(Factories))]
    public void Length_is_known_only_when_the_factory_is_given_it_or_holds_the_content(Factory factory)
    {
        var source = factory.Create(new Probe(Text));

        Assert.Equal(factory.KnowsItsLength, source.Length.HasValue);
    }

    [Theory]
    [MemberData(nameof(FactoriesOverAResource))]
    public async Task A_complete_read_releases_what_it_opened(Factory factory)
    {
        var probe = new Probe(Text);
        var source = factory.Create(probe);

        var read = await source.ReadAll().WaitAsync(Guard);

        Assert.True(read.IsSuccess);
        Assert.Equal(factory.OpensPerRead, probe.Opened);
        Assert.Equal(factory.OpensPerRead, probe.Released);
    }

    [Theory]
    [MemberData(nameof(FactoriesOverAResource))]
    public async Task A_read_that_fails_releases_what_it_opened(Factory factory)
    {
        var probe = new Probe(Text, failsAfterTheFirstChunk: true);
        var source = factory.Create(probe);

        var read = await source.ReadAll().WaitAsync(Guard);

        Assert.True(read.IsFailure);
        Assert.Contains(Probe.Failure, read.Error);
        Assert.Equal(1, probe.Opened);
        Assert.Equal(1, probe.Released);
    }

    [Theory]
    [MemberData(nameof(FactoriesOverAResource))]
    public async Task A_subscription_disposed_early_releases_what_it_opened(Factory factory)
    {
        var probe = new Probe(Text);
        var source = factory.Create(probe);

        var firstChunk = await source.Bytes.FirstAsync().ToTask().WaitAsync(Guard);
        await probe.EverythingOpenedIsReleased.WaitAsync(Guard);

        Assert.Equal(probe.Content[..ChunkSize], firstChunk);
        Assert.InRange(probe.Opened, 1, factory.OpensPerRead);
        Assert.Equal(probe.Opened, probe.Released);
    }

    [Theory]
    [MemberData(nameof(FactoriesThatOpenInATask))]
    public async Task A_subscription_disposed_while_the_factory_opens_releases_what_it_opens_without_reading_it(Factory factory)
    {
        var probe = new Probe(Text, opensWhenLetOpen: true);
        var source = factory.Create(probe);
        var chunksReceived = 0;

        source.Bytes.Subscribe(_ => Interlocked.Increment(ref chunksReceived), _ => { }).Dispose();
        probe.LetOpen();
        await probe.SomethingOpened.WaitAsync(Guard);
        await probe.EverythingOpenedIsReleased.WaitAsync(Guard);

        Assert.Equal(1, probe.Opened);
        Assert.Equal(1, probe.Released);
        Assert.Equal(0, probe.Reads);
        Assert.Equal(0, Volatile.Read(ref chunksReceived));
    }

    [Theory]
    [MemberData(nameof(FactoriesThatOpenInATask))]
    public async Task A_read_cancelled_while_the_factory_opens_fails_once_what_it_opens_is_released_without_reading_it(Factory factory)
    {
        var probe = new Probe(Text, opensWhenLetOpen: true);
        var source = factory.Create(probe);
        using var cancellation = new CancellationTokenSource();

        var read = source.ReadAll(cancellation.Token);
        var releasedWhenTheResultArrives = read.ContinueWith(_ => probe.Released, TaskContinuationOptions.ExecuteSynchronously);
        cancellation.Cancel();
        probe.LetOpen();

        Assert.True((await read.WaitAsync(Guard)).IsFailure);
        Assert.Equal(1, await releasedWhenTheResultArrives);
        Assert.Equal(1, probe.Opened);
        Assert.Equal(0, probe.Reads);
    }

    // FromStream is single-use by decision (#138), so it is not one of the factories above: these tests pin
    // what it does instead.
#pragma warning disable CS0618
    [Fact]
    public async Task FromStream_reads_its_stream_once_and_releases_it()
    {
        var probe = new Probe(Text);
        var source = ByteSource.FromStream(probe.OpenStream(), ChunkSize);

        var read = await source.ReadAll().WaitAsync(Guard);

        Assert.Equal(probe.Content, read.Value);
        Assert.Equal(1, probe.Released);
    }

    [Fact]
    public async Task FromStream_fails_a_second_read_saying_it_is_single_use()
    {
        var probe = new Probe(Text);
        var source = ByteSource.FromStream(probe.OpenStream(), ChunkSize);

        await source.ReadAll().WaitAsync(Guard);
        var second = await source.ReadAll().WaitAsync(Guard);

        Assert.True(second.IsFailure);
        Assert.Contains("single-use", second.Error);
        Assert.Contains(nameof(ByteSource.FromStreamFactory), second.Error);
        Assert.Equal(1, probe.Opened);
    }

    [Fact]
    public void FromStream_has_the_remaining_length_of_a_seekable_stream_before_it_is_read()
    {
        var probe = new Probe(Text);
        var stream = probe.OpenStream();
        stream.Position = Half;

        var source = ByteSource.FromStream(stream, ChunkSize);

        Assert.Equal(probe.Content.LongLength - Half, source.Length.Value);
    }

    [Fact]
    public async Task FromStream_has_no_length_once_it_is_read()
    {
        var probe = new Probe(Text);
        var source = ByteSource.FromStream(probe.OpenStream(), Maybe.From(probe.Content.LongLength), ChunkSize);

        await source.ReadAll().WaitAsync(Guard);

        Assert.False(source.Length.HasValue);
    }
#pragma warning restore CS0618

    /// <summary>
    /// A factory of <see cref="ByteSource"/>, the resources one read of its source opens, whether its source
    /// has a <see cref="IByteSource.Length"/> and whether it opens them in a task (<see cref="Probe.OpenStreamAsync"/>,
    /// <see cref="Probe.OpenLeaseAsync"/> or the server), which waits until the probe lets it open.
    /// </summary>
    public sealed record Factory(string Name, int OpensPerRead, bool KnowsItsLength, Func<Probe, IByteSource> Create, bool OpensInATask = false)
    {
        public override string ToString() => Name;
    }

    /// <summary>The content behind a source, counting what the source opens, reads and releases to read it.</summary>
    public sealed class Probe(string text, bool failsAfterTheFirstChunk = false, bool opensWhenLetOpen = false)
    {
        public const string Failure = "the source failed";

        private readonly object gate = new();
        private readonly List<Task> releases = [];
        private readonly TaskCompletionSource mayOpen = NewSignal(isSet: !opensWhenLetOpen);
        private readonly TaskCompletionSource somethingOpened = NewSignal(isSet: false);
        private int released;
        private int reads;

        public string Text => text;

        public byte[] Content { get; } = Encoding.UTF8.GetBytes(text);

        public int Opened
        {
            get
            {
                lock (gate)
                {
                    return releases.Count;
                }
            }
        }

        public int Released => Volatile.Read(ref released);

        /// <summary>The reads of the content's streams, also those that fail.</summary>
        public int Reads => Volatile.Read(ref reads);

        /// <summary>Ends once the first resource is opened.</summary>
        public Task SomethingOpened => somethingOpened.Task;

        public Task EverythingOpenedIsReleased
        {
            get
            {
                lock (gate)
                {
                    return Task.WhenAll(releases);
                }
            }
        }

        public Stream OpenStream() => OpenStream(Range.All);

        public Stream OpenStream(Range range) => new ContentStream(Content[range], failsAfterTheFirstChunk, Open(), CountRead);

        /// <summary>Opens the content as a network delivers it, once the probe lets it open: a read returns at most <see cref="ChunkSize"/> bytes.</summary>
        public async Task<Stream> OpenPacketsAsync()
        {
            await mayOpen.Task;
            return new ContentStream(Content, failsAfterTheFirstChunk, Open(), CountRead, ChunkSize);
        }

        /// <summary>Opens the content once the probe lets it open.</summary>
        public async Task<Stream> OpenStreamAsync()
        {
            await mayOpen.Task;
            return OpenStream();
        }

        /// <summary>Opens a lease on the content once the probe lets it open.</summary>
        public async Task<Result<Lease>> OpenLeaseAsync()
        {
            await mayOpen.Task;
            var content = ByteSource.FromStreamFactory(() => new ContentStream(Content, failsAfterTheFirstChunk, () => { }, CountRead), ChunkSize);
            return new Lease(content, Open());
        }

        /// <summary>Lets the factories of a probe built with <c>opensWhenLetOpen</c> open what they wait to open.</summary>
        public void LetOpen() => mayOpen.SetResult();

        private static TaskCompletionSource NewSignal(bool isSet)
        {
            var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (isSet)
            {
                signal.SetResult();
            }

            return signal;
        }

        private void CountRead() => Interlocked.Increment(ref reads);

        private Action Open()
        {
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var done = 0;
            lock (gate)
            {
                releases.Add(release.Task);
            }

            somethingOpened.TrySetResult();

            // Counted before the task ends: a release can come from another thread than the one that waits for it.
            return () =>
            {
                if (Interlocked.Exchange(ref done, 1) == 0)
                {
                    Interlocked.Increment(ref released);
                    release.SetResult();
                }
            };
        }
    }

    /// <summary>A disposable that is not the stream its content is read from.</summary>
    public sealed class Lease(IByteSource content, Action release) : IDisposable
    {
        public IByteSource Content => content;

        public void Dispose() => release();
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

    private sealed class ContentStream(byte[] content, bool failsAfterTheFirstChunk, Action release, Action read, int packetSize = int.MaxValue) : MemoryStream(content, writable: false)
    {
        private int reads;

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            read();
            reads++;
            return failsAfterTheFirstChunk && reads > 1
                ? ValueTask.FromException<int>(new IOException(Probe.Failure))
                : base.ReadAsync(buffer[..Math.Min(buffer.Length, packetSize)], cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            release();
            base.Dispose(disposing);
        }
    }
}
