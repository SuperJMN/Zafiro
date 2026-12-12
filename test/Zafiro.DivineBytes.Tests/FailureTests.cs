using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using CSharpFunctionalExtensions;

namespace Zafiro.DivineBytes.Tests;

/// <summary>
/// How a failure crosses a source: a failed <see cref="Result"/> given to a factory, or a rule of the library that
/// a read broke, travels as a <see cref="ByteSourceException"/> that holds its error, and every edge gives that
/// failure in its own idiom.
/// </summary>
public class FailureTests
{
    private const string Error = "no such release";
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    public static TheoryData<Named<IByteSource>> SourcesGivenAFailedResult => new(
    [
        new Named<IByteSource>("Defer", ByteSource.Defer(_ => Task.FromResult(Result.Failure<IByteSource>(Error)))),
        new Named<IByteSource>("Using", ByteSource.Using(
            _ => Task.FromResult(Result.Failure<MemoryStream>(Error)),
            stream => ByteSource.FromStreamFactory(() => stream))),
        new Named<IByteSource>("FromWriter", ByteSource.FromWriter((_, _) => Task.FromResult(Result.Failure(Error)))),
        new Named<IByteSource>("Failed", ByteSource.Failed(Error)),
    ]);

    public static TheoryData<Named<IByteSource>> ReadsThatBreakARule => new(
    [
        new Named<IByteSource>("WithLength of a longer source", ByteSource.FromString("abc").WithLength(2)),
        new Named<IByteSource>("WithLength of a shorter source", ByteSource.FromString("abc").WithLength(4)),
        new Named<IByteSource>("Timeout", ByteSource.FromStreamFactory(() => new Gate()).Timeout(TimeSpan.FromHours(1), new InstantTime())),
        new Named<IByteSource>("Tee into a sink that fails", ByteSource.FromString("abc").Tee(
            Sink.FromReader<int>((_, _) => Task.FromResult(Result.Failure<int>(Error))),
            out _)),
        new Named<IByteSource>("Through a decoder that returns no stream", ByteSource.FromString("abc").Through(Pipe.Decode(_ => null!))),
        new Named<IByteSource>("Through an encoder that returns no stream", ByteSource.FromString("abc").Through(Pipe.Encode(_ => null!))),
    ]);

    [Theory]
    [MemberData(nameof(SourcesGivenAFailedResult))]
    public async Task WriteTo_gives_the_failure_of_the_result(Named<IByteSource> source)
    {
        var result = await source.Value.WriteTo(new MemoryStream()).WaitAsync(Guard);

        Assert.Equal(Result.Failure(Error), result);
    }

    [Theory]
    [MemberData(nameof(SourcesGivenAFailedResult))]
    public async Task ReadAll_gives_the_failure_of_the_result(Named<IByteSource> source)
    {
        var result = await source.Value.ReadAll().WaitAsync(Guard);

        Assert.Equal(Result.Failure<byte[]>(Error), result);
    }

    [Theory]
    [MemberData(nameof(SourcesGivenAFailedResult))]
    public async Task A_read_of_the_chunks_throws_the_error_as_a_value(Named<IByteSource> source)
    {
        var failure = await Reads.Failure(source.Value);

        Assert.Equal(Error, Assert.IsType<ByteSourceException>(failure).Error);
    }

    [Theory]
    [MemberData(nameof(SourcesGivenAFailedResult))]
    public async Task ToStream_throws_an_IOException_that_holds_the_failure(Named<IByteSource> source)
    {
        await using var stream = source.Value.ToStream();

        var failure = await Record.ExceptionAsync(() => stream.ReadAsync(new byte[1]).AsTask().WaitAsync(Guard));

        var inner = Assert.IsAssignableFrom<IOException>(failure).InnerException;
        Assert.Equal(Error, Assert.IsType<ByteSourceException>(inner).Error);
    }

    [Theory]
    [MemberData(nameof(SourcesGivenAFailedResult))]
    public void ToStream_read_synchronously_throws_an_IOException_that_holds_the_failure(Named<IByteSource> source)
    {
        using var stream = source.Value.ToStream();

        var failure = Record.Exception(() => stream.ReadByte());

        var inner = Assert.IsAssignableFrom<IOException>(failure).InnerException;
        Assert.Equal(Error, Assert.IsType<ByteSourceException>(inner).Error);
    }

    [Theory]
    [MemberData(nameof(SourcesGivenAFailedResult))]
    public async Task Lines_throws_the_error_as_a_value(Named<IByteSource> source)
    {
        var failure = await Record.ExceptionAsync(() => All(source.Value.Lines()).WaitAsync(Guard));

        Assert.Equal(Error, Assert.IsType<ByteSourceException>(failure).Error);
    }

