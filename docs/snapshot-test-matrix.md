# Snapshot test matrix

Status of `GitSnapshotBuilder` against the Git object model and the repository
states Codelaxy must judge. A cell is DONE only when a test proves it.

Legend:

| Mark | Meaning |
|---|---|
| ✅ | covered by a test (name given) |
| ❌ | known defect, reproduced |
| ❓ | untested, behaviour unknown |
| 📝 | needs an explicit decision before a test can be written |
| ➖ | not applicable |

Fingerprints: **H** = Head, **I** = Index, **S** = Staged, **W** = WorkingTree.
`=` must stay equal, `≠` must change.

---

## 1. Entry kinds

Every mode Git can store, and every kind of object that can appear untracked.

| Entry | Tracked | Untracked | Notes |
|---|---|---|---|
| regular file `100644` | ✅ ChangesWorkingTreeFingerprintWhenContentChanges | ✅ ChangesWorkingTreeFingerprintWhenUntrackedContentChanges | |
| executable file `100755` | ✅ covered by 5 executable/fileMode tests | ✅ Linux: BuildAsync_ChangesWorkingTreeIdentityWhenUntrackedExecutableBitChangesOnLinux | Linux: the observer reads the executable bit of an untracked file, and the bit counts in W. Windows: the observer does not read an executable bit and records untracked regular files as `100644`. |
| empty file | ✅ DistinguishesDeletedAndEmptyTrackedFile | ✅ CountsEmptyUntrackedFile | |
| symlink to file `120000` | ✅ tracked symlink tests | ✅ untracked symlink tests | hashes link target text |
| symlink retargeted, same content | ✅ W changes | ✅ W changes | |
| dangling symlink | ✅ supported | ✅ supported | legal Git state |
| symlink to directory | ✅ supported | ✅ supported | |
| symlink pointing outside repo | ✅ independent of external target content | ✅ same | |
| gitlink / submodule `160000` | ✅ refused: RefusesTrackedGitlink (submodule initialised and not initialised) | ➖ | BuildAsync returns the diagnostic `Tracked gitlink '…' is not yet supported for exact working-tree observation.` without a Snapshot. |
| nested repository | ✅ refused in place of a tracked path: RefusesRepositoryInPlaceOfTrackedFile (with and without a commit; in a subdirectory); path staged only, symbolic link, `skip-worktree` or in conflict: RefusesRepositoryInPlaceOfTrackedPath; also when the `.gitignore` of the project names it: RefusesRepositoryInPlaceOfTrackedFileIgnoredByGitignore | ✅ refused: RefusesNestedRepository (with and without a commit; two levels down in an untracked directory); ignored only by `.git/info/exclude` or `core.excludesFile`: RefusesNestedRepositoryIgnoredOnlyByLocalRules; Windows only, a junction to a repository (the content behind the junction is not observed): RefusesJunctionToRepositoryOnWindows | Untracked: BuildAsync returns `Git treats '<path>' as a nested repository or worktree inside the observed working tree; its content cannot be observed, so no Snapshot was produced.` Git lists such a directory as one entry that ends in `/`; with several, the first in ordinal order is named: NamesFirstNestedRepositoryInOrdinalOrder. Neither repository changes: LeavesBothRepositoriesUnchangedWhenRefusing; the same tree without the nested repository gives a Snapshot: SameTreeWithoutNestedRepositoryGivesSnapshot. Ignored by the `.gitignore` of the project it lies outside the observed scope: ✅ LeavesOutNestedRepositoryIgnoredByGitignore; a rule for its files only (`nested/*`) does not take it out: RefusesNestedRepositoryWhenGitignoreNamesOnlyItsFiles. In place of a tracked path Git lists nothing, and BuildAsync returns `Tracked path '<path>' is a directory that contains '.git' in the observed working tree; its content cannot be observed reliably, so no Snapshot was produced.` |
| linked worktree inside worktree | ✅ refused in place of a tracked path: RefusesRepositoryInPlaceOfTrackedFile (linked worktree) | ✅ refused: RefusesNestedWorktree (a worktree of the observed repository and of another one) | the same diagnostics. Ignored by the `.gitignore` of the project it lies outside the observed scope: ✅ LeavesOutNestedWorktreeIgnoredByGitignore |
| directory that Git does not take for a repository (a broken `.git`, a bare repository) | ✅ with an entry named `.git`, refused in place of a tracked path: RefusesBrokenDotGitInPlaceOfTrackedFile; without one, its files count in W: ObservesPlainDirectoryInPlaceOfTrackedFile, ObservesBareRepositoryInPlaceOfTrackedFile | ✅ ObservesDirectoryThatGitDoesNotTakeForRepository | Untracked: the files that Git lists are observed one by one, and an edit of one changes W. Entries named `.git` are outside the observed scope at every level; an edit of one does not change W: LeavesOutEntriesNamedDotGit. In place of a tracked path any entry named `.git` is refused with the diagnostic for a tracked path above, also a symbolic link (RefusesSymbolicLinkNamedDotGitInPlaceOfTrackedFileOnLinux, with and without a target) and a junction (RefusesJunctionNamedDotGitInPlaceOfTrackedFileOnWindows); a name that only starts with `.git`, such as `.gitignore`, is not: ObservesNamesThatStartWithDotGitInPlaceOfTrackedFile. An entry whose name differs from `.git` only in case (`.GIT`) is refused there too, with the diagnostic `Unable to observe working-tree path '<path>/.git': Case-only path mismatch while observing '<path>/.git'.`: RefusesDotGitInOtherCaseInPlaceOfTrackedFile. This holds on every system and for every `core.ignoreCase`, also where the file system tells the two names apart and Git lists the files of the directory |
| outer repository tracks a file inside a nested repository | ✅ CountsFilesOfNestedRepositoryWhenOuterRepositoryTracksOneOfThem | ✅ same test | Git lists the other files of the nested repository one by one, and each listed file counts in W. A file that a `.gitignore` inside the nested repository ignores is outside the observed scope: LeavesOutFileIgnoredInsideNestedRepositoryWithTrackedFile. Checked with Git 2.53.0 on Linux and 2.56.0.windows.2 on Windows (2026-12-09, not a CI run). |
| Windows: tracked path behind a junction or mount point on its path | ✅ refused: RefusesTrackedPathBehindJunction (a junction to a directory outside the tree, one level up, two levels up, deeper in the tree, and to a directory inside the tree); with the skip-worktree bit: RefusesSkipWorktreePathBehindJunction; a junction whose target does not exist: RefusesTrackedPathBehindJunctionWithoutTarget | ➖ | BuildAsync returns `Tracked path '<path>' lies behind the junction or mount point '<directory>'; the content behind it cannot be observed exactly, so no Snapshot was produced.` Git follows the junction as a directory. Before this change the path was reported as missing and an edit behind the junction changed no fingerprint; a junction to a directory inside the tree gave a Snapshot. Any other reparse point on the path, and one whose kind cannot be read, is refused, naming its tag where it can be read (WorkingTreeEntryObserverReparseTagTests). Neither the repository, the junction nor its target changes: LeavesRepositoryJunctionAndTargetUnchangedWhenRefusing. A symbolic link on the path is not followed, as by Git: the path stays missing and an edit behind the link changes no fingerprint: ObservesTrackedPathBehindSymbolicLinkAsMissingOnWindows (skipped without the right to create symbolic links), ObservesTrackedPathBehindSymbolicLinkAsMissingOnLinux. Checked with Git 2.56.0.windows.2 (2026-12-17, not a CI run). |
| Windows: untracked file behind a junction | ➖ | ✅ CountsUntrackedFileBehindJunction | Git lists it one by one; it counts in W, and an edit behind the junction changes W. |
| Windows: OneDrive cloud folder inside the tree (reparse tag of the `0x9000…01a` family) | ❓ known limitation, no test | ➖ | In a local probe (Git 2.56.0.windows.2, 2026-12-09, not a CI run) BuildAsync saw such a folder as an ordinary directory in its usual process: a regular repository under OneDrive gave a Snapshot and an edit changed W, before and after the junction change. A process to which Windows shows the tag would have a tracked path behind the folder refused, with the tag named; before the junction change such a path was reported as missing (by reading of the code). The mechanism is not verified, and the tag is not exempted. |
| empty directory | ➖ | ✅ IgnoresEmptyDirectories | Git does not list it; H, I, S and W do not change |
| sparse index directory `040000` | ✅ SparseCheckoutHasSameIdentityAsSkipWorktreePaths (sparse index) | ➖ | BuildAsync never reads such an entry, because Git expands the index when it lists it; the paths below the directory are observed as `skip-worktree` paths |
| path with `skip-worktree`, file on disk | ✅ SkipWorktreeFlagOfFileOnDiskDoesNotChangeIdentity | ➖ | the flag alone changes none of H, I, S and W |
| path with `skip-worktree`, file not on disk | ✅ DistinguishesUnmaterializedFromMissingFile; several paths: SeveralSkipWorktreePathsChangeOnlyWorkingTreeIdentity | ➖ | recorded as `unmaterialized`: W differs from the file on disk and from the same file missing without the flag; H, I and S do not change |

