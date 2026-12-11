# Zafiro.FileSystem.Dynamic

Contracts for directories whose contents are live
[DynamicData](https://github.com/reactivemarbles/DynamicData) change sets:
`IDynamicDirectory` exposes `Files` and `Directories` as
`IObservable<IChangeSet<…, string>>`, plus `AddOrUpdateFile` and `DeleteFile`.
`DynamicMixin` adds `AllFiles()` and `AllDirectories()` (recursive).

```
dotnet add package Zafiro.FileSystem.Dynamic
```

## What to expect

**Experimental.** The package holds interfaces only: there is no
implementation of `IDynamicDirectory` in Zafiro yet. For a working file-system
API, use
[`Zafiro.FileSystem.Mutable`](https://github.com/SuperJMN/Zafiro/tree/master/src/Zafiro.FileSystem.Mutable).