    [Theory]
    [MemberData(nameof(SourcesGivenAFailedResult))]
    public async Task ToObservable_signals_the_error_as_a_value(Named<IByteSource> source)
    {
        var failure = await Record.ExceptionAsync(() => source.Value.ToObservable().ToList().ToTask().WaitAsync(Guard));

        Assert.Equal(Error, Assert.IsType<ByteSourceException>(failure).Error);
    }

    [Theory]
    [MemberData(nameof(ReadsThatBreakARule))]
    public async Task A_read_that_breaks_a_rule_of_the_library_fails_a_terminal_with_the_error_it_threw(Named<IByteSource> source)
    {
        var failure = await Reads.Failure(source.Value);

        var result = await source.Value.ReadAll().WaitAsync(Guard);

        Assert.Equal(Result.Failure<byte[]>(Assert.IsType<ByteSourceException>(failure).Error), result);
    }

    [Fact]
    public async Task The_task_of_a_Tee_whose_sink_fails_gives_the_failure_of_the_sink()
    {
        var source = ByteSource.FromString("abc").Tee(Sink.FromReader<int>((_, _) => Task.FromResult(Result.Failure<int>(Error))), out var seen);

        await Reads.Failure(source);

        Assert.Equal(Result.Failure<int>(Error), await seen.WaitAsync(Guard));
    }

    [Theory]
    [MemberData(nameof(SourcesGivenAFailedResult))]
    public async Task The_stream_of_a_source_read_back_into_a_source_gives_the_failure_of_the_result(Named<IByteSource> source)
    {
        var again = ByteSource.FromStreamFactory(() => source.Value.ToStream());

        var result = await again.ReadAll().WaitAsync(Guard);

        Assert.Equal(Result.Failure<byte[]>(Error), result);
    }

    [Theory]
    [MemberData(nameof(SourcesGivenAFailedResult))]
    public async Task A_decoder_over_the_source_gives_the_failure_of_the_result(Named<IByteSource> source)
    {
        var decoded = source.Value.Through(Pipe.Inflate());

        var failure = await Reads.Failure(decoded);
        var result = await decoded.ReadAll().WaitAsync(Guard);

        Assert.Equal(Error, Assert.IsType<ByteSourceException>(failure).Error);
        Assert.Equal(Result.Failure<byte[]>(Error), result);
    }

    [Fact]
    public async Task An_exception_that_is_not_of_the_library_crosses_the_source_as_it_is()
    {
        var thrown = new IOException("the disk failed");
        var source = ByteSource.FromStreamFactory(() => throw thrown);

        var failure = await Reads.Failure(source);
        await using var stream = source.ToStream();
        var streamed = await Record.ExceptionAsync(() => stream.ReadAsync(new byte[1]).AsTask().WaitAsync(Guard));
        var result = await source.ReadAll().WaitAsync(Guard);

        Assert.Same(thrown, failure);
        Assert.Same(thrown, streamed);
        Assert.Equal(Result.Failure<byte[]>("the disk failed"), result);
    }

    [Fact]
    public async Task A_source_over_chunks_fails_a_read_with_an_error_by_throwing_the_exception()
    {
        var source = ByteSource.FromChunks(_ => Throwing());

        var result = await source.ReadAll().WaitAsync(Guard);

        Assert.Equal(Result.Failure<byte[]>(Error), result);

        static async IAsyncEnumerable<ReadOnlyMemory<byte>> Throwing()
        {
            await Task.Yield();
            throw new ByteSourceException(Error);
#pragma warning disable CS0162 // The yield makes the method an iterator.
            yield break;
#pragma warning restore CS0162
        }
    }

    [Fact]
    public async Task Disposing_the_stream_of_a_source_whose_release_fails_throws_an_IOException_that_holds_the_failure()
    {
        var stream = ByteSource.FromChunks(_ => FailingToRelease()).ToStream();
        stream.ReadExactly(new byte[1]);

        var failure = await Record.ExceptionAsync(() => stream.DisposeAsync().AsTask().WaitAsync(Guard));

        var inner = Assert.IsAssignableFrom<IOException>(failure).InnerException;
        Assert.Equal(Error, Assert.IsType<ByteSourceException>(inner).Error);

        static async IAsyncEnumerable<ReadOnlyMemory<byte>> FailingToRelease()
        {
            try
            {
                await Task.Yield();
                yield return new byte[] { 1 };
                yield return new byte[] { 2 };
            }
            finally
            {
                throw new ByteSourceException(Error);
            }
        }
    }

    [Fact]
    public void The_exception_takes_no_error_that_a_failed_result_cannot_hold()
    {
        Assert.Throws<ArgumentNullException>(() => new ByteSourceException(null!));
        Assert.Throws<ArgumentException>(() => new ByteSourceException(""));
    }

    private static async Task<List<string>> All(IAsyncEnumerable<string> lines)
    {
        var all = new List<string>();
        await foreach (var line in lines)
        {
            all.Add(line);
        }

        return all;
    }
}
