// Comments in English. No underscores for private fields.

using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using CSharpFunctionalExtensions;

namespace Zafiro.Settings;


public sealed class JsonSettingsStore : ISettingsStore
{
    private readonly JsonSerializerOptions serializerOptions;

    public JsonSettingsStore(JsonSerializerOptions? options = null)
    {
        serializerOptions = options ?? CreateDefaultOptions();
    }

    private static JsonSerializerOptions CreateDefaultOptions()
    {
        var defaultOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true,
            AllowTrailingCommas = true,
            ReadCommentHandling = JsonCommentHandling.Skip
        };

        defaultOptions.Converters.Add(new JsonStringEnumConverter());
        return defaultOptions;
    }

    // Tolerant but predictable JSON.
    public Result<T> Load<T>(string path, Func<T> createDefault)
    {
        try
        {
            if (!File.Exists(path))
            {
                var def = createDefault();
                var save = Save(path, def);
                return save.IsFailure ? Result.Failure<T>(save.Error) : Result.Success(def);
            }

            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var loaded = JsonSerializer.Deserialize<T>(stream, serializerOptions);
            return loaded is null
                ? Result.Failure<T>($"Invalid JSON in settings file: {path}.")
                : Result.Success(loaded);
        }
        catch (Exception ex)
        {
            return Result.Failure<T>($"Load error at {path}: {ex.Message}");
        }
    }

    /// <summary>
    /// Writes <paramref name="instance"/> as JSON to the file at <paramref name="path"/> through a
    /// <see cref="FileReplacement"/>: the file is replaced only once the JSON is whole and on disk, and a failure
    /// leaves it as it was and no other file behind.
    /// </summary>
    public Result Save<T>(string path, T instance)
    {
        return FileReplacement.Create(FileReplacement.LocalDisk, path, Maybe<string>.None)
            .Bind(file => Result.Try(() =>
                {
                    JsonSerializer.Serialize(file.Stream, instance, serializerOptions);
                    file.Stream.Flush(flushToDisk: true);
                }, exception => exception.Message)
                .Match(file.Commit, file.Abandon))
            .MapError(error => $"Save error at {path}: {error}");
    }
}
