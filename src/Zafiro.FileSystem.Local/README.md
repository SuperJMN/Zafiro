# Zafiro.FileSystem.Local

The local disk as a Zafiro
[`IMutableFileSystem`](https://github.com/SuperJMN/Zafiro/tree/master/src/Zafiro.FileSystem.Mutable),
on top of [System.IO.Abstractions](https://github.com/TestableIO/System.IO.Abstractions).

```
dotnet add package Zafiro.FileSystem.Local
```

```csharp
using CSharpFunctionalExtensions;
using Zafiro.FileSystem.Mutable;

IMutableFileSystem fs = new Zafiro.FileSystem.Local.FileSystem(new System.IO.Abstractions.FileSystem());

// InitialPath is the user's home folder.
Result<IEnumerable<IMutableDirectory>> folders = await fs.GetDirectory(fs.InitialPath)
    .Bind(home => home.Directories());
```

Pass a `MockFileSystem` from `System.IO.Abstractions.TestingHelpers` to test
code that uses it without touching the disk.

## What to expect

- **Linux and Windows only.** On other operating systems `GetDirectory`
  throws `NotSupportedException`.
- **Paths** are relative `Zafiro.DivineBytes.Path` values: `home/me/docs` on
  Linux (the leading `/` is added for you), `C:/Users/me` on Windows, where the
  empty path lists the drives.
- `GetTemporaryDirectory` creates a new temporary folder each time.
- `SetContents` replaces a file only once the whole source is written, through
  a temporary file beside it: on failure or cancellation the file is as it was
  before.
