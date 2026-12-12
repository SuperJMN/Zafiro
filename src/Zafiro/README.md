# Zafiro

The core of the Zafiro family: extensions that make
[CSharpFunctionalExtensions](https://github.com/vkhorikov/CSharpFunctionalExtensions)
(`Result`, `Maybe`) and [System.Reactive](https://github.com/dotnet/reactive)
(`IObservable<T>`) work well together, plus a set of general-purpose
utilities.

```
dotnet add package Zafiro
```

Targets `net8.0`. Dependencies: CSharpFunctionalExtensions, System.Reactive,
DynamicData, Microsoft.Extensions.Http and .Logging, Serilog, NodaTime,
MoreLINQ and System.IO.Abstractions. No UI framework, no ReactiveUI.

## Map

| Namespace | What is in it |
| --- | --- |
| `Zafiro.CSharpFunctionalExtensions` | `Combine` for sequences of `Task<Result>`, `Map`, `Bind` and `SelectMany` over `IObservable<Result<T>>`, `Successes()`, `Failures()`, `Values()` for `Maybe`, `ToMaybe`, `AsMaybe`, `MapEach`. |
| `Zafiro.Reactive` | Rx operators: `ToSignal`, `ReplayLastActive`, boolean helpers (`Not`, `And`, `Trues`, `Falses`), null helpers (`NotNull`, `Null`). Bytes are not here: see [`Zafiro.DivineBytes`](https://github.com/SuperJMN/Zafiro/blob/master/src/Zafiro.DivineBytes/README.md). |
| `Zafiro.Settings` | `JsonSettings<T>`: typed settings in a JSON file, with `Get`, `Update`, `Reload` and an `IObservable<T> Changes`. A save replaces the file only once the JSON is whole, and a failed one keeps the previous file and leaves no other file behind. `AddSettings<T>` registers it in Microsoft DI. |
| `Zafiro` | `FileReplacement`: the atomic write of a file, through a temporary file that is moved over the destination once it is whole and deleted otherwise. `JsonSettingsStore` and the file writes of `Zafiro.DivineBytes` use it. |
| `Zafiro.ProgressReporting` | The progress model: `Progress` records `Proportional`, `Absolute`, `NotStarted`, `Completed`, `Unknown`. |
| `Zafiro.Commands` | `Command`: runs an operating-system process and returns its output as `Task<Result<string>>`. Not an MVVM command (those are in `Zafiro.UI`). |
| `Zafiro.Trees` | `ToTreeNodes` turns any hierarchy into `TreeNode<T>`s with path, parent and children. |
| `Zafiro.Intervals` | `Interval<T>`, overlaps, intersections and simplification; NodaTime bridges. |
| `Zafiro.Tables`, `Zafiro.DataAnalysis` | Labelled 2D tables, single-linkage clustering, heatmaps with dendrograms and force-directed graphs. |
| `Zafiro.Mixins` | Everyday extensions on enumerables, strings, dictionaries, tasks and reflection (`JoinWith`, `Flatten`, `AddOrReplace`…). |

## Results and observables

```csharp
using System.Reactive.Linq;
using CSharpFunctionalExtensions;
using Zafiro.CSharpFunctionalExtensions;

// Run a list of Result-returning operations; stop at the first failure.
// maxConcurrency defaults to 1 (sequential).
IEnumerable<Func<Task<Result<int>>>> work = ids.Select(id => (Func<Task<Result<int>>>)(() => Fetch(id)));
Result<IEnumerable<int>> all = await work.Combine(maxConcurrency: 4);

// Map and Bind over observables of Result: failures flow through untouched.
IObservable<Result<string>> inputs = Observable.Return(Result.Success("42"));
IObservable<Result<int>> numbers = inputs
    .Map(text => text.Trim())
    .Bind(text => int.TryParse(text, out var n) ? Result.Success(n) : Result.Failure<int>($"'{text}' is not a number"));

// Split a stream of results.
numbers.Successes().Subscribe(value => Console.WriteLine(value));
numbers.Failures().Subscribe(error => Console.WriteLine(error));

// Nullable to Maybe
Maybe<int> maybe = ((int?)3).ToMaybe();
```

## Reactive helpers

```csharp
using Zafiro.Reactive;

IObservable<bool> canSave = isBusy.Not().And(isValid);
IObservable<Unit> saved = saveResults.ToSignal();        // drop the value, keep the timing
IObservable<Status> status = expensive.ReplayLastActive(); // Replay(1).RefCount()
```

## Settings

```csharp
using Zafiro.Settings;

public record Preferences(bool DarkMode, int Volume);

using var settings = new JsonSettings<Preferences>(
    "/home/me/.config/myapp/settings.json",
    new JsonSettingsStore(),
    () => new Preferences(DarkMode: true, Volume: 7));

Result<Preferences> current = settings.Get();
Result updated = settings.Update(p => p with { Volume = 10 });
settings.Changes.Subscribe(p => Console.WriteLine($"Volume is now {p.Volume}"));
```

For settings stored through `Zafiro.UserStorage` (including the browser), see
`UserStorageSettingsStore` in that package.

## Processes

```csharp
using Zafiro.Commands;

Result<string> output = await new Command(Maybe<Serilog.ILogger>.None).Execute("git", "--version");
```

## What to expect

- **Maintained and tested:** the `Result`/observable helpers, `Combine`,
  `Settings`, `Trees`, `Intervals`, `Tables` and clustering.
- **Removed in this major:** `Zafiro.Actions`, `Zafiro.Works`, `Zafiro.Values`,
  `Zafiro.TopologicalSorting`, `Zafiro.Testing` and several small root-level
  types that had no consumer, and the byte helpers of `Zafiro.Reactive`
  (the stream readers, the asynchronous `Using`, `WriteTo` and `ToStream` over
  observables of bytes), which `Zafiro.DivineBytes` replaces. Progress is
  `Zafiro.ProgressReporting` and the jobs in `Zafiro.UI`.
- **Name collisions.** `Not`, `ToSignal` and a few others exist in more than
  one Zafiro namespace. Import only the namespaces you need.
- **Query syntax over `IObservable<Result<T>>`.** `from x in a from y in b
  select …` uses Zafiro's `SelectMany`, but when the `select` expression would
  also compile against plain Rx (with `x` and `y` as `Result`s, as in string
  interpolation), C# reports an ambiguous call. Use `Map` and `Bind` then.
- **No test helpers in the package.** `Microsoft.Reactive.Testing` is no
  longer a dependency: a test project that uses `TestScheduler` references it
  itself.
