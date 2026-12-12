# Agent Workflow

This index holds what every session needs and names the workflow document to
read when an activity applies; read only those your task touches. `AGENTS.md`
owns the project's principles. Each rule lives in one document, and the
others point to it.

| Read when you | Document |
| --- | --- |
| choose, claim, publish or clean up an issue, carry a roadmap, or need the labels | `docs/workflow/Claiming.md` |

## Code navigation

- Find definitions, literals, every spelling of a name, tests and
  documentation with `git grep`, bounded: `git grep -n -m <n> <pattern> --
  <path>`.
- Libraries live in `src/<Package>/`, their tests in `test/<Package>.Tests/`
  (`src/XPath.Tests` is the exception), samples in `samples/` and
  benchmarks in `benchmarks/`. `Zafiro.sln` at the root holds them all.
- Package versions are central (`Directory.Packages.props`); build settings
  are in `Directory.Build.props` and `src/Common.props`.
- The owner's code that consumes these packages, such as
  `/home/jmn/Repos/Zafiro.Avalonia`, shows how a public API is used: read it
  before changing one.

## Testing

- Focused run while developing: `dotnet test test/<Project>/<Project>.csproj
  --filter "FullyQualifiedName~<Class>" --blame-hang-timeout 60s
  --blame-hang-dump-type none`. A test that hangs then fails the run within
  the bound, which names it and writes no dump.
- The merge gate, which `issue.py` runs and which also gates every release
  (DotnetDeployer.Fleet builds and tests the whole solution on each merge to
  `master`, without the hang bound): `dotnet build Zafiro.sln -c Release --nologo && dotnet test
  Zafiro.sln -c Release --nologo --no-build --blame-hang-timeout 5m
  --blame-hang-dump-type none`. Test projects run in parallel
  there: a test that needs a display, a network, Docker or a given order
  fails the release.
- Tests use xUnit and FluentAssertions. Write them by Khorikov's principles
  (the `dotnet-testing-khorikov` skill): observable behaviour through the
  public API, real in-memory collaborators, mocks only at true boundaries,
  no branching logic in a test. Reactive code is tested by subscribing as a
  consumer would, including a second subscription and cancellation when the
  type promises cold or cancellable behaviour.
- Never test views (XAML or AXAML, bindings, controls, layout); test view
  models and domain code instead.

## Mechanisms

Recovering by reading text, or by guessing, a datum the system already had is
a defect, however small the patch that does it: an exception's message,
generated code or names parsed back, a heuristic such as "the first match".
The datum travels as data instead. For a new mechanism, look first at how a
well-established reference in the same domain does it; a design that departs
from it is justified in the issue. Existing code is not precedent: a
mechanism a change extends is judged as a new one.
In this repository the same applies to errors: a failure travels as a
`Result` or `Maybe` (CSharpFunctionalExtensions) with its cause, and is never
recovered from an exception's message.

## Reporting

A report says what changed, what was verified and what the user must decide,
naming issues, pull requests and files, in the user's language. Commits, pull
requests, issues and their comments are in English. A subagent's brief
repeats those rules, because its report reaches the user through its parent.

A defect or test gap that review finds within the issue's scope is fixed in
the same pull request. A finding within the scope of another open issue goes
to that issue with `python3 $TMP/issue.py note <issue> --from <n> --body-file
<file>`, never into its body. Outside both, a follow-up issue takes only a
regression of an earlier change; data loss, corruption or a crash; a defect
that a user, a sample or a test of the repository shows; two internal paths
that do the same thing (name both), a path nothing uses or a mechanism that
"Mechanisms" calls a defect; or a product question for the owner. It says why
in one sentence and, for a defect, how it reproduces, and gets a `priority:*`
label. Any other defect outside the scope gets one line in the pull request
body under "Not filed", where a later change to that code finds it.
