# Zafiro.FileSystem.Core

The original, path-based file-system API of Zafiro, kept because the newer
packages build on parts of it.

```
dotnet add package Zafiro.FileSystem.Core
```

Namespace `Zafiro.FileSystem.Core`:

- `IZafiroFileSystem`, `IObservableFileSystem`, `IFileSystemRoot`,
  `IZafiroDirectory`, `IZafiroFile`: read and write files by path, with
  `Task<Result>` methods and `IObservable<byte>` contents.
- File comparison: `IFileCompareStrategy`, `SizeCompareStrategy`,
  `HashCompareStrategy`.
- `INode`, the base of the nodes in `Zafiro.FileSystem.Mutable`.
- Stream helpers: `PositionReportingStream`, `ReadTimeOutStream`.

## What to expect

**Legacy.** New code should use
[`Zafiro.FileSystem.Mutable`](https://github.com/SuperJMN/Zafiro/tree/master/src/Zafiro.FileSystem.Mutable)
and a backend such as `Zafiro.FileSystem.Local`. No backend in this
repository implements `IZafiroFileSystem` any more. The package depends on
ReactiveUI, Serilog and System.IO.Abstractions.