## 2. State transitions

What each change must and must not do to the four fingerprints.

| Change | H | I | S | W | Status |
|---|---|---|---|---|---|
| no change, second run | = | = | = | = | ✅ ProducesSameFingerprintsForSameRepositoryState |
| edit tracked file, unstaged | = | = | = | ≠ | ✅ ChangesWorkingTreeFingerprintWhenContentChanges |
| stage an edit | = | ≠ | ≠ | = | ✅ ChangesIndexAndStagedFingerprintsWhenStagedContentChanges |
| unstaged edit leaves staged identity intact | = | = | = | ≠ | ✅ SeparatesStagedAndWorkingTreeIdentity |
| add / edit untracked file | = | = | = | ≠ | ✅ ChangesWorkingTreeFingerprintWhenUntrackedContentChanges |
| delete tracked file, unstaged | = | = | = | ≠ | ✅ ChangesOnlyWorkingTreeFingerprintForUnstagedDeletion |
| delete tracked file, staged | = | ≠ | ≠ | ≠ | ✅ ChangesIndexAndStagedFingerprintsForStagedDeletion |
| staged rename | = | ≠ | ≠ | ≠ | ✅ ChangesIndexAndStagedFingerprintsForStagedRename |
| staged copy | = | ≠ | ≠ | ≠ | ✅ RepresentsStagedCopyByHardState |
| merge conflict (stages 1/2/3) | = | ≠ | ≠ | ≠ | ✅ SupportsUnmergedRepositoryState |
| new commit with identical tree, unchanged canonical index and materialized state | ≠ | = | ≠ | = | ✅ ChangesHeadAndStagedIdentityForNewCommitWithSameTree |
| switch branch name, same HEAD, index and materialized state | = | = | = | = | ✅ DoesNotDependOnBranchName (branch renamed; another branch at the same commit) |
| checkout different repository state | depends | depends | depends | depends | 📝 define exact fixture before asserting fingerprint transitions |
| touch file (mtime only) | = | = | = | = | ✅ DoesNotDependOnModificationTime (tracked and untracked file) |
| index stat refresh (`git status` without optional-locks guard) | = | = | = | = | ✅ DoesNotDependOnIndexStatData |
| edit ignored file | = | = | = | = | ✅ IgnoresFileIgnoredByGitignore; nested `.gitignore` files and negated patterns: FollowsNestedGitignoreAndNegation |
| file ignored only by `.git/info/exclude` | = | = | = | ≠ | ✅ the file counts in W, and adding the rule changes nothing: CountsFileIgnoredOnlyByInfoExclude; two repositories with the same content and different local rules have the same H, I, S and W: SameContentHasSameIdentityUnderDifferentLocalIgnoreRules |
| symlink retargeted, same content | = | = | = | ≠ | ✅ tracked + untracked retarget tests on Linux |
| CRLF ↔ LF on disk, same blob | = | = | = | ≠ | ✅ byte-exact: DistinguishesLineEndingsOfTrackedFileWithSameBlob; under three `.gitattributes` settings that keep the blob the same, and under `-text`, where Git itself sees another blob: DistinguishesLineEndingsWhateverGitattributesSay; untracked file: DistinguishesLineEndingsOfUntrackedFile; one commit checked out with `core.autocrlf` `true` and `false`: DistinguishesCheckoutsOfSameCommitWithDifferentLineEndings |
| Windows chmod | ➖ | ➖ | ➖ | ➖ | NTFS has no executable bit |

