using System.IO.Compression;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using CSharpFunctionalExtensions;
using Zafiro.Reactive;

namespace Zafiro.DivineBytes.Benchmarks;

/// <summary>
/// The Rx half of <see cref="PullVsRx"/>: the scenarios of line 10 of #176 over the public members of today's core,
/// each with its default chunk size. Where that core has no member, the half writes what a consumer writes today.
/// </summary>
internal static class RxCore
{
    public static IByteSource FromBytes(byte[] bytes) => ByteSource.FromBytes(bytes);

    public static IByteSource FromFile(string path) => ByteSource.FromStreamFactory(() => File.OpenRead(path));

    public static IByteSource Concat(IEnumerable<byte[]> parts) => ByteSource.Concat(parts.Select(part => ByteSource.FromBytes(part)));

    public static Task<Result> WriteTo(IByteSource source, Stream destination) => source.WriteTo(destination);

    public static Task<Result<byte[]>> ReadAll(IByteSource source) => source.ReadAll();

    public static Task<byte[]> CompressedSha256(IByteSource source) => Compressed(source).Sha256().ToTask();

    /// <summary>
    /// The first bytes of a source. The Rx core has no <c>Take</c> by bytes (Rx's own counts chunks), so this is the
    /// idiom of the owner's code today, as DotnetPackaging's <c>LinuxElfInspector</c> writes it.
    /// </summary>
    public static Task<byte[]> Head(IByteSource source, int count) => source.Bytes.Flatten().Take(count).ToArray().ToTask();

    /// <summary>
    /// The bytes of a source compressed into raw deflate as a push transform over <see cref="IByteSource.Bytes"/>: the
    /// Rx core has no <c>Compressed</c>, so this is the operator of the proof of concept of #150
    /// (<c>poc/ByteCarriers/Rx/Operators.cs</c>), the same algorithm and level as the pull <c>Pipe.Deflate</c>.
    /// </summary>
    private static IByteSource Compressed(IByteSource source) => ByteSource.FromByteObservable(Observable.Create<byte[]>(observer =>
    {
        // Dispose may arrive from another thread while OnNext runs, hence the gate.
        var gate = new object();
        var output = new MemoryStream();
        var deflate = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true);
        var closed = false;

        var subscription = source.Bytes.Subscribe(
            chunk =>
            {
                lock (gate)
                {
                    if (!closed)
                    {
                        deflate.Write(chunk);
                        Emit();
                    }
                }
            },
            observer.OnError,
            () =>
            {
                lock (gate)
                {
                    if (closed)
                    {
                        return;
                    }

                    Close();
                    Emit();
                }

                observer.OnCompleted();
            });

        return new CompositeDisposable(subscription, Disposable.Create(() =>
        {
            lock (gate)
            {
                if (!closed)
                {
                    Close();
                }
            }
        }));

        void Emit()
        {
            if (output.Length > 0)
            {
                var produced = output.ToArray();
                output.SetLength(0);
                observer.OnNext(produced);
            }
        }

        void Close()
        {
            closed = true;
            deflate.Dispose();
        }
    }));
}
