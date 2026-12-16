# Git: Commit, compare and History

Tuga Edit runs the `git` installed on your computer, so your configuration, hooks and credentials all apply.
It never waits for a password on an invisible terminal: if the server needs credentials that are not stored
(credential helper, ssh-agent, key without passphrase), the operation fails and shows git's message. Errors are
always shown as git wrote them.

## Commit page
In the activity bar, the branch icon opens the **Commit** page of the active project.

- **Top:** the current branch (click to switch or create one) and `↑a ↓b`, commits to send and to receive
  compared with the upstream. The buttons refresh, **pull** and **push**; the ⋮ menu has fetch, stash, pop
  stash, new branch and **History**. The first push of a new branch sets its upstream
  (`git push -u origin <branch>`).
- **Message** and **Commit** (Ctrl/Cmd+Enter). *Amend last commit* adds the included changes to the last
  commit and starts from its message.
- **Changes:** each file has a check box — checked = goes into the next commit (it is in the *index*), half
  checked = only part of the file does. The box on top checks or unchecks everything. The letter on the right
  says what happened: M modified, A added, D deleted, R renamed, U untracked, C conflict.
- Clicking a file opens it **side by side with HEAD**. The right-click menu has include/remove and *discard
  changes* (asks first; a new file is deleted).
- **Merge/rebase/cherry-pick/revert in progress** (usually conflicts): a banner offers *Continue* and *Abort*.
  Resolve the conflicts in the editor, check the files and press *Continue*.

The page refreshes when shown, after each action and when you come back to the app (e.g. after using git in a
terminal).

## Compare with HEAD
The editor shows the last commit's version on the left (read-only) and the current file on the right, still
editable. Removed lines are red on the left, new or changed lines green on the right; a thin line marks where
lines were deleted. Both sides scroll together.

In the bar above: ▲ ▼ jump to the previous/next change, **Include block** puts only the block at the cursor into
the next commit (the file is saved first), **Remove block** takes it out, ✕ closes the comparison. Also in
*View → Compare with HEAD*.

## History
*⋮ → History* opens a tab with:

- on the left, local **branches** (● = current), **remotes**, **tags** and **stashes**, each with a context
  menu (check out, merge into current, rebase current onto, delete; apply/pop/drop stash). Double click a
  branch to switch to it; a remote one creates the local branch tracking it;
- in the middle, the **graph** of all commits, one color per branch line, branch and tag labels, author, date
  and hash. It shows 300 commits; *Load more* brings the next ones;
- at the bottom, the selected commit's full message and the **files** it changed: clicking one opens the file as
  that commit left it, next to the version before (read-only, tab `file @ hash`).

Commit context menu: check out, new branch here, new tag here, merge into current, rebase current onto this,
cherry-pick, revert, reset (soft / mixed / hard) and copy hash.

**Confirmations:** reset (any kind), revert, merge, rebase, deleting a branch/tag/stash, deleting a branch on the
server and checking out a commit without a branch always ask first. Deleting a branch with commits that are on no
other branch asks a second time before forcing.

After actions that change files (checkout, pull, reset, stash…) open tabs without unsaved changes are reloaded
from disk; tabs with unsaved changes are left alone.
