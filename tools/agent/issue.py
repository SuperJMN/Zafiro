#!/usr/bin/env python3
"""Read an issue; claim, review, gate, publish and clean up the work on it; add issues to a roadmap, read and write a
roadmap's state comment, write an issue's design comment, record what blocks an issue and leave a finding on another
open issue, as docs/workflow/Claiming.md says. tools/agent/flow.json, beside this file, configures it for the
repository: its name, the default branch and the merge gate.

Run the copy on origin's default branch, because the main checkout can be behind: only cleanup moves it, and only when
it is clean on that branch. claim copies it, with flow.json, into the issue's directory /tmp/<slug>-<issue>-<name>
($TMP below) and prints that directory; run the copy from the checkout or worktree you work in. Its GitHub commands
(read, design, roadmap-add, roadmap-state, block, note) also run from the issue's directory. Before a claim, copy both
files into a directory of your own:

  git fetch -q origin
  git show origin/<branch>:tools/agent/issue.py > $TMP/issue.py
  git show origin/<branch>:tools/agent/flow.json > $TMP/flow.json
  python3 $TMP/issue.py claim 1298 bank-crossing
  python3 $TMP/issue.py submit -m "Fix ..."
  python3 $TMP/issue.py submit
  python3 $TMP/issue.py submit -m "Apply the review's nits" --nits
  python3 $TMP/issue.py submit --choice redesign --why-file $TMP/why.md
  python3 $TMP/issue.py start publish -- python3 $TMP/issue.py publish --title "..." --body-file pr.md
  python3 $TMP/issue.py wait publish
  python3 $TMP/issue.py cleanup 1298
  python3 $TMP/issue.py cleanup 1298 --release [--met $TMP/met.md]
  python3 $TMP/issue.py roadmap-add 1354 1570 --after 1562
  python3 $TMP/issue.py roadmap-state 1354 [--body-file state.md]
  python3 $TMP/issue.py block 1570 --by 1562 [--note-file needs.md]
  python3 $TMP/issue.py read 1570 [--comments 3 4]
  python3 $TMP/issue.py design 1570 --body-file $TMP/design.md
  python3 $TMP/issue.py note 1629 --from 1570 --body-file finding.md
  python3 tools/agent/issue.py pick --roadmap 1354 --exclude 1562 --running 1570
  python3 $TMP/issue.py watch <session id>
  python3 $TMP/issue.py usage <session id> [--json]
  python3 tools/agent/issue.py labels

Each command's --help says what it does, where it runs and what it refuses.

Exit codes: 0 done, 1 the gate, a review or a git or gh step failed, 2 bad usage or a precondition does not hold (the
message says which), 3 the work is taken (another session holds the issue, or its roadmap already has its claims), 4
merging the default branch conflicts, 124 a wait ran out: run the command again.
"""

from __future__ import annotations

import sys

# Run as a script, issue.py sits in $TMP among the session's own scripts: drop its directory from the import path, as
# `python3 -P` does, so a file there named like a module cannot load in that module's place.
if __name__ == "__main__" and not sys.flags.safe_path:
    del sys.path[0]

import argparse
import contextlib
import fcntl
import json
import os
import re
import shutil
import signal
import subprocess
import tempfile
import textwrap
import time
from collections.abc import Sequence
from dataclasses import dataclass
from datetime import datetime
from pathlib import Path

ACCOUNTS = {
    "claim": """\
claim, from any checkout, checks that the work is free and starts it:
- the issue must be open, without agent:claimed, and with no worktree or branch of its number on this machine or on
  origin, except work a released claim kept (below) (exit 3 otherwise);
- when its parent is a roadmap, fewer than roadmap_claims (flow.json, 2 by default) of the roadmap's open sub-issues
  may be labelled agent:claimed (exit 3 otherwise);
- it makes the issue's directory /tmp/<slug>-<issue>-<name> afresh with origin's copies of issue.py and flow.json and,
  in the file repository, the GitHub repository, so that the copy's gh calls need no checkout, and prints it;
- it labels the issue agent:claimed, comments with the branch (first line <!-- claim -->), and creates the worktree
  .claude/worktrees/<issue>-<name> on agent/<issue>-<name> from a freshly fetched origin default branch;
- work a released claim kept (cleanup --release) is the issue's one agent branch, with no session in its worktree,
  when the last of the issue's claim and release comments is a release: claim takes it up, keeps its branch and name,
  and merges the default branch into it when that merges cleanly;
- under a roadmap, it prints each other claimed sub-issue, its branch and its design comment, so that a design that
  shares a format with it starts from it.
A machine-wide lock keeps two sessions from claiming at the same time.
""",
    "pick": """\
pick, from any checkout, prints what a batch pick chooses from, as one JSON object on one line, read from GitHub's
labels, dependencies and sub-issue lists and git's worktrees and branches, never from an issue's text:
- at: the epoch seconds;
- room: whether the machine has more than room_memory_gb (flow.json, 4 by default) of memory available;
- scope: its name and, with --roadmap, the roadmap's open sub-issues, how many of them a running Claude Code session
  works on outside --running (held), and whether it is done (none open);
- candidates: the first five free issues of the scope, in order, with number, title, labels and roadmap (0 for none),
  and more, how many follow. An issue is left out when it is labelled later, is claimed (agent:claimed, or work that
  is not kept by a release), has an open blocker, or is named in --exclude or --running; a roadmap is never a
  candidate. left_out counts them by reason. The default scope is the backlog: the issues outside every open roadmap
  and, of each open roadmap, the sub-issue it would give next, ordered by priority (high, medium, low, none), then
  bugs first, then the older first, without flow work (layer:workflow and not bug); --outside drops one roadmap's
  sub-issues. With --roadmap, that roadmap's free sub-issues by priority, then its order. With --issues, the free
  ones among those, flow work included. A roadmap that already has its claims gives none;
- busy: each open issue's worktree outside --running, whether a session works in it, and the files it changes.
""",
    "submit": """\
submit, in an issue's worktree, carries a version of the change from a commit to its review and its merge gate. Each
run takes the steps the issue's state asks for until one needs the author, prints what the author owes and exits;
after --seconds it exits 124 and the next run takes up the same state. Its record is submit.json in the issue's
directory. A version is a commit, its review round and its gate.
- With -m it first commits the whole tree (git add --all). With --nits too, the commit only applies the nits of the
  last round's READY TO MERGE report: it joins that version, opens no round, and the version's gate starts again.
  After a NOT READY report, -m with nothing to commit makes an empty commit, so that a round opens on findings the
  author declines (the brief says why).
- While the last round's report (review-<v>.md, which the reviewer writes) is not written, it waits for it, then prints
  it. A report that says NOT READY exits 1: fix each finding at every site of its type and run submit -m.
- After a READY TO MERGE report on HEAD, it waits for the version's gate job (gate-<n>) and says to publish when it
  passed; a failed gate exits 1 (fix it with submit -m, which opens a round), a merge conflict 4.
- Otherwise it opens version <v> on HEAD: the tree must be clean, HEAD must have commits on top of the default branch
  and must merge with it (exit 4 otherwise, naming the paths: merge it and commit the merge with submit -m). It
  starts the version's gate job, stopping an earlier gate of the issue that still runs, and prints the round's brief
  with gaps, which the author writes to brief-<v>.md with its gaps filled and sends to the reviewer.
From round 4 on, after a report that did not say READY TO MERGE, another patch is not a round: it needs --choice
(redesign or narrow) and --why-file, which it writes on the issue before it opens the round.
""",
    "gate": """\
gate <commit>, run inside the issue's worktree as submit's job gate-<n>, runs the merge gate on the commit merged
with the origin default branch, as publish would test it. It exits 4 when that merge conflicts.
""",
    "publish": """\
publish, run inside the issue's worktree on committed work, refuses unless submit's last version had a READY TO
MERGE report and HEAD holds nothing since it but commits of the default branch and clean merges of it (a merge that
resolves a conflict needs a round: commit it with submit -m). It merges the origin default branch
into the branch when it moved (a conflict exits 4), runs the merge gate on that final code (flow.json's gate, in a
detached checkout of its own, under a machine-wide lock; none when a gate already passed on the same tree and default
branch), pushes, opens or reuses the pull request (its body gets the production lines), squash-merges exactly the
tested commit, closes the issue and removes agent:claimed. While GitHub has not merged yet and the pull request can
merge, it tries again for about 15 minutes; then run it again later, never merge by hand.
With --meets <issue> <note file>, once per issue, it also closes an open issue that the branch's issue blocks and
whose acceptance the change's tests hold, leaving the note on it.
""",
    "lines": """\
lines prints the production lines (flow.json's production paths and extensions, outside test directories) that this
worktree adds and removes against its merge base with the default branch; publish adds that line to the pull request.
""",
    "cleanup": """\
cleanup, run from outside the worktree, removes the worktree, the local and remote branch, agent:claimed and the
issue's directory once a merged pull request contains both branch tips and the worktree has no uncommitted change.
With --release, the session that holds the issue lets it go unmerged (blocked, not reproduced, split): it also accepts
tips the default branch already contains, and when the worktree or a tip holds work it keeps them, removes
agent:claimed and comments on the issue (first line <!-- release -->) with what it kept, so that a later claim takes
it up. With --met <file> too, it first closes the issue as completed with that file, the evidence, as its comment.
After a removal it fast-forwards the main checkout's default branch when it is checked out and clean.
""",
    "roadmap-add": """\
roadmap-add makes an issue a sub-issue of a roadmap and moves it right after another of its sub-issues in GitHub's
native order, which is the roadmap's order. It refuses before writing when --after is not a sub-issue of the
roadmap or the issue has another parent.
""",
    "roadmap-state": """\
roadmap-state prints a roadmap's state comment (first line <!-- roadmap-state -->) and the comments updated since.
With --body-file it writes the file as that comment, creating it or replacing the oldest and deleting the others; a
body over 3000 bytes is refused.
""",
    "design": """\
design writes the body file as the issue's design comment (first line <!-- design -->): it creates it, or replaces
its body. Under a roadmap it then prints the other claimed sub-issues as claim does.
""",
    "read": """\
read prints an issue in one call: a header (title, state, labels, parent), its body and its comments, numbered K/N
oldest first. Over 25000 bytes the older comments go by their first line, with the command that prints them whole
(--comments K ...).
""",
    "block": """\
block records the GitHub dependency "issue is blocked by blocker". With --note-file it also leaves the file on the
blocker, as note does.
""",
    "note": """\
note leaves a finding that belongs to another open issue on it, as one comment that starts "From #<source>:".
""",
    "start": """\
start, in an issue's worktree, runs a command detached from the call that starts it, as a job of the issue: its
output goes to jobs/<name>/log in the issue's directory and its exit code to jobs/<name>/exit. The command follows
`--`. A name is used once per issue.
""",
    "wait": """\
wait returns when the named job ends, printing the log's last lines and `<name> exited with <code>`, and returns the
job's code. After --seconds with the job still running it exits 124: run it again. Run it as a Bash call with a
timeout of 600000.
""",
    "watch": """\
watch <session>, from any directory, is how batch waits on a headless session it started: the claude process whose
arguments hold the session id. It returns 0 once that ended, 124 after --seconds with it running, and 3 when none of
the session's transcripts changed for 20 minutes the machine was awake: it then ends the session (a stall).
""",
    "usage": """\
usage prints one line for a Claude Code session: its wall-clock hours, the hours it waited on jobs alone and the
minutes submit waited for the reviewer's reports, tokens per model, the cost at API prices, the review rounds submit
opened and the scouts it launched. --json prints one object with line, cost, reviews, scouts, hours, waiting, review
(in hours) and ended. batch runs it after each session.
""",
    "labels": """\
labels creates the labels the flow uses that the repository lacks.
""",
    "enter-check": """\
enter-check is EnterWorktree's PreToolUse hook (.claude/settings.json): it stops a call to enter the directory the
shell is already in, which EnterWorktree would refuse, and says to cd to the main checkout first.
""",
}

