# Git behavior

How Codelaxy treats repository states where its answer can differ from what `git status` shows, or
where it gives no Snapshot.

This page is not complete. It covers ignore rules, submodules, nested repositories and worktrees,
and entries named `.git`. The behavior is tested on Windows and Linux.

A Snapshot has four fingerprints. W is the fingerprint of the working tree.

When Codelaxy cannot observe a state, it returns a diagnostic and no Snapshot.

## Observed scope

Codelaxy observes tracked paths and the untracked files that the project's `.gitignore` files do
not ignore. `.gitignore` files in subdirectories and negated patterns apply.

A change of an ignored untracked file changes no fingerprint.

### Local ignore rules do not apply

`.git/info/exclude` and the files named by `core.excludesFile` do not take anything out of the
scope. A file that only these rules ignore counts in W, although `git status` does not show it.
Two repositories with the same content but different local rules have the same fingerprints.

### Entries named `.git`

A file or directory named `.git` is outside the observed scope at every level. A change of it does
not change W.

## Submodules

A tracked gitlink (a submodule) is not supported, whether it is initialized or not:

```text
Tracked gitlink '<path>' is not yet supported for exact working-tree observation.
```

## Nested repositories and worktrees

### Untracked

A nested repository or worktree that is untracked and not ignored by `.gitignore` is refused, with
or without commits:

```text
Git treats '<path>' as a nested repository or worktree inside the observed working tree; its content cannot be observed, so no Snapshot was produced.
```

- On Windows, a junction that points to a repository is refused too.
- A local ignore rule does not help, although `git status` then no longer shows the directory.
- To leave the directory out, ignore the directory itself in `.gitignore` (`/nested/`). A rule for
  its contents only (`/nested/*`) does not take it out.

### In place of a tracked path

When a tracked path is now a directory that contains an entry named `.git`, Codelaxy refuses it:

```text
Tracked path '<path>' is a directory that contains '.git' in the observed working tree; its content cannot be observed reliably, so no Snapshot was produced.
```

This applies even when the `.git` is broken and even when `.gitignore` names the path.

A name that differs from `.git` only in case, such as `.GIT`, is refused there on every system:

```text
Unable to observe working-tree path '<path>/.git': Case-only path mismatch while observing '<path>/.git'.
```

### Supported, although unusual

- A bare repository inside the working tree. Its files are observed like any other files.
- An untracked directory with a broken `.git` file. Its files are observed like any other files.
- A nested repository in which the outer repository tracks a file. Git then lists the other files
  one by one, and each of them counts in W, unless a `.gitignore` ignores it.
