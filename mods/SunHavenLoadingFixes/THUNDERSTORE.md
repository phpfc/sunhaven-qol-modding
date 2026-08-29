# Thunderstore listing

**Mod name:** Loading Screen Reliability Tweaks
**Game:** Sun Haven
**Category:** Tweaks / Performance

## Short description (128 chars)

Keeps the loading screen open long enough for decoration-heavy scenes to finish, and nudges item icons to stop popping in blank.

## Full description

**What it does:** Two independent, small tweaks that reduce visual pop-in around scene transitions — unrelated fixes that happen to target the same symptom from different angles.

**Key features:**
- Raises the loading screen's wait timeout for decoration-dense scenes (crafting workshops and similar) so it doesn't release control to the player before everything's actually settled
- Hooks item icon loading (crafting queues, notifications) into the game's own visual-load tracker, so those icons are covered by the same wait the loading screen already does for decorations

**Installation:** Standard BepInEx plugin install — drop the mod folder into `BepInEx/plugins/`.

**Compatibility:** No known conflicts.

**Known issues:** The item-icon fix is still being verified — some recipe-list icons may still pop in on first UI *interaction* rather than on scene load, which happens after the loading screen has already closed and isn't gated by it.

**Credits:** None needed — standalone.