## 3. Configuration and environment independence

Snapshot identity must not depend on how the observer is configured.

| Input | Status |
|---|---|
| `status.renames` | ✅ FingerprintsDoNotDependOnStatusRenameConfiguration |
| `core.autocrlf` | ✅ FingerprintsDoNotDependOnCoreAutoCrlfConfiguration |
| repository-declared clean filter (`filter.<name>.clean`) with `core.autocrlf=true` | ✅ untracked files, Windows + Linux: BuildAsync_DoesNotRunCleanFilterOrConvertUntrackedFileWithAutoCrlf. The test first proves, with the same fixture, that where filters are allowed the filter runs and the blob is converted (LF, pinned blob ID); then that `--no-filters` hashes the bytes on disk (pinned CRLF blob ID); then that BuildAsync runs no filter (marker file absent) and produces the same W as a control repository without the filter and with `core.autocrlf=false`. It fails, with an F12 message, when the untracked batch loses `--no-filters` (checked on Windows and Linux, audit run 2026-10-28). Tracked files, Windows + Linux, without `core.autocrlf`: ✅ BuildAsync_DoesNotRunCleanFilterForTrackedFile, with the same kind of positive control; BuildAsync runs no filter (marker file absent) and gives the same H, I, S and W as a control repository without the filter. It fails when the tracked batch loses `--no-filters`, and so does FingerprintsDoNotDependOnCoreAutoCrlfConfiguration (mutation run 2026-12-07, Windows and Linux, not a CI run). |
| `core.excludesFile` | ✅ FingerprintsDoNotDependOnCoreExcludesFile |
| Git configuration after an observation | ✅ BuildAsync_LeavesGitConfigurationUnchanged (the listing of the configuration with its origins is the same before and after; a changed setting is noticed) |
| `core.fileMode` | ✅ FileModeConfigurationDoesNotChangeExecutableWorkingTreeIdentityOnLinux |
| `core.symlinks` | ✅ SupportsTrackedSymlinkMaterializedAsRegularFileWhenCoreSymlinksFalse + UsesSameWorkingTreeFingerprintForMaterializedAndNativeTrackedSymlinkOnLinux |
| `core.ignoreCase` | ✅ FingerprintsDoNotDependOnCoreIgnoreCase (no path differs in case); with `true`, a case-only rename never yields a Snapshot blind to it (see §5) |
| inherited `GIT_*` repository-local variables | ✅ Invariants/GitEnvironmentInvariantTests + drift test |
| console code page (e.g. 852) | ✅ CreateProcessStartInfo_PinsRedirectedGitOutputToUtf8 |
| `core.untrackedCache` | ✅ FingerprintsDoNotDependOnCoreUntrackedCache (filled cache; cache older than the files) |

