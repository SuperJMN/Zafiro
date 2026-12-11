# Claiming and publishing work

How to choose, claim, publish and clean up an issue, how roadmaps work, and the
labels.

## Choosing and claiming work

Several sessions share this machine and repository. `tools/agent/issue.py`,
configured by `tools/agent/flow.json`, claims, reviews, gates, publishes and
cleans up an issue's work. The main checkout can be behind, so run origin's
copy. `claim` makes the issue's directory `/tmp/zafiro-<issue>-<name>` afresh
with origin's `issue.py` and `flow.json` and prints it: that directory is
`$TMP` from then on. Before a claim, copy both files into a directory of your
own (in Claude Code, a `mktemp -d -p` directory in the scratchpad):

```bash
git fetch -q origin
git show origin/master:tools/agent/issue.py > <dir>/issue.py
git show origin/master:tools/agent/flow.json > <dir>/flow.json
python3 <dir>/issue.py claim <issue> <name>
```

When GitHub cannot be reached, `claim` fails; claim by hand then:

1. Skip an issue labelled `agent:claimed`, or with a worktree or branch of
   its number (`git fetch --prune`, `git worktree list`, `git branch -a`):
   another session holds it.
2. A claim is the `agent:claimed` label and a comment naming the branch and
   worktree. Work that is abandoned is released with `issue.py cleanup
   <issue> --release`, run by the session that holds it: it removes what is
   merged, keeps what holds work, removes the label and says so in a comment,
   so that a later `claim` takes that work up. With `--met <file>`, for an
   issue `master` already meets, it first closes the issue with that file,
   the evidence, as its comment.
3. Work in `.claude/worktrees/<issue>-<name>` on `agent/<issue>-<name>`, from
   a freshly fetched `origin/master`. Never edit or remove another session's
   worktree or branch, and never move a worktree.

Priority decides: `priority:high`, then `medium`, then `low`; within one
priority, bugs before features. Within a `roadmap`, follow its order, which
wins over bugs before features. An issue labelled `later` is parked by the
owner: do not start it unless the user asks. Every new issue gets a
`priority:*` label, or `later` when the owner parks it. When an issue has to
wait for another, record it as a GitHub dependency with `python3 $TMP/issue.py
block <n> --by <blocker>`; when it needs something of the blocker, add
`--note-file <file>` saying what, which leaves that note on the blocker.

## Publication

`issue.py submit` hands each version to review and starts its merge gate
(`flow.json`'s `gate`, in a detached checkout of its own) as a job;
`issue.py publish --title <title> --body-file <file>`, run in the worktree on
committed work that the last review called `READY TO MERGE`, merges
`origin/master` if it moved, runs the gate on the final code (none when a
gate already passed on the same code and `master`), pushes, adds the
production lines to the PR body, squash-merges and closes the issue. It keeps
trying a merge GitHub has not done yet for about 15 minutes; when it gives
up, run it again later, never merge by hand. Publishes and gates run one at a
time on the machine. `issue.py cleanup <issue>`, run from outside the
worktree, removes the worktree, the branches and the issue's directory, and
fast-forwards the main checkout. Run neither while a subagent still works in
that worktree.

- An issue with tests (documentation alone has none), a passing gate and a
  clean independent review is merged without asking again. The review is
  defect-first, by a `zafiro-reviewer` without the author's context.
- Never run `git config` in a worktree: it writes the configuration every
  checkout shares. A value for one command goes in `git -c`.
- Update the parent roadmap when a sub-issue merges, as "Roadmaps" says,
  before `cleanup`, which removes the issue's directory and its `issue.py`.

## Claude Code and batch

In Claude Code, `/issue <n>` runs this cycle: one session explores, designs,
implements and fixes the change, and the `zafiro-reviewer` subagent reviews
it without that session's context. The `batch` workflow
(`.claude/workflows/batch.js`) runs `/issue` over the backlog
(`{ max: <merges> }`), a roadmap (`{ roadmap: <n> }`) or the issues the owner
names (`{ issues: [<n>, ...] }`), in up to two lanes (`lanes: 1 | 2`), each
issue in a fresh headless session (`claude -p`, without auto-memory) on Opus,
or on Fable when the issue is labelled `model:fable`. A `zafiro-scout` picks
each issue among the candidates `issue.py pick` prints. In a roadmap run, a
lane that finds no free sub-issue carries a backlog issue meanwhile, unless
the run has `backlog: false`. A lane waits on its session with `issue.py
watch`, which ends a session whose transcripts have not changed for 20
minutes; a session that ends without its result is resumed once. After each
session `issue.py usage` gives its hours, tokens, cost and review rounds.
Every 8 sessions and at the end, a retrospective reads the sessions'
transcripts and files at most one `layer:workflow` issue for a change to the
agents' environment that recurs; every 8 merges, and at once after an alarm
on the run's trajectory (a chain of issues opened by issues, more than 0.7
new issues per merge, a roadmap that does not shrink), a design review on the
other model reads the merged pull requests and may file root-cause issues,
block symptom issues on them, or stop the run for an owner's decision.
`batch` needs the allow rule `Bash(claude -p:*)` in the main checkout's
`.claude/settings.local.json`, which stays out of the versioned settings, so
sessions in worktrees cannot start sessions unasked.