CONFIG_FILE = "flow.json"
CONFIG_PATH = "tools/agent/flow.json"
SCRIPT_PATH = "tools/agent/issue.py"
DEFAULTS = {
    "branch": "master",
    "gate_env": {},
    "production": {"paths": ["src"], "extensions": []},
    "test_pattern": r"(^|/)[^/]*Test(s|ing|Support|Fixture)[^/]*(/|$)|(^|/)tests?(/|$)",
    "roadmap_claims": 2,
    "room_memory_gb": 4,
}
CLAIM_LABEL = "agent:claimed"
ROADMAP_LABEL = "roadmap"
LATER_LABEL = "later"
BUG_LABEL = "bug"
FLOW_LABEL = "layer:workflow"
FABLE_LABEL = "model:fable"
PRIORITY_LABELS = ("priority:high", "priority:medium", "priority:low")
LABELS = {
    CLAIM_LABEL: ("5319e7", "A session works on this issue"),
    ROADMAP_LABEL: ("0e8a16", "Goal with a done condition; its sub-issues are its order"),
    LATER_LABEL: ("cfd3d7", "Parked by the owner"),
    FLOW_LABEL: ("fbca04", "Work on the agents' environment"),
    FABLE_LABEL: ("d93f0b", "Run its session on Fable"),
    "priority:high": ("b60205", "Do first"),
    "priority:medium": ("e99695", "Do after high"),
    "priority:low": ("f9d0c4", "Do last"),
    BUG_LABEL: ("d73a4a", "Something is not working"),
    "enhancement": ("a2eeef", "New feature or request"),
    "documentation": ("0075ca", "Documentation"),
}
WORKTREES = Path(".claude/worktrees")
BRANCH_PREFIX = "agent/"
NAME = re.compile(r"[a-z0-9]+(?:-[a-z0-9]+)*")
ISSUE_BRANCH = re.compile(r"agent/(\d+)-")
ISSUE_DIRECTORIES = Path("/tmp")
REPOSITORY_FILE = "repository"
JOB_NAME = re.compile(r"[A-Za-z0-9][A-Za-z0-9._-]*")
WAIT_SECONDS = 540
POLL_SECONDS = 1
WATCH_SECONDS = 270
APPEAR_SECONDS = 30
STALL_SECONDS = 20 * 60
STOP_GRACE = 30
STALLED = 3
LOG_TAIL_LINES = 40
PROC = Path("/proc")
SESSION_COMMAND = "claude"
STATE_MARKER = "<!-- roadmap-state -->"
DESIGN_MARKER = "<!-- design -->"
CLAIM_MARKER = "<!-- claim -->"
RELEASE_MARKER = "<!-- release -->"
STATE_CAP = 3000
READ_CAP = 25_000
PICK_SHOWN = 5
GITHUB_ATTEMPTS = 5
GITHUB_PAUSE_SECONDS = 20
GATE_ROUNDS = 3
FREE_ROUNDS = 3
ROUND_CHOICES = ("redesign", "narrow")
READY = "READY TO MERGE"
SUBMIT_RECORD = "submit.json"
GATE_RECORD = "gate-passed.json"
GATE_FAILED = "gate-failed.json"
GATE_LOG = "gate.log"
GATE_FAILED_LOG = "gate-failed.log"
MERGE_CONFLICTS = 4
MERGE_TRIES = 30
MERGE_PAUSE_SECONDS = 30
MERGE_BLOCKED = ("BEHIND", "BLOCKED", "DIRTY", "DRAFT")
# API prices in dollars per million tokens; a cache write costs 1.25 times the input (five minutes) or 2 times (one hour).
PRICES = {
    "claude-opus-5-5": {"input": 4, "cache_read": 0.20, "output": 20},
    "claude-sonnet-5-5": {"input": 2, "cache_read": 0.20, "output": 10},
    "claude-haiku-5-5": {"input": 0.10, "cache_read": 0.01, "output": 0.50},
    "claude-fable-5-2": {"input": 8, "cache_read": 0.20, "output": 40},
}
PROJECTS = Path.home() / ".claude" / "projects"
JOB_WAITS = "flow-job-waits.jsonl"
REVIEWS = "flow-reviews.jsonl"
OPERATION_MARKERS = ("MERGE_HEAD", "rebase-merge", "rebase-apply", "CHERRY_PICK_HEAD", "REVERT_HEAD", "sequencer")


class Refused(Exception):
    """A precondition does not hold; the message tells the agent what to do."""

    def __init__(self, message: str, code: int = 2) -> None:
        super().__init__(message)
        self.code = code


class Stopped(Exception):
    """A SIGTERM reached a job that cleans up after itself."""


# flow.json


_config: dict | None = None


def config() -> dict:
    """The repository's flow.json: the copy beside this file, else origin's, read from the checkout the command runs in."""
    global _config
    if _config is None:
        beside = Path(__file__).resolve().parent / CONFIG_FILE
        try:
            text = beside.read_text(encoding="utf-8") if beside.is_file() else \
                subprocess.run(["git", "show", f"origin/HEAD:{CONFIG_PATH}"], capture_output=True, text=True, check=True).stdout
        except subprocess.CalledProcessError:
            raise Refused(f"No {CONFIG_FILE} beside {Path(__file__).resolve()} nor on origin: copy {CONFIG_PATH} from origin's default "
                          "branch beside issue.py.") from None
        loaded = json.loads(text)
        missing = [key for key in ("project", "slug", "gate") if not loaded.get(key)]
        if missing:
            raise Refused(f"{CONFIG_FILE} lacks {', '.join(missing)}.")
        _config = {**DEFAULTS, **loaded}
    return _config


def default_branch() -> str:
    return config()["branch"]


def upstream() -> str:
    return f"origin/{default_branch()}"


def lock_path(name: str) -> Path:
    return ISSUE_DIRECTORIES / f"{config()['slug']}-{name}.lock"


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(prog="issue.py", description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="command", required=True)

    def command(name: str, **options) -> argparse.ArgumentParser:
        return commands.add_parser(name, description=ACCOUNTS[name], formatter_class=argparse.RawDescriptionHelpFormatter, **options)

    claim_parser = command("claim", help="claim an issue and create its worktree")
    claim_parser.add_argument("issue", type=int)
    claim_parser.add_argument("name", help="a few lowercase words joined by hyphens, e.g. bank-crossing")
    gate_parser = command("gate", help="submit's job gate-<n>: the merge gate on a commit")
    gate_parser.add_argument("commit")
    publish_parser = command("publish", help="gate, push, open and squash-merge the current branch")
    publish_parser.add_argument("--title", required=True, help="pull request title, in English")
    publish_parser.add_argument("--body-file", required=True, type=Path, help="pull request body")
    publish_parser.add_argument("--meets", nargs=2, action="append", default=[], metavar=("ISSUE", "NOTE"),
                                help="also close this open issue the branch's issue blocks, whose acceptance the change's tests hold")
    cleanup_parser = command("cleanup", help="remove a merged issue's worktree and branches")
    cleanup_parser.add_argument("target", help="issue number or agent/ branch name")
    cleanup_parser.add_argument("--release", action="store_true", help="let the issue go unmerged, keeping work that is not merged")
    cleanup_parser.add_argument("--met", type=Path, metavar="COMMENT", help="with --release: close the issue as met, with this evidence")
    command("lines", help="print the production lines this worktree adds and removes")
    roadmap_parser = command("roadmap-add", help="make an issue a sub-issue of a roadmap, right after another")
    roadmap_parser.add_argument("roadmap", type=int)
    roadmap_parser.add_argument("issue", type=int)
    roadmap_parser.add_argument("--after", required=True, type=int)
    state_parser = command("roadmap-state", help="print or write a roadmap's state comment")
    state_parser.add_argument("roadmap", type=int)
    state_parser.add_argument("--body-file", type=Path)
    read_parser = command("read", help="print an issue's header, body and comments")
    read_parser.add_argument("issue", type=int)
    read_parser.add_argument("--comments", type=int, nargs="+", metavar="K")
    design_parser = command("design", help="write the issue's design comment")
    design_parser.add_argument("issue", type=int)
    design_parser.add_argument("--body-file", required=True, type=Path)
    block_parser = command("block", help="record that an issue is blocked by another")
    block_parser.add_argument("issue", type=int)
    block_parser.add_argument("--by", required=True, type=int, dest="blocker")
    block_parser.add_argument("--note-file", type=Path)
    note_parser = command("note", help="leave a finding on another open issue")
    note_parser.add_argument("issue", type=int)
    note_parser.add_argument("--from", required=True, type=int, dest="source")
    note_parser.add_argument("--body-file", required=True, type=Path)
    pick_parser = command("pick", help="print what a batch pick chooses from")
    pick_scope = pick_parser.add_mutually_exclusive_group()
    pick_scope.add_argument("--roadmap", type=int)
    pick_scope.add_argument("--outside", type=int, metavar="ROADMAP")
    pick_scope.add_argument("--issues", type=int, nargs="+", metavar="N")
    pick_parser.add_argument("--exclude", type=int, nargs="*", default=[], metavar="N")
    pick_parser.add_argument("--running", type=int, nargs="*", default=[], metavar="N")
    usage_parser = command("usage", help="print a Claude Code session's hours, tokens, cost and review rounds")
    usage_parser.add_argument("session")
    usage_parser.add_argument("--projects", type=Path)
    usage_parser.add_argument("--json", action="store_true")
    start_parser = command("start", usage="%(prog)s name -- command ...", help="run a command detached, as a job of this issue")
    start_parser.add_argument("name")
    start_parser.add_argument("misplaced", nargs=argparse.REMAINDER, help=argparse.SUPPRESS)
    submit_parser = command("submit", help="carry this issue's version to review and gate, and say what the author owes")
    submit_parser.add_argument("-m", "--message", help="commit the whole tree with this message first")
    submit_parser.add_argument("--nits", action="store_true", help="with -m: the commit only applies a READY TO MERGE report's nits")
    submit_parser.add_argument("--choice", choices=ROUND_CHOICES)
    submit_parser.add_argument("--why-file", type=Path)
    submit_parser.add_argument("--seconds", type=float, default=WAIT_SECONDS)
    wait_parser = command("wait", help="wait for a job of this issue to end")
    wait_parser.add_argument("name")
    wait_parser.add_argument("--seconds", type=float, default=WAIT_SECONDS)
    watch_parser = command("watch", help="wait for a headless session to end, ending it when it stalls")
    watch_parser.add_argument("session")
    watch_parser.add_argument("--seconds", type=float, default=WATCH_SECONDS)
    command("labels", help="create the labels the flow uses")
    command("enter-check", help="EnterWorktree's PreToolUse hook")
    # start's job wrapper: run-job <exit file> -- <command>.
    if argv[:1] == ["run-job"] and argv[2:3] == ["--"]:
        return run_job(Path(argv[1]), argv[3:])
    separator = argv.index("--") if argv[:1] == ["start"] and "--" in argv else len(argv)
    args = parser.parse_args(argv[:separator])

    try:
        if args.command == "start":
            return start(Path.cwd(), args.name, [] if args.misplaced else argv[separator + 1:])
        if args.command == "wait":
            return wait(Path.cwd(), args.name, args.seconds)
        if args.command == "submit":
            if args.nits and args.message is None:
                submit_parser.error("--nits commits the nits, so it needs -m")
            return submit(Path.cwd(), args.message, args.nits, args.choice, args.why_file, args.seconds)
        if args.command == "watch":
            return watch(args.session, args.seconds)
        if args.command == "enter-check":
            return enter_check(hook_input())
        if args.command == "usage":
            return usage(args.projects or PROJECTS, args.session, args.json)
        if args.command == "pick":
            return pick(main_checkout(Path.cwd()), args.roadmap, args.outside, args.issues, args.exclude, args.running)
        if args.command == "claim":
            return claim(main_checkout(Path.cwd()), args.issue, args.name)
        if args.command == "gate":
            return gate(Path.cwd(), args.commit)
        if args.command == "publish":
            if not all(number.isdigit() for number, _ in args.meets):
                publish_parser.error("--meets takes an issue's number and the file with its note")
            return publish(Path.cwd(), args.title, args.body_file, [(int(number), Path(note)) for number, note in args.meets])
        if args.command == "lines":
            print(production_lines(worktree_root(Path.cwd())))
            return 0
        if args.command == "roadmap-add":
            return roadmap_add(Path.cwd(), args.roadmap, args.issue, args.after)
        if args.command == "roadmap-state":
            return roadmap_state(Path.cwd(), args.roadmap, args.body_file)
        if args.command == "read":
            return read(Path.cwd(), args.issue, args.comments)
        if args.command == "design":
            return design(Path.cwd(), args.issue, args.body_file)
        if args.command == "block":
            return block(Path.cwd(), args.issue, args.blocker, args.note_file)
        if args.command == "note":
            return note(Path.cwd(), args.issue, args.source, args.body_file)
        if args.command == "labels":
            return labels(Path.cwd())
        return cleanup(main_checkout(Path.cwd()), args.target, args.release, args.met)
    except Refused as refusal:
        print(refusal, file=sys.stderr)
        return refusal.code
    except subprocess.CalledProcessError as error:
        print(f"`{' '.join(map(str, error.cmd))}` failed: {(error.stderr or '').strip()}", file=sys.stderr)
        return 1


