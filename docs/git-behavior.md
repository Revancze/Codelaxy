# Git behavior

How Codelaxy treats repository states where its answer can differ from what `git status` shows, or
where it gives no Snapshot.

This page is not complete. It covers ignore rules, submodules, nested repositories and worktrees,
entries named `.git`, and junctions on Windows. The behavior is tested on Windows and Linux.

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

## Junctions and other reparse points (Windows)

Git follows a junction or mount point as if it were a directory. Codelaxy cannot observe exactly
what lies behind it, so it refuses a tracked path that passes through one:

```text
Tracked path '<path>' lies behind the junction or mount point '<directory>'; the content behind it cannot be observed exactly, so no Snapshot was produced.
```

- This applies to a path with the `skip-worktree` flag and to a junction whose target does not
  exist.
- A reparse point of any other kind on the path is refused too, except a symbolic link, when
  Windows shows the directory to Codelaxy as a reparse point. The diagnostic names the tag, for
  example `the reparse point '<directory>' (tag 0x8000001B)`, or says
  `whose kind could not be read`. This rule is tested with a tag supplied to the code, not with a
  real reparse point of that kind. See the OneDrive limitation below.
- A symbolic link on the path is not followed, as Git does not follow it. The tracked file behind
  it is treated as missing, and an edit of the file behind the link changes no fingerprint.
- Untracked files behind a junction are listed by Git one by one. They count in W, and an edit of
  one of them changes W.
- A refusal changes neither the repository, the junction nor its target.
- A `.git` that is a symbolic link (Linux) or a junction (Windows) in the place of a tracked path
  is refused like any other entry named `.git`, as described above.

### Known limitation: OneDrive

In a local probe on Windows (2026-12-09), a regular repository inside a OneDrive folder gave a
Snapshot, and an edit of a file changed W. The OneDrive root itself is a reparse point, but it lies
above the root of the repository, so Codelaxy does not walk through it. A file that was available
only online was shown to Codelaxy by Windows as an ordinary file, and the observation downloaded
it.

A OneDrive folder with a cloud tag inside the repository was not probed. By reading of the code, a
tracked path behind such a folder is refused when Windows shows the folder to Codelaxy as a reparse
point. The diagnostic then names its tag, or says that its kind could not be read, and the tag is
not exempted. No test covers this, and the mechanism is not verified.
