# Zafiro

Zafiro is a family of .NET libraries published as NuGet packages: the core
utilities (`Zafiro`: CSharpFunctionalExtensions helpers, reactive streams,
commands), `Zafiro.DivineBytes` (byte sources and containers), the
`Zafiro.FileSystem` abstraction and its backends, `Zafiro.UI` and
`Zafiro.UserStorage`. Its consumers are the owner's applications and
libraries, such as `Zafiro.Avalonia`. `docs/Development.md` describes the layout
and the commands in more detail.

## Project

- Failures travel as `Result` and `Maybe` (CSharpFunctionalExtensions), never
  as exceptions a caller must catch, and asynchronous or streaming data as
  Rx observables or tasks; a public API keeps the semantics its type
  promises (a cold observable can be subscribed twice, a disposable is
  disposed on every path).
- Every merge to `master` is a release: DotnetDeployer.Fleet builds and tests
  the whole solution and publishes the packages, with versions from
  GitVersion. A public API change is a change for every consumer: say it in
  the issue and the pull request.

<!-- batch-flow:begin -->
## Working in this repository

The live user request or issue defines the task. Current source and
executable tests describe implemented behaviour.

Before choosing or starting an issue, follow `docs/workflow/Claiming.md`
"Choosing and claiming work": other sessions share this machine, and
`tools/agent/issue.py` claims, publishes and cleans up an issue's work. Put
scratch files in a fresh directory of your own (`mktemp -d -p <session temp
dir>`, inside `$TMP` once claimed). In a worktree, run `git` as a plain
command with literal paths and write scripts or message bodies as files
rather than inline shell text.

Report to the user briefly, in the user's language and plain words; commits,
pull requests, issues and their comments are in English. Credit no AI agent
in anything published. `docs/AgentWorkflow.md` is the index of the workflow:
it holds what every session needs and names the document under
`docs/workflow/` to read when an activity applies. Change the rules of those
documents, of the agents in `.claude/agents/` and of the skills in
`.claude/skills/` in a change of their own, not inside a feature change.
Keep the rules few and short: a change of rules adds one only for a failure
that neither review nor a tool catches, and removes what it replaces.
<!-- batch-flow:end -->
