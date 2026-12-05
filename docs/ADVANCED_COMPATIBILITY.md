# Advanced compatibility analysis

## Use the update

Select a priority number to edit it. Priorities count every row in the profile, including disabled and filtered-out rows. Enter or leaving the field commits a valid insertion. Escape returns to the original number. The launcher reports new dependency inversions and leaves the edit available for Undo. Saving uses the existing profile workflow.

Drag by the table handle. Hover inside either edge of the table to scroll at a speed that increases toward that edge. The gold line marks the current insertion point. Dropping on a visible row uses that row's position in the full profile. Escape, pointer capture loss and release outside the table cancel the move. Filtered-out rows retain their relative order.

**Check Compatibility** offers three choices.

- **Standard Scan** uses the available installation inventory to check metadata, version selection, dependencies, repeated identities, file paths, archive problems and class collisions.
- **Deep Scan** rereads enabled configuration files and tests supported game loading rules. It compares values, projects room and resource definitions, checks selected references and Java signatures, and proposes an order where the evidence supports one.
- **Full Deep Rescan** also rebuilds the enabled installations' inventories and vanilla index and bypasses cached parsing. Use the toolbar's **Rescan** if installations have been added or removed or the game build changed.

**Cancel Scan** stops the scan cooperatively. A completed report belongs to the profile state that was scanned. Edits and installation refreshes invalidate its advanced preview. Export supports HTML, Markdown and JSON. HTML groups findings by category. JSON carries structured configuration and recipe evidence for external analysis.

The Compatibility tab can restrict findings to selected mods, filter by severity, confidence and category, or search by mod, target and evidence path. Expand evidence to compare source values and copy paths or explanations. The advanced order preview shows full-profile priority changes, constraint reasons, projected improvements and regressions. Applying the preview is one Undo operation. Enabled flags and disabled row slots are preserved.

**Order Rules** accepts one line per rule using logical IDs, such as 'platform before patch' or 'patch after platform'. Preferences travel with the profile. They take effect when both mods are enabled. The editor checks cycles and conflicts with active declared requirements. The optimizer explains skipped preferences. The existing **Fix Load Order** workflow remains available.

## Limits

- Reports describe supported static inputs and a projected order. Confirm gameplay in a test world if an issue depends on launching or founding a capital.
- Unknown JARs and ambiguous version or case resolution disable affected projections. Runtime hooks lower projection confidence. First-match TXT consumers, language overlays and custom registries have separate semantics.
- The production graph covers direct resource IDs, supported room recipes, explicit AI rates, minables and growables. Vanilla resources seed reachability to avoid false alerts for special producers. NPC demand, regional rates, map conditions, all special producers and runtime recipe indices are outside this model.
- Technology checks cover grid-to-definition references. Java checks cover bounded static symbols and recognized declarations. API visibility, reflection, custom loaders and runtime mixin targets need further evidence.
- The optimizer uses stable constraints and bounded recipe comparisons. It does not exhaustively search possible orders.
- Manager text follows the existing English convention. The game-launcher language catalog supplies strings for official game screens and has no Choir-specific translations.

## Verification and coverage

Standard Scan uses installation inventory. Deep Scan evaluates supported game data and records uncertainty when runtime extensions can change how it is loaded. Full Deep Rescan rebuilds enabled inventories and the vanilla index, and bypasses cached parsing. Deep parsing is limited to 256 KiB per configuration, 32 MiB per pass and 12,000 configuration reads. Findings flag affected syntax or coverage limits.

Accepting an advanced proposal edits the profile using stable entry IDs. Normal profile Apply still uses the verified settings workflow. Compatibility reports show the supported projection and individual evidence. Gameplay verification is needed for dynamic mod behavior and conflicts outside this model.

Build with the .NET 10 SDK, install the .NET 8 runtime for tests, and run the public Release solution. Synthetic coverage exercises parsing, runtime warnings, production dependencies, cache and cancellation, order constraints, report redaction and preview invalidation.
