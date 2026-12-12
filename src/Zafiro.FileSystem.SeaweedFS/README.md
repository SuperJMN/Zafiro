# Zafiro.FileSystem.SeaweedFS

A [SeaweedFS](https://github.com/seaweedfs/seaweedfs) Filer as a Zafiro
[`IMutableFileSystem`](https://github.com/SuperJMN/Zafiro/tree/master/src/Zafiro.FileSystem.Mutable).
The HTTP client it uses ships separately as `Zafiro.FileSystem.SeaweedFS.Filer.Client`.

```
dotnet add package Zafiro.FileSystem.SeaweedFS
```

```csharp
using Zafiro.FileSystem.Mutable;
using Zafiro.FileSystem.SeaweedFS.Filer.Client;

var client = new SeaweedFSClient(new HttpClient { BaseAddress = new Uri("http://filer:8888") });
IMutableFileSystem fs = new Zafiro.FileSystem.SeaweedFS.FileSystem(client);

var root = await fs.GetDirectory(fs.InitialPath);   // the Filer's root
```

## What to expect

- **Experimental.** Its tests in this repository run against a mocked Filer
  client; none runs against a SeaweedFS server.
- `GetTemporaryDirectory` is not implemented and throws
  `NotImplementedException`.
