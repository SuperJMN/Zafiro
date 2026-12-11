# Zafiro.FileSystem.SeaweedFS.Filer.Client

A small [Refit](https://github.com/reactiveui/refit)-based client for the HTTP
API of a [SeaweedFS](https://github.com/seaweedfs/seaweedfs) Filer: list
directories, read file metadata, download, upload and delete. Every call
returns a `Result`.

```
dotnet add package Zafiro.FileSystem.SeaweedFS.Filer.Client
```

```csharp
using Zafiro.FileSystem.SeaweedFS.Filer.Client;

ISeaweedFS client = new SeaweedFSClient(new HttpClient { BaseAddress = new Uri("http://filer:8888") });
var listing = await client.GetContents("photos/2024");   // Result<RootDirectory>
```

Most applications use it through
[`Zafiro.FileSystem.SeaweedFS`](https://www.nuget.org/packages/Zafiro.FileSystem.SeaweedFS),
which exposes the Filer as an `IMutableFileSystem`. Experimental: no
automated tests.
