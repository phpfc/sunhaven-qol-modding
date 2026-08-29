# Thunderstore listing

**Mod name:** Seamless Decoration Loading
**Game:** Sun Haven
**Category:** Tweaks / Performance

## Short description (101 chars)

Consolidates ~1,000 decoration sprites into one bundle so busy scenes stop popping in piece by piece.

## Full description

**What it does:** Bundles the game's own decoration sprites — auto-discovered by scanning the shipped game files directly, no manual curation — into a single classic AssetBundle that loads instantly, instead of the hundreds of tiny Addressables bundles the game normally loads one at a time when a scene full of furniture/crafting stations comes into view.

**Key features:**
- Covers ~1,000 sprites across both placeable items and scene props
- Fully automatic rescan after game content updates — no manual per-item setup, ever
- Verified pixel-for-pixel and field-for-field against the original game data before shipping

**Installation:** Standard BepInEx plugin install — drop the mod folder into `BepInEx/plugins/`.

**Compatibility:** No known conflicts. Anything not covered by the consolidated bundle falls straight through to the game's normal loading path, unaffected.

**Known issues:** Only static sprite layers are covered — animated decorations (`AnimatorController`) still load the original way. This release is a correctness/coverage pass; no per-scene loading-*time* improvement has been measured yet.

**Credits:** None needed — standalone.
