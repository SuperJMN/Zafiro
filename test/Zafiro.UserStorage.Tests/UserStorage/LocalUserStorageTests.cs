using System.Reactive.Disposables;
using System.Reactive.Linq;
using Zafiro.UserStorage;

namespace Zafiro.UserStorage.Tests;

public class LocalUserStorageTests : IDisposable
{
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    private readonly string root = global::System.IO.Path.Combine(global::System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task Save_load_and_list_roundtrips_without_public_paths()
    {
        var storage = LocalUserStorage.ForDirectory(root);

        Assert.True((await storage.Save("teams/default", ByteSource.FromString("team"))).IsSuccess);
        Assert.True((await storage.Save("teams/other", ByteSource.FromString("other"))).IsSuccess);

        var loaded = await storage.Load("teams/default");
        Assert.True(loaded.IsSuccess);
        var text = await loaded.Value.Value.ReadAllText();
        Assert.True(text.IsSuccess);
        Assert.Equal("team", text.Value);

        var list = await storage.List("teams");
        Assert.True(list.IsSuccess);
        Assert.Equal(["teams/default", "teams/other"], list.Value.Select(source => source.Key.Value));
    }

    [Fact]
    public async Task Save_overwrites_existing_content()
    {
        var storage = LocalUserStorage.ForDirectory(root);

        await storage.Save("settings/graphics", ByteSource.FromString("old"));
        await storage.Save("settings/graphics", ByteSource.FromString("new"));

        var loaded = await storage.Load("settings/graphics");
        var text = await loaded.Value.Value.ReadAllText();
        Assert.True(text.IsSuccess);
        Assert.Equal("new", text.Value);
    }

    [Fact]
    public async Task Delete_missing_key_succeeds()
    {
        var storage = LocalUserStorage.ForDirectory(root);

        Assert.True((await storage.Delete("missing/key")).IsSuccess);
    }

    [Fact]
    public async Task A_key_ending_in_tmp_is_listed()
    {
        var storage = LocalUserStorage.ForDirectory(root);

        Assert.True((await storage.Save("backup.tmp", ByteSource.FromString("kept"))).IsSuccess);

        var list = await storage.List(Path.Empty);
        Assert.True(list.IsSuccess);
        Assert.Equal(["backup.tmp"], list.Value.Select(source => source.Key.Value));
    }

    [Fact]
    public async Task A_failed_save_keeps_the_previous_content_and_leaves_only_the_key()
    {
        var storage = LocalUserStorage.ForDirectory(root);
        await storage.Save("document", ByteSource.FromString("old"));

        var saved = await storage.Save("document", ByteSource.FromObservable(Observable.Return<ReadOnlyMemory<byte>>(new byte[] { 1, 2, 3 })
            .Concat(Observable.Throw<ReadOnlyMemory<byte>>(new InvalidOperationException("boom")))));

        Assert.True(saved.IsFailure);
        var text = await (await storage.Load("document")).Value.Value.ReadAllText();
        Assert.Equal("old", text.Value);
        var list = await storage.List(Path.Empty);
        Assert.Equal(["document"], list.Value.Select(source => source.Key.Value));
        Assert.Empty(global::System.IO.Directory.GetFiles(global::System.IO.Path.Combine(root, ".userstorage-staging")));
    }

    [Fact]
    public async Task A_save_in_flight_is_not_listed()
    {
        var storage = LocalUserStorage.ForDirectory(root);
        var (source, waits) = WaitsAfterThreeBytes();
        using var cancellation = new CancellationTokenSource();

        var saving = storage.Save("document", source, cancellation.Token);
        await waits.WaitAsync(Guard);

        var list = await storage.List(Path.Empty);
        cancellation.Cancel();
        await saving.WaitAsync(Guard);
        Assert.True(list.IsSuccess);
        Assert.Empty(list.Value);
    }

    [Theory]
    [InlineData(".userstorage-staging")]
    [InlineData(".userstorage-staging/document")]
    [InlineData(".UserStorage-Staging/document")]
    [InlineData(".userstorage-staging. /document")]
    public async Task A_key_under_the_staging_directory_fails_naming_it(string key)
    {
        var storage = LocalUserStorage.ForDirectory(root);

        var saved = await storage.Save(key, ByteSource.FromString("content"));

        Assert.True(saved.IsFailure);
        Assert.Contains($"'{key}'", saved.Error);
    }

    [Fact]
    public async Task Listing_the_staging_directory_fails()
    {
        var storage = LocalUserStorage.ForDirectory(root);

        var list = await storage.List(".userstorage-staging");

        Assert.True(list.IsFailure);
    }

    private static (IByteSource Source, Task Waits) WaitsAfterThreeBytes()
    {
        var waits = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var chunks = Observable.Return<ReadOnlyMemory<byte>>(new byte[] { 1, 2, 3 })
            .Concat(Observable.Create<ReadOnlyMemory<byte>>(_ =>
            {
                waits.TrySetResult();
                return Disposable.Empty;
            }));

        return (ByteSource.FromObservable(chunks), waits.Task);
    }

    public void Dispose()
    {
        if (global::System.IO.Directory.Exists(root))
        {
            global::System.IO.Directory.Delete(root, recursive: true);
        }
    }
}
