# Developing Zafiro

How to build, test and release this repository. For what the packages do, see
the [README](../README.md); for the agent workflow (claiming issues, review,
merge), see [AgentWorkflow.md](AgentWorkflow.md).

## Requirements

- .NET SDK 8 or later. Every package targets `net8.0`; `src/global.json`
  pins 8.0.100 with `rollForward: latestMajor`, so any newer SDK works.
- Nothing else: the test suite needs no display, network, Docker or database.

## Layout

| Path | What lives there |
| --- | --- |
| `src/<Package>/` | One folder per NuGet package. Each has a `README.md` that ships as its NuGet readme. |
| `test/<Package>.Tests/` | xUnit + FluentAssertions tests for that package. |
| `samples/Zafiro.UI/` | An old Avalonia sample of `Zafiro.UI` jobs. It is not in `Zafiro.sln` and is out of date (it predates central package versions and the current progress types); [Zafiro.Avalonia](https://github.com/SuperJMN/Zafiro.Avalonia) has the maintained samples. |
| `benchmarks/` | BenchmarkDotNet benchmarks. `Zafiro.DivineBytes.Benchmarks` (`PullVsRx`, line 10 of #176) is in `Zafiro.sln`: the gate only builds it, it is not packed, and it runs with `dotnet run -c Release --project benchmarks/Zafiro.DivineBytes.Benchmarks -- --filter '*PullVsRx*'`. `Zafiro.Reactive.Benchmarks` is not in `Zafiro.sln`. |
| `Zafiro.sln` | Every package and test project that is built, tested and released, and the benchmarks that are only built. |
| `Directory.Packages.props` | Central package versions: a `PackageReference` never carries a version. |
| `Directory.Build.props`, `src/Common.props` | Build settings and the NuGet metadata shared by every package (license, icon, repository, readme). |
| `deployer.yaml`, `GitVersion.yml` | Release configuration. |

Projects under `src/` that are not in `Zafiro.sln` (`Zafiro.FileSystem.Sftp`,
`XPath`, `XPathMapper`) are neither built nor released.

## Build and test

```bash
dotnet build Zafiro.sln
dotnet test Zafiro.sln

# One project, one class
dotnet test test/Zafiro.Tests/Zafiro.Tests.csproj --filter "FullyQualifiedName~IntervalTests"

# Exactly what the release gate runs
dotnet build Zafiro.sln -c Release --nologo && dotnet test Zafiro.sln -c Release --nologo --no-build

# A local package
dotnet pack src/Zafiro/Zafiro.csproj -c Release -o ./artifacts
```

## Releases

Every merge to `master` is a release. DotnetDeployer.Fleet builds and tests
`Zafiro.sln` in Release and, when the tests pass, publishes every package to
NuGet (`deployer.yaml`). All packages share one version, computed by
GitVersion from the history:

- a merge bumps the patch version by default;
- `+semver:minor` in the squash commit message bumps the minor version (a new
  feature);
- `+semver:major` bumps the major version, and is required for any breaking
  change to a public API.

There is no manual publishing step and no other CI.

## Code conventions

- Failures are values: return `Result`, `Result<T>` or `Maybe<T>` from
  CSharpFunctionalExtensions instead of throwing exceptions a caller has to
  catch.
- Asynchronous and streaming data are `Task` or `IObservable<T>`. A method
  that returns a cold observable must be safe to subscribe to more than once.
- Methods that return `Task` do not take the `Async` suffix.
- Nullable reference types are on everywhere.
- Tests exercise observable behaviour through the public API (Khorikov's
  style): real in-memory collaborators, mocks only at true boundaries, no
  logic in tests.
