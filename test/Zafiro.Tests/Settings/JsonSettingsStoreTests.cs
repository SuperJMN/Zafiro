using System;
using System.IO;
using System.Linq;
using Zafiro.Settings;

namespace Zafiro.Tests.Settings;

public sealed class JsonSettingsStoreTests : IDisposable
{
    private readonly string directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))).FullName;

    private sealed record Volume(int Value);

    /// <summary>A value whose serialization throws once it has started.</summary>
    private sealed class Unserializable
    {
        public int Written => 1;

        public int Failing => throw new InvalidOperationException("this value cannot be serialized");
    }

    public void Dispose() => Directory.Delete(directory, recursive: true);

    [Fact]
    public void Save_whose_serialization_fails_leaves_an_empty_directory_empty()
    {
        var result = new JsonSettingsStore().Save(Path.Combine(directory, "settings.json"), new Unserializable());

        result.IsFailure.Should().BeTrue();
        Directory.EnumerateFileSystemEntries(directory).Should().BeEmpty();
    }

    [Fact]
    public void Save_whose_serialization_fails_keeps_the_previous_file_and_adds_nothing()
    {
        var path = Path.Combine(directory, "settings.json");
        var store = new JsonSettingsStore();
        store.Save(path, new Volume(7)).IsSuccess.Should().BeTrue();

        var result = store.Save(path, new Unserializable());

        result.IsFailure.Should().BeTrue();
        Directory.EnumerateFileSystemEntries(directory).Select(Path.GetFileName).Should().Equal("settings.json");
        store.Load(path, () => new Volume(0)).Value.Should().Be(new Volume(7));
    }

    [Fact]
    public void Save_replaces_the_previous_file_and_adds_nothing()
    {
        var path = Path.Combine(directory, "settings.json");
        var store = new JsonSettingsStore();
        store.Save(path, new Volume(7)).IsSuccess.Should().BeTrue();

        var result = store.Save(path, new Volume(8));

        result.IsSuccess.Should().BeTrue();
        Directory.EnumerateFileSystemEntries(directory).Select(Path.GetFileName).Should().Equal("settings.json");
        store.Load(path, () => new Volume(0)).Value.Should().Be(new Volume(8));
    }
}