def hook_input() -> dict:
    with contextlib.suppress(ValueError):
        value = json.loads(sys.stdin.read() or "{}")
        return value if isinstance(value, dict) else {}
    return {}


@contextlib.contextmanager
def locked(path: Path, waiting: str):
    """Holds the lock at path, printing `waiting` when it has to wait for the process that holds it."""
    with open(path, "a+") as lock:
        try:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            print(waiting, flush=True)
            fcntl.flock(lock, fcntl.LOCK_EX)
        yield


def append_line(path: Path, entry: dict) -> None:
    with open(path, "a", encoding="utf-8") as file:
        file.write(json.dumps(entry) + "\n")


def recorded(path: Path) -> dict | None:
    try:
        return json.loads(path.read_text(encoding="utf-8"))
    except (FileNotFoundError, ValueError):
        return None


def record(path: Path, value: dict) -> None:
    """Writes the record atomically, so a reader never sees half of it."""
    temporary = path.with_name(path.name + ".tmp")
    temporary.write_text(json.dumps(value, indent=1), encoding="utf-8")
    os.replace(temporary, path)


# claim


def claim(root: Path, issue: int, name: str) -> int:
    if not NAME.fullmatch(name):
        raise Refused(f"The name {name!r} must be lowercase words joined by hyphens, e.g. bank-crossing.")
    with locked(lock_path("claim"), "Another claim runs on this machine; waiting for it to end."):
        claim_locked(root, issue, name)
    return 0


def claim_locked(root: Path, issue: int, name: str) -> None:
    branch = f"{BRANCH_PREFIX}{issue}-{name}"
    worktree = root / WORKTREES / f"{issue}-{name}"
    with_retries(lambda: git(root, "fetch", "--quiet", "--prune", "origin"))
    details = json.loads(gh(root, "api", f"repos/{{owner}}/{{repo}}/issues/{issue}"))
    if details["state"] != "open":
        raise Refused(f"#{issue} is {details['state']}.")
    if CLAIM_LABEL in label_names(details):
        raise Refused(f"#{issue} is labelled {CLAIM_LABEL}: another session is on it.", 3)
    machine = list(machine_work(root).values())
    work = [entry for entry in machine if entry.issue == issue]
    kept = released_work(root, issue, work)
    if work and kept is None:
        taken = [item for entry in work for item in (*([str(entry.worktree)] if entry.worktree else []), *entry.refs)]
        raise Refused(f"#{issue} already has work on this machine or on origin: {', '.join(taken)}.", 3)
    if kept is not None:
        branch = kept.branch
        worktree = kept.worktree or root / WORKTREES / branch.removeprefix(BRANCH_PREFIX)
    parent = parent_issue(root, details)
    siblings = claimed_siblings(root, issue, parent)
    if len(siblings) >= config()["roadmap_claims"]:
        names = ", ".join(f"#{entry['number']}" for entry in siblings)
        raise Refused(f"Roadmap #{parent['number']} already has {len(siblings)} claimed sub-issues ({names}); pick another issue "
                      "or wait for one to end.", 3)
    report = sibling_report(root, parent, siblings, machine)

    directory = make_issue_directory(root, branch)
    gh(root, "issue", "edit", str(issue), "--add-label", CLAIM_LABEL)
    try:
        if kept is None:
            git(root, "worktree", "add", "--quiet", "--no-track", "-b", branch, str(worktree), upstream())
        elif kept.worktree is None:
            git(root, "worktree", "add", "--quiet", *((str(worktree), branch) if branch in kept.refs
                                                     else ("--no-track", "-b", branch, str(worktree), f"origin/{branch}")))
    except subprocess.CalledProcessError:
        gh(root, "issue", "edit", str(issue), "--remove-label", CLAIM_LABEL)
        raise
    taking_up = ", taking up the work kept at its release" if kept is not None else ""
    gh(root, "issue", "comment", str(issue), "--body",
       f"{CLAIM_MARKER}\nClaimed: branch `{branch}`, worktree `{in_checkout(root, worktree)}`{taking_up}.")
    print(f"Claimed #{issue}: {details['title']}")
    print(f"Worktree: {worktree}")
    print(f"Branch:   {branch}")
    print(f"Directory: {directory} (holds origin's issue.py and flow.json; cleanup removes it)")
    if kept is not None:
        print(take_up(worktree, branch))
    if report:
        print(report)


def released_work(root: Path, issue: int, work: Sequence[Work]) -> Work | None:
    """The work a released claim kept: the issue's one agent branch, with no session in its worktree, when the last of its
    claim and release comments is a release."""
    if len(work) != 1 or work[0].session:
        return None
    history = [comment["body"] for comment in listed(root, f"repos/{{owner}}/{{repo}}/issues/{issue}/comments")
               if is_marked(comment["body"], CLAIM_MARKER) or is_marked(comment["body"], RELEASE_MARKER)]
    return work[0] if history and is_marked(history[-1], RELEASE_MARKER) else None


def take_up(worktree: Path, branch: str) -> str:
    commits = git(worktree, "log", "--oneline", f"{upstream()}..HEAD")
    said = [f"Took up the work kept on {branch}: " + (f"its commits since {upstream()} are\n{textwrap.indent(commits, '  ')}"
                                                     if commits else f"it has no commit since {upstream()}.")]
    if git(worktree, "status", "--porcelain"):
        said.append(f"Its worktree has uncommitted changes, so {upstream()} was not merged: commit them first, then merge it.")
        return "\n".join(said)
    try:
        tree, _ = merge_with_master(worktree, git(worktree, "rev-parse", "HEAD"), "submit")
    except Refused as refusal:
        if refusal.code != MERGE_CONFLICTS:
            raise
        said.append(str(refusal))
        return "\n".join(said)
    if tree is None:
        said.append(f"It already contains {upstream()}.")
    else:
        git(worktree, "merge", "--quiet", "--no-edit", upstream())
        said.append(f"Merged {upstream()} into it.")
    return "\n".join(said)


def make_issue_directory(root: Path, branch: str) -> Path:
    """Makes the issue's directory afresh with origin's issue.py and flow.json and the repository gh resolves."""
    directory = issue_directory(branch)
    if directory.exists():
        stop_jobs(directory)
        shutil.rmtree(directory)
    directory.mkdir(parents=True)
    (directory / "issue.py").write_text(git(root, "show", f"{upstream()}:{SCRIPT_PATH}") + "\n")
    try:
        flow = git(root, "show", f"{upstream()}:{CONFIG_PATH}")
    except subprocess.CalledProcessError:
        flow = json.dumps(config(), indent=2)
    (directory / CONFIG_FILE).write_text(flow + "\n")
    (directory / REPOSITORY_FILE).write_text(gh(root, "repo", "view", "--json", "nameWithOwner", "--jq", ".nameWithOwner") + "\n")
    return directory


def claimed_siblings(root: Path, issue: int, parent: dict) -> list[dict]:
    if ROADMAP_LABEL not in label_names(parent):
        return []
    return [entry for entry in roadmap_claims(listed(root, f"{parent['url']}/sub_issues")) if entry["number"] != issue]


def sibling_report(root: Path, parent: dict, siblings: list[dict], machine: Sequence[Work]) -> str:
    if not siblings:
        return ""
    lines = [f"Claimed sub-issues of roadmap #{parent['number']} besides this one; align with their design when yours shares a format:"]
    for entry in siblings:
        refs = [ref for work in machine if work.issue == entry["number"] for ref in work.refs]
        lines += [f"  #{entry['number']} {entry['title']}",
                  f"    branch: {', '.join(refs) or 'none on this machine or on origin'}",
                  f"    design: {design_comment_url(root, entry['number']) or 'none yet'}"]
    return "\n".join(lines)


def roadmap_claims(sub_issues: list[dict]) -> list[dict]:
    return [entry for entry in sub_issues if entry["state"] == "open" and CLAIM_LABEL in label_names(entry)]


@dataclass
class Work:
    """One agent branch on this machine or on origin: its issue, its refs, its worktree and whether a session works there."""
    branch: str
    issue: int | None
    refs: list[str]
    worktree: Path | None = None
    session: bool = False


def machine_work(root: Path) -> dict[str, Work]:
    work: dict[str, Work] = {}
    for ref in git(root, "branch", "--all", "--format=%(refname:short)").splitlines():
        branch = ref.removeprefix("origin/")
        if branch.startswith(BRANCH_PREFIX):
            work.setdefault(branch, Work(branch, issue_of(branch), [])).refs.append(ref)
    directories = session_directories()
    path = None
    for line in git(root, "worktree", "list", "--porcelain").splitlines():
        if line.startswith("worktree "):
            path = Path(line.removeprefix("worktree "))
        elif (entry := work.get(line.removeprefix("branch refs/heads/"))) is not None:
            entry.worktree = path
            entry.session = any(path == directory or path in directory.parents for directory in directories)
    return work


def session_pids() -> list[int]:
    """The processes of the Claude Code sessions running on this machine."""
    found = []
    for entry in PROC.iterdir():
        with contextlib.suppress(OSError):
            if entry.name.isdigit() and (entry / "comm").read_text().strip() == SESSION_COMMAND:
                found.append(int(entry.name))
    return found


def session_directories() -> list[Path]:
    directories = []
    for pid in session_pids():
        with contextlib.suppress(OSError):
            directories.append(Path(os.readlink(PROC / str(pid) / "cwd")))
    return directories


# publish and the gate


def publish(worktree: Path, title: str, body_file: Path, meets: Sequence[tuple[int, Path]] = ()) -> int:
    with locked(lock_path("publish"), "Another publish runs on this machine; waiting for it to end."):
        return publish_locked(worktree, title, body_file, meets)


def publish_locked(worktree: Path, title: str, body_file: Path, meets: Sequence[tuple[int, Path]]) -> int:
    root, branch = committed_branch(worktree, "Publish")
    issue = issue_of(branch)
    body = body_file.read_text(encoding="utf-8")
    merged = merged_pull_request(root, branch, git(root, "rev-parse", "HEAD"))
    notes = met_notes(root, issue, meets, merged is not None)
    if merged is not None:
        print(f"#{merged} already merged this branch; finishing the issue.")
        return finish(root, issue, branch, merged, notes)
    if refusal := unreviewed(root, branch):
        raise Refused(refusal)
    for closed in (*reversed(notes), issue):
        body = with_closing_reference(body, closed)
    tested = gate_until_current(root, branch)
    if tested is None:
        return 1
    with_retries(lambda: git(root, "push", "--quiet", "-u", "origin", "HEAD"))
    body = f"{body.rstrip()}\n\n{production_lines(root)}"
    number = open_pull_request(root, branch, title, body)
    merge_pull_request(root, number, tested)
    return finish(root, issue, branch, number, notes)


def unreviewed(root: Path, branch: str) -> str | None:
    """Why publish must not merge HEAD yet, by submit's record; None when the last version's report said READY TO MERGE
    and HEAD holds nothing since but merges of the default branch."""
    state = recorded(issue_directory(branch) / SUBMIT_RECORD)
    if not state or not state.get("versions"):
        return "No version of this issue was reviewed: hand it to review with submit first."
    last = state["versions"][-1]
    if not report_ready(last):
        return f"Round {len(state['versions'])}'s report ({last['report']}) does not say {READY}: run submit."
    head = git(root, "rev-parse", "HEAD")
    if head != last["commit"]:
        if not is_ancestor(root, last["commit"], head):
            return "HEAD does not contain the reviewed version: run submit."
        if extra := git(root, "rev-list", "--no-merges", f"{last['commit']}..{head}", f"^{upstream()}"):
            return f"HEAD holds {len(extra.splitlines())} commit(s) that no review read: run submit."
        for merge in git(root, "rev-list", "--merges", f"{last['commit']}..{head}", f"^{upstream()}").splitlines():
            if not clean_merge(root, merge):
                return (f"The merge {merge[:12]} holds changes of its own (a resolved conflict), which no review read: "
                        "run submit, which opens a round on it.")
    return None


def clean_merge(root: Path, merge: str) -> bool:
    """Whether a merge commit's tree is what git merges its two parents into, with nothing added by hand."""
    parents = git(root, "rev-list", "--parents", "-n", "1", merge).split()[1:]
    if len(parents) != 2:
        return False
    automatic = subprocess.run(["git", "merge-tree", "--write-tree", "--no-messages", *parents], cwd=root, capture_output=True, text=True)
    return automatic.returncode == 0 and automatic.stdout.split()[0] == git(root, "rev-parse", f"{merge}^{{tree}}")


