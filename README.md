<p align="center"><img src="icon.png" width="96" alt="Zafiro logo"></p>

# Zafiro

[![NuGet](https://img.shields.io/nuget/v/Zafiro.svg?label=Zafiro)](https://www.nuget.org/packages/Zafiro)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
![.NET 8+](https://img.shields.io/badge/.NET-8%2B-512BD4)

**Functional and reactive building blocks for .NET applications.**

Zafiro is a family of NuGet packages for writing .NET code where failures are
values (`Result` and `Maybe` from
[CSharpFunctionalExtensions](https://github.com/vkhorikov/CSharpFunctionalExtensions))
and anything asynchronous or streaming is a `Task` or an `IObservable<T>`
([System.Reactive](https://github.com/dotnet/reactive)). On top of that it
offers lazy byte sources, a file-system abstraction, per-user storage and
UI-agnostic view-model building blocks (navigation, wizards, stoppable
commands, jobs).

It is the foundation of [Zafiro.Avalonia](https://github.com/SuperJMN/Zafiro.Avalonia),
the Avalonia controls and helpers that use these view models, and of the
author's applications. It is not tied to any UI framework.

## Packages

| Package | What it gives you | Status |
| --- | --- | --- |
| [`Zafiro`](src/Zafiro/README.md) | Helpers for `Result`/`Maybe`, Rx operators, settings, process runner, trees, intervals, tables and clustering. | Stable core |
| [`Zafiro.DivineBytes`](src/Zafiro.DivineBytes/README.md) | `IByteSource`: lazy, re-readable byte streams with `Result`-based reads and writes, hashing, in-memory directory trees and `Path`. | Stable |
| [`Zafiro.UI`](src/Zafiro.UI/README.md) | Framework-agnostic view-model pieces: sections and navigation, shells, wizards, stoppable and enhanced commands, jobs. Built on ReactiveUI. | Stable, used by Zafiro.Avalonia |
| [`Zafiro.UserStorage`](src/Zafiro.UserStorage/README.md) | Save and load per-user data and JSON settings on disk, in memory or in the browser's `localStorage`. | New |
| [`Zafiro.FileSystem.Mutable`](src/Zafiro.FileSystem.Mutable/README.md) | The file-system contract: `IMutableFileSystem`, `IMutableDirectory`, `IMutableFile`, with change notifications. | Stable API, no tests yet |
| [`Zafiro.FileSystem.Local`](src/Zafiro.FileSystem.Local/README.md) | `IMutableFileSystem` over the local disk (Linux and Windows). | In use, no tests yet |
| [`Zafiro.FileSystem.SeaweedFS`](src/Zafiro.FileSystem.SeaweedFS/README.md) | `IMutableFileSystem` over a [SeaweedFS](https://github.com/seaweedfs/seaweedfs) Filer, plus its HTTP client (`Zafiro.FileSystem.SeaweedFS.Filer.Client`). | Experimental |
| [`Zafiro.FileSystem.Dynamic`](src/Zafiro.FileSystem.Dynamic/README.md) | Interfaces for directories exposed as DynamicData change sets. | Experimental, no implementation yet |
| [`Zafiro.FileSystem.Core`](src/Zafiro.FileSystem/README.md) | The original path-based file-system API (`IZafiroFileSystem`) and file comparers. A dependency of the others. | Legacy: prefer `Mutable` |

Every package targets `net8.0` and is MIT licensed.

## Quick start

```
dotnet add package Zafiro
dotnet add package Zafiro.DivineBytes
```

```csharp
using CSharpFunctionalExtensions;
using Zafiro.CSharpFunctionalExtensions;
using Zafiro.DivineBytes;

// Download two files and save them, without a single try/catch.
// Every step returns a Result; the first failure short-circuits the rest.
var downloads = new[] { "https://example.com/a.txt", "https://example.com/b.txt" }
    .Select(url => (Func<Task<Result>>)(() =>
        ByteSourceUriFactoryMethods.FromUri(url, httpClient)
            .Bind(source => source.WriteTo(System.IO.Path.Combine("downloads", new Uri(url).Segments.Last())))));

Result result = await downloads.Combine();   // runs one after another

result
    .Tap(() => Console.WriteLine("Done"))
    .TapError(error => Console.WriteLine($"Failed: {error}"));
```

More examples live in each package's README, linked in the table above.

## What to expect

- **Errors are values.** Public APIs return `Result`, `Result<T>` or
  `Maybe<T>` for anything that can fail at run time (I/O, parsing, network).
  Exceptions are kept for programming errors, such as a null argument.
- **Observables are honest.** A method that returns a cold observable can be
  subscribed to more than once, and each subscription does the work again.
  Where something is single-use or blocking, its README says so.
- **One version for everything.** All packages are released together with the
  same version number. Every merge to `master` is a release, and breaking
  changes bump the major version, which is why the major is high and moves
  often. Pin a version and read the commit log before jumping majors.
- **Opinionated.** Zafiro is the toolbox of one author and their applications.
  The APIs those applications use are maintained and tested; corners of the
  core package that nobody uses any more (see the [`Zafiro` README](src/Zafiro/README.md#what-to-expect))
  may be removed in a future major.
- **What is not shipped.** Folders under `src/` that are not in `Zafiro.sln`
  (`Zafiro.FileSystem.Sftp`, `XPath`, `XPathMapper`) are not built, tested or
  published. The `Zafiro.FileSystem.Sftp` package on NuGet (5.x) is
  unmaintained.

## For AI coding agents

Zafiro's API surface is large and mostly made of extension methods, so here is
the short version:

- Machine-readable index: [`llms.txt`](llms.txt). Each package README is
  self-contained and lists its namespaces, main types and semantics.
- Work with `Result`/`Maybe`, not exceptions: compose with `Map`, `Bind`,
  `Tap`, `Ensure` and Zafiro's `Combine` instead of `try`/`catch`.
- For bytes, use `IByteSource` and its `ReadAll`/`ReadAllText`/`WriteTo`
  extensions (namespace `Zafiro.DivineBytes`). `WriteTo`'s cancellation token
  is its fourth parameter: pass it by name (`cancellationToken: ct`).
- `Zafiro.DivineBytes.Path` clashes with `System.IO.Path`; alias it
  (`using Path = Zafiro.DivineBytes.Path;`).
- For file systems, code against `IMutableFileSystem` / `IMutableDirectory` /
  `IMutableFile` (`Zafiro.FileSystem.Mutable`), not the legacy
  `IZafiroFileSystem`.
- `Zafiro.Commands.Command` runs operating-system processes; MVVM commands are
  in `Zafiro.UI.Commands` (`StoppableCommand`, `EnhancedCommand`).
- The source is the reference: the tests under `test/` show the intended use
  of each API.

## Contributing

Build and test with `dotnet build Zafiro.sln && dotnet test Zafiro.sln`.
[docs/Development.md](docs/Development.md) covers the layout, conventions and
releases; [AGENTS.md](AGENTS.md) and [docs/AgentWorkflow.md](docs/AgentWorkflow.md)
describe how issues are claimed, reviewed and merged.

## Credits

- Built on [CSharpFunctionalExtensions](https://github.com/vkhorikov/CSharpFunctionalExtensions)
  by Vladimir Khorikov, [System.Reactive](https://github.com/dotnet/reactive),
  [DynamicData](https://github.com/reactivemarbles/DynamicData) and
  [ReactiveUI](https://github.com/reactiveui/ReactiveUI).
- Contains code by [Pedro Lamas](https://github.com/pedrolamas)
  ([Cimbalino Toolkit](https://github.com/Cimbalino/Cimbalino-Toolkit)).

[MIT](LICENSE) © José Manuel Nieto ([@SuperJMN](https://github.com/SuperJMN))
