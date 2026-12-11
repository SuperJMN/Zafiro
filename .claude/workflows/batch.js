export const meta = {
  name: 'batch',
  description: 'Carry Zafiro issues from the backlog, one roadmap or a list, through /issue in up to two lanes',
  whenToUse: 'A long run over the priority backlog, a roadmap or a list of issues: each issue gets a fresh /issue orchestrator. Args: { roadmap?: <n>, issues?: [<n>, ...] (instead of roadmap: only these issues), max?: <merges; default: none with a roadmap or issues, 6 otherwise>, lanes?: 1 | 2, backlog?: false (with roadmap: a lane with no free sub-issue stays idle instead of carrying a backlog issue) }.',
  phases: [
    { title: 'Pick', detail: 'a scout chooses among the free issues `issue.py pick` lists' },
    { title: 'Issue', detail: 'one headless /issue session per issue, up to two lanes' },
    { title: 'Wait', detail: 'an idle lane waits 9 minutes before it picks again, unless the other lane ends first' },
    { title: 'Retro', detail: "a retrospective of the agents' environment every 8 sessions and at the end of the run, which also judges the open flow issues" },
    { title: 'Design', detail: 'a review of the design of what the run merged, every 8 merges and when a trajectory alarm fires, on Opus when most of those merges ran on Fable and on Fable otherwise' },
    { title: 'Close', detail: "a roadmap's closing check" },
  ],
}

// Scheduling only: what an issue's cycle does is /issue's, how issues are
// chosen is Claiming.md's. This adds what a lane without the
// user needs. An agent inside a workflow cannot launch subagents, so each
// cycle runs as its own headless session, which can.


