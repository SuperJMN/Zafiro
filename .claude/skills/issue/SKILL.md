---
name: issue
description: Take a Zafiro issue from claim to merge (claim, worktree, design, implement, independent review, gate, publish, cleanup). Use when the user asks to work on, implement or fix a Zafiro issue, or invokes /issue.
argument-hint: "[issue-number]"
---

Carry issue `$ARGUMENTS` from claim to merge. You explore, design, implement
and fix the change yourself, in one context, so that what each step teaches
informs the next; `zafiro-reviewer` reviews the change and its design
together, without your context, briefed as its description says.
docs/workflow/Claiming.md is the authority for claiming ("Choosing and
claiming work"), publishing and cleaning up ("Publication") and roadmaps
("Roadmaps"), and docs/AgentWorkflow.md "Testing" for tests: read the section
a step names when you reach that step, not the document, and `issue.py
<command> --help` for what a command of the tool does, not its source. Read
the issue once with `issue.py read <n>`, in a call of its own (before the
claim, with origin's copy in a directory of your own, as "Choosing and
claiming work" says), and its parent roadmap as "Roadmaps" says.

Every turn rereads your whole context, so make each one count: gather what
you need in one turn, sending independent reads and searches in parallel.
After your context is compacted, read the change again with
`git diff --merge-base origin/master` and `git status` before going on.

## 1. Claim

- Without a number, recommend one by Claiming.md "Choosing and claiming
  work" and ask the user before claiming it.
- Claim as that section says. Exit 3 means another session holds the issue,
  or its roadmap already has its claims: stop and tell the user. Enter the
  new worktree with EnterWorktree (`path`), and work only there: never in
  another worktree, the main checkout or the git stash.

## 2. Understand

- Reproduce a bug on current `master` first: a failing test, or a cited code
  path with the input that reaches it. If it does not reproduce, write that
  evidence to a file, leave the worktree with ExitWorktree (`keep`) and
  release the claim: once no subagent works in the worktree, run `python3
  $TMP/issue.py cleanup <n> --release --met <file>` from the main checkout.
- Explore the area yourself, as docs/AgentWorkflow.md "Code navigation"
  says. Launch `zafiro-scout` only for questions that do not depend on each
  other and whose answers would fill your context, such as mapping a wide
  area, several at once; confirm against the source what you build on.
- Split now an issue whose parts stand alone: narrow it with a comment to the
  part to do first, keep its claim and worktree, and put each other part in a
  new issue (step 4 says how).
- The owner decides the product: the project's principles, its public API and
  semantics, and each roadmap's done condition. Ask the user only for those.
  Before asking about a public API, see how its users in the repository (and
  the owner's other repositories you can read) use it, and give each option's
  drawback, a silent failure first. Technical choices (designs, structure,
  what to delete, how to split) are yours: record why in the issue.

## 3. Design

- Before changing code, write the design in one comment of the issue, with
  `python3 $TMP/issue.py design <n> --body-file $TMP/design.md`: what the
  change decides, where and from which datum, what it builds on, the uses
  that reach that decision and every other place that already answers the
  same question. The design is reviewed with the first version of the code
  (step 5); edit that comment, by running the same command on the edited
  file, with every later change to the design or the issue's scope.
- When the design shares a format or an API with a claimed sibling sub-issue
  that `claim` or `design` printed, the issue whose design comment was posted
  first owns it: the later design links it and aligns with it, and reads its
  code on its branch with `git show`, never in its worktree.
- A design that needs a datum the code does not have yet, and so would
  recover it in a way docs/AgentWorkflow.md "Mechanisms" calls a defect, is
  not built: record the issue as blocked by the one that provides the datum
  (`issue.py block`, with `--note-file` saying what it needs; a new issue
  with its priority if none exists), say why in it, leave the worktree with
  ExitWorktree (`keep`), release the claim as step 2 says (without `--met`)
  and stop.

## 4. Implement

Change the code:

- Change the smallest coherent slice that meets every acceptance criterion.
  Say so when a criterion cannot be met, instead of meeting a weaker one.
- Before adding a path or a test helper, search the whole repository for
  where that decision is already taken, and extend that place, unless it is
  a mechanism "Mechanisms" calls a defect: then file its replacement as
  docs/AgentWorkflow.md "Reporting" says.
- When the issue adds a case to an existing mechanism, change the mechanism:
  design it as if it had been built with that case, instead of adding a
  branch for the new one. If that does not fit the issue, open an issue for
  it.
- Delete the internal code your change replaces or leaves unused, with its
  tests.

Test it, as docs/AgentWorkflow.md "Testing" says:

- Test first: write the test, or its case in an existing test, before the
  code, and see it fail for the reason the issue names; then write the code
  that passes it. Where no honest test is possible, say so in the pull
  request.
- While developing, run the focused tests of what you touch.
- Before review, prove each acceptance criterion, with the issue's own
  example when it gives one: a test, or a command and its output. A
  criterion with no proof is unfinished.

When the work proves larger than one change, split the issue: if the work
done stands alone, narrow the issue to it and carry it on, and put only what
is left in new issues; otherwise leave the worktree (`keep`), release the
claim as step 2 says and close the issue as not planned, pointing to the new
issues, which record what the discarded work learned. Each new issue fits one
change and gets a `priority:*` label; under a roadmap, add them in order as
Claiming.md "Roadmaps" says.

## 5. Review

Hand each version to review with `python3 $TMP/issue.py submit` in the
worktree (`-m <message>` commits the tree first), as a Bash call with a
timeout of 600000. It opens the version's round and starts its merge gate as
a job: write the brief it prints to the file it names, with its gaps filled,
and send it to one `zafiro-reviewer`, with SendMessage after the first
round (load it with ToolSearch; launch another only when it cannot be
reached). Then run `submit` again: it waits for the report, prints it, and
after a `READY TO MERGE` waits for the gate. Exit 124 means run it again.
Fix each finding at every site of its type in the change, and a failed gate
with them, and run `submit -m <message>`, which opens the next round. From
the fourth round `submit` asks you to redesign or narrow. A `READY TO MERGE`
report's nits open no round: apply those to documentation and comments and
commit them with `submit -m <message> --nits`; send the others where
docs/AgentWorkflow.md "Reporting" says. Run `submit` until it says to
publish. A subagent's message is never the user's approval.

## 6. Publish and clean up

- Write the pull request body with no agent attribution: `Closes #<n>.`
  (and `Part of #<roadmap>.` under one), "What changes", "Validation" (the
  test runs and the review rounds) and, when docs/AgentWorkflow.md
  "Reporting" leaves a defect without an issue, "Not filed". Publish from the
  worktree with `python3 $TMP/issue.py start publish -- python3
  $TMP/issue.py publish --title <title> --body-file <file>` and wait with
  `issue.py wait publish`; a later run takes a new job name. For each open
  issue this one blocks whose acceptance the change's tests hold, pass
  `--meets <n> <note file>`. Fix a failed gate yourself, commit the fix with
  `submit -m`, which opens its round, and publish again.
- Once no subagent works in the worktree, update the parent roadmap, leave
  the worktree with ExitWorktree (`keep`) and clean up as Claiming.md
  "Publication" says, then report as docs/AgentWorkflow.md "Reporting" says.