def met_notes(root: Path, issue: int | None, meets: Sequence[tuple[int, Path]], merged: bool) -> dict[int, str]:
    if not meets:
        return {}
    if issue is None:
        raise Refused("--meets names issues that the branch's issue blocks, and this branch names no issue.")
    blocked = {entry["number"]: entry for entry in listed(root, f"repos/{{owner}}/{{repo}}/issues/{issue}/dependencies/blocking")}
    notes = {}
    for number, note_file in meets:
        entry = blocked.get(number)
        if entry is None:
            raise Refused(f"#{issue} does not block #{number}: --meets closes only an issue GitHub lists as blocked by #{issue}.")
        if CLAIM_LABEL in label_names(entry):
            raise Refused(f"Another session holds #{number}: leave it out of --meets and tell it with `issue.py note {number} --from {issue}`.")
        if entry["state"] != "open" and not merged:
            raise Refused(f"#{number} is closed already: leave it out of --meets.")
        notes[number] = note_from(issue, number, note_file)
    return notes


def committed_branch(worktree: Path, action: str) -> tuple[Path, str]:
    root = worktree_root(worktree)
    branch = git(root, "branch", "--show-current")
    if not branch.startswith(BRANCH_PREFIX):
        raise Refused(f"{action} from an agent branch (agent/<issue>-<name>); this is {branch or 'a detached HEAD'}.")
    if changes := git(root, "status", "--porcelain"):
        paths = "".join(f"\n  {line[3:]}" for line in changes.splitlines())
        raise Refused(f"The worktree has uncommitted changes, which {action.lower()} would not see:{paths}\nCommit them with submit -m first.")
    return root, branch


def commit_to_test(root: Path, head: str, command: str) -> tuple[str, str]:
    """The commit the gate tests and publish merges, with the default branch's commit it contains: head when it already
    contains it, otherwise their merge, made without touching the worktree."""
    tree, master = merge_with_master(root, head, command)
    if git(root, "rev-list", "--count", f"{upstream()}..{head}") == "0":
        raise Refused(f"The branch has no commits on top of {upstream()}.")
    if tree is None:
        return head, master
    return git(root, "commit-tree", tree, "-p", head, "-p", master, "-m", f"Merge {upstream()}"), master


def merge_with_master(root: Path, head: str, command: str) -> tuple[str | None, str]:
    """Fetches the default branch and returns the tree of its merge with head (None when head contains it) and its commit;
    a conflict is refused with MERGE_CONFLICTS and the paths."""
    with_retries(lambda: git(root, "fetch", "--quiet", "origin", default_branch()))
    master = git(root, "rev-parse", upstream())
    if is_ancestor(root, master, head):
        return None, master
    merge = subprocess.run(["git", "-c", "core.quotePath=false", "merge-tree", "--write-tree", "--name-only", "--no-messages",
                            master, head], cwd=root, capture_output=True, text=True)
    if merge.returncode == 1:
        paths = "".join(f"\n  {path}" for path in merge.stdout.splitlines()[1:])
        then = f"merge {upstream()}, commit the merge with submit -m (its review reads the resolution), and run {command} again" \
            if command != "submit" else f"merge {upstream()} and commit the merge with submit -m"
        raise Refused(f"Merging {upstream()} conflicts in:{paths}\nBefore anything else, {then}.", MERGE_CONFLICTS)
    if merge.returncode != 0:
        raise Refused(f"Merging {upstream()} failed (exit {merge.returncode}).\n{merge.stdout}{merge.stderr}".rstrip())
    return merge.stdout.split()[0], master


def gate(worktree: Path, commit: str) -> int:
    """submit's gate job: the merge gate on the commit merged with the default branch, as publish would test it."""
    root = worktree_root(worktree)
    branch = git(root, "branch", "--show-current")
    worktree_issue_directory(root, "Run the gate")
    tested, master = commit_to_test(root, commit, "submit")
    return run_gate(root, branch, tested, master)


def run_gate(root: Path, branch: str, tested: str, master: str) -> int:
    """The merge gate's exit code on `tested`: flow.json's gate command, in a detached checkout of its own, under the
    machine's gate lock; 0 at once when a gate already passed on its tree with the same default branch. A failure keeps
    its log as gate-failed.log in the issue's directory."""
    directory = issue_directory(branch)
    directory.mkdir(parents=True, exist_ok=True)
    key = {"tree": git(root, "rev-parse", f"{tested}^{{tree}}"), "master": master}
    signal.signal(signal.SIGTERM, stop_signal)
    with locked(lock_path("gate"), "Another merge gate runs on this machine; waiting for it to end."):
        if recorded(directory / GATE_RECORD) == key:
            print("The merge gate already passed on this code with this default branch; it does not run again.", flush=True)
            return 0
        print(f"Running the merge gate in a checkout of its own: {config()['gate']}", flush=True)
        log = directory / GATE_LOG
        with tempfile.TemporaryDirectory(prefix=f"{config()['slug']}-gate-") as temporary:
            checkout = Path(temporary) / "checkout"
            try:
                git(root, "worktree", "add", "--quiet", "--detach", str(checkout), tested)
                with open(log, "wb") as output:
                    process = subprocess.Popen(["bash", "-c", config()["gate"]], cwd=checkout, stdout=output, stderr=subprocess.STDOUT,
                                               stdin=subprocess.DEVNULL, env={**os.environ, **config()["gate_env"]}, start_new_session=True)
                    try:
                        code = process.wait()
                    except BaseException:
                        with contextlib.suppress(ProcessLookupError):
                            os.killpg(process.pid, signal.SIGTERM)
                        process.wait()
                        raise
            finally:
                subprocess.run(["git", "worktree", "remove", "--force", str(checkout)], cwd=root, capture_output=True)
    if code != 0:
        shutil.copyfile(log, directory / GATE_FAILED_LOG)
        record(directory / GATE_FAILED, {**key, "commit": tested})
        print_tail(log)
        print(f"The merge gate failed (exit {code}); its log is {directory / GATE_FAILED_LOG}.", file=sys.stderr)
        return code
    record(directory / GATE_RECORD, key)
    with contextlib.suppress(FileNotFoundError):
        (directory / GATE_FAILED).unlink()
    print("The merge gate passed.", flush=True)
    return 0


def stop_signal(*_) -> None:
    raise Stopped()


def gate_until_current(root: Path, branch: str) -> str | None:
    """Runs the gate until it passed on the branch with the latest default branch merged in; returns the tested commit."""
    for _ in range(GATE_ROUNDS):
        tested, master = commit_to_test(root, git(root, "rev-parse", "HEAD"), "publish")
        if tested != git(root, "rev-parse", "HEAD"):
            print(f"{upstream()} moved: merging it into the branch.", flush=True)
            git(root, "merge", "--ff-only", "--quiet", tested)
        if run_gate(root, branch, tested, master) != 0:
            print("Nothing was pushed.", file=sys.stderr)
            return None
        if git(root, "rev-parse", "HEAD") != tested or git(root, "status", "--porcelain"):
            raise Refused("The branch changed while the gate ran. Commit what belongs to it and publish again.")
        with_retries(lambda: git(root, "fetch", "--quiet", "origin", default_branch()))
        if is_ancestor(root, upstream(), "HEAD"):
            return tested
        print(f"{upstream()} moved during the gate: merging it and running the gate again.", flush=True)
    raise Refused(f"{upstream()} kept moving during {GATE_ROUNDS} gates; publish again later.", 1)


def merged_pull_request(root: Path, branch: str, *tips: str) -> int | None:
    for pull in json.loads(gh(root, "pr", "list", "--head", branch, "--state", "merged", "--json", "number,headRefOid")):
        if all(tip == pull["headRefOid"] or is_ancestor(root, tip, pull["headRefOid"]) for tip in tips):
            return pull["number"]
    return None


def issue_of(branch: str) -> int | None:
    match = ISSUE_BRANCH.match(branch)
    return int(match.group(1)) if match else None


def with_closing_reference(body: str, issue: int | None) -> str:
    if issue is None or re.search(rf"\b(?:close[sd]?|fix(?:e[sd])?|resolve[sd]?) #{issue}\b", body, re.IGNORECASE):
        return body
    return f"Closes #{issue}.\n\n{body}"


def production_lines(root: Path) -> str:
    """Production lines this worktree adds and removes against its merge base, uncommitted and untracked files included."""
    paths = config()["production"]["paths"]
    base = git(root, "merge-base", upstream(), "HEAD")
    rows = [line.split("\t", 2) for line in git(root, "diff", "--numstat", "--no-renames", base, "--", *paths).splitlines()]
    rows += [[None, "0", path] for path in git(root, "ls-files", "--others", "--exclude-standard", "--", *paths).splitlines()]
    added = removed = 0
    for plus, minus, path in rows:
        if is_production(path) and plus != "-":
            plus = plus or len((root / path).read_text(encoding="utf-8", errors="replace").splitlines())
            added, removed = added + int(plus), removed + int(minus)
    where = ", ".join(f"{path}/" for path in paths)
    return f"Production lines: +{added} −{removed} (net {added - removed:+}), {where} without tests."


def is_production(path: str) -> bool:
    production = config()["production"]
    extensions = tuple(production["extensions"])
    return (path.startswith(tuple(f"{entry.rstrip('/')}/" for entry in production["paths"]))
            and (not extensions or path.endswith(extensions)) and not is_test(path))


def is_test(path: str) -> bool:
    return re.search(config()["test_pattern"], path.rpartition("/")[0] + "/") is not None


def open_pull_request(root: Path, branch: str, title: str, body: str) -> int:
    existing = json.loads(gh(root, "pr", "list", "--head", branch, "--state", "open", "--json", "number"))
    if existing:
        number = existing[0]["number"]
        gh(root, "pr", "edit", str(number), "--title", title, "--body", body)
        return number
    url = with_retries(lambda: gh(root, "pr", "create", "--base", default_branch(), "--head", branch, "--title", title, "--body", body))
    print(url)
    return int(url.rstrip("/").rsplit("/", 1)[1])


def merge_pull_request(root: Path, number: int, tested: str) -> None:
    """Squash-merges the pull request at the tested commit; the pull request's state decides, never the call's error."""
    for attempt in range(1, MERGE_TRIES + 1):
        if attempt > 1:
            time.sleep(MERGE_PAUSE_SECONDS)
        failure = ""
        try:
            gh(root, "pr", "merge", str(number), "--squash", "--match-head-commit", tested)
        except subprocess.CalledProcessError as error:
            failure = last_line(error)
        try:
            pull = json.loads(gh(root, "pr", "view", str(number), "--json", "state,mergeStateStatus,headRefOid"))
        except subprocess.CalledProcessError as error:
            if not is_server_error(error.stderr or ""):
                raise
            print(f"#{number}, try {attempt}/{MERGE_TRIES}: reading its state failed ({last_line(error)}).", flush=True)
            continue
        if pull["state"] == "MERGED":
            print(f"Merged #{number}.")
            return
        if blocker := merge_blocker(pull, tested):
            raise Refused(f"#{number} cannot merge: {blocker}." + (f" The merge said: {failure}" if failure else ""), 1)
        waiting = f"the merge failed ({failure})" if failure else "GitHub accepted the merge"
        print(f"#{number} is not merged yet, try {attempt}/{MERGE_TRIES}: {waiting}; it is {pull['mergeStateStatus']}.", flush=True)
    raise Refused(f"#{number} is still open after {MERGE_TRIES} tries. Run publish again later; do not merge by hand.", 1)


def last_line(error: subprocess.CalledProcessError) -> str:
    return ((error.stderr or "").strip().splitlines() or ["no message"])[-1]


def merge_blocker(pull: dict, tested: str) -> str | None:
    if pull["state"] != "OPEN":
        return f"it is {pull['state']}"
    if pull["headRefOid"] != tested:
        return f"its head is {pull['headRefOid']}, not the tested {tested}"
    if pull["mergeStateStatus"] in MERGE_BLOCKED:
        return f"GitHub reports it {pull['mergeStateStatus']}"
    return None


def finish(root: Path, issue: int | None, branch: str, number: int, notes: dict[int, str]) -> int:
    if issue is not None:
        time.sleep(3)
        if CLAIM_LABEL in finish_issue(root, issue, number):
            gh(root, "issue", "edit", str(issue), "--remove-label", CLAIM_LABEL)
        for met, text in notes.items():
            if text not in (comment["body"].strip() for comment in listed(root, f"repos/{{owner}}/{{repo}}/issues/{met}/comments")):
                post_comment(root, met, text)
                print(f"Left the note on #{met}.")
            finish_issue(root, met, number)
        blocking = listed(root, f"repos/{{owner}}/{{repo}}/issues/{issue}/dependencies/blocking")
        waiting = [entry for entry in blocking if entry["state"] == "open" and entry["number"] not in notes]
        if waiting:
            print(f"#{issue} was blocking {len(waiting)} open issue(s):")
            for entry in waiting:
                print(f"  #{entry['number']} {entry['title']}")
            print("For each whose acceptance this change's tests hold, run publish again with `--meets <n> <note file>`; on each "
                  f"other, say what remains with `issue.py note <n> --from {issue} --body-file <file>`.")
    print(f"Next: leave this worktree, then run `issue.py cleanup {issue or branch}` from outside it.")
    return 0