const ROADMAP = Number(args?.roadmap) || null
// The issues a run carries when the owner names them, as a list, a number or
// text; a run carries a roadmap or a list, and a list that names no issue is a
// mistake, never the backlog.
const ISSUES = args?.issues == null ? [] : [args.issues].flat().flatMap(v => String(v).split(/[\s,#]+/)).filter(Boolean).map(Number)
if (args?.issues != null && (ROADMAP || !ISSUES.length || !ISSUES.every(n => Number.isInteger(n) && n > 0))) {
  throw new Error(ROADMAP ? 'batch takes a roadmap or issues, not both' : `issues must name issue numbers only: ${JSON.stringify(args.issues)}`)
}
const LANES = Number(args?.lanes) === 1 ? 1 : 2
const BACKLOG = Boolean(ROADMAP) && args?.backlog !== false && args?.backlog !== 'false'
// A roadmap or a list ends on its own; a backlog does not, so it needs a limit.
const MAX = Number(args?.max) || (ROADMAP || ISSUES.length ? Infinity : 6)
// A lane whose pick found nothing while the other lane runs picks again after
// this wait, or when the other lane ends if that comes first: an issue freed
// from outside the run, or room on the machine, waits no longer than this.
// Two foreground Bash calls of half of it hold it, each under the 5-minute
// prompt cache, as issue.py watch's waits are.
const IDLE_SECONDS = 540
const IDLE_MINUTES = IDLE_SECONDS / 60

const PICK = {
  type: 'object',
  properties: {
    issue: { type: 'integer', description: 'The issue to run next, or 0 when none is free' },
    printed: { type: 'string', description: 'The JSON object the last run of issue.py pick printed, whole and unchanged' },
    reason: { type: 'string', description: 'Why no issue is free, when issue is 0' },
    skipped: {
      type: 'array',
      items: {
        type: 'object',
        properties: {
          issue: { type: 'integer' },
          why: { type: 'string' },
          owner: { type: 'boolean', description: "True when skipped for an owner's choice no comment settles" },
        },
        required: ['issue', 'why', 'owner'],
      },
    },
  },
  required: ['issue', 'printed', 'skipped'],
  additionalProperties: false,
}

const CYCLE = {
  type: 'object',
  properties: {
    status: { type: 'string', enum: ['merged', 'split', 'closed', 'owner', 'failed', 'stopped'] },
    pr: { type: 'integer', description: 'The merged pull request, or 0' },
    summary: { type: 'string', description: 'A couple of sentences for the user, as docs/AgentWorkflow.md "Reporting" says' },
    question: { type: 'string', description: 'The decision asked of the owner on the issue, for status owner' },
    newIssues: { type: 'array', items: { type: 'integer' }, description: 'Issues this cycle opened (splits, follow-ups)' },
  },
  required: ['status', 'pr', 'summary', 'newIssues'],
  additionalProperties: false,
}

const RETRO = {
  type: 'object',
  properties: {
    filed: { type: 'array', items: { type: 'integer' }, description: 'Issues this retrospective opened' },
    commented: { type: 'array', items: { type: 'integer' }, description: 'Open issues it added evidence to' },
    closed: { type: 'array', items: { type: 'integer' }, description: 'Flow issues it closed as stale or superseded' },
    ripe: { type: 'array', items: { type: 'integer' }, description: 'Every open flow issue that is ripe after its judgement' },
    notes: { type: 'string', description: 'A few lines in English: the one-off findings, and what worked and should stay' },
  },
  required: ['filed', 'commented', 'closed', 'ripe', 'notes'],
  additionalProperties: false,
}

const DESIGN = {
  type: 'object',
  properties: {
    verdict: { type: 'string', enum: ['continue', 'stop'], description: 'stop only for a product decision of the owner, or a roadmap that does not converge and that your powers cannot put right' },
    filed: { type: 'array', items: { type: 'integer' }, description: 'Root-cause issues this review opened, two at most' },
    blocked: { type: 'array', items: { type: 'integer' }, description: 'Open issues it blocked on a root-cause issue' },
    closed: { type: 'array', items: { type: 'integer' }, description: 'Issues the run opened that it closed as not planned' },
    notice: { type: 'string', description: 'For the owner, as docs/AgentWorkflow.md "Reporting" says: what it saw and what it did, in a few plain sentences' },
  },
  required: ['verdict', 'filed', 'blocked', 'closed', 'notice'],
  additionalProperties: false,
}

const CLOSE = {
  type: 'object',
  properties: {
    summary: { type: 'string', description: 'What the closing check found and did, as docs/AgentWorkflow.md "Reporting" says' },
    newIssues: { type: 'array', items: { type: 'integer' }, description: 'Sub-issues it added' },
  },
  required: ['summary', 'newIssues'],
  additionalProperties: false,
}

// What a lane returns: the session's result, the session that produced it,
// and died when the session ended without a result; for an issue cycle, also
// whether the session returned its result and the issue's worktree.
function withSession(schema, issue) {
  const properties = { ...schema.properties, session: { type: 'string', description: "The headless session's id, absent when it never started" },
    usage: { type: 'string', description: 'The line issue.py usage printed for the session, or the end of its error' },
    cost: { type: 'number', description: 'The cost issue.py usage printed for the session' },
    reviews: { type: 'integer', description: 'The review rounds issue.py usage counted for the session' },
    hours: { type: 'number', description: 'The hours issue.py usage measured for the session' },
    waiting: { type: 'number', description: 'The hours of them issue.py usage counted as waiting on jobs' },
    ended: { type: 'integer', description: 'The epoch seconds issue.py usage gave as the end of the session' },
  }
  if (properties.status) properties.status = { ...properties.status, enum: [...properties.status.enum, 'died'] }
  if (!issue) return { ...schema, properties }
  properties.output = { type: 'boolean', description: 'What the jq command of step 6 printed: true when out.json held a structured_output, false otherwise' }
  properties.worktree = { type: 'string', description: "The issue's worktree, absent when none exists" }
  return { ...schema, properties, required: [...schema.required, 'output'] }
}

const ROADMAPS = 'docs/workflow/Claiming.md "Roadmaps"'

// A flow issue is one labelled FLOW: work on the agents' environment, which
// retrospectives file and judge. It enters a run through the retrospective
// pick, within the flow's budget, or as a sub-issue of the run's roadmap;
// `issue.py pick` leaves it out of the backlog, unless it is a bug (a red
// master or a broken tool goes first).
const FLOW = 'layer:workflow'

// A pick's scope is the arguments `issue.py pick` takes for it: none for the
// backlog, which leaves flow work unless it is a bug and takes of a roadmap
// only its next sub-issue; the roadmap's sub-issues in a roadmap run; the
// named issues in a run over a list.
const scope = ROADMAP ? `--roadmap ${ROADMAP}` : ISSUES.length ? `--issues ${ISSUES.join(' ')}` : ''
// What a lane without a free sub-issue may carry when BACKLOG is set: the
// backlog, minus the roadmap's own sub-issues.
const backlogPickScope = `--outside ${ROADMAP}`

// others: the running issue numbers.
// pickScope: where to choose; only a roadmap's own pick is about its end.
// The command prints, as one JSON object, the order, the claims, the blockers,
// the busy files, the room and the roadmap's counts. The agent judges the
// candidates it lists and returns the object whole (a script runs no command):
// readPick takes from it every fact the run uses.
function pickPrompt(exclude, others, pickScope = scope) {
  const command = ['python3 tools/agent/issue.py pick', pickScope, exclude.length ? `--exclude ${exclude.join(' ')}` : '', others.length ? `--running ${others.join(' ')}` : ''].filter(Boolean).join(' ')
  return `Choose the next Zafiro issue for a batch run, in the repository's main checkout. Change nothing: no claim, comment or label.

Run \`${command}\`, in a call of its own. It prints one JSON object: the time, whether the machine has room, the free issues of the pick's scope (candidates) in the order docs/workflow/Claiming.md gives, how many more follow, and the files that the worktrees of open issues outside this run's running lanes already change (busy: claims outside --running). Rebuild none of that from gh or git. Return as printed the object of the last run of the command, whole and unchanged.
${others.length ? `
Another lane runs (${others.map(n => `#${n}`).join(', ')}): when room.free is false, return issue 0 at once.
` : ''}
Take the candidates in order. Read one with its comments (\`python3 tools/agent/issue.py read <n>\`, a call of its own). Skip it when it leaves an owner's choice (.claude/skills/issue/SKILL.md step 2) that no comment settles, with owner true and the question as why. When busy is non-empty, skip it, with the shared files as why, when its change will likely touch a file of a busy worktree of another issue (a candidate's own worktree is the work a released claim kept, which its claim takes up). Return the first candidate you do not skip. When you skipped every candidate and more follow, run the command again with those added to --exclude.

Return issue 0 with the reason when nothing is free.`
}

// A pick's answer with the facts of the object it returned as printed: the
// time, the room, the roadmap's counts (0 outside a roadmap's pick) and the
// chosen candidate's title, labels and roadmap. null for an answer that is
// not one: no object, or an issue that is not among its candidates.
function readPick(p) {
  let o
  try {
    o = JSON.parse(p.printed)
  } catch {
    return null
  }
  const chosen = p.issue ? o?.candidates?.find(c => c.number === p.issue) : { labels: [], roadmap: 0 }
  if (!o || !chosen || typeof o.at !== 'number' || typeof o.room?.free !== 'boolean') return null
  const { open = 0, held = 0, done = false } = o.scope ?? {}
  return { ...p, at: o.at, room: o.room.free, open, held, roadmapDone: done, title: chosen.title, labels: chosen.labels, roadmap: chosen.roadmap }
}

const FOREGROUND = 'This session ends when you end your turn, and whatever still runs then is lost: never end it while a subagent or a command you started still runs. Launch subagents in the foreground.'
// An issue cycle works in an issue's worktree, where issue.py start and wait apply.
const CYCLE_WAITS = 'zafiro-reviewer always runs in the background, whatever the launch asks: wait on it, after its launch and after each SendMessage, as /issue step 5 says. Run a command that can outlast a Bash call, such as `publish` (`issue.py submit` starts the merge gate of each version itself), with `issue.py start <name> -- <command>` and wait on it with `issue.py wait <name>`, as `issue.py start --help` and `issue.py wait --help` say.'

// fable: the issue carries the label model:fable, so its session runs on
// Fable (Claiming.md "Labels"), and so does its reviewer, whose definition
// names Opus.
function cycleRules(roadmap, fable) {
  return `You run headless, as one lane of a batch run that may hold another, and there is no user to ask.
- ${FOREGROUND}
- ${CYCLE_WAITS}${fable ? `
- The issue is labelled model:fable: launch zafiro-reviewer with the Agent tool's model set to fable.` : ''}
- When the work needs an owner's decision, ask it in a comment on the issue, stop, keeping the claim and the worktree, and return it.
- Where /issue says to claim or choose another issue, return instead: the batch run picks the next one.${roadmap ? `
- The issue is a sub-issue of roadmap #${roadmap}: carry it and update its state comment as ${ROADMAPS} says.` : ''}

Status: merged (a pull request merged and cleaned up, even after narrowing the issue), split (closed into new issues without a merge), closed (closed without a merge, such as a bug that does not reproduce), owner (with the question), failed (the publish gate failed twice after fixes, or another stop; the summary says where the work is), stopped (\`claim\` exited 3, or /issue step 3 blocked the issue on another; list a blocker you opened in newIssues).`
}

const CLOSE_RULES = `You run headless, at the end of a batch run, and there is no user to ask.
- ${FOREGROUND} Keep each command within one foreground Bash call.
- When the work needs an owner's decision, ask it in a comment on the roadmap, and say so in the summary.
- If you add a sub-issue, stop there and say so: a new batch run carries it.`

// A retrospective reads the sessions' transcripts for changes to the agents'
// environment, while the lanes go on; it files only what recurs, and judges
// the flow issues: it returns the ripe ones and closes the stale ones.
const RETRO_EVERY = 8

const issueList = numbers => numbers.map(n => `#${n}`).join(', ') || 'none'

// The UTC hour and minute of epoch seconds.
const clockTime = seconds => new Date(seconds * 1000).toISOString().slice(11, 16)
const hoursText = seconds => `${(seconds / 3600).toFixed(1)} h`

// The lanes' idle stretches so far, an open one up to the run's clock, as the
// retrospective reads them; '' when no lane was idle.
function idleText() {
  const stretches = [...idle, ...[...idleOpen.values()].map(s => ({ ...stretch(s, clock), open: true }))].filter(s => s.to > s.from)
  if (!stretches.length) return ''
  const lanes = [...new Set(stretches.map(s => s.lane))].sort()
  return lanes.map(l => {
    const own = stretches.filter(s => s.lane === l)
    return `- lane ${l}: ${hoursText(own.reduce((sum, s) => sum + s.to - s.from, 0))} idle\n${own.map(s => `  - ${clockTime(s.from)}–${clockTime(s.to)} UTC${s.open ? ' (still idle)' : ''}, ${hoursText(s.to - s.from)}: ${s.why}`).join('\n')}`
  }).join('\n')
}

// earlier: the retrospectives this run already made, as entries of `retros`.
// final: the run's last retrospective, which judges every open flow issue,
// even with no session left to read.
// lanes: the lanes' idle stretches (idleText), '' when none.
function retroPrompt(sessions, earlier, final, lanes) {
  const judged = final ? 'every flow issue' : 'the flow issues that these sessions show, or that you file or comment on'
  return `Run a retrospective of the Zafiro batch sessions below: find changes to the agents' environment that would make later issues cheaper or safer, and judge the open flow issues, those labelled ${FLOW}. The environment is AGENTS.md, docs/AgentWorkflow.md and docs/workflow/, .claude/agents/, .claude/skills/, .claude/workflows/ and tools/agent/; the code the sessions changed is not your subject. Other sessions keep working meanwhile: change no repository file or worktree, no claim and no label of an existing issue, and close issues only as "Judge" says.

${sessions.length ? `Sessions (issue, session id, the line issue.py usage printed, with its hours and those it waited on jobs alone):
${sessions.map(s => `- #${s.issue} ${s.session}${s.anomalies.length ? ` (anomalous: ${s.anomalies.join('; ')})` : ''}: ${s.usage ?? 'no usage'}`).join('\n')}` : 'No session is left to read: the earlier retrospectives read this run\'s sessions. File nothing; judge only.'}
${lanes ? `
The run's lanes were idle, with nothing to carry, for these stretches so far, with the reason of the pick that found nothing first and, when more did, their number and the last one's reason (an idle lane picks again every ${IDLE_MINUTES} minutes and when the other lane ends; the stretch ends at the lane's first pick that finds an issue, or at the lane's end). No session shows this: it is the run's own time.
${lanes}
` : ''}${earlier.length ? `
Earlier retrospectives of this run, in order, with the sessions they read and their notes; their sessions count towards a pattern, and you may read their transcripts again to confirm one:
${earlier.map(r => `- ${r.sessions.map(s => `#${s.issue} ${s.session}`).join(', ')}; filed ${issueList(r.filed)}, closed ${issueList(r.closed)}, ripe ${issueList(r.ripe)}: ${r.notes}`).join('\n')}
` : ''}
Each session is an orchestrator running .claude/skills/issue/SKILL.md with the subagents of .claude/agents/. Its transcript is ~/.claude/projects/<project>/<session id>.jsonl, and its subagents' are the *.jsonl under <project>/<session id>/subagents/. They are megabytes of JSONL: read them only through short Python scripts you write in a directory of your own (\`mktemp -d -p <your scratchpad directory>\`) and run with \`python3 -I\`, and bound everything you print. Extract each agent's tool calls with their durations and output sizes, refused or failed calls, retries and waits, the reviewers' verdict lines and findings, and the gate's runs.

Look for, with figures (minutes, rounds, calls):
- checks: a mistake a test run, a tool or a check could have caught sooner; a check that was slow, blocked or misused;
- review: a defect found only in a later round, or fixed at one site while others of its kind remained;
- steering: a rule ignored, contradicted or without effect, a prescribed command that was refused, a place where an agent improvised because a rule was unclear;
- tool economy: expensive, refused or repeated calls, waits, rebuilds;
- information: something an agent needed and could not get.

File an issue, one at most, only for a pattern seen in two sessions or more of this run, or for one cause that cost 60 minutes or more in one session or in the lanes' idle time. A cause you believe another change fixed still counts until a session that ran after that change measures the fix: file it, or comment on its issue, naming that change. First search the open issues (\`gh issue list --state open --search <words>\`), the flow issues among them: when one covers it, add the new evidence in a comment on it instead, unless "Judge" finds it ripe. Start the issue or the comment with "From the retrospective of the sessions of" and the issues of the sessions that show the pattern; then write the problem and its figures, and in an issue the change (which file, what it says or what tool does it) and what it replaces; a change to the rules of those documents, agents or skills says it goes in a change of its own. Label a new issue ${FLOW}, enhancement and priority:high when it costs ten minutes or more in each session where it happens, or 60 minutes or more once, priority:medium otherwise. Propose a tool or a check before a rule; never a check that searches text or messages, or a rule that repeats one; keep what works. Credit no AI in what you publish.

Judge the flow issues, which are the open issues labelled ${FLOW}, unless one is labelled agent:claimed or later:
- Ripe, of every flow issue: one whose evidence, in its body and all its comments, sums to 30 minutes or more, or names five sessions or more that show its pattern. Change no label of it and add no comment or evidence to it: the run picks the ripe issues within its budget for flow work.
- Stale, of ${judged}: an issue that is not ripe whose pattern none of the last ten sessions the retrospectives read shows. An issue that names no pattern a session can show, such as a design change the owner or a coordinating session filed, is never stale. The sessions read are this run's, in the order above, and before them those of the earlier batch runs, in their records: the files ~/.claude/projects/<the main checkout's project directory>/*/workflows/wf_*.json whose workflowName is batch, result.retros[].issues, in the order of the run's timestamp and of the entries (a run without a result counts none). Its body and comments say which sessions showed its pattern. Close it as not planned with one comment that gives its evidence and the sessions read since, and says that a later retrospective files it again if the pattern comes back.
- Superseded, of ${judged}: when it contradicts or undoes another issue, open or merged, say so in one comment on each and judge the pair by their figures: close the weaker one as not planned when it is open and a flow issue you may judge; any other gets the comment only.
Never close an issue because you believe another change fixed it: it stays open until a session that ran after that change measures the fix. Close issues only so.

Return the issues you filed, commented and closed, as ripe every open flow issue that is ripe after your judgement, and in notes the one-off findings and what worked.`
}

// A design review reads what the run merged since the last one, not the
// sessions: the reviewer sees one change and the retrospective the agents'
// environment, so nothing else looks at the code from one issue to the next.
// It runs on another model than the one that wrote and reviewed the changes:
// on Opus when most of the merges it reads ran on Fable, on Fable otherwise.
// window: { merged: [{ issue, pr, fable }], opened: [{ issue, by }], alarms: [text] }.
// earlier: the design reviews this run already made, as entries of `designs`.
const DESIGN_EVERY = 8

function designPrompt(window, earlier) {
  return `Review the design of what a Zafiro batch run merged, as the lead engineer of a team would between sprints: the reviewer of each change saw that change alone, and nobody has looked at them together. AGENTS.md holds the project's principles and docs/AgentWorkflow.md "Mechanisms" what counts as a defective mechanism. Other sessions keep working meanwhile: change no repository file, worktree or claim, and change issues only as "Powers" says.

${ROADMAP ? `The run carries roadmap #${ROADMAP}: read its body, with its done condition, and its state comment (${ROADMAPS}).` : 'The run carries the backlog, outside any one roadmap.'}
Merged since the last design review (issue, pull request): ${window.merged.map(m => `#${m.issue} (PR #${m.pr})`).join(', ') || 'none'}.
Issues the run opened meanwhile, with the issue whose cycle opened each: ${window.opened.map(o => `#${o.issue} (by #${o.by})`).join(', ') || 'none'}.
${window.alarms.length ? `The run's trajectory raised an alarm, and its lanes pick nothing until you return:
${window.alarms.map(a => `- ${a}`).join('\n')}
` : ''}${earlier.length ? `Earlier design reviews of this run, in order:
${earlier.map(d => `- of ${issueList(d.issues)}: ${d.verdict}; filed ${issueList(d.filed)}, blocked ${issueList(d.blocked)}, closed ${issueList(d.closed)}: ${d.notice}`).join('\n')}
` : ''}
Read each merged pull request (\`gh pr view <n> --json title,body,files,additions,deletions\`, and \`gh pr diff <n>\` for the files that matter) and each opened issue (\`gh issue view <n>\`), through short scripts you write in a directory of your own (\`mktemp -d -p <your scratchpad directory>\`) and run with \`python3 -I\`, bounding everything you print. Read the current code of an area on origin/master when a question needs it. Do not read the sessions' transcripts.

Answer each question with evidence (issues, pull requests, files); "no" is an answer:
1. Do three or more bugs or follow-ups, among those merged, opened and the open issues they name, hit the same mechanism? Then the fault is the mechanism's design, not each case.
2. Did a change add or extend something a well-established reference design in the same domain would not do, a mechanism "Mechanisms" calls a defect, or a second path for one case where a general one should cover it?
3. Which production area grew most, and does what its users gained justify it?
4. Which tests did correct changes have to adapt or delete, and did the tests a change added cost more lines than the code they guard?
5. ${ROADMAP ? 'Does the roadmap converge: does its done condition need each issue the run opened?' : 'Did the run open issues that no user, sample or test of the repository needs?'}

Powers, each used only on the evidence of a question, never on an issue labelled agent:claimed or later (a session carries it, or the owner parked it), with the copy of tools/agent/issue.py on origin/master in your directory (docs/workflow/Claiming.md "Choosing and claiming work" says how):
- File at most two root-cause issues, labelled priority:high and bug or enhancement. Each names the mechanism, the cases that show its fault and the design that covers them all, and what it replaces; its acceptance names only cases the repository's code, tests, samples or users show (the test of ${ROADMAPS}). Search the open issues first, and comment on one that already covers it instead.
- Block on a root-cause issue the open issues that patch a symptom of it (\`issue.py block <n> --by <root cause>\`, with \`--note-file\` saying what the root cause must cover).${ROADMAP ? `
- Add a root-cause issue to the roadmap when its done condition cannot hold without it (\`issue.py roadmap-add\`, as ${ROADMAPS} says).` : ''}
- Label model:fable (docs/workflow/Claiming.md "Labels") each root-cause issue you file and the issues an alarm's chain opened last.
- Close as not planned, with one comment that gives the reason and says a later session files it again if a real case appears, an issue the run opened that ${ROADMAP ? "the roadmap's done condition does not need and " : ''}no user, sample or test of the repository needs.
Change nothing else: no code, no other label, no other issue. Credit no AI in what you publish.

Return continue unless the run must not go on: stop is for a product decision that is the owner's (/issue step 2 says which are), asked in a comment on ${ROADMAP ? 'the roadmap' : 'the issue it concerns'}, or for a roadmap that does not converge and that the powers above cannot put right. Return the issues you filed, blocked and closed, and in notice what you saw and what you did, for the owner.`
}

// The UTF-8 byte length of a string, as wc -c counts it.
function utf8Length(text) {
  let bytes = 0
  for (const c of text) {
    const code = c.codePointAt(0)
    bytes += code < 0x80 ? 1 : code < 0x800 ? 2 : code < 0x10000 ? 3 : 4
  }
  return bytes
}

// The launch is one plain `claude -p` command, which the allow rule
// Bash(claude -p:*) covers whole; the rule lives in the main checkout's
// .claude/settings.local.json (Claiming.md). Anything chained to it
// sends it to the auto mode classifier, which denies it on some runs. A
// subagent's Bash calls all start in the run's directory, so the run checks
// that it is the main checkout instead of entering it. The prompt and OWN_DIR
// go into double-quoted shell words: keep `$`, backticks and double quotes out
// of them.
// The schema goes into a single-quoted one, with its apostrophes escaped.
// The session names its model (model): without --model it takes the user's
// default, which a /model in any other session changes. It runs without
// auto-memory (--settings): the memory of the main checkout's project is the
// coordinating session's, not an issue's, and the session would load its index
// on every turn of every agent. ScheduleWakeup and Monitor are
// denied: with them a session opened autonomous loops or waited in the
// background, and ended without its structured output.
// For an issue cycle (issue > 0) the wrapper also checks GitHub before taking
// a missing or failed result as one, says whether out.json held the session's
// structured output, read from the JSON, and names the issue's worktree;
// resume is the session id of a first run to continue, which may have ended
// before it claimed the issue: the resumed session reads that in its own history.
const RESUME_PROMPT = 'Continue the work of the previous run of this session. When that run did not claim the issue, claim it as /issue step 1 says before working on it. Wait for subagents and commands the way your rules say. Return the structured output.'
// A headless session has no scratchpad, the directory AGENTS.md and
// Claiming.md send a session to before a claim: the wrapper's own directory,
// where it already copied origin's issue.py and flow.json, takes its place.
// It goes into the system prompt (--append-system-prompt), not the prompt,
// whose words after /issue <n> would become the skill's arguments.
const OWN_DIR = "Your own directory, which this headless session has instead of Claude Code's scratchpad, is <dir>: it holds origin's issue.py and flow.json, fetched as the session started. Where AGENTS.md or docs/workflow/Claiming.md send you to the scratchpad, use <dir>: run origin's issue.py as python3 <dir>/issue.py instead of fetching and copying it again, the claim included, and make each directory of your own inside it with mktemp -d -p <dir>. After a claim, the issue's directory that claim printed takes its place, as AGENTS.md says."

function headlessPrompt(prompt, rules, schema, fallback, issue, resume, model) {
  const json = JSON.stringify(schema).replace(/'/g, '\\u0027')
  return `Run one headless Claude Code session and return its result. Do nothing else: do not read, judge or change its work.

Shell variables do not persist between your tool calls: in every command below, write the literal directory that step 1 prints where it says <dir>.

1. Make a directory of your own: \`mktemp -d -p <your scratchpad directory>\`. Write \`<dir>/rules.md\` verbatim, the text between the RULES markers, with a quoted heredoc whose delimiter does not appear in it, and check that \`wc -c < <dir>/rules.md\` prints ${utf8Length(rules) + 1}. Rewrite it if not.
RULES-BEGIN
${rules}
RULES-END
2. Run \`pwd\` and \`git rev-parse --path-format=absolute --git-common-dir\`, as two commands. When the first is not the parent of the second, return ${fallback}, with the summary "batch must run from the repository's main checkout", and stop. Then run \`git fetch -q origin\`, \`git show origin/master:tools/agent/issue.py > <dir>/issue.py\` and \`git show origin/master:tools/agent/flow.json > <dir>/flow.json\` as three commands of their own, the second and third also when the first fails; when the second or third fails, return ${fallback}, with the end of its error as the summary, and stop.${resume ? '' : " Then run \`python3 -c 'import uuid;print(uuid.uuid4())'\` as a command of its own: its output is the session id <uuid>, written literally in step 3."}${issue ? ' Then run \`date -u +%Y-%m-%dT%H:%M:%SZ\` as a command of its own: its output is the launch time <launched>, written literally in step 7.' : ''}
3. Start the session with Bash's run_in_background option, with exactly this command, the directory written out in full where it says <dir>. Put nothing before or after it: no \`D=\` or other shell variable, no \`cd\`, not even \`&\`. The permission rule that lets the session start covers only a command that begins with \`claude -p\`; anything else sends it to a check that may deny it:
   \`claude -p "${resume ? RESUME_PROMPT : prompt}"${resume ? ` --resume ${resume}` : ' --session-id <uuid>'} --model ${model} --settings '{"autoMemoryEnabled":false}' --disallowedTools ScheduleWakeup Monitor --append-system-prompt-file <dir>/rules.md --append-system-prompt "${OWN_DIR}" --json-schema '${json}' --output-format json --permission-mode auto --permission-prompts none < /dev/null > <dir>/out.json 2> <dir>/err.txt\`
4. Wait until it ends with \`python3 <dir>/issue.py watch ${resume ?? '<uuid>'}\`, whose argument is the session id and which finds the session's process itself, as a foreground Bash command with a timeout of 600000, and run it again at once each time it exits 124: the session can run for hours. Each run waits at most 270 s, which ends it before your prompt cache's 5-minute life, so that your next turn reads your context from the cache instead of writing it again, and before Bash's own timeout, which would move it to the background and leave it running beside the next one. On exit 0 the session has ended: go to step 5. On any other exit go to step 5 too, and the end of what watch printed is the summary of a fallback return below: on 3 watch ended the session because its transcripts had not changed for 20 minutes the machine was awake, a stall, which is never a usage limit: its fallback status is failed, never died; on another the error is watch's own. Do not wait with Monitor or a background command, which return at once: your turn must not end while the session runs, because ending it kills the session. Do nothing else meanwhile.
5. Run \`python3 <dir>/issue.py usage ${resume ?? '<uuid>'} --json\`. The session started when it prints its object, or \`<dir>/out.json\` exists and is not empty; when it did not start, return no \`session\` below. On every return below, set \`usage\`, \`cost\`, \`reviews\`, \`hours\`, \`waiting\` and \`ended\` to the fields line, cost, reviews, hours, waiting and ended of the JSON object it prints; when it fails, set \`usage\` to the end of its error and leave the others out.
6. ${issue ? `Run \`jq '.structured_output != null' <dir>/out.json\` and \`realpath -e .claude/worktrees/${issue}-*\` as two commands of their own. On every return below, set \`output\` to true when the first printed \`true\`, and to false otherwise (also when it failed or printed nothing), and set \`worktree\` to the path the second printed, leaving it out when that failed. Then read \`<dir>/out.json\`. When \`output\` is true and its \`structured_output\`'s status is not failed, return that \`structured_output\`, with \`session\` set to the session id (when started).
7. Otherwise (no \`structured_output\`, or status failed) check GitHub: \`gh issue view ${issue} --json state\` and \`gh pr list --state merged --search '"Closes #${issue}" in:body merged:>=<launched>' --json number,body --limit 100\`, which lists only pull requests merged since this session's launch, not one that closed the issue before it was reopened. When the issue is CLOSED and a merged pull request's body contains Closes #${issue} followed by a character that is not a digit (or by the end of the body), return status merged, pr its number, the summary "the session lost or failed its structured output after merging" and \`session\` (when started). Otherwise return the \`structured_output\` when there is one, else ${fallback}, with the summary step 4 named, else the end of its \`result\` or of \`<dir>/err.txt\`, as the summary and \`session\` when the session started.` : `Read \`<dir>/out.json\`. Return its \`structured_output\`, with \`session\` set to the session id (when started). When it has none, return ${fallback}, with the summary step 4 named, else the end of its \`result\` or of \`<dir>/err.txt\`, as the summary, and \`session\` when the session started.`}`
}

function runHeadless(label, phase, prompt, rules, schema, fallback, issue = 0, resume = null, model = 'opus') {
  return agent(headlessPrompt(prompt, rules, schema, fallback, issue, resume, model), {
    label,
    phase,
    schema: withSession(schema, issue),
    agentType: 'general-purpose',
    model: 'sonnet',
    effort: 'low',
  })
}

const running = new Map()
const handled = new Set()
const skipped = new Map()
const results = []
// The issue sessions the run left that can be resumed: { issue, session, worktree }.
const resumable = []
const stops = []
let merged = 0
let backlogMerged = 0
let finished = 0
let roadmapDone = false
let exhausted = false
// Sessions no retrospective has read, the one retrospective that runs and
// those that ended, whether one started and the final one did; the
// retrospective picks the run made, of the last retrospective's ripe issues.
let unread = []
let retroRun = null
const retros = []
let retroStarted = false
let finalRan = false
let retroPicks = 0
let ripe = []
// The costs and hours of the merged sessions, by the model they ran on: the
// anomalies' medians. Fable costs twice Opus per token, so a session is
// compared with its own model's sessions.
const costs = { opus: [], fable: [] }
const hours = { opus: [], fable: [] }
// A script has no clock (Date.now() would break resume), so the run's clock is
// the latest time its agents gave: the picks' `at` and the sessions' `ended`,
// in epoch seconds, and the idle lanes' waits' `at`. A lane's idle stretch
// opens at a pick that found nothing to carry, goes on over the lane's later
// picks that find nothing, which it counts, keeping the first's reason and
// the last's, and closes at its pick that finds an issue, or at the clock
// when the lane ends or meets the run's merge cap, from where it only waits
// for the run's last sessions: idle holds the closed ones
// ({ lane, from, to, why }), idleOpen the open one of each lane.
let clock = 0
const idle = []
const idleOpen = new Map()
function tick(seconds) {
  if (typeof seconds === 'number' && seconds > clock) clock = seconds
}
function closeIdle(laneNumber, at) {
  const open = idleOpen.get(laneNumber)
  if (!open) return
  idleOpen.delete(laneNumber)
  if (at > open.from) idle.push(stretch(open, at))
}
function stretch(open, to) {
  const why = open.picks > 1 ? `${open.first}; ${open.picks} picks found nothing, the last: ${open.last}` : open.first
  return { lane: open.lane, from: open.from, to, why }
}
function openIdle(laneNumber, reason) {
  const open = idleOpen.get(laneNumber)
  if (!open) idleOpen.set(laneNumber, { lane: laneNumber, from: clock, first: reason, last: reason, picks: 1 })
  else Object.assign(open, { last: reason, picks: open.picks + 1 })
}

function stop(reason) {
  stops.push(reason)
}

// Alarms on the run's trajectory, from numbers that need no judgement: one
// starts a design review, and the lanes pick nothing until it returns
// (Claiming.md). Each counts from the last design review, since the run goes
// on after it. openedBy: issue this run opened -> the issue whose cycle did.
// unreviewed and openedSince: the merged cycles ({ issue, pr, fable }) and the issues
// opened that no design review has read; pendingAlarms: those no review holds.
const openedBy = new Map()
const alarms = []
let unreviewed = []
let openedSince = []
let pendingAlarms = []
let roadmapMergesSince = 0
let openAtReview = null
let openNow = null
// The one design review that runs, whether it holds an alarm, and those that ended.
let designRun = null
let designHolds = false
const designs = []

// roadmapMerge: the cycle merged a sub-issue of the run's roadmap; fable: its
// session ran on Fable.
function noteTrajectory(issue, r, roadmapMerge, fable) {
  const fresh = (r.newIssues ?? []).filter(n => n !== issue && !openedBy.has(n))
  for (const n of fresh) openedBy.set(n, issue)
  openedSince.push(...fresh)
  if (r.status === 'merged') unreviewed.push({ issue, pr: r.pr, fable })
  if (roadmapMerge) roadmapMergesSince++
  const raised = []
  if (fresh.length && openedBy.has(issue)) {
    const chain = [issue]
    while (openedBy.has(chain[0]) && !chain.includes(openedBy.get(chain[0]))) chain.unshift(openedBy.get(chain[0]))
    raised.push(`chain: ${chain.map(n => `#${n}`).join(' → ')} → ${fresh.map(n => `#${n}`).join(', ')}, each opened by the cycle of the one before`)
  }
  if (unreviewed.length >= 5 && openedSince.length / unreviewed.length > 0.7)
    raised.push(`growth: ${openedSince.length} new issues for ${unreviewed.length} merges since the last design review (${openedSince.map(n => `#${n}`).join(', ')})`)
  if (ROADMAP && roadmapMergesSince >= 6 && openAtReview !== null && openNow >= openAtReview)
    raised.push(`no progress: #${ROADMAP} had ${openAtReview} open sub-issues at the last design review and ${openNow} at the last pick, after ${roadmapMergesSince} merges`)
  // A measure a waiting alarm already gives is not raised again; a chain is an event of its own.
  const waiting = new Set(pendingAlarms.map(a => a.split(':')[0]))
  const added = raised.filter(a => a.startsWith('chain:') || !waiting.has(a.split(':')[0]))
  if (added.length) {
    alarms.push(...added)
    pendingAlarms.push(...added)
    log(`alarm after #${issue}: ${added.join('; ')}`)
  }
  startDesignIfDue(false)
}

// One design review at a time: with an alarm waiting, every DESIGN_EVERY
// merges, and when the run ends (final) with half that many unread. None
// after a session died on a usage limit, which a review would meet too. It
// takes the window, so the alarms' measures start again from it. A review
// that says stop stops the run, and so does one that fails with an alarm, so
// that no alarm goes unread; a failed one stays in the result as failed.
function startDesignIfDue(final) {
  if (designRun || results.some(r => r.status === 'died')) return
  if (!pendingAlarms.length && unreviewed.length < (final ? DESIGN_EVERY / 2 : DESIGN_EVERY)) return
  const window = { merged: unreviewed, opened: openedSince.map(n => ({ issue: n, by: openedBy.get(n) })), alarms: pendingAlarms }
  unreviewed = []
  openedSince = []
  pendingAlarms = []
  roadmapMergesSince = 0
  openAtReview = openNow
  designHolds = window.alarms.length > 0
  const names = issueList(window.merged.map(m => m.issue))
  designRun = agent(designPrompt(window, designs), {
    label: `design:${names}`,
    phase: 'Design',
    schema: DESIGN,
    agentType: 'general-purpose',
    model: 2 * window.merged.filter(m => m.fable).length > window.merged.length ? 'opus' : 'fable',
  }).catch(() => null).then(r => {
    if (!r) {
      log(`design review of ${names} failed`)
      designs.push({ issues: window.merged.map(m => m.issue), alarms: window.alarms, verdict: 'failed', filed: [], blocked: [], closed: [], notice: 'the design review failed: nothing read these merges' })
      if (window.alarms.length) stop(`alarm: ${window.alarms.join('; ')} (its design review failed)`)
      return
    }
    designs.push({ issues: window.merged.map(m => m.issue), alarms: window.alarms, ...r })
    log(`design review of ${names}: ${r.verdict}; filed ${issueList(r.filed)}, blocked ${issueList(r.blocked)}, closed ${issueList(r.closed)}; ${r.notice}`)
    if (r.verdict === 'stop') stop(`design review: ${r.notice}`)
  }).then(() => {
    designRun = null
    designHolds = false
    startDesignIfDue(final)
  })
}

// Picks run one at a time, so a lane registers its issue before the other
// lane picks.
let pickChain = Promise.resolve()
function withPickLock(fn) {
  const next = pickChain.then(fn)
  pickChain = next.catch(() => {})
  return next
}

// The median of the run's earlier merged sessions' figures, once 3 are measured.
function median(figures) {
  const sorted = [...figures].sort((a, b) => a - b)
  return sorted.length >= 3 ? sorted[Math.floor(sorted.length / 2)] : null
}

// A session is anomalous when it failed, had 3 review rounds or more, cost or
// took more than twice the median of the run's earlier merged sessions on its
// model, or waited on jobs alone more than half its hours. Returns why, for
// the retrospective that reads the session and for the run's result.
function noteSession(issue, r, model) {
  const anomalies = []
  if (!r.session) return anomalies
  if (r.status === 'failed') anomalies.push('failed')
  if ((r.reviews ?? 0) >= 3) anomalies.push(`${r.reviews} review rounds`)
  const usual = { cost: median(costs[model]), hours: median(hours[model]) }
  if (usual.cost !== null && typeof r.cost === 'number' && r.cost > 2 * usual.cost) anomalies.push(`$${r.cost.toFixed(2)}, over twice the ${model} median $${usual.cost.toFixed(2)}`)
  if (usual.hours !== null && typeof r.hours === 'number' && r.hours > 2 * usual.hours) anomalies.push(`${r.hours.toFixed(1)} h, over twice the ${model} median ${usual.hours.toFixed(1)} h`)
  if (typeof r.hours === 'number' && typeof r.waiting === 'number' && r.waiting > r.hours / 2) anomalies.push(`${r.waiting.toFixed(1)} of its ${r.hours.toFixed(1)} h waiting on jobs`)
  if (r.status === 'merged' && typeof r.cost === 'number') costs[model].push(r.cost)
  if (r.status === 'merged' && typeof r.hours === 'number') hours[model].push(r.hours)
  unread.push({ issue, session: r.session, usage: r.usage, anomalies })
  startRetroIfDue(false)
  return anomalies
}

// One retrospective at a time: every RETRO_EVERY sessions and once when the
// run ends (final), over what is left and every open flow issue, when the
// run read any session. None after
// a session died on a usage limit, which a retrospective would meet too.
// While the last one's ripe issues stay, a lane picks one of them first, up
// to one retrospective pick per ten merges of the run.
function startRetroIfDue(final) {
  if (retroRun || results.some(r => r.status === 'died')) return
  if (final ? finalRan || (!unread.length && !retroStarted) : unread.length < RETRO_EVERY) return
  retroStarted = true
  finalRan = final
  const sessions = unread
  unread = []
  const names = sessions.map(s => `#${s.issue}`).join(', ') || 'the open issues'
  retroRun = agent(retroPrompt(sessions, retros, final, idleText()), {
    label: `retro:${names}`,
    phase: 'Retro',
    schema: RETRO,
    agentType: 'general-purpose',
  }).catch(() => null).then(r => {
    if (!r) {
      log(`retrospective of ${names} failed`)
      return
    }
    retros.push({ sessions, ...r })
    ripe = r.ripe
    log(`retrospective of ${names}: filed ${issueList(r.filed)}, commented ${issueList(r.commented)}, closed ${issueList(r.closed)}, ripe ${issueList(r.ripe)}; ${r.notes}`)
  }).then(() => {
    retroRun = null
    startRetroIfDue(final)
  })
}

// Resolves when a running lane finishes its issue, at once when none runs.
function otherLaneFinishes() {
  return Promise.race([...running.values()].map(r => r.done).concat(running.size ? [] : [Promise.resolve()]))
}

const WAITED = {
  type: 'object',
  properties: { at: { type: 'integer', description: 'What date +%s printed after the wait' } },
  required: ['at'],
  additionalProperties: false,
}

// Resolves once an idle lane has waited IDLE_SECONDS since from, its empty
// pick's time: the script has no clock or timer, so an agent waits. A wait
// that returns nothing, or returns before that time, never resolves, and the
// lane waits for the other lane instead of picking again at once. A wait the
// other lane's end overtakes runs out on its own.
async function idleWait(lane, from) {
  const w = await agent(`Wait ${IDLE_MINUTES} minutes for a batch run's idle lane, then return the time. Do nothing else. Run exactly \`python3 -c 'import time; time.sleep(${IDLE_SECONDS / 2})'\` twice, as two foreground Bash calls with a timeout of 600000 each, not in the background and not with Monitor; then run \`date +%s\` as a command of its own, and return what it printed as at.`, {
    label: `wait:lane${lane + 1}`,
    phase: 'Wait',
    schema: WAITED,
    agentType: 'general-purpose',
    model: 'sonnet',
    effort: 'low',
  })
  tick(w?.at)
  if (w && w.at >= from + IDLE_SECONDS) return
  log(`lane ${lane + 1}: an idle wait ${w ? 'returned early' : 'returned nothing'}, without waiting ${IDLE_MINUTES} minutes`)
  await new Promise(() => {})
}

function roadmapRunning() {
  return [...running.values()].filter(r => !r.backlog).length
}

// pickScope: where to choose, the run's own scope unless named (the backlog
// of a BACKLOG run, or the ripe flow issues).
async function pick(lane, pickScope = scope, name = '') {
  const own = pickScope === scope
  // The last answer, whose counts (open, held) a fallback below keeps.
  let last = {}
  for (let attempt = 0; attempt < 3; attempt++) {
    const others = [...running.keys()]
    const exclude = [...handled]
    const answer = await agent(pickPrompt(exclude, others, pickScope), {
      label: `pick:lane${lane + 1}${name ? `:${name}` : ''}`,
      phase: 'Pick',
      schema: PICK,
      agentType: 'zafiro-scout',
    })
    let p = answer && readPick(answer)
    if (!p) return { issue: 0, halt: true, reason: 'the picker failed' }
    // No session starts beside another without room, whatever the agent chose.
    if (others.length && !p.room) p = { ...p, issue: 0, reason: 'no room' }
    last = p
    tick(p.at)
    for (const s of p.skipped) skipped.set(s.issue, s)
    if (p.roadmapDone && own) roadmapDone = true
    const owner = p.skipped.find(s => s.owner)
    if (ROADMAP && own && owner) return { issue: 0, halt: true, reason: `#${owner.issue} waits for the owner: ${owner.why}` }
    if (!p.issue || (!exclude.includes(p.issue) && !others.includes(p.issue))) return p
  }
  return { ...last, issue: 0, reason: 'the picker kept returning issues this run holds or handled' }
}

async function lane(i) {
  for (;;) {
    const entry = await withPickLock(async () => {
      // After an alarm, the design review that holds it decides first whether
      // the run goes on; one that waits for a running review starts when that ends.
      while (designRun && (designHolds || pendingAlarms.length)) await designRun
      if (stops.length) return null
      if (merged + roadmapRunning() >= MAX) return running.size ? { wait: true } : null
      const seen = finished
      // Within the flow's budget, one retrospective pick per ten merges, a
      // pick takes a ripe flow issue before the run's own scope,
      // outside a roadmap's counts; any answer spends it.
      let p = null
      let retro = false
      // A run over named issues carries only those.
      if (ripe.length && !ISSUES.length && retroPicks < Math.floor((merged + backlogMerged) / 10)) {
        retroPicks++
        const r = await pick(i, `--issues ${ripe.join(' ')}`, 'retro')
        if (stops.length) return null
        if (r.issue || r.halt || r.reason === 'no room') p = r
        retro = Boolean(r.issue)
      }
      p ??= await pick(i)
      let backlog = retro && Boolean(ROADMAP)
      if (ROADMAP && p.open > 0) {
        openAtReview ??= p.open
        openNow = p.open
      }
      // The other lane may have stopped the run, or filled it, during the pick.
      if (stops.length) return null
      // With no free sub-issue while the other lane or another session works
      // on the roadmap, the lane carries a backlog issue meanwhile and picks
      // from the roadmap first again.
      if (!p.issue && !p.halt && BACKLOG && (roadmapRunning() > 0 || p.held > 0) && p.reason !== 'no room') {
        const b = await pick(i, backlogPickScope, 'backlog')
        if (stops.length) return null
        if (b.issue) {
          p = b
          backlog = true
        } else {
          p = { ...p, reason: `${p.reason || 'nothing is free'}; backlog: ${b.reason || 'nothing is free'}` }
        }
      }
      if (!p.issue) return { p, seen }
      if (!backlog && merged + roadmapRunning() >= MAX) return running.size ? { wait: true } : null
      let finish
      const done = new Promise(resolve => { finish = resolve })
      running.set(p.issue, { done, backlog })
      return { p, finish, backlog, retro }
    })
    if (!entry) {
      closeIdle(i + 1, clock)
      return
    }
    if (entry.wait) {
      closeIdle(i + 1, clock)
      await otherLaneFinishes()
      continue
    }
    const { p, finish, backlog, retro } = entry
    // The pick that just ended gave the clock its latest time.
    if (!p.issue) {
      const reason = p.reason || 'nothing is free'
      if (p.halt) {
        closeIdle(i + 1, clock)
        stop(reason)
        return
      }
      // An answer given while the other lane ran is out of date once it ends.
      if (finished !== entry.seen) continue
      if (running.size === 0) {
        closeIdle(i + 1, clock)
        exhausted = true
        stop(reason)
        return
      }
      openIdle(i + 1, reason)
      await Promise.race([otherLaneFinishes(), idleWait(i, clock)])
      continue
    }
    closeIdle(i + 1, clock)

    log(`lane ${i + 1}${retro ? ' (retrospective)' : backlog ? ' (backlog)' : ''}: #${p.issue} ${p.title ?? ''}`)
    // The issue's session runs on Fable when it carries the label model:fable.
    const fable = p.labels.includes('model:fable')
    const extra = { ...(backlog ? { backlog: true } : {}), ...(retro ? { retro: true } : {}), ...(fable ? { fable: true } : {}) }
    const model = fable ? 'fable' : 'opus'
    const cycle = resume => runHeadless(`#${p.issue}`, 'Issue', `/issue ${p.issue}`, cycleRules(backlog || !ROADMAP ? p.roadmap || null : ROADMAP, fable), CYCLE,
      'status died if the session stopped on a usage limit and failed otherwise, pr 0 and no new issues', p.issue, resume, model)
    const first = await cycle(null)
    let r = first
    // A session that ended without returning its result (an API error, a
    // signal) and did not merge is resumed once; it claims the issue then if
    // it had not. A result it returned, failed included, is its decision. One
    // that died on a usage limit is not resumed: it would meet the limit again.
    if (first?.session && !first.output && first.status !== 'merged') {
      if (first.status !== 'died') {
        log(`#${p.issue}: the session ended without its structured output (${first.summary || 'no summary'}); resuming it once`)
        r = await cycle(first.session)
      }
      // One that did not return it again either, or died, is left for the
      // launching session to resume, after a usage limit's reset. The resume
      // keeps the session's id, which its wrapper may not return.
      const worktree = r?.worktree ?? first.worktree
      if (!r?.output && r?.status !== 'merged' && worktree) resumable.push({ issue: p.issue, session: first.session, worktree })
    }
    tick(r?.ended)
    running.delete(p.issue)
    handled.add(p.issue)
    skipped.delete(p.issue)
    finished++
    finish()

    if (!r || r.status === 'died') {
      results.push({ issue: p.issue, status: 'died', ...extra, ...r })
      stop(`the run for #${p.issue} died (a usage limit or an API error); its claim and worktree stay`)
      return
    }
    const anomalies = noteSession(p.issue, r, model)
    results.push({ issue: p.issue, title: p.title, ...extra, ...r, anomalies })
    log(`#${p.issue}: ${r.status}${r.pr ? ` (PR #${r.pr})` : ''}${r.usage ? ` - ${r.usage}` : ''}`)
    if (r.status === 'merged') backlog ? backlogMerged++ : merged++
    noteTrajectory(p.issue, r, r.status === 'merged' && !backlog, fable)
    if (r.status === 'failed' || (ROADMAP && !backlog && r.status === 'owner')) {
      stop(`#${p.issue}: ${r.status}`)
      return
    }
  }
}

await Promise.all(Array.from({ length: LANES }, (_, i) => lane(i)))
// The design reviews that ended before the last pick: a later one is a last review.
const designsBefore = designs.length

// The last retrospective reads the sessions left and judges every open flow
// issue.
while (retroRun) await retroRun
startRetroIfDue(true)
while (retroRun) await retroRun

// The last design review reads the merges left, when they are half a window.
while (designRun) await designRun
startDesignIfDue(true)
while (designRun) await designRun
// A last review, one that ended after the lanes' last pick, that stopped the
// run or filed an issue may have reopened the roadmap's work: the closing check waits for the next run.
const reopened = designs.slice(designsBefore).some(d => d.verdict === 'stop' || d.filed.length)

let closing = null
if (ROADMAP && roadmapDone && exhausted && !reopened) {
  phase('Close')
  closing = await runHeadless(
    `close:#${ROADMAP}`,
    'Close',
    `Every sub-issue of Zafiro roadmap #${ROADMAP} is closed. Run the closing check that ${ROADMAPS} describes, and record in the roadmap's state comment that it ran.`,
    CLOSE_RULES,
    CLOSE,
    'no new issues',
  )
}

return {
  merged,
  // In a roadmap run, the merges off the roadmap: backlog and retrospective picks.
  backlogMerged,
  stops: stops.length ? stops : [`reached the maximum of ${MAX} merges`],
  alarms,
  results,
  // Sessions to resume with `claude -p --resume <session>`, with the worktree the issue had; a session that died before it claimed the issue claims it when resumed.
  resumable,
  table: results.map(r => `#${r.issue} ${r.status}${r.pr ? ` PR #${r.pr}` : ''}${r.retro ? ' (retrospective)' : r.backlog ? ' (backlog)' : ''}${r.fable ? ' (fable)' : ''} — ${r.usage || 'no usage'}`),
  backlog: results.filter(r => r.backlog && !r.retro),
  skipped: [...skipped.values()],
  retros: retros.map(r => ({ issues: r.sessions.map(s => s.issue), filed: r.filed, commented: r.commented, closed: r.closed, notes: r.notes })),
  // What each design review read, did and tells the owner.
  designs,
  // The lanes' idle stretches, in epoch seconds, with the first and the last reason of the picks that found nothing.
  idle: idle.map(s => ({ ...s, hours: Number(((s.to - s.from) / 3600).toFixed(1)) })),
  // The last retrospective's ripe issues: the next flow work to report to the owner.
  ripe,
  closing,
}
