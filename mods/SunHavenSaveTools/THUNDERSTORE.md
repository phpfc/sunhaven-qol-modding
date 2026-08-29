# Thunderstore listing

**Mod name:** Continue Button & Save Slots
**Game:** Sun Haven
**Category:** QoL / Miscellaneous

## Short description (140 chars)

Adds a working Continue button, resumes exactly where you saved instead of always at home, and lets you duplicate your save into a new slot.

## Full description

**What it does:** Fixes and finishes three related save-system gaps the game shipped with the backend for but never completed.

**Key features:**
- Real "Continue" button on the main menu, using the game's own existing (but never wired up) last-played tracking
- Loading a save resumes at your exact position and scene, instead of always dropping you at home
- `/duplicatesave` console command clones your current save into a brand new loadable slot

**Installation:** Standard BepInEx plugin install — drop the mod folder into `BepInEx/plugins/`.

**Compatibility:** No known conflicts.

**Known issues:** Exact-resume doesn't restore nearby wild animal/monster state — the game doesn't persist that anywhere for any other system either, so recreating it is out of scope here.

**Credits:** None needed — standalone.