def finish_issue(root: Path, issue: int, number: int) -> list[str]:
    details = json.loads(gh(root, "issue", "view", str(issue), "--json", "state,labels"))
    if details["state"] == "OPEN":
        gh(root, "issue", "close", str(issue), "--reason", "completed", "--comment", f"Closed by #{number}.")
    print(f"Closed #{issue}.")
    return label_names(details)


# cleanup


def cleanup(root: Path, target: str, release: bool = False, met: Path | None = None) -> int:
    if met is not None and not release:
        raise Refused("--met closes an issue that its holder releases: pass --release with it.")
    if not target.isdigit() and not target.startswith(BRANCH_PREFIX):
        raise Refused(f"Cleanup only removes agent branches; {target} is not one.")
    branches = machine_work(root)
    found = sorted(name for name, entry in branches.items() if entry.issue == int(target)) if target.isdigit() else [target]
    if len(found) != 1:
        raise Refused(f"Expected one agent/{target}-* branch, found {found or 'none'}. Pass the branch name.")
    branch = found[0]
    worktree = branches[branch].worktree if branch in branches else None
    if worktree is not None and Path.cwd().resolve().is_relative_to(worktree.resolve()):
        raise Refused(f"Run cleanup from outside {worktree}: it removes that directory.")
    issue = issue_of(branch)
    labels_of = label_names(json.loads(gh(root, "issue", "view", str(issue), "--json", "labels"))) if issue is not None else []
    work = None
    if worktree is not None and git(worktree, "status", "--porcelain"):
        work = f"{worktree} has uncommitted changes; look at them before removing it."
    if work is not None and not release:
        raise Refused(work)
    if met is not None:
        close_met(root, issue, met)
    with_retries(lambda: git(root, "fetch", "--quiet", "--prune", "origin"))
    local = git(root, "branch", "--list", "--format=%(objectname)", branch)
    remote = remote_tip(root, branch)
    tips = [tip for tip in (local, remote) if tip]
    in_master = release and all(is_ancestor(root, tip, upstream()) for tip in tips)
    if work is None and not in_master and merged_pull_request(root, branch, *tips) is None:
        if not release:
            raise Refused(f"No merged pull request contains every tip of {branch}; it may hold unmerged work. Cleanup only removes merged work.")
        work = f"{branch} has commits that neither {upstream()} nor a merged pull request holds."
    if work is not None:
        print(f"Kept {worktree or branch} and its branches: {work}")
    else:
        if worktree is not None:
            git(root, "worktree", "remove", str(worktree))
            print(f"Removed {worktree}")
        if local:
            git(root, "branch", "-D", branch)
            print(f"Deleted {branch}")
        if remote:
            with_retries(lambda: git(root, "push", "--quiet", "origin", "--delete", branch))
            print(f"Deleted origin/{branch}")
    if CLAIM_LABEL in labels_of:
        gh(root, "issue", "edit", str(issue), "--remove-label", CLAIM_LABEL)
        print(f"Removed {CLAIM_LABEL} from #{issue}")
    if work is not None:
        if issue is not None and met is None:
            kept = f"branch `{branch}`" + (f" and worktree `{in_checkout(root, worktree)}`" if worktree is not None else "")
            gh(root, "issue", "comment", str(issue), "--body", f"{RELEASE_MARKER}\nReleased with its work kept: {work} `claim` takes "
               f"up {kept} again once nothing blocks #{issue}.")
            print(f"Commented on #{issue} that its release kept {kept}")
        return 0
    directory = issue_directory(branch)
    if issue is not None and directory.exists():
        stop_jobs(directory)
        shutil.rmtree(directory)
        print(f"Removed {directory}")
    fast_forward_main(root)
    return 0


def close_met(root: Path, issue: int | None, comment_file: Path) -> None:
    if issue is None:
        raise Refused("--met closes the branch's issue, and this branch names none.")
    comment = comment_file.read_text(encoding="utf-8").strip()
    if not comment:
        raise Refused(f"{comment_file} is blank; write in it the evidence that the default branch already meets #{issue}.")
    if json.loads(gh(root, "issue", "view", str(issue), "--json", "state"))["state"] != "OPEN":
        print(f"#{issue} is already closed; left it as it is.")
        return
    gh(root, "issue", "close", str(issue), "--reason", "completed", "--comment", comment)
    print(f"Closed #{issue} as completed, with {comment_file} as its comment.")


def fast_forward_main(root: Path) -> None:
    """Brings the main checkout's default branch up to origin's, so new sessions load the merged rules; it only moves a
    clean checkout of that branch with no operation in progress."""
    try:
        branch = git(root, "branch", "--show-current")
        if branch != default_branch():
            reason = f"it is on {branch or 'a detached HEAD'}, not {default_branch()}"
        elif is_ancestor(root, upstream(), "HEAD"):
            print(f"The main checkout's {branch} is already up to date.")
            return
        elif git(root, "--no-optional-locks", "status", "--porcelain", "--untracked-files=no"):
            reason = "it has uncommitted changes to tracked files"
        elif operation := operation_in_progress(root):
            reason = f"an operation is in progress ({operation})"
        else:
            git(root, "merge", "--ff-only", "--quiet", upstream())
            print(f"Fast-forwarded the main checkout's {branch} to {upstream()}.")
            return
    except subprocess.CalledProcessError as error:
        reason = f"`{' '.join(error.cmd)}` failed ({last_line(error)})"
    print(f"Warning: left the main checkout {root} as it was, because {reason}. Update it by hand to load the merged rules.", file=sys.stderr)


def operation_in_progress(root: Path) -> str | None:
    git_dir = Path(git(root, "rev-parse", "--absolute-git-dir"))
    return next((marker for marker in OPERATION_MARKERS if (git_dir / marker).exists()), None)


def remote_tip(root: Path, branch: str) -> str:
    try:
        return git(root, "rev-parse", "--verify", "--quiet", f"refs/remotes/origin/{branch}")
    except subprocess.CalledProcessError:
        return ""


# jobs


def issue_directory(branch: str) -> Path:
    return ISSUE_DIRECTORIES / f"{config()['slug']}-{branch.removeprefix(BRANCH_PREFIX)}"


def worktree_issue_directory(directory: Path, action: str) -> Path:
    branch = git(directory, "branch", "--show-current")
    if issue_of(branch) is None:
        raise Refused(f"{action} in an issue's worktree, on its agent/<issue>-<name> branch; {branch or 'a detached HEAD'} is not one.")
    return issue_directory(branch)


def jobs_directory(directory: Path) -> Path:
    return worktree_issue_directory(directory, "Run start and wait for a job") / "jobs"


def start(directory: Path, name: str, command: list[str]) -> int:
    log = start_job(directory, name, command)
    print(f"Started {name}; its output goes to {log}.")
    print(f"Wait for it with `python3 {Path(__file__).resolve()} wait {name}`, as a Bash call with a timeout of 600000.")
    return 0


def start_job(directory: Path, name: str, command: list[str]) -> Path:
    """Starts the command detached, as the job <name> of the worktree's issue, and returns its log. The wrapper holds the
    job's lock while it runs and leads the job's process group, which stop_job ends."""
    if not JOB_NAME.fullmatch(name):
        raise Refused(f"A job's name is letters, digits, dots, underscores and hyphens; {name!r} is not one.")
    if not command:
        raise Refused("Give the command after --: issue.py start <name> -- <command>.")
    jobs = jobs_directory(directory)
    jobs.mkdir(parents=True, exist_ok=True)
    job = jobs / name
    try:
        job.mkdir()
    except FileExistsError:
        raise Refused(f"A job named {name} was already started for this issue; choose another name.") from None
    wrapper = [sys.executable, "-I", str(Path(__file__).resolve()), "run-job", str(job / "exit"), "--", *command]
    lock = os.open(job / "lock", os.O_WRONLY | os.O_CREAT, 0o644)
    try:
        fcntl.flock(lock, fcntl.LOCK_EX)
        with open(job / "log", "wb") as log:
            process = subprocess.Popen(wrapper, cwd=directory, stdin=subprocess.DEVNULL, stdout=log, stderr=subprocess.STDOUT,
                                       start_new_session=True, pass_fds=(lock,))
    finally:
        os.close(lock)
    (job / "pid").write_text(f"{process.pid}\n")
    return job / "log"


def run_job(exit_file: Path, command: list[str]) -> int:
    """Runs a job's command and writes its exit code atomically; a SIGTERM to the job's group ends both."""
    signal.signal(signal.SIGTERM, signal.SIG_DFL)
    try:
        code = subprocess.run(command, stdin=subprocess.DEVNULL).returncode
    except OSError as error:
        print(error, file=sys.stderr, flush=True)
        code = 127
    temporary = exit_file.with_name(exit_file.name + ".tmp")
    temporary.write_text(f"{code if code >= 0 else 128 - code}\n")
    os.replace(temporary, exit_file)
    return 0


def stop_job(job: Path) -> bool:
    """Ends a job that still runs, with SIGTERM to its process group; whether it ran."""
    if not (job / "lock").exists() or not holds_lock(job):
        return False
    with contextlib.suppress(OSError, ValueError):
        os.killpg(int((job / "pid").read_text()), signal.SIGTERM)
    end = time.monotonic() + STOP_GRACE
    while holds_lock(job) and time.monotonic() < end:
        time.sleep(POLL_SECONDS)
    return True


def stop_jobs(directory: Path) -> None:
    """Ends every job of the issue's directory that still runs, before the directory goes."""
    for job in sorted((directory / "jobs").glob("*")):
        if stop_job(job):
            print(f"Stopped the job {job.name}, which still ran.")


def wait(directory: Path, name: str, seconds: float) -> int:
    deadline = time.monotonic() + seconds
    check = job_check(directory, name)
    started = time.time()
    try:
        while True:
            code = check()
            if code is not None:
                return code
            if time.monotonic() >= deadline:
                print(f"{name} did not end within {seconds:g} s; run wait again.", file=sys.stderr)
                return 124
            time.sleep(POLL_SECONDS)
    finally:
        record_job_wait(started, time.time(), [jobs_directory(directory) / name])


def job_check(directory: Path, name: str):
    """A check of the job: None while it runs; once it ended, prints its log's tail and how it ended, and returns its code."""
    job = jobs_directory(directory) / name
    if not (job / "lock").exists():
        started = sorted(entry.name for entry in job.parent.iterdir()) if job.parent.is_dir() else []
        raise Refused(f"No job named {name} was started for this issue; the jobs started are: {', '.join(started) or 'none'}.")

    def check() -> int | None:
        code = job_exit(job)
        if code is None:
            return None
        print_tail(job / "log")
        print(f"{name} exited with {code}; output in {job / 'log'}")
        return code

    return check


def job_exit(job: Path) -> int | None:
    """The job's exit code, None while it runs, 1 when it died without one."""
    code = exit_code(job)
    if code is None and not holds_lock(job):
        code = exit_code(job)
        if code is None:
            return 1
    return code


def exit_code(job: Path) -> int | None:
    try:
        return int((job / "exit").read_text())
    except (FileNotFoundError, ValueError):
        return None


def holds_lock(job: Path) -> bool:
    lock = os.open(job / "lock", os.O_RDONLY)
    try:
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        return False
    except BlockingIOError:
        return True
    finally:
        os.close(lock)


def print_tail(log: Path) -> None:
    with contextlib.suppress(FileNotFoundError):
        for line in log.read_text(errors="replace").splitlines()[-LOG_TAIL_LINES:]:
            print(line)


# watch


