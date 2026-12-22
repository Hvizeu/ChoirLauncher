# Game-build compatibility

ChoirLauncher does not authorize game builds through one hardcoded checksum.

At runtime it:

1. checks an explicit override or prior validated user selection, then discovers
   Steam through native Windows, Linux, Flatpak/Snap, or macOS roots, every `libraryfolders.vdf`, and app
   `1162750`'s actual `installdir`;
2. verifies that launch files are ordinary files inside that game directory;
3. checks the JAR structure and native PE, ELF, or Mach-O executable signature;
4. reads the game version from the constant metadata in `game/VERSION.class`
   without loading game code;
5. records the actual JAR and executable SHA-256 values in diagnostics;
6. recognizes cataloged builds when possible, but does not reject an otherwise
   valid build merely because a Steam patch changed its checksum.

This distinction matters: a checksum is valuable evidence for bug reports and
build recognition, but it is not a durable compatibility rule.

If no valid game root is found automatically, setup and the desktop launcher ask
the user to select the main folder that directly contains `SongsOfSyx.jar`. The
selection is validated before it is saved. Numeric Workshop IDs read from the
official `LauncherSettings.txt` are not treated as proof that their installation
folders were scanned successfully.

The current mod-analysis behavior and integrated Songs of Syx Settings editor are
validated against v71.44 and v71.96. Launch can still proceed for an older or newly patched
build. If another version has an incompatible settings schema, the editor reports
that limitation and does not write the file.

Conflict and dependency analysis uses only the active profile's enabled entries.
Disabled installed mods remain visible in inventory but cannot create findings,
compatibility acknowledgements, or launch blockers until they are enabled.

## Vanilla-aware static analysis

When the selected game installation is available, ChoirLauncher builds a
read-only index of:

- binary class names in `SongsOfSyx.jar`;
- virtual data paths in `base/data.zip`.

It never loads game or mod classes and does not extract or modify either archive.
The index allows the active profile analysis to distinguish an ordinary mod
class from an exact vanilla Java shadow, identify vanilla data overrides, and
detect path casing that will behave differently across operating systems.

A single consumer mod's exact vanilla Java shadows are grouped into one
high-severity, version-sensitive finding. That finding is not by itself proof
that the mod is broken: class replacement is a supported legacy technique. It
records that load order cannot compose the replacement and that the exact game
build matters. Recognized platform runtimes such as SyxForge and Choir are
expected to own approved compatibility shadows, so their ownership is not
presented as a standalone conflict. Different enabled mods or platforms
replacing the same binary class remain a blocking collision.

Exact vanilla data overrides are informational unless another enabled mod also
owns the virtual path. Corrupt JARs, duplicate class entries inside one JAR,
internal case-only path collisions, and `_IgnoreVanilla.txt` directives are
reported separately because they have different remedies.

The desktop **Export Report** action and CLI `scan --out` accept `.html`, `.md`,
or `.json`. Reports omit physical mod roots and are suitable for bug reports.
They remain static evidence, not a claim that gameplay compatibility has been
proven.

## Platform manifests and suggested order

ChoirLauncher reads native SyxForge consumer manifests from
`V71/syxforge/core-platform.properties`. It uses declared required and optional
mods plus required and optional capability providers when calculating a
low-to-high suggested order. Legacy Choir descriptors remain readable for older
installed mods.

For order-resolvable file and data conflicts, the suggestion preserves the
currently selected winner when doing so does not violate a declared dependency
or capability relationship. Cycles and incompatible Java class definitions are
reported as constraints that ordering cannot safely repair.

The desktop applies a suggestion through stable profile-entry identities rather
than stored logical IDs. This keeps profiles created before a mod adopted its
canonical SyxForge ID orderable without discarding the profile or hiding a
declared dependency.

Java-agent handling also follows the actual launch route. Direct Linux and macOS
launch starts the bundled Java runtime itself, so persistent `JVM_ARGS2`
(`JVM_ARGS3` on current game builds) `-javaagent` entries are not active providers or blockers on that route.
ChoirLauncher injects only hash-approved agents belonging to enabled mods into
the child process. Windows and native official-launcher routes continue to
inspect stale or disabled persistent entries because those routes may consume
them. This distinction supports multiple local development copies without adding
a generic override that would weaken a route where a disabled agent can execute.

The following remain blocking safety failures:

- missing game or launch files;
- files outside the discovered game root;
- reparse-point launch files;
- a malformed or structurally unrelated JAR;
- a selected target without its operating system's native executable signature;
- a running game/launcher process where a guarded operation requires exclusivity;
- a held configuration lock.

When reporting a compatibility problem, include the version, JAR SHA-256,
executable SHA-256, launch route, and the relevant ChoirLauncher log entry from
the platform data folder shown in the installation guide.
