# Rules for coding agents (Claude, Gemini, others)

## Versions

How the numbers work (decided with the user on 2026-12-09):

| Number | Means | Example |
|---|---|---|
| `0.N.M` (third digit) | One **category** of work, or a few close ones: "scene loading", "lighting and the look", "effects and the liquid silver", "playback speed". When a category is done, the next category gets the next number. | `0.7.8` scene loading, `0.7.9` lighting |
| `0.N.M.K` (fourth digit) | A **bug fix or small change inside** version `0.N.M`: no new category, nothing the user needs to learn. | `0.7.9.1` a light that was off by one frame |
| `0.N` (second digit) | A **line** of work. `0.7` finishes and fixes what DEDUCER already does; `0.8` is new rendering or data architecture. Only the user moves to the next line. | `0.8` |

- 0.7 is closed (tag `v0.7.24.3`). The user opened **0.8** on 2026-12-14. The lines 0.8, 0.9 (story), 0.10 (Genshin)
  and 1.0 are planned in `docs/ROADMAP.md`; work them in the order listed there.
- DEDUCER stays on **0.8.x** until the user says otherwise. The next category version is the highest `## 0.8.N`
  heading in `docs/CHANGELOG.md` plus one (`0.8.0` opened the line, so the next is `0.8.1`); a line always opens with
  `0.N.0` (closing the old line and writing the plan); a small fix is a `0.8.N.K` of the newest version only
  (K counts from 1; see "Numbers only go forward"). Do not move to 0.9, 0.10, 1.0 or any other line on your own.
- Do not pile everything into the newest heading: one heading, one category. (The old 0.7.8 was split into
  0.7.8-0.7.11 on 2026-12-09 for this reason.) New work (a new category) opens the next version; it never goes back into an older heading.
- **Numbers only go forward** (user rule 2026-12-10). Never renumber or relabel a version that is already written,
  committed or pushed, and never add a `.K` to an older version. A fix, even one to code from an older version,
  is a `.K` of the **newest** `0.7.N`; new work that fits no open category is the next `0.7.N+1`. Example: with
  `0.7.16` the newest, a bug in 0.7.9's lighting is `0.7.16.1`, not `0.7.9.1`. (`0.7.14.1` of 2026-12-10 broke this
  and stays as written.)
- Every version heading in `docs/CHANGELOG.md` reads `## 0.7.N (date) — Category` followed by an italic line saying
  what the category covers; a fix to it is a `### 0.7.N.K (date)` block under that heading.
- `1.0.63.6` (shown in the app's footer) is the Silver Palace client version, not DEDUCER's.

## Work order (user rule 2026-12-16)

- The main work is the next row of the 0.8 table in `docs/ROADMAP.md`, one category at a time. Take the next row, not the next bug.
- A bug found on the way goes into the bug queue in `docs/ROADMAP.md` (`Q` number, one line: what, where, suspected cause) and the main work goes on.
  Fix a queued bug only when the main work cannot continue without it. Do not start bug fixes just because they are easy.
- One step open at a time, as a workflow; no jumping between fixes and features. Several agents may work on the same repo, and a
  compressed context forgets half-done work: write the state of the open step in `docs/WORK_LOG.md` when you start and when you stop.
- A fix an agent already started is finished; do not start new ones for the queue unless the rule above applies.

## Commits

- One commit per **category of work** (for example lighting, characters, performance), not per fix. Small
  corrections, changelog wording and test tweaks go into the commit of the work they belong to.
- Keep the work uncommitted until the category is done and checked. Push when a block of work is done or the user asks, not after every step; the user works alone on one machine. Keep `CHANGELOG.md`, `WORK_LOG.md` and `ROADMAP.md` short: one entry per category, written once, not rewritten at every step.
- The working tree is shared by several agents: read the diff of each file before staging it and stage only your
  own changes.

## Tags

A tag marks a finished version (`v0.7.N`) or a fix to it (`v0.7.N.K`). Only tag when the user asks. Every release tag is
an **annotated** tag with a description. Never create a lightweight tag (`git tag v0.7.N`) or one with only a title
(`git tag -a v0.7.N -m "fix"`).

The description is written **against the previous tag**: it says what is different for someone who has `v<previous>`.
Get the material with:

```
git describe --tags --abbrev=0 HEAD         # the previous tag
git log --oneline <previous>..HEAD           # every commit since
git diff --stat <previous>..HEAD             # files that changed
```

1. Write the message to a file, then run `git tag -a v0.7.N -F <file>` on the commit that contains the
   matching changelog entry.
2. Message layout (version tags `v0.7.N` list the **Key changes**; fix tags `v0.7.N.K` list the **Bug fixes**):

   ```
   v0.7.N: <one-line summary of the category>
   Compared with v<previous>.

   Key changes
   - <feature or behaviour>: what it does for the user, and where (page or files).

   Bug fixes
   - <bug>: what was wrong, what causes it, what changed (files).

   Known gaps
   - What is not done or not compared with the game.

   Verified
   - How it was checked (tests, selftest, screenshots in docs/proof/).
   ```

   Leave out a section with nothing in it. Each bullet says what changed, not only a file or commit name. For a
   `v0.7.N.K` tag the message is short: the bug, its cause, the fix, how it was checked.

   **Long gaps** (user rule 2026-12-10): when the previous tag is several versions back and the full list would be
   too long, do not copy the changelog into the tag. Write only the main **Key changes** (one bullet per version or
   category, what it does for the user), then point to the changelog: `Full list: docs/CHANGELOG.md, 0.7.A to 0.7.B.`
   Keep "Known gaps" and "Verified" for the version being tagged.
3. Check it with `git tag -n30 v0.7.N` before telling the user it is done.
4. Do not push tags or move an existing tag unless the user asks.

## Disk

The tests write several GB: `output/reports/*` folders (not the PS handoff files `PS_HANDOFF.md`, `LOCKED_DATA_REPORT.md`,
`locked_known_names.tsv`, `aes_final_key_audit.json`), and the Unreal importer's bundles in
`unreal_poc/DeducerUe54Poc/Content/DeducerImport`. After running tests, run `scripts/clean-test-output.ps1`. Do not leave
selftest screenshot folders in the scratchpad. The media cache (`output/CacheMedia`) trims itself to 3 GB
(`DEDUCER_CACHE_MAX_MB` changes it). The user's drive is small: check free space before a long test run.

## Work log

`docs/WORK_LOG.md` is how the next agent (and the user) learns what happened. Keep it short but exact: each entry
says who, when and why, not only what.

- **Who**: which agent did it (Claude, Gemini, other) and the model if known.
- **When**: the date (and time of day for work spread over a day) it was asked for and when it was done or stopped.
- **Asked by**: the user's request in a few words, or "own initiative" with the reason.
- **State**: done and checked / done but not checked / partly done / not started. Name what is uncommitted and
  which files, and what was not verified. Never mark an item done that was not run.
- **Evidence**: the commit hash, test or command that was run and its result, and the proof file in `docs/proof/`.
- **Stopped because**: if work ended early (quota, token limit, blocked), say where and what is next.
- Write one entry per category of work, update it when the state changes, and do not rewrite other agents' entries.