## 4. Repository kinds

| Repository | Status | Notes |
|---|---|---|
| SHA-1 | ✅ (all tests) | |
| SHA-256 | ✅ SupportsSha256Repository | |
| unborn HEAD (no commit yet) | 📝 reported rejection by `rev-parse --verify HEAD` | decide whether to represent unborn HEAD or fail conservatively |
| detached HEAD | ✅ DetachedHeadHasSameIdentityAsBranch | same H, I, S and W as on a branch at the same commit |
| linked worktree as the observed repo | ✅ LinkedWorktreeHasSameIdentityAsMainWorktreeInSameState | supported as the root of the observation; same H, I, S and W as the main worktree in the same state, clean and changed |
| shallow clone | ✅ ShallowCloneHasSameIdentityAsFullClone | same H, I, S and W as a full clone at the same commit |
| sparse checkout | ✅ cone, non-cone and with a sparse index: SparseCheckoutHasSameIdentityAsSkipWorktreePaths; with a sparse index on disk and Git's advice about it left at its default, turned on and turned off: AdviceAboutSparseIndexDoesNotPreventSnapshot | observed as `skip-worktree` paths, with the same H, I, S and W; W differs from a full checkout of the same commit. An observation changes neither the sparse index nor the configuration: LeavesSparseIndexAndConfigurationUnchanged. Checked with Git 2.53.0 on Linux and 2.56.0.windows.2 on Windows (2026-12-08, not a CI run). |
| bare repository | ✅ Invariants/SnapshotBuild_ReturnsNoSnapshotForBareRepository | diagnostic, no snapshot |
| outside any repository | ✅ Invariants/SnapshotBuild_ReturnsNoSnapshotOutsideRepository | |