def watch(session: str, seconds: float) -> int:
    """Waits until the session's process ends, or ends it once its transcripts stalled."""
    deadline = time.monotonic() + seconds
    appear = time.monotonic() + APPEAR_SECONDS
    while (pid := session_process(session)) is None and time.monotonic() < appear:
        time.sleep(POLL_SECONDS)
    if pid is None:
        print(f"no claude process of session {session} runs: it ended or never started.")
        return 0
    while (started := process_start(pid)) is not None:
        files = [file for transcript in transcripts_of(PROJECTS, session)
                 for file in (transcript, *(transcript.parent / session).rglob("*.jsonl"))]
        idle = silence(session, max([started, *(file.stat().st_mtime for file in files)]))
        if idle >= STALL_SECONDS:
            for number in (signal.SIGTERM, signal.SIGKILL):
                with contextlib.suppress(ProcessLookupError):
                    os.kill(pid, number)
                end = time.monotonic() + STOP_GRACE
                while process_start(pid) is not None and time.monotonic() < end:
                    time.sleep(POLL_SECONDS)
                if process_start(pid) is None:
                    break
            print(f"session {session} stalled: no transcript of it changed for {idle / 60:.0f} min the machine was awake, so watch ended it.")
            return STALLED
        if time.monotonic() >= deadline:
            print(f"session {session} still runs after {seconds:g} s; run watch again.", file=sys.stderr)
            return 124
        time.sleep(POLL_SECONDS)
    return 0


def silence(session: str, changed: float) -> float:
    """The seconds the machine was awake since the session's latest change; a sleep of the machine froze the session too."""
    store = Path(__file__).resolve().parent / f"watch-{session}.json"
    now, asleep = time.time(), slept()
    with contextlib.suppress(OSError, ValueError, KeyError, TypeError):
        seen = json.loads(store.read_text(encoding="utf-8"))
        if abs(seen["changed"] - changed) < 1:
            return now - changed - (asleep - seen["slept"])
    store.write_text(json.dumps({"changed": changed, "slept": asleep}), encoding="utf-8")
    return now - changed


def slept() -> float:
    return time.clock_gettime(time.CLOCK_BOOTTIME) - time.clock_gettime(time.CLOCK_MONOTONIC)


def session_process(session: str) -> int | None:
    for pid in session_pids():
        with contextlib.suppress(OSError):
            if session.encode() in (PROC / str(pid) / "cmdline").read_bytes().split(b"\0"):
                return pid
    return None


def process_start(pid: int) -> float | None:
    """The epoch seconds the process started; None once it ended, a zombie included."""
    with contextlib.suppress(OSError, IndexError, ValueError):
        stat = (PROC / str(pid) / "stat").read_text()
        fields = stat[stat.rindex(")") + 2:].split()
        if fields[0] != "Z":
            return time.time() - time.clock_gettime(time.CLOCK_BOOTTIME) + int(fields[19]) / os.sysconf("SC_CLK_TCK")
    return None


def transcripts_of(projects: Path, session: str) -> list[Path]:
    return sorted(projects.glob(f"*/{session}.jsonl"))


def session_record(name: str) -> Path | None:
    """The file `name` beside the transcript of the Claude Code session that runs this; None outside one."""
    session = os.environ.get("CLAUDE_CODE_SESSION_ID", "")
    transcript = next(iter(transcripts_of(PROJECTS, session)), None) if session else None
    if transcript is None:
        return None
    (transcript.parent / session).mkdir(exist_ok=True)
    return transcript.parent / session / name


def job_kind(name: str) -> str:
    return re.sub(r"-[0-9.]+$", "", name)


def record_job_wait(start_at: float, end: float, jobs: list[Path]) -> None:
    entries = []
    for job in jobs:
        until = end
        with contextlib.suppress(FileNotFoundError):
            until = min(end, (job / "exit").stat().st_mtime)
        if until > start_at:
            entries.append({"job": job_kind(job.name), "until": until})
    record_wait({"kind": "jobs", "start": start_at, "end": end, "jobs": entries})


def record_review_wait(start_at: float, end: float) -> None:
    """submit's wait for the reviewer's report, which usage counts apart from the waits on jobs."""
    record_wait({"kind": "review", "start": start_at, "end": end})


def record_wait(entry: dict) -> None:
    if (path := session_record(JOB_WAITS)) is not None:
        append_line(path, entry)


def record_review() -> None:
    if (path := session_record(REVIEWS)) is not None:
        append_line(path, {"opened": "round"})


# submit


def submit(directory: Path, message: str | None, nits: bool, choice: str | None, why_file: Path | None, seconds: float) -> int:
    root = worktree_root(directory)
    branch = git(root, "branch", "--show-current")
    issue = issue_of(branch)
    if issue is None:
        raise Refused(f"Run submit in an issue's worktree, on its agent/<issue>-<name> branch; {branch or 'a detached HEAD'} is not one.")
    base = issue_directory(branch)
    base.mkdir(parents=True, exist_ok=True)
    path = base / SUBMIT_RECORD
    state = recorded(path) or {"versions": [], "gates": 0}
    last = state["versions"][-1] if state["versions"] else None
    if nits and (last is None or not report_ready(last)):
        raise Refused(f"--nits joins the nits of a {READY} report, and the last round has none: run submit -m without --nits.")
    if nits and last["commit"] != git(root, "rev-parse", "HEAD"):
        raise Refused("HEAD moved since the reviewed version: --nits joins only a commit made on it. Run submit to open a round.")
    if message is not None:
        if git(root, "status", "--porcelain"):
            git(root, "add", "--all")
            git(root, "commit", "--quiet", "-m", message)
            print(f"Committed {git(root, 'rev-parse', '--short', 'HEAD')}: {message}")
        elif nits:
            raise Refused("Nothing to commit: --nits needs the nits' changes in the tree.")
        elif last is not None and Path(last["report"]).is_file() and not report_ready(last) \
                and git(root, "rev-parse", "HEAD") == last["commit"]:
            git(root, "commit", "--quiet", "--allow-empty", "-m", message)
            print("Nothing to commit: made an empty commit, so that the next round reads why you declined the findings.")
        else:
            print("Nothing to commit.")
        if nits:
            last["commit"] = git(root, "rev-parse", "HEAD")
            last.setdefault("nits", []).append(last["commit"])
            start_gate(root, base, state, last, lambda: record(path, state))
            print(f"The nits joined version {len(state['versions'])}, whose gate starts again as {last['gate']}.")
    deadline = time.monotonic() + seconds
    head = git(root, "rev-parse", "HEAD")
    if last is not None:
        report = Path(last["report"])
        started = time.time()
        while not (report.is_file() and report.stat().st_size > 0):
            if time.monotonic() >= deadline:
                record_review_wait(started, time.time())
                draft = base / f"brief-{len(state['versions'])}.draft"
                print(f"Round {len(state['versions'])}'s report {report} is not written yet; run submit again. The round's brief, "
                      f"to send to the reviewer if it has not had it, is {draft}.", file=sys.stderr)
                return 124
            time.sleep(POLL_SECONDS)
        if time.time() - started > 1:
            record_review_wait(started, time.time())
        if not last.get("printed"):
            print(report.read_text(errors="replace").rstrip())
            last["printed"] = True
            record(path, state)
        if head == last["commit"]:
            if not report_ready(last):
                print(f"\nRound {len(state['versions'])} said NOT READY ({report}). Fix each finding at every site of its type, "
                      "then run submit -m <message>, which opens the next round (with nothing to commit, when you decline "
                      "every finding, it makes an empty commit; say why in the brief)." + gate_note(base, last))
                return 1
            return await_gate(root, base, state, last, deadline)
    return open_version(root, base, path, state, choice, why_file, issue)


def report_ready(version: dict) -> bool:
    report = Path(version["report"])
    return report.is_file() and report.read_text(errors="replace").partition("\n")[0].strip() == READY


def gate_note(base: Path, version: dict) -> str:
    """What the author must know of the version's gate after a NOT READY report: its failure, which the fix answers too."""
    code = job_exit(base / "jobs" / version["gate"]) if version.get("gate") else None
    if code in (None, 0):
        return ""
    return f"\nIts gate {version['gate']} failed too (exit {code}; {base / 'jobs' / version['gate'] / 'log'}): fix it in the same version."


def await_gate(root: Path, base: Path, state: dict, version: dict, deadline: float) -> int:
    """After a READY TO MERGE report on HEAD: waits for the version's gate and says what follows."""
    job = base / "jobs" / version["gate"]
    started = time.time()
    while (code := job_exit(job)) is None:
        if time.monotonic() >= deadline:
            record_job_wait(started, time.time(), [job])
            print(f"Round {len(state['versions'])} said {READY}; its gate {version['gate']} still runs. Run submit again.", file=sys.stderr)
            return 124
        time.sleep(POLL_SECONDS)
    record_job_wait(started, time.time(), [job])
    if code == 0:
        print(f"Round {len(state['versions'])} said {READY} and its gate {version['gate']} passed: publish.")
        return 0
    print_tail(job / "log")
    if code == MERGE_CONFLICTS:
        print(f"Merging {upstream()} conflicts: merge it and commit the merge with submit -m, which opens the next round.")
        return MERGE_CONFLICTS
    print(f"The gate {version['gate']} failed (exit {code}): fix it and commit the fix with submit -m, which opens the next round.")
    return 1


def open_version(root: Path, base: Path, path: Path, state: dict, choice: str | None, why_file: Path | None, issue: int) -> int:
    if changes := git(root, "status", "--porcelain"):
        paths = "".join(f"\n  {line[3:]}" for line in changes.splitlines())
        raise Refused(f"The worktree has uncommitted changes, which the review would not see:{paths}\nCommit them with submit -m.")
    head = git(root, "rev-parse", "HEAD")
    commit_to_test(root, head, "submit")
    # What can fail goes before the round opens: the design comment is read first.
    design_url = design_comment_url(root, issue)
    number, report = open_round(root, base, state, choice, why_file, issue)
    previous = state["versions"][-1] if state["versions"] else None
    version = {"commit": head, "reviewed": head, "report": str(report)}
    state["versions"].append(version)
    start_gate(root, base, state, version, lambda: record(path, state))
    record_review()
    text = brief(root, base, state, issue, previous, design_url)
    (base / f"brief-{number}.draft").write_text(text + "\n")
    print(text)
    print(f"\nWrite this brief, its gaps filled, to {base / f'brief-{number}.md'} as a new file and send it to the reviewer; then run "
          "submit again, which waits for the report.")
    return 0


def open_round(root: Path, base: Path, state: dict, choice: str | None, why_file: Path | None, issue: int) -> tuple[int, Path]:
    number = len(state["versions"]) + 1
    if number <= FREE_ROUNDS or (state["versions"] and report_ready(state["versions"][-1])):
        if choice is not None or why_file is not None:
            raise Refused(f"Round {number} needs no choice; one is for round {FREE_ROUNDS + 1} on, after a report that did not say {READY}.")
    else:
        why = why_file.read_text(encoding="utf-8").strip() if why_file is not None else ""
        if choice is None or not why:
            raise Refused(f"{number - 1} review rounds are open: round {number} is not another patch of the report's defects. Run it "
                          "again with --choice and --why-file: redesign, when you redesign the mechanism so that it is right for every "
                          "case of its kind, with every review's cases among its tests; or narrow, when what is done and tested stands "
                          "alone, you narrow the issue to it and the cases left go to a new issue.")
        url = post_comment(root, issue, f"Review round {number}: {choice}.\n\n{why}")["html_url"]
        print(f"Wrote the choice on the issue: {url}")
    return number, base / f"review-{number}.md"


def start_gate(root: Path, base: Path, state: dict, version: dict, save) -> None:
    """Stops the issue's gate jobs that still run, whose code is no longer the version's, records the version's gate
    (save) under the first free name, and starts it."""
    for earlier in state["versions"]:
        if earlier.get("gate"):
            stop_job(base / "jobs" / earlier["gate"])
    number = state.get("gates", 0) + 1
    while (base / "jobs" / f"gate-{number}").exists():
        number += 1
    state["gates"] = number
    version["gate"] = f"gate-{number}"
    save()
    start_job(root, version["gate"], [sys.executable, "-I", str(Path(__file__).resolve()), "gate", version["commit"]])


def brief(root: Path, base: Path, state: dict, issue: int, previous: dict | None, design_url: str | None) -> str:
    number = len(state["versions"])
    version = state["versions"][-1]
    lines = [f"Round {number} of the review of #{issue}.", f"Worktree: {root}", f"The issue's directory ($TMP): {base}",
             f"Design comment: {design_url or 'none'}",
             f"Report file: {version['report']}",
             f"The merge gate runs beside the review as the job {version['gate']}: do not wait for it; submit gives the author its result."]
    gaps = ["The reason for each new path or test helper", "The measured need of each special path or optimization"]
    if previous is not None:
        changed = sorted(set(git(root, "log", "--format=", "--name-only", "--no-merges", f"{previous['reviewed']}..{version['commit']}",
                                 f"^{upstream()}").split()))
        lines += [f"The last round's report: {previous['report']}",
                  f"The files changed since the version you last read ({previous['reviewed'][:12]}):", *(f"- {name}" for name in changed)]
        gaps.append("The findings declined, and why")
        code = job_exit(base / "jobs" / previous["gate"]) if previous.get("gate") else None
        if code not in (None, 0):
            lines.append(f"The last version's gate failed: its log, {base / 'jobs' / previous['gate'] / 'log'}, joins the last round's findings.")
    lines += ["", "The author's part (write each, or none):", *(f"- {gap}: <fill in>" for gap in gaps)]
    return "\n".join(lines)


