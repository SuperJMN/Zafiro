# Zafiro.FileSystem.Mutable

The file-system contract of the Zafiro family: directories and files you can
list, create, read, write and delete, with change notifications, where every
operation returns a `Result` and file contents are
[`IByteSource`](https://github.com/SuperJMN/Zafiro/tree/master/src/Zafiro.DivineBytes)s.

```
dotnet add package Zafiro.FileSystem.Mutable
```

You normally reference a backend, which brings this package with it:

| Backend | Package |
| --- | --- |
| Local disk (Linux, Windows) | [`Zafiro.FileSystem.Local`](https://www.nuget.org/packages/Zafiro.FileSystem.Local) |
| SeaweedFS Filer | [`Zafiro.FileSystem.SeaweedFS`](https://www.nuget.org/packages/Zafiro.FileSystem.SeaweedFS) |
| Avalonia storage provider | `AvaloniaFileSystemPicker` in [Zafiro.Avalonia](https://github.com/SuperJMN/Zafiro.Avalonia) |

## The contract

Namespace `Zafiro.FileSystem.Mutable`.

| Type | Members |
| --- | --- |
| `IMutableFileSystem` | `InitialPath`, `GetDirectory(Path)`, `GetTemporaryDirectory(Path)` |
| `IMutableDirectory` | `GetChildren()`, `CreateFile(name)`, `CreateSubdirectory(name)`, `DeleteFile(name)`, `DeleteSubdirectory(name)`, `HasFile(name)`, `HasSubdirectory(name)`, and the observables `FileCreated`, `FileDeleted`, `DirectoryCreated`, `DirectoryDeleted` |
| `IMutableFile` | `GetContents()` → `Result<IByteSource>`, `SetContents(IByteSource)` |
| `MutableMixin` | `Files()`, `Directories()`, `GetFile(Path)`, `CreateFileWithContents(name, IByteSource)`, `AsReadOnly()` |
| `DirectoryBase` | A base class for backends that raises the change notifications for you. |

## Usage

```csharp
using CSharpFunctionalExtensions;
using Zafiro.DivineBytes;
using Zafiro.FileSystem.Mutable;
using Path = Zafiro.DivineBytes.Path;

IMutableFileSystem fs = new Zafiro.FileSystem.Local.FileSystem(new System.IO.Abstractions.FileSystem());

Result<IEnumerable<IMutableFile>> files = await fs.GetDirectory(fs.InitialPath)
    .Bind(home => home.Files());

Result written = await fs.GetDirectory(fs.InitialPath)
    .Bind(home => home.CreateFileWithContents("hello.txt", ByteSource.FromString("Hello")));

Result<string> text = await fs.GetFile(fs.InitialPath.Combine("hello.txt"))
    .Bind(file => file.GetContents())
    .Bind(contents => contents.ReadAllText());
```

## What to expect

- Paths are `Zafiro.DivineBytes.Path` values, relative and `/`-separated, even
  on Windows. Each backend translates them.
- Code against these interfaces, not against `IZafiroFileSystem` from
  `Zafiro.FileSystem.Core`, which is the older API.
- The interfaces are stable and used by Zafiro.Avalonia, but this package and
  its backends have no automated tests in this repository yet.
