# Zafiro.UserStorage

Per-user storage for applications: save, load, list and delete byte content or
JSON values under `/`-separated keys, on disk, in memory or in the browser's
`localStorage`, with every operation returning a `Result`.

```
dotnet add package Zafiro.UserStorage
```

Targets `net8.0`. Depends on `Zafiro` and `Zafiro.DivineBytes`.

## Stores

| Type | Where data goes |
| --- | --- |
| `LocalUserStorage.ForApplication("MyApp")` | A folder named after the application in the user's application data (`%APPDATA%` on Windows, `~/.config` on Linux), or in the app's personal folder on Android and iOS. Writes go to a temporary file first, then replace the target. |
| `InMemoryUserStorage` | Memory; thread-safe. Handy for tests. |
| `BrowserLocalStorageUserStorage("myapp")` | The browser's `localStorage`, for WebAssembly applications. |
| `JsonUserStorage(storage)` | Typed JSON values on top of any of the above. |
| `UserStorageSettingsStore(json)` | Adapts it to `Zafiro.Settings.ISettingsStore`, for `JsonSettings<T>`. |

## Usage

```csharp
using CSharpFunctionalExtensions;
using Zafiro.DivineBytes;
using Zafiro.UserStorage;

IUserStorage storage = LocalUserStorage.ForApplication("MyApp");
var json = new JsonUserStorage(storage);

public record Preferences(bool DarkMode, int Volume);

Result<Preferences> prefs = await json.LoadOrCreate("settings/ui", () => new Preferences(true, 7));
Result saved = await json.Save("settings/ui", new Preferences(false, 3));
Result<Maybe<Preferences>> loaded = await json.Load<Preferences>("settings/ui"); // None if missing
Result<IReadOnlyList<StoredValue<Preferences>>> all = await json.List<Preferences>("settings");

// Raw bytes
await storage.Save("cache/avatar.png", ByteSource.FromBytes(pngBytes));
Result<Maybe<IByteSource>> avatar = await storage.Load("cache/avatar.png");
```

## What to expect

- **Keys** are `Zafiro.DivineBytes.Path` values. A key must not be empty, and
  its segments must not be `.` or `..` or contain `\ : * ? " < > |`, and
  its first segment must not be `.userstorage-staging`, where
  `LocalUserStorage` keeps the writes in flight. `List`
  matches whole segments: the prefix `settings` lists `settings/ui`, not
  `settings2/x`.
- **Missing is not an error.** `Load` returns `Maybe.None` for a key that does
  not exist; a failure means the storage itself failed.
- **Whole values.** Content is read fully into memory on save and on load: this
  is for settings, caches and documents, not for large files.
- **Blocking adapter.** `UserStorageSettingsStore` waits synchronously, because
  `ISettingsStore` is synchronous. Avoid it on a UI thread in the browser.