# roadmaps, issues and comments


def roadmap_add(directory: Path, roadmap: int, issue: int, after: int) -> int:
    details, follows = (json.loads(gh(directory, "api", f"repos/{{owner}}/{{repo}}/issues/{number}")) for number in (issue, after))
    if parent_issue(directory, follows).get("number") != roadmap:
        raise Refused(f"#{after} is not a sub-issue of #{roadmap}; pass --after with one of its sub-issues.")
    if issue == after:
        raise Refused(f"#{issue} cannot follow itself.")
    parent = parent_issue(directory, details).get("number")
    if parent not in (None, roadmap):
        raise Refused(f"#{issue} is a sub-issue of #{parent}, and GitHub gives an issue one parent; record what it waits for with `issue.py block`.")
    if parent is None:
        gh(directory, "api", "-X", "POST", f"repos/{{owner}}/{{repo}}/issues/{roadmap}/sub_issues", "-F", f"sub_issue_id={details['id']}")
        print(f"#{issue} is now a sub-issue of #{roadmap}.")
    gh(directory, "api", "-X", "PATCH", f"repos/{{owner}}/{{repo}}/issues/{roadmap}/sub_issues/priority",
       "-F", f"sub_issue_id={details['id']}", "-F", f"after_id={follows['id']}")
    print(f"#{issue} follows #{after} in #{roadmap}.")
    return 0


def roadmap_state(directory: Path, roadmap: int, body_file: Path | None) -> int:
    body = None if body_file is None else marked_body(body_file.read_text(encoding="utf-8"), STATE_MARKER)
    if body is not None and len(body.encode()) > STATE_CAP:
        raise Refused(f"The state comment would be {len(body.encode()):,} bytes, over the cap of {STATE_CAP:,}. Keep only what neither "
                      "the code nor GitHub holds.")
    if ROADMAP_LABEL not in label_names(json.loads(gh(directory, "api", f"repos/{{owner}}/{{repo}}/issues/{roadmap}"))):
        raise Refused(f"#{roadmap} has no {ROADMAP_LABEL} label; pass the roadmap's number.")
    if body is None:
        comments = listed(directory, f"repos/{{owner}}/{{repo}}/issues/{roadmap}/comments")
        print_state(roadmap, [comment for comment in comments if is_marked(comment["body"], STATE_MARKER)], comments)
    else:
        action, url = write_marked_comment(directory, roadmap, STATE_MARKER, body)
        print(f"{action} the state comment of #{roadmap} ({len(body.encode()):,} bytes of {STATE_CAP:,}): {url}")
    return 0


def is_marked(body: str, marker: str) -> bool:
    return body.partition("\n")[0].strip() == marker


def marked_body(text: str, marker: str) -> str:
    content = text.partition("\n")[2] if is_marked(text, marker) else text
    return f"{marker}\n{content}"


def write_marked_comment(directory: Path, issue: int, marker: str, body: str) -> tuple[str, str]:
    marked = [comment for comment in listed(directory, f"repos/{{owner}}/{{repo}}/issues/{issue}/comments") if is_marked(comment["body"], marker)]
    if not marked:
        return "Created", post_comment(directory, issue, body)["html_url"]
    gh(directory, "api", "-X", "PATCH", f"repos/{{owner}}/{{repo}}/issues/comments/{marked[0]['id']}", "-f", f"body={body}")
    for extra in marked[1:]:
        gh(directory, "api", "-X", "DELETE", f"repos/{{owner}}/{{repo}}/issues/comments/{extra['id']}")
        print(f"Deleted the extra comment {extra['html_url']}")
    return "Updated", marked[0]["html_url"]


def print_state(roadmap: int, states: list[dict], comments: list[dict]) -> None:
    for state in states:
        size = len(state["body"].encode())
        over = f"; over the cap: the next write must trim it to {STATE_CAP:,} bytes" if size > STATE_CAP else ""
        print(f"State comment of #{roadmap}: {state['html_url']}\nupdated {state['updated_at']}, {size:,} bytes of {STATE_CAP:,}{over}\n")
        print(f"{state['body']}\n")
    since = max((state["updated_at"] for state in states), default="")
    newer = [comment for comment in comments if comment not in states and comment["updated_at"] >= since]
    print(f"{len(newer)} comment(s) updated since it:" if states else f"#{roadmap} has no state comment; its {len(newer)} comment(s):")
    for comment in newer:
        print(f"\n{comment_text(comment)}")


def comment_text(comment: dict, label: str = "") -> str:
    return f"{comment_header(comment, label)}\n{comment['body']}"


def comment_header(comment: dict, label: str = "") -> str:
    return f"--- {label}{comment['user']['login']}, updated {comment['updated_at']}: {comment['html_url']}"


def read(directory: Path, issue: int, only: list[int] | None) -> int:
    details = json.loads(gh(directory, "api", f"repos/{{owner}}/{{repo}}/issues/{issue}"))
    parent = parent_issue(directory, details)
    comments = listed(directory, f"repos/{{owner}}/{{repo}}/issues/{issue}/comments")
    if only and not all(1 <= number <= len(comments) for number in only):
        raise Refused(f"#{issue} has {len(comments)} comment(s); number them from 1 as read prints them.")
    shown = ", ".join(label_names(details)) or "none"
    parent_line = f"; parent #{parent['number']} {parent['title']}" if parent else ""
    head = f"#{issue} {details['title']} ({details['state']}; labels: {shown}{parent_line})\n{details['html_url']}"
    if not only:
        head = f"{head}\n\n{details.get('body') or ''}"
    if not comments:
        print(f"{head}\n\n#{issue} has no comments.")
        return 0
    numbers = sorted(set(only or range(1, len(comments) + 1)))
    label = {number: f"{number}/{len(comments)}, " for number in numbers}
    whole = {number: comment_text(comments[number - 1], label[number]) for number in numbers}
    short = {number: f"{comment_header(comments[number - 1], label[number])}\n{first_line(comments[number - 1]['body'])} "
                     f"[... {len(comments[number - 1]['body'].encode()):,} bytes]" for number in numbers}

    def printout(shortened: int) -> str:
        older = " ".join(map(str, numbers[:shortened]))
        hint = (f"Comments shown by their first line: {older}. `python3 {Path(__file__).resolve()} read {issue} --comments {older}` "
                "prints them, under the same cap.")
        return "\n\n".join([head, *(short[number] for number in numbers[:shortened]), *(whole[number] for number in numbers[shortened:]),
                            *([hint] if shortened else [])])

    shortened = len(numbers) - 1
    while shortened and len(printout(shortened - 1).encode()) <= READ_CAP:
        shortened -= 1
    print(printout(shortened))
    return 0


def first_line(text: str) -> str:
    return next((line.strip() for line in text.splitlines() if line.strip()), "")


def design(directory: Path, issue: int, body_file: Path) -> int:
    body = marked_body(body_file.read_text(encoding="utf-8"), DESIGN_MARKER)
    if not body.partition("\n")[2].strip():
        raise Refused(f"{body_file} is blank; write the design of #{issue} in it.")
    parent = parent_issue(directory, json.loads(gh(directory, "api", f"repos/{{owner}}/{{repo}}/issues/{issue}")))
    try:
        machine = list(machine_work(main_checkout(directory)).values())
    except subprocess.CalledProcessError:
        machine = []
    report = sibling_report(directory, parent, claimed_siblings(directory, issue, parent), machine)
    action, url = write_marked_comment(directory, issue, DESIGN_MARKER, body)
    print(f"{action} the design comment of #{issue}: {url}")
    if report:
        print(report)
    return 0


def design_comment_url(directory: Path, issue: int) -> str | None:
    return next((comment["html_url"] for comment in listed(directory, f"repos/{{owner}}/{{repo}}/issues/{issue}/comments")
                 if is_marked(comment["body"], DESIGN_MARKER)), None)


def block(directory: Path, issue: int, blocker: int, note_file: Path | None) -> int:
    details = json.loads(gh(directory, "api", f"repos/{{owner}}/{{repo}}/issues/{blocker}"))
    note_body = None if note_file is None else checked_note(details, issue, note_file)
    if blocker in (entry["number"] for entry in listed(directory, f"repos/{{owner}}/{{repo}}/issues/{issue}/dependencies/blocked_by")):
        print(f"#{issue} is already blocked by #{blocker}.")
    else:
        gh(directory, "api", "-X", "POST", f"repos/{{owner}}/{{repo}}/issues/{issue}/dependencies/blocked_by", "-F", f"issue_id={details['id']}")
        print(f"#{issue} is now blocked by #{blocker}.")
    if note_body is not None:
        print(f"Left the note on #{blocker}: {post_comment(directory, blocker, note_body)['html_url']}")
    return 0


def note(directory: Path, issue: int, source: int, body_file: Path) -> int:
    body = checked_note(json.loads(gh(directory, "api", f"repos/{{owner}}/{{repo}}/issues/{issue}")), source, body_file)
    print(f"Left the note on #{issue}: {post_comment(directory, issue, body)['html_url']}")
    return 0


def checked_note(target: dict, source: int, body_file: Path) -> str:
    number = target["number"]
    if number == source:
        raise Refused(f"A note goes to another issue; put what #{source} learned in its own comments.")
    if "pull_request" in target or target["state"] != "open":
        raise Refused(f"#{number} is not an open issue; file a follow-up issue instead, as docs/AgentWorkflow.md \"Reporting\" says.")
    return note_from(source, number, body_file)


def note_from(source: int, number: int, body_file: Path) -> str:
    text = body_file.read_text(encoding="utf-8").strip()
    if not text:
        raise Refused(f"{body_file} is blank; write the finding for #{number} in it.")
    return f"From #{source}:\n\n{text}"


def post_comment(directory: Path, issue: int, body: str) -> dict:
    return json.loads(gh(directory, "api", "-X", "POST", f"repos/{{owner}}/{{repo}}/issues/{issue}/comments", "-f", f"body={body}"))


def labels(directory: Path) -> int:
    existing = {entry["name"] for entry in json.loads(gh(directory, "label", "list", "--limit", "500", "--json", "name"))}
    for name, (color, description) in LABELS.items():
        if name not in existing:
            gh(directory, "label", "create", name, "--color", color, "--description", description)
            print(f"Created {name}")
    print("Every label of the flow exists.")
    return 0


# pick


