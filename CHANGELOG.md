# Changelog

All notable public changes will be recorded here.

## 0.3.0-rc9 - 2026-12-22

Support for Songs of Syx 0.71.96:

- Follows the game's new mod folder rule. Since 0.71.81 the game loads the
  folder matching its exact version, such as `V71_96`, or otherwise the highest
  numbered one. Scans, conflict checks and Java agents now use that same folder,
  and mods that only ship `V71_xx` folders are no longer reported as empty.
- Uses the Java agent from the folder the game loads. A mod with a newer
  `V71_xx` build asks for approval once more because its file changed.
- Reads persistent JVM arguments from `JVM_ARGS3`, which replaced `JVM_ARGS2`.
  An agent left in the old list no longer counts as active or blocks launch.
- Adds the 120 FPS cap to the game settings. Older game builds treat it as 100.
- Recognizes the 0.71.96 game files, so Deep analysis can again model effective
  data values. Songs of Syx 0.71.44 remains supported.

## 0.3.0-rc8 - 2026-12-09

Contributed by [LupusSmoth](https://github.com/lupussmoth-netizen) in
[#3](https://github.com/Hvizeu/ChoirLauncher/pull/3) and
[#4](https://github.com/Hvizeu/ChoirLauncher/pull/4):

- Moves a mod straight to a typed priority position in the full profile, also
  while a search or filter is active, with Undo/Redo.
- Scrolls the mod list automatically while dragging near its edges, with Escape
  to cancel a drag, and keeps rows correct when searching, filtering or
  switching profiles in long lists.
- Adds **Deep** and **Full Deep Rescan** compatibility checks next to the quick
  Standard scan. They compare supported configuration values, identifiers,
  resources, recipes and technologies, and read Java class signatures without
  loading mod code.
- Evaluates and previews a suggested load order, showing improvements and
  regressions before anything changes. Applying keeps entry IDs and enabled
  flags and can be undone.
- Exports compatibility findings as JSON, HTML and Markdown reports with local
  paths redacted.
- Re-checks for a running game after taking the apply lock and restores the
  original settings when an apply is cancelled after the file was replaced.

Maintainer follow-up:

- Startup failures are logged and shown again instead of closing silently.
- Newly installed mods are again added, disabled, to every saved profile
  automatically, as in RC7.
- Compatibility reports also redact paths found in mod versions, file, class
  and configuration names, recipes, and more Linux and macOS locations.
- A mod listing itself in load-after or load-before is no longer reported as a
  dependency cycle.
- A refresh requested while the launcher is busy now says it was skipped.
- A Deep scan can be cancelled while it fingerprints the game JAR.
- The launcher reports when an apply succeeded but its record was not saved
  because the profile was edited during the apply.

## 0.3.0-rc7 - 2026-09-09

- Corrects the desktop display brand to **Choir Launcher**.
- Opens mod and game-information folders through the native file manager on
  Windows, Linux, and macOS, with clear errors when the handoff fails.

## 0.3.0-rc6 - 2026-07-30

- Fixes dependency-aware ordering for profiles created before mods adopted
  canonical SyxForge manifest IDs. Suggested order is now applied through stable
  profile-entry identities, so a consumer cannot remain below its required
  platform merely because its stored logical ID is outdated.
- Stops presenting a recognized platform runtime's expected vanilla class
  ownership as a standalone conflict. Actual collisions between two enabled
  owners of the same class remain blocking.
- Reworks the desktop workflow around **Check Compatibility** and
  **Fix Load Order**, with readable order previews, separate issue and note
  counts, calmer informational styling, and clearer profile/load-order hierarchy.
- Restores the launcher name as the primary desktop identity and presents the
  release number as secondary metadata instead of naming the application after
  its load-order feature.
- Adds regression tests for platform-before-consumer ordering, legacy profile
  identities, expected platform ownership, and real cross-platform class
  collisions.
- Adds Windows portable and setup artifacts to the tag-driven release workflow
  alongside the existing native Linux and macOS packages.

## 0.3.0-rc5 - 2026-07-30

- Reads native SyxForge platform manifests from
  `V71/syxforge/core-platform.properties`, including required and optional
  mod and capability relationships, while retaining legacy Choir descriptor
  support.
- Detects the standalone SyxForge runtime by its canonical public API class
  when the runtime package has no consumer manifest.
- Makes Suggested Order dependency- and conflict-aware: providers load before
  consumers, available optional integrations are respected, and the current
  winner of order-resolvable file/data conflicts is preserved when that does
  not violate the dependency graph.
- Reports constraints that cannot be satisfied safely instead of pretending
  that load order can compose incompatible Java classes or cyclic requirements.
- Adds read-only vanilla-aware compatibility analysis by indexing class names
  from the selected `SongsOfSyx.jar` and virtual data paths from its sibling
  `base/data.zip` without loading game or mod code.
- Reports grouped exact vanilla Java shadows, vanilla data overrides, path-case
  mismatches, corrupt JARs, duplicate classes inside one JAR, internal
  case-colliding paths, and `_IgnoreVanilla.txt` usage.
- Keeps all findings scoped strictly to the active profile's enabled mods.
- Adds deterministic, portable compatibility-report export in standalone HTML,
  Markdown, or redacted JSON from both the desktop launcher and CLI.
- Documents the native static-analysis boundary and portable report behavior.

## 0.3.0-rc4 - 2026-07-23

- Makes the detected ChoirLauncher install folder and Songs of Syx game folder
  editable in the Windows setup program.
- Adds separate Browse controls and a game-folder **Auto-detect** action that
  reruns native Steam discovery after a mistaken path edit.
- Keeps the setup window open with a clear validation error when **Continue** is
  selected with an invalid install or game path.
- Adds equivalent first-run game-location confirmation to portable Windows,
  Linux, and macOS builds, including displayed application/data locations,
  editable game path, Browse, Auto-detect, and Continue.
- Remembers a valid confirmed game location so setup does not repeat on every
  launch.

## 0.3.0-rc3 - 2026-07-23

- Adds a bounded, read-only GitHub Releases update check for Windows, Linux, and
  macOS.
- Checks once per day by default without blocking normal startup and provides an
  **Updates** dialog for manual checks, channel selection, and disabling startup
  checks.
- Supports Preview / RC and Stable channels, with SemVer filtering that keeps RC
  tags out of Stable even when GitHub release metadata is incorrect.
- Selects the matching HTTPS Windows, Linux, Intel Mac, or Apple Silicon Mac
  package and opens it only after explicit user action.
- Uses public GitHub access without a token, bounded responses, timeouts, and
  ETag caching under manager-owned state.
- Does not automatically download, replace, or run release binaries; automatic
  replacement remains gated on signed manifests and an offline signing identity.

## 0.3.0-rc2 - 2026-07-22

- Fixes direct macOS and Linux launch being blocked by a persistent
  `JVM_ARGS2` Java-agent entry owned by a disabled local development copy.
- Makes persistent Java-agent handling route-aware: direct Linux/macOS launch
  injects only approved agents belonging to enabled mods through the child
  process, because that route starts the bundled Java runtime directly.
- Keeps stale and disabled persistent-agent protection on Windows and native
  official-launcher routes where those arguments may actually be applied.
- Adds regression coverage for duplicate enabled/disabled development copies.
- Clarifies that the current macOS packages remain unsigned and unnotarized
  until a Developer ID certificate and Apple notarization credentials are
  configured for the release workflow.

## 0.3.0-rc1 - 2026-07-22

- Adds native Windows, Linux x64, Intel macOS, and Apple Silicon macOS desktop
  targets while retaining the Windows setup program.
- Adds platform-owned Songs of Syx user-data and ChoirLauncher state paths.
- Discovers standard Steam libraries on Windows and macOS plus native, Flatpak,
  and Snap Steam roots on Linux.
- Resolves `SongsOfSyxMac.app` to its internal Resources game root.
- Validates native PE, ELF, Mach-O, and universal-binary launch targets and uses
  argument-safe process startup.
- Adds native-host self-contained packaging, Linux permission preservation,
  macOS `.app`/icon metadata, SHA-256 manifests, and multi-OS GitHub Actions.
- Adds complete step-by-step installation and update instructions for all three
  desktop operating systems.
- Retains the 0.2.0-rc14 disabled-mod conflict fix, Windows compatibility manifest,
  and native Windows shortcut/taskbar icon behavior.

## 0.2.0-rc14 - 2026-07-22

- Excludes disabled profile entries from every conflict-analysis category, so a
  disabled bad or duplicate mod cannot create a launch warning or blocker.
- Adds explicit `asInvoker` and Windows 10/11 compatibility metadata to setup,
  preventing Program Compatibility Assistant from treating it as a legacy
  installer after a successful installation.
- Embeds the documented multi-size native icon into both Windows executables so
  setup, the desktop shortcut, title bar, dialogs, and taskbar share one identity.
- Notifies Windows Shell after creating or updating the shortcut so a cached
  generic icon is refreshed.

## 0.2.0-rc13 - 2026-07-22

- Discovers Steam through Windows registry metadata and all configured Steam
  libraries instead of assuming one default installation root.
- Reads app `1162750`'s actual `installdir` from its Steam app manifest.
- Clearly separates the ChoirLauncher install folder from the Songs of Syx game
  folder during setup.
- Opens a native folder picker when automatic game discovery fails and rejects
  selections that do not directly contain `SongsOfSyx.jar`.
- Persists the validated game folder under manager-owned local state and repeats
  the recovery flow before scanning if the game is later moved.
- Logs environment-discovery diagnostics so unresolved Workshop installations can
  be diagnosed without mistaking IDs read from `LauncherSettings.txt` for a
  successful scan.

## 0.2.0-rc12 - 2026-07-21

- Adds hash-bound Java-agent launch support for enabled mods that require
  pre-start JVM instrumentation.
- Adds a curated SoSTransit recipe so Workshop item `3753609143` can launch
  through ChoirLauncher without manual `LauncherSettings.txt` edits.
- Adds safe Songs of Syx texture-cache invalidation for agent-backed mods that
  need the game atlas rebuilt before startup.
- Keeps Java-agent injection transient to the child game process and leaves
  `LauncherSettings.txt` unchanged unless the selected launch action explicitly
  applies a profile.

## 0.2.0-rc10 - 2026-07-20

- Keeps long Play/apply compatibility-warning text inside a vertical scroll area.
- Keeps the acknowledgement button visible when a compatibility warning contains
  many details.
- Retains the RC9 profile-import workflow and version-aware launch behavior.

## 0.2.0-rc9 - 2026-07-17

- Expanded **Import** into a guided menu for importing either a ChoirLauncher
  profile JSON file or a saved Songs of Syx `LauncherSettings.txt` mod list.
- Lets the user create a new profile from an import or replace the current
  profile after confirmation.
- Preserves the official game's highest-first `MODS` order while presenting the
  imported profile in ChoirLauncher's low-to-high priority order.
- Keeps missing imported mods as disabled unresolved entries, so the profile can
  be repaired rather than silently discarding its list.

## 0.2.0-rc8 - 2026-07-16

- Removed the brittle global checksum authorization for `SongsOfSyx.jar`,
  `SyxWithout.exe`, and `SongsofSyx.exe`.
- Added safe game-version detection from `game/VERSION.class` without loading game
  code.
- Kept JAR and executable SHA-256 values as nonblocking known-build diagnostics.
- Added structural game-root, JAR, reparse-point, and Windows executable checks.
- Made mod compatibility analysis use the detected game version when available.
- Decoupled launch and the Info screen from the v71.44 launcher-settings schema.
- Verified compatibility behavior against an older game-version artifact with
  previously unknown hashes.

The integrated settings editor remains validated against v71.44 and fails without
writing if another version lacks its required settings fields.

## 0.2.0-rc7 - 2026-07-16

- Added a self-contained Windows x64 installer and desktop shortcut.
- Added verified direct-game and official-launcher handoff.
- Added integrated game settings, language selection, and system information.
- Added persistent profiles, deterministic low-to-high priority editing, conflict
  explanations, suggested order, backups, and rollback.
- Added compatibility warnings and missing-mod save-risk diagnostics.
- Added a permanent Default profile and profile inventory reconciliation.
- Published under the ChoirLauncher Source-Available Contribution License 1.0.

This remains a pre-release limited to Songs of Syx 0.71.44.