## Roadmaps

A roadmap is an issue labelled `roadmap` whose body holds its goal and its
done condition: each line of the done condition is a command with its bound
(a test filter with a minimum count of passing tests, a benchmark with a
threshold, a search that finds nothing); "every sub-issue is closed" is not a
line of it. The owner decides the done condition. `batch` carries one with
`{ roadmap: <n> }`.

- Its sub-issues are its GitHub sub-issues, and their native order, the one
  GitHub shows, is the roadmap's order. An issue belongs to one roadmap;
  what it waits for in another is a `blocked_by` link. Read the roadmap's
  body, its sub-issues, and its state comment with the comments updated
  since, which `python3 $TMP/issue.py roadmap-state <roadmap>` prints.
- The next sub-issue is the first open one, by priority and then the
  roadmap's order, that has no open blocker. A sub-issue another session
  holds is its lane: skip it and what it blocks. At most `roadmap_claims`
  (`flow.json`) sub-issues of a roadmap are claimed at once: `claim` refuses
  more (exit 3).
- An issue joins the roadmap when the done condition does not hold without
  it (a part of a split sub-issue, or a follow-up that "Reporting" files),
  when it is a regression the roadmap's work introduced, or when the owner
  asks; its comment names the line of the done condition it serves. Add it
  with `python3 $TMP/issue.py roadmap-add <roadmap> <issue> --after <m>`,
  never by hand; a part of a split goes right after the sub-issue it came
  from, with that sub-issue's priority. Other follow-ups stay outside.
- After each merge or split of a sub-issue, update the roadmap's state
  comment: print it with `roadmap-state <roadmap>`, write its body whole to a
  new file, folding in the decisions of the newer comments, and write it
  with `roadmap-state <roadmap> --body-file <file>`, which refuses a body
  over 3000 bytes. It holds only what neither the code nor GitHub holds: the
  owner's decisions not yet in the roadmap's body, measured pitfalls, what a
  later sub-issue now owns, and whether the closing check ran.
- When every sub-issue is closed, and unless the state comment says it ran,
  the closing check briefs a `zafiro-scout` with the merged pull requests
  to list internal paths they added that duplicate another, that nothing
  uses any more, or that "Mechanisms" calls a defect. If it finds any, it
  adds a sub-issue for each; otherwise it runs the done condition's commands
  and closes the roadmap if they hold.

## Labels

`agent:claimed`, `roadmap`, `later`, `bug`, `enhancement`, `documentation`,
`model:fable`, `layer:workflow` and `priority:high|medium|low`; `python3
tools/agent/issue.py labels` creates the missing ones.

`model:fable` makes `batch` run the issue's `/issue` session, its reviewer
included, on Fable instead of Opus. The owner or the coordinating session
applies it, and so does an agent that files an issue whose work is a
mechanism's redesign, or a public API or semantics decision.
`layer:workflow` marks work on the agents' environment, which `batch`'s
retrospectives file and judge: a backlog pick leaves it out unless it is a
bug, and a run takes ripe flow issues within a budget of one per ten merges.
