# Rules for coding agents (Claude, Gemini, others)

## Versions

- DEDUCER stays on **0.7.x** until the user says otherwise. The next version is the highest `## 0.7.N` heading in
  `docs/CHANGELOG.md` plus one. Do not move to 0.8, 1.0 or any other line on your own.
- `1.0.63.6` (shown in the app's footer) is the Silver Palace client version, not DEDUCER's.

## Commits

- One commit per **category of work** (for example lighting, characters, performance), not per fix. Small
  corrections, changelog wording and test tweaks go into the commit of the work they belong to.
- Keep the work uncommitted until the category is done and checked. Pushing often is fine.
- The working tree is shared by several agents: read the diff of each file before staging it and stage only your
  own changes.

## Tags

Every release tag is an **annotated** tag with a description. Never create a lightweight tag (`git tag v0.7.N`)
or one with only a title (`git tag -a v0.7.N -m "fix"`).

1. Write the message to a file, then run `git tag -a v0.7.N -F <file>` on the commit that contains the
   matching changelog entry.
2. Message layout:

   ```
   v0.7.N: <one-line summary>

   New
   - <feature>: what it does for the user, and where (page or files).

   Fixed
   - <bug>: what was wrong, what causes it, what changed (files).

   Changed
   - <behaviour or setting that works differently now>.

   Verified
   - How it was checked (tests, selftest, screenshots in docs/proof/).
   ```

   Leave out a section with nothing in it. Each bullet says what changed, not only a file or commit name.
3. Check it with `git tag -n30 v0.7.N` before telling the user it is done.
4. Do not push tags or move an existing tag unless the user asks.