## 5. Paths and scale

| Case | Status | Notes |
|---|---|---|
| path with spaces | ✅ tracked and untracked, Windows + Linux: BuildAsync_ObservesSpecialNamesWithoutLosingWorkingTreeChanges (`space name.txt`) | Detection of change only: the test edits each special-named file in turn and asserts that H, I and S stay equal and W changes. It pins no Golden value and does not check which object ID belongs to which path; that attribution is covered by the F11 Golden tests (§7), which use ASCII names. On Linux the same test also covers names with a leading quote, a backslash and a tab. A runner test for spaces exists as well. |
| Unicode paths in index (NFC/NFD and supplementary-plane characters) | ✅ IndexGoldenUnicode001_GitFixturePreservesPathsAndProducesExpectedIndexFingerprint | A real Git fixture with NFC and NFD `é` and supplementary-plane names pins the index fingerprint. Unicode paths in W: ✅ detection only, tracked and untracked, Windows + Linux: BuildAsync_ObservesSpecialNamesWithoutLosingWorkingTreeChanges with `český-žluťoučký.txt`, `日本語-文書.txt`, `emoji-😀.txt` (U+1F600, supplementary plane), precomposed `composed-é.txt` and decomposed `decomposed-e` + U+0301; no W value is pinned. |
| path with leading `-` | ✅ tracked and untracked, Windows + Linux: BuildAsync_ObservesSpecialNamesWithoutLosingWorkingTreeChanges (`-leading-dash.txt`) | Regular files are named in quoted records on standard input, not as command-line arguments, so a leading `-` cannot be taken for an option. The test proves success and that W follows the file; the same evidence boundary as for spaces applies (change detection, no Golden value). |
| many files (long path list) | ✅ Windows, regression proven. Linux: tests run and pass, no RED claimed | Regular tracked paths and, separately, regular untracked paths are sent to `git hash-object --no-filters --stdin-paths` on standard input (`GitObjectHasher`: strict UTF-8, C-style quoting, validated output) instead of the command line; symbolic-link targets are hashed separately with `--stdin`. Tests: Windows only BuildAsync_HandlesTrackedPathsExceedingWindowsCommandLineLimit and BuildAsync_HandlesUntrackedPathsExceedingWindowsCommandLineLimit (450 paths, about 38 000 and 40 000 characters, above the 32 767-character command-line limit); Windows + Linux BuildAsync_ReadableFilesAmongManyPaths_Succeeds, BuildAsync_UnreadableFileAmongManyPaths_ReturnsFailureWithoutThrowing (Git stops reading standard input early; the payload is asserted to be at least 128 KiB) and GitObjectHasherTests. Regression evidence: the same tests against the previous builder (`ab71863`) fail on Windows (6 tests; audit run 2026-10-28, not a CI run). Boundary: the previous implementation was not run on Linux and is not expected to fail there at these sizes (about 130 KiB of paths against an `ARG_MAX` of 2 MiB), so no Linux RED is claimed. The Linux limit (an earlier audit checkpoint reported 20 000 files passing and 100 000 failing) was not re-measured. |
| path containing LF (newline) | ✅ Linux, tracked and untracked: BuildAsync_AcceptsLineFeedPathOnLinux. ➖ Windows | NTFS cannot hold LF in a file name, so there is no Windows snapshot test. The batch input writes every byte outside 33–126, and `"` and `\`, as a three-digit octal escape inside quotes, so an LF cannot split a record: GitObjectHasherTests.TryEncodePaths_EncodesLineFeedWithGitOctalEscape (all platforms). The Linux test asserts success and that W changes; it does not pin a Golden value for the LF path. |
| file changes during snapshot | ✅ Windows + Linux: a change between the two observations (sub-case 5); ✅ Linux: a branch switch inside one observation; ✅ deterministic sub-cases on Windows + Linux (named in the notes) | BuildAsync performs two complete observations and compares SchemaVersion, H/I/S/W fingerprints. Detected drift returns a diagnostic without a Snapshot. Coordinated ABA remains a known observation-model limitation. A change between the two observations is proven on Windows and Linux by sub-case (5). A change inside one observation is proven only at fixed moments: sub-cases (1)–(4), and on Linux a branch switch right after the first HEAD read (BuildAsync_FailsWhenRepositoryChangesDuringCaptureOnLinux; skipped visibly on other systems). A change by a concurrent process at an arbitrary moment is not exercised on any system. Deterministic sub-cases, each driven by a test-only Git proxy or a direct deletion: (1) GitSnapshotVanishedUntrackedF10Tests.BuildAsync_ReturnsDiagnosticWhenEnumeratedUntrackedFileVanished (an enumerated untracked file, or its directory, vanishes before inspection; Linux: unhandled exception fixed, Windows: diagnostic pinned). (2) A tracked path vanishes before the working tree is observed: BuildAsync_ReturnsSnapshotOfMissingPathWhenTrackedPathVanishedBeforeObservation; the result is a valid Snapshot whose H, I, S and W equal a clean BuildAsync of the tree after the race. (3) A tracked path vanishes after observation, before its content is read: BuildAsync_ReturnsDiagnosticWhenTrackedPathVanishedAfterObservation; a diagnostic without a Snapshot. In (2) and (3) the symbolic-link case runs on Linux only. (4) An entry vanishes after its directory listing was read and before its attributes are read: WorkingTreeEntryObserverTests.Observe_FailsWhenListedEntryVanishesBeforeItsAttributesAreRead; a failed observation, not an exception and not `missing`. (5) The repository changes once between two complete observations: a test-only Git proxy changes it right before the second observation starts. BuildAsync_ReturnsDiagnosticWhenRepositoryChangesBetweenObservations, three cases: the content of a tracked file (W), `git add` of a file changed before the run (I and S), an empty commit (H and S). Each case also checks, with a clean BuildAsync before and after the run, that exactly these fingerprints changed; the result is a diagnostic without a Snapshot. In a mutation run (2026-12-06, Windows and Linux, not a CI run) every case failed without the comparison of the two observations; the W case alone failed when W was not compared, the I+S case alone when I and S were not compared, the H case alone when H and S were not compared. H, I or S left out alone is caught by the others, because S is derived from H and I (equivalent mutants). |
| untracked path that Git lists but that cannot be observed | ✅ Windows: a file named `NUL`. ✅ Linux: a file or a symbolic link whose directory loses its search permission (`r--r--r--`) after Git listed it, unprivileged user | BuildAsync returns a diagnostic without a Snapshot. Before the fix of pull request #30 an exception left BuildAsync: `IOException` on Windows, `UnauthorizedAccessException` on Linux. Tests: BuildAsync_ReturnsDiagnosticWhenUntrackedPathCannotBeObservedOnWindows, BuildAsync_ReturnsDiagnosticWhenUntrackedPathCannotBeObservedOnLinux (a test-only Git proxy removes the search permission right after Git's clean listing; a file and a symbolic link; each test is skipped visibly on the other system, the Linux test also for a privileged process). A directory that is already `r--r--r--` when Git lists it makes Git warn; that case belongs to the next row. Other names and permission states were not searched exhaustively. |
| directory that Git cannot read (reported only as a warning) | ✅ Windows: a directory the user may not list (ACL) and a path too long for Git (`core.longpaths=false`). ✅ Linux: a directory with mode `000` and with mode `r--r--r--`, unprivileged user. ✅ all platforms: a warning that a test-only Git proxy adds to a complete listing | `git ls-files --others` prints a warning and exits with 0. Its listing then either leaves the directory's content out (ACL, long path, `000`) or contains it without the directory's `.gitignore` having been read (`r--r--r--`). A successful enumeration with any text on standard error therefore ends in a diagnostic (`Unable to enumerate untracked files: …`) without a Snapshot; Git's text is not inspected, because the runner does not set Git's language. Tests: BuildAsync_ReturnsDiagnosticWhenGitCannotListDirectoryOnWindows, BuildAsync_ReturnsDiagnosticWhenPathIsTooLongForGitOnWindows, BuildAsync_ReturnsDiagnosticWhenGitWarnsAboutUnreadableDirectoryOnLinux, BuildAsync_ReturnsDiagnosticWhenUntrackedEnumerationWritesToStandardError. The first three first check that Git exited with 0, warned and still listed the readable `other.txt`; the Windows tests are skipped visibly on Linux, the Linux test on Windows and for a privileged process. The fourth runs on all platforms and checks that the proxy acted on a complete listing, so the decision rests on standard error alone. One message is not printed: for this command BuildAsync turns off Git's advice that a sparse index was expanded (decision of the maintainer of 2026-12-07). The rule itself does not change; with a sparse index a directory that Git cannot read is still refused: BuildAsync_RefusesUnreadableDirectoryUnderSparseIndexOnLinux, BuildAsync_RefusesUnreadableDirectoryUnderSparseIndexOnWindows. Known limitation of availability: any warning of this command, even a harmless one, prevents a Snapshot until its cause is removed (observed in a probe, not pinned by a test: the deprecated key `core.fsyncObjectFiles`, Git 2.53 on Linux). |
| untracked names that differ only by a trailing dot or space | ✅ Windows: `a` next to `a.`, and `a` next to `a ` (both created through the extended-length path). ➖ Linux | The ordinary Win32 path of `a.` or `a ` opens `a`. Git lists both names and then cannot open the alias, so BuildAsync returns a diagnostic (`Unable to hash untracked files: …`) without a Snapshot. The failure matters: a builder that read untracked content through .NET would hash the alias with the content of `a` and claim a state that is not on disk. Test: BuildAsync_ReturnsDiagnosticWhenUntrackedNameDiffersOnlyByTrailingDotOrSpaceOnWindows (both suffixes; it first checks that both entries exist, that Git lists both without a warning and that the ordinary .NET path of the alias opens `a`; skipped visibly on other systems). The test pins the outcome, not Git's text. Ignoring the failed `git hash-object` alone does not yet give a Snapshot, because the check of Git's output stops the builder (observed in a mutation run, not pinned by a test). A tracked pair cannot be created, because `git add` refuses the alias (observed in a probe, not pinned by a test). |
| filename differing only in case | ✅ with `core.ignoreCase=true`, never a Snapshot blind to the rename: BuildAsync_DoesNotLoseCaseOnlyRenamedTrackedFileWhenGitIgnoresCase (all platforms) + BuildAsync_DoesNotLoseCaseOnlyRenamedTrackedFileOnWindows | The tests accept either a refusal ("Case-only path mismatch") or a correctly distinct W. The current implementation refuses. `core.ignoreCase=false`: ✅ a Snapshot whose W counts the rename and the content under the new name: BuildAsync_CountsCaseOnlyRenameWhenGitDistinguishesCase (all platforms) |
| symlink target with invalid UTF-8 bytes (Unix) | untracked ✅ never merged: BuildAsync_DoesNotMergeSymlinkTargetsWithDifferentInvalidUtf8OnLinux; tracked ✅ refused: BuildAsync_RefusesTrackedSymbolicLinkWithInvalidUtf8TargetOnLinux | The test for untracked links accepts either a refusal or a distinct W; the test for a tracked link pins the refusal. The current implementation refuses a lossily decoded target. Arbitrary target-byte fidelity stays unsupported. |

## 6. Platforms

Platform coverage is evaluated against the supported
behavior of each scenario, not by requiring every test
to pass on every operating system.

Tests named `…OnLinux` exercise their target behavior
only on Linux. An early return on Windows does not
constitute Windows coverage, even if the test runner
reports success.

Every scenario must have an explicit disposition:

- SUPPORTED
- CONSERVATIVE FAILURE
- OUT OF SCOPE
- KNOWN LIMITATION

A scenario is complete only when its required behavior
is supported by applicable evidence or an explicitly
documented scope decision.

---

## 7. Independent Golden reference tests

Golden tests compare snapshot fingerprints against fixed values
calculated independently of Codelaxy.

| Fingerprint | Golden coverage | Evidence |
|---|---|---|
| H — HEAD | ✅ Windows + Ubuntu | HsGolden001_ProducesIndependentExpectedFingerprints |
| I — Index | ✅ | INDEX-GOLDEN-001 and INDEX-GOLDEN-UNICODE-001 |
| S — Staged | ✅ Windows + Ubuntu | HsGolden001_ProducesIndependentExpectedFingerprints |
| W — WorkingTree | ✅ Windows + Ubuntu | WORKTREE-GOLDEN-001; WorktreeGolden001_ProducesIndependentExpectedFingerprints |
| W — object ID ↔ path attribution (F11) | ✅ Windows + Ubuntu (symlink case Linux only) | WorktreeGoldenF11_MultiplePathsKeepOidAttribution (tracked and untracked), WorktreeGoldenF11_MixedTrackedStatesKeepOidAttribution (missing file, directory conflict), WorktreeGoldenF11_MixedUntrackedSymlinkKeepsOidAttribution (Linux only) |

H/S Golden fixture:
- fixed SHA-1 HEAD commit;
- empty index and one staged regular file;
- independently calculated SHA-256 reference values;
- H stays equal while I and S change.

W Golden fixture:
- fixed SHA-1 HEAD commit;
- staged regular file and untracked regular file;
- H, I and S remain unchanged;
- unstaged content edit produces two independently pinned W values;
- reference calculated by tests/golden_worktree_reference.py.

F11 Golden fixtures (the batch hash keeps every object ID attached to its path):
- three files whose blob-ID order differs from their path order (a.txt `alpha`, b.txt `charlie`, c.txt `bravo`), once tracked and once untracked;
- tracked states: b.txt missing, or replaced by a directory (no object ID in W);
- Linux only: an untracked symlink between two regular files, retargeted to a.txt and to c.txt;
- reference values: tests/golden_f11_reference.py (hashlib only, no Codelaxy code). It also cross-checks the constants pinned in the C# tests and, on Unix, the real-Git symlink fixture (not verified on Windows);
- mutants (audit run 2026-10-28): sorting the batch object IDs before pairing them with the paths is killed on the tracked batch and on the untracked batch, each by the corresponding MultiplePaths case. The reference's M8/M9 variants exist only as a Python model and were not executed against the C# code;
- CI: run 40724167266 (PR head d020ecb, test merge 40d59be), Windows and Ubuntu SUCCESS; the symlink test is skipped on Windows.

Cross-platform evidence:
- GitHub Actions run 39478019502;
- windows-latest: SUCCESS;
- ubuntu-24.04: SUCCESS;
- Golden Git configuration isolation: SUCCESS on both;
- verified PR HEAD: 7d9d84a.