def pick(root: Path, roadmap: int | None, outside: int | None, only: list[int] | None, exclude: list[int], running: list[int]) -> int:
    with_retries(lambda: git(root, "fetch", "--quiet", "--prune", "origin"))
    issues = {entry["number"]: entry for entry in listed(root, "repos/{owner}/{repo}/issues?state=open&per_page=100")
              if "pull_request" not in entry}
    if roadmap is not None and not is_roadmap(issues.get(roadmap, {})):
        raise Refused(f"#{roadmap} is not an open roadmap.")
    roadmaps = {number: listed(root, f"repos/{{owner}}/{{repo}}/issues/{number}/sub_issues?per_page=100")
                for number, entry in issues.items() if is_roadmap(entry) and has_open_sub_issues(entry)}
    parents = {entry["number"]: number for number, sub_issues in roadmaps.items() for entry in sub_issues}
    full = {number for number, sub_issues in roadmaps.items() if len(roadmap_claims(sub_issues)) >= config()["roadmap_claims"]}
    work = [entry for entry in machine_work(root).values() if entry.issue is not None]
    worked: dict[int, list[Work]] = {}
    for entry in work:
        worked.setdefault(entry.issue, []).append(entry)
    worktrees = {entry.issue: entry for entry in work if entry.worktree is not None}
    left: dict[str, int] = {}

    def leave(reason: str, entries: list[dict]) -> None:
        if entries:
            left[reason] = left.get(reason, 0) + len(entries)

    def claimed(entry: dict) -> bool:
        return CLAIM_LABEL in label_names(entry) or (entry["number"] in worked and released_work(root, entry["number"], worked[entry["number"]]) is None)

    def free(entries: list[dict]) -> list[dict]:
        reasons = {
            "later": lambda entry: LATER_LABEL in label_names(entry),
            "claimed": claimed,
            "blocked": lambda entry: (entry.get("issue_dependencies_summary") or {}).get("blocked_by", 0) > 0,
            "excluded": lambda entry: entry["number"] in exclude or entry["number"] in running,
            "in a roadmap with its claims": lambda entry: parents.get(entry["number"]) in full,
        }
        kept = []
        for entry in entries:
            reason = next((name for name, applies in reasons.items() if applies(entry)), None)
            if reason is None:
                kept.append(entry)
            else:
                leave(reason, [entry])
        return kept

    def open_sub_issues(number: int) -> list[dict]:
        return [entry for entry in roadmaps.get(number, []) if entry["state"] == "open" and not is_roadmap(entry)]

    def roadmap_free(number: int) -> list[dict]:
        return sorted(free(open_sub_issues(number)), key=priority)

    if roadmap is not None:
        sub_issues = open_sub_issues(roadmap)
        held = [entry["number"] for entry in sub_issues if entry["number"] not in running
                and entry["number"] in worktrees and worktrees[entry["number"]].session]
        scope = {"name": f"roadmap #{roadmap}", "open": len(sub_issues), "held": len(held), "done": not sub_issues}
        candidates = roadmap_free(roadmap)
    elif only is not None:
        scope = {"name": "the issues " + ", ".join(f"#{number}" for number in only)}
        candidates = sorted(free([issues[n] for n in only if n in issues and not is_roadmap(issues[n])]), key=backlog_rank)
    else:
        scope = {"name": "the backlog" + (f" outside roadmap #{outside}" if outside is not None else "")}
        alone = free([entry for number, entry in issues.items() if number not in parents and not is_roadmap(entry)])
        nexts = []
        for number in roadmaps:
            if number != outside:
                ranked = roadmap_free(number)
                nexts.extend(ranked[:1])
                leave("after its roadmap's next sub-issue", ranked[1:])
        flow = [entry for entry in alone + nexts if FLOW_LABEL in label_names(entry) and BUG_LABEL not in label_names(entry)]
        leave("flow work", flow)
        candidates = sorted([entry for entry in alone + nexts if entry not in flow], key=backlog_rank)

    available = available_memory()
    print(json.dumps({
        "at": int(time.time()),
        "room": {"free": available > config()["room_memory_gb"], "available_gb": round(available, 1), "needed_gb": config()["room_memory_gb"]},
        "scope": scope,
        "candidates": [{"number": entry["number"], "title": entry["title"], "labels": label_names(entry),
                        "roadmap": parents.get(entry["number"], 0)} for entry in candidates[:PICK_SHOWN]],
        "more": max(0, len(candidates) - PICK_SHOWN),
        "left_out": left,
        "busy": [{"issue": number, "worktree": str(entry.worktree), "session": entry.session, "files": busy_files(entry.worktree)}
                 for number, entry in sorted(worktrees.items()) if number in issues and number not in running],
    }))
    return 0


def is_roadmap(entry: dict) -> bool:
    return ROADMAP_LABEL in label_names(entry)


def has_open_sub_issues(entry: dict) -> bool:
    summary = entry.get("sub_issues_summary") or {}
    return summary.get("completed", 0) < summary.get("total", 0)


def priority(entry: dict) -> int:
    names = label_names(entry)
    return next((place for place, label in enumerate(PRIORITY_LABELS) if label in names), len(PRIORITY_LABELS))


def backlog_rank(entry: dict) -> tuple[int, bool, int]:
    return priority(entry), BUG_LABEL not in label_names(entry), entry["number"]


def busy_files(worktree: Path) -> list[str] | None:
    try:
        changed = git(worktree, "-c", "core.quotePath=false", "diff", "--name-only", "--no-renames", "--merge-base", upstream())
        untracked = git(worktree, "-c", "core.quotePath=false", "ls-files", "--others", "--exclude-standard")
    except (FileNotFoundError, NotADirectoryError):
        return None
    return sorted({*changed.splitlines(), *untracked.splitlines()})


def available_memory() -> float:
    available = re.search(r"^MemAvailable:\s+(\d+) kB$", Path("/proc/meminfo").read_text(), re.MULTILINE)
    return int(available.group(1)) / 1024 ** 2


# usage


def usage(projects: Path, session: str, as_json: bool = False) -> int:
    transcripts = transcripts_of(projects, session)
    if not transcripts:
        raise Refused(f"no transcript of session {session} under {projects}")
    beside = transcripts[0].parent / session
    messages: dict[str, dict] = {}
    times: list[datetime] = []
    for file in transcripts[:1] + sorted((beside / "subagents").rglob("*.jsonl")):
        for text in file.read_text(encoding="utf-8", errors="replace").splitlines():
            try:
                entry = json.loads(text)
            except ValueError:
                continue
            if not isinstance(entry, dict):
                continue
            if isinstance(entry.get("timestamp"), str):
                with contextlib.suppress(ValueError):
                    times.append(datetime.fromisoformat(entry["timestamp"].replace("Z", "+00:00")))
            message = entry.get("message")
            if entry.get("type") == "assistant" and isinstance(message, dict) and message.get("usage") and message.get("model") != "<synthetic>":
                messages[message.get("id") or f"{file}:{len(messages)}"] = message
    totals: dict[str, dict[str, int]] = {}
    for message in messages.values():
        used = message["usage"]
        split = used.get("cache_creation") or {}
        write5 = split.get("ephemeral_5m_input_tokens", 0) if split else used.get("cache_creation_input_tokens", 0)
        total = totals.setdefault(message["model"], dict.fromkeys(("input", "write5", "write1", "cache_read", "output"), 0))
        for key, count in (("input", used.get("input_tokens")), ("write5", write5), ("write1", split.get("ephemeral_1h_input_tokens")),
                           ("cache_read", used.get("cache_read_input_tokens")), ("output", used.get("output_tokens"))):
            total[key] += count or 0
    cost, unpriced, parts = 0.0, [], []
    for model, total in sorted(totals.items()):
        parts.append(f"{model} in {tokens(total['input'])}, cache write {tokens(total['write5'] + total['write1'])}, "
                     f"cache read {tokens(total['cache_read'])}, out {tokens(total['output'])}")
        price = PRICES.get(model)
        if price is None:
            unpriced.append(model)
            continue
        cost += (total["input"] * price["input"] + total["write5"] * price["input"] * 1.25 + total["write1"] * price["input"] * 2
                 + total["cache_read"] * price["cache_read"] + total["output"] * price["output"]) / 1_000_000
    reviews = 0
    with contextlib.suppress(FileNotFoundError):
        reviews = sum(1 for line in (beside / REVIEWS).read_text(encoding="utf-8").splitlines() if line.strip())
    scouts = 0
    for meta in (beside / "subagents").rglob("*.meta.json"):
        with contextlib.suppress(ValueError, OSError):
            scouts += str(json.loads(meta.read_text(encoding="utf-8")).get("agentType", "")).endswith("-scout")
    first, last = (min(times).timestamp(), max(times).timestamp()) if times else (0, 0)
    hours = (last - first) / 3600
    waits = recorded_waits(beside / JOB_WAITS, last)
    waiting = covered([(entry["start"], entry["end"]) for entry in waits if entry["kind"] == "jobs"]) / 3600
    review = covered([(entry["start"], entry["end"]) for entry in waits if entry["kind"] == "review"]) / 3600
    by_job: dict[str, list[tuple[float, float]]] = {}
    for entry in waits:
        for job in entry["jobs"]:
            by_job.setdefault(job["job"], []).append((entry["start"], job["until"]))
    jobs = {kind: round(covered(intervals) / 60, 1) for kind, intervals in by_job.items()}
    split_text = ", ".join(f"{kind} {minutes:.0f} min" for kind, minutes in sorted(jobs.items(), key=lambda pair: -pair[1]))
    cost_text = f"${cost:.2f}" + (f" (cost not counted: {', '.join(unpriced)})" if unpriced else "")
    line = "; ".join([f"{hours:.1f} h ({waiting:.1f} h waiting on jobs{': ' + split_text if split_text else ''}; "
                      f"review {review * 60:.0f} min)", *parts, cost_text,
                      f"reviews {reviews}, scouts {scouts}"])
    figures = {"line": line, "cost": round(cost, 2), "reviews": reviews, "scouts": scouts, "hours": round(hours, 4),
               "waiting": round(waiting, 4), "review": round(review, 4), "jobs": jobs, "ended": int(last)}
    print(json.dumps(figures) if as_json else line)
    return 0


def recorded_waits(path: Path, last: float) -> list[dict]:
    waits = []
    with contextlib.suppress(FileNotFoundError):
        for text in path.read_text(encoding="utf-8").splitlines():
            with contextlib.suppress(ValueError, KeyError, TypeError):
                entry = json.loads(text)
                jobs = [{"job": str(job["job"]), "until": min(float(job["until"]), last)} for job in entry.get("jobs", [])]
                # An entry with no kind was written by an issue.py older than the kinds: it counts as a wait on jobs, as it did then.
                waits.append({"kind": str(entry.get("kind", "jobs")), "start": float(entry["start"]),
                              "end": min(float(entry["end"]), last), "jobs": jobs})
    return waits


def covered(intervals: list[tuple[float, float]]) -> float:
    """The seconds the intervals cover, those that overlap counted once."""
    total, reach = 0.0, 0.0
    for begin, end in sorted(intervals):
        begin = max(begin, reach)
        if end > begin:
            total += end - begin
            reach = end
    return total


def tokens(count: int) -> str:
    return f"{count / 1_000_000:.1f}M" if count >= 1_000_000 else f"{count / 1000:.0f}k" if count >= 10_000 else str(count)


# hooks


def enter_check(hook: dict) -> int:
    cwd = Path(str(hook.get("cwd") or "."))
    requested = (hook.get("tool_input") or {}).get("path")
    if not requested or (cwd / requested).resolve() != cwd.resolve():
        return 0
    try:
        root = main_checkout(cwd)
    except subprocess.CalledProcessError:
        return 0
    print(f"The shell is already in {cwd}, so EnterWorktree would refuse it: run `cd {root}` as a Bash call of its own, then call "
          "EnterWorktree again.", file=sys.stderr)
    return 2


# git and gh


def in_checkout(root: Path, path: Path) -> Path:
    return path.relative_to(root) if path.is_relative_to(root) else path


def main_checkout(directory: Path) -> Path:
    return Path(git(directory, "rev-parse", "--path-format=absolute", "--git-common-dir")).parent


def worktree_root(directory: Path) -> Path:
    return Path(git(directory, "rev-parse", "--show-toplevel"))


def is_ancestor(directory: Path, ancestor: str, descendant: str) -> bool:
    return subprocess.run(["git", "merge-base", "--is-ancestor", ancestor, descendant], cwd=directory, capture_output=True).returncode == 0


def parent_issue(directory: Path, details: dict) -> dict:
    url = details.get("parent_issue_url")
    return json.loads(gh(directory, "api", url)) if url else {}


def listed(directory: Path, endpoint: str) -> list[dict]:
    return [json.loads(line) for line in gh(directory, "api", "--paginate", "--jq", ".[]", endpoint).splitlines()]


def label_names(entry: dict) -> list[str]:
    return [label["name"] for label in entry.get("labels", [])]


def git(directory: Path, *arguments: str) -> str:
    return subprocess.run(["git", *arguments], cwd=directory, check=True, capture_output=True, text=True).stdout.strip()


def gh(directory: Path, *arguments: str) -> str:
    """Runs gh; the copy in an issue's directory names the repository the claim recorded beside it."""
    environment = {**os.environ, "GH_PROMPT_DISABLED": "1"}
    repository = Path(__file__).resolve().parent / REPOSITORY_FILE
    if repository.is_file():
        environment["GH_REPO"] = repository.read_text(encoding="utf-8").strip()
    return subprocess.run(["gh", *arguments], cwd=directory, check=True, capture_output=True, text=True, env=environment).stdout.strip()


def with_retries(action):
    for attempt in range(GITHUB_ATTEMPTS):
        try:
            return action()
        except subprocess.CalledProcessError as error:
            if attempt == GITHUB_ATTEMPTS - 1 or not is_server_error(error.stderr or ""):
                raise
            print(f"GitHub failed ({last_line(error)}); retrying.", file=sys.stderr, flush=True)
            time.sleep(GITHUB_PAUSE_SECONDS)


def is_server_error(stderr: str) -> bool:
    pattern = r"(?:HTTP|error:?)\s*5\d\d\b|Internal Server Error|Bad Gateway|Service Unavailable|Gateway Time-?out|timed out"
    return re.search(pattern, stderr, re.IGNORECASE) is not None


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
