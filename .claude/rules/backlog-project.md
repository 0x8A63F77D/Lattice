# Backlog & GitHub Project workflow (always loaded)

Lattice tracks execution backlog in **GitHub Project #1 (`Lattice`)**:
`https://github.com/users/0x8A63F77D/projects/1` (`--owner 0x8A63F77D`, project number `1`).

## Single source of truth

Avoid duplicating status across files:

- **GitHub Project #1 (`Lattice`)** — authoritative for live execution `Status`, `Priority`, `Kind`,
  and `Owner Gate`.
- **GitHub Issues / PRs / Milestones / Sub-issues / `Blocked by`** — authoritative for work item
  definitions, phase grouping (`Milestone`), and dependency order (synced onto Project #1).
- **Plan docs (`docs/superpowers/plans/*.md`)** — static design and slice blueprints, not live
  status trackers. Do not treat plan-doc checkboxes as current status.
- **`CLAUDE.md` Milestones section** — high-level roadmap and settled scope rulings (what was cut,
  deferred, or adopted and why), not an issue-by-issue tracker.

## Fields & views

- **`Status`** (built-in): `Todo` · `In Progress` · `Blocked on Owner` · `Done`.
- **`Kind`**: `Bug` · `Enhancement` · `Visual` · `Infra`.
- **`Priority`**: `P0` (urgent / blocking active work) · `P1` (next up) · `P2` (normal backlog).
- **`Owner Gate`**: `Decision` · `Visual sign-off` · `Hardware` (leave blank when no owner gate
  applies).
- **`Milestone`** / **`Parent issue`** / **`Sub-issues progress`** / **`Linked pull requests`**:
  native repository fields synced automatically — never create duplicate custom fields for them.
- **Views**: `Board` (kanban by `Status`), `Backlog` (`-status:Done`), `Needs Owner`
  (`status:"Blocked on Owner"`), `Alignment Ladder` (`milestone:"Alignment ladder (#206/#216)"`).

## Session lifecycle rules

1. **Read before picking work**: inspect open items with
   `gh project item-list 1 --owner 0x8A63F77D --limit 100 --format json` (and check native
   `Blocked by` dependencies before starting a slice).
2. **Claiming work**: when actively starting an issue (before a PR is linked), set `Status` to
   `In Progress`.
3. **Waiting on the owner**: whenever work stops for an owner design ruling, visual sign-off
   captures, or hardware check, move `Status` to `Blocked on Owner`, set `Owner Gate` to the
   matching option, and comment on the issue/PR with the exact question or artifact links.
4. **Completion is automation-driven**: link PRs with `Closes #<n>` (or `Refs #<n>` for partial
   slices) and let the built-in Project workflows move linked issues to `In Progress` and merged /
   closed items to `Done`. Never manually set `Status = Done` before merge/close.
5. **Multi-slice plans**: represent active slices as real GitHub sub-issues under the parent issue
   with native dependency links (`gh issue create --parent <parent> --blocked-by <nums>`), not
   draft items — `Auto-add sub-issues to project` and `Sub-issues progress` then stay automatic.
6. **Degraded environments**: `gh project` requires the `project` token scope (`gh auth status`;
   the owner grants it with `gh auth refresh -s project`). In cloud sandboxes or sessions without
   `project` scope / network access, never block or fail the task on board writes — note the
   intended `Status` / `Owner Gate` transition in the issue/PR comment for the next authenticated
   session or the owner to sync.

## CLI quick reference

```sh
# List board items / inspect field & option IDs
gh project item-list 1 --owner 0x8A63F77D --limit 100 --format json
gh project field-list 1 --owner 0x8A63F77D --format json

# Add an existing issue or PR (if not auto-added)
gh project item-add 1 --owner 0x8A63F77D --url https://github.com/0x8A63F77D/Lattice/issues/<n>

# Update a single-select field (look up project-id, item-id, field-id, and option-id dynamically)
gh project item-edit \
  --project-id <project-id> \
  --id <item-id> \
  --field-id <field-id> \
  --single-select-option-id <option-id>
```
