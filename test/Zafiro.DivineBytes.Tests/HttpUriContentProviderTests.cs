using System.Net;
using System.Net.Http;
using System.Text;

namespace Zafiro.DivineBytes.Tests;

public class HttpUriContentProviderTests
{
    private static readonly Uri Uri = new("http://example.com/resource");
    private static readonly byte[] Payload = Encoding.UTF8.GetBytes("streaming-content");
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Creating_a_source_sends_no_request()
    {
        var handler = new FakeHandler(_ => Ok(Payload));
        using var client = new HttpClient(handler);

        var fromProvider = await new HttpUriContentProvider(client).GetByteSourceAsync(Uri);
        var fromUri = await ByteSourceUriFactoryMethods.FromUri(Uri, client);

        Assert.True(fromProvider.IsSuccess);
        Assert.True(fromUri.IsSuccess);
        Assert.Equal(0, handler.Requests);
    }

    [Fact]
    public async Task Each_read_sends_its_own_request_and_returns_the_same_bytes()
    {
        var handler = new FakeHandler(_ => Ok(Payload));
        using var client = new HttpClient(handler);
        var source = (await ByteSourceUriFactoryMethods.FromUri(Uri, client)).Value;

        var first = await source.ReadAll().WaitAsync(Guard);
        var second = await source.ReadAll().WaitAsync(Guard);

        Assert.Equal(Payload, first.Value);
        Assert.Equal(Payload, second.Value);
        Assert.Equal(2, handler.Requests);
    }

    [Fact]
    public async Task A_network_error_fails_the_read_naming_the_uri()
    {
        var handler = new FakeHandler(_ => Task.FromException<HttpResponseMessage>(new HttpRequestException("boom")));
        using var client = new HttpClient(handler);
        var source = (await new HttpUriContentProvider(client).GetByteSourceAsync(Uri)).Value;

        var read = await source.ReadAll().WaitAsync(Guard);

        Assert.True(read.IsFailure);
        Assert.Contains(Uri.ToString(), read.Error);
        Assert.Contains("boom", read.Error);
    }

    [Fact]
    public async Task A_status_that_is_not_success_fails_the_read_naming_the_uri()
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        using var client = new HttpClient(handler);
        var source = (await new HttpUriContentProvider(client).GetByteSourceAsync(Uri)).Value;

        var read = await source.ReadAll().WaitAsync(Guard);

        Assert.True(read.IsFailure);
        Assert.Contains(Uri.ToString(), read.Error);
        Assert.Contains("404", read.Error);
    }

    [Theory]
    [InlineData("ftp://example.com/file")]
    [InlineData("file:///tmp/file")]
    [InlineData("/resource")]
    public async Task An_unsupported_uri_fails_at_creation_without_a_request(string uri)
    {
        var handler = new FakeHandler(_ => Ok(Payload));
        using var client = new HttpClient(handler);
        var unsupported = new Uri(uri, UriKind.RelativeOrAbsolute);

        var fromProvider = await new HttpUriContentProvider(client).GetByteSourceAsync(unsupported);
        var fromUri = await ByteSourceUriFactoryMethods.FromUri(unsupported, client);
        var withoutClient = await unsupported.FromUri();

        Assert.Contains("Unsupported URI", fromProvider.Error);
        Assert.Contains("Unsupported URI", fromUri.Error);
        Assert.Contains("Unsupported URI", withoutClient.Error);
        Assert.Equal(0, handler.Requests);
    }

    [Fact]
    public async Task Cancelling_the_read_cancels_the_request_in_flight()
    {
        var requestCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requestSent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new FakeHandler(async cancellationToken =>
        {
            cancellationToken.Register(() => requestCancelled.TrySetResult());
            requestSent.SetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return Ok(Payload);
        });
        using var client = new HttpClient(handler);
        var source = (await ByteSourceUriFactoryMethods.FromUri(Uri, client).WaitAsync(Guard)).Value;
        using var cancellation = new CancellationTokenSource();

        var read = source.ReadAll(cancellation.Token);
        await requestSent.Task.WaitAsync(Guard);
        cancellation.Cancel();

        Assert.True((await read.WaitAsync(Guard)).IsFailure);
        await requestCancelled.Task.WaitAsync(Guard);
    }

    [Fact]
    public async Task Cancelling_a_write_cancels_a_read_of_a_stalled_body_and_releases_the_response()
    {
        var body = new StalledStream();
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) });
        using var client = new HttpClient(handler);
        var source = (await ByteSourceUriFactoryMethods.FromUri(Uri, client).WaitAsync(Guard)).Value;
        using var cancellation = new CancellationTokenSource();
        using var destination = new MemoryStream();

        var write = source.WriteTo(destination, cancellationToken: cancellation.Token);
        await body.ReadStarted.WaitAsync(Guard);
        cancellation.Cancel();

        Assert.True((await write.WaitAsync(Guard)).IsFailure);
        Assert.True(body.Disposed);
    }

    private static HttpResponseMessage Ok(byte[] content) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(content) };

    private sealed class FakeHandler(Func<CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        private int requests;

        public FakeHandler(Func<CancellationToken, HttpResponseMessage> respond) : this(cancellationToken => Task.FromResult(respond(cancellationToken)))
        {
        }

        public int Requests => Volatile.Read(ref requests);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref requests);
            return respond(cancellationToken);
        }
    }

    /// <summary>A body whose bytes never arrive: a read waits until its token is cancelled.</summary>
    private sealed class StalledStream : MemoryStream
    {
        private readonly TaskCompletionSource readStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task ReadStarted => readStarted.Task;

        public bool Disposed { get; private set; }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            readStarted.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            return await ReadAsync(buffer.AsMemory(offset, count), cancellationToken);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            // Stream's own ReadAsync runs this, which cannot be cancelled: it waits, bounded, as a stalled network does.
            readStarted.TrySetResult();
            Thread.Sleep(2 * Guard);
            return 0;
        }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }
}
