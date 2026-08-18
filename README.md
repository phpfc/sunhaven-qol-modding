# Sun Haven Mods

Six independent [BepInEx](https://github.com/BepInEx/BepInEx) mods for [Sun Haven](https://store.steampowered.com/app/1432860/Sun_Haven/), each fixing a different area of the game, found by reading the game's own decompiled code. Everything here is a Harmony patch applied at runtime — no game files are modified on disk.

Each mod is its own `.csproj` / plugin DLL under `mods/`, with its own `Plugin.cs` (own `BepInPlugin` GUID) and its own `BepInEx/plugins/<mod name>/` deploy folder. They don't depend on each other — installing or removing one has no effect on the others.

| Mod | Goal |
|---|---|
| [`mods/SunHavenSpriteConsolidation`](#sun-haven-sprite-consolidation) | Decoration visual pop-in via a consolidated sprite AssetBundle |
| [`mods/SunHavenLoadingFixes`](#sun-haven-loading-fixes) | Loading-screen timeout/tracking mitigations, unrelated to sprite consolidation |
| [`mods/SunHavenSaveTools`](#sun-haven-save-tools) | Save slots, Continue button, exact-position resume |
| [`mods/SunHavenHouseFixes`](#sun-haven-house-fixes) | Building demolition bugs (furniture dupe, lost contents/upgrades) |
| [`mods/SunHavenProgressFixes`](#sun-haven-progress-fixes) | Snaccoon path blockers, Wilt mine keys |
| [`mods/SunHavenDevTools`](#sun-haven-dev-tools) | Diagnostic-only, not a player-facing fix |

## Requirements

- Sun Haven with BepInEx 5.4.23.5 already installed (the game already ships with several community BepInEx mods, so this is likely already set up if you're reading this).
- .NET SDK (net48 target) to build.

## Building

All 6 mods share their reference paths and build config via `mods/Directory.Build.props` (game/BepInEx assembly references, hardcoded `SunHavenDir` — edit it there if your install is elsewhere) and `mods/Directory.Build.targets` (the deploy step below). Each mod's own `.csproj` only sets its `AssemblyName`.

Build one mod:
```bash
cd mods/SunHavenSaveTools
dotnet build
```

Build all of them:
```bash
for d in mods/*/; do (cd "$d" && dotnet build); done
```

Each build copies its own DLL (and, for Sprite Consolidation, its `AssetBundle`) into its own `BepInEx/plugins/<AssemblyName>/` folder automatically — installing a mod is building it once, removing one is deleting its `BepInEx/plugins/<AssemblyName>/` folder.

## What's fixed, and why

Every item below was found by decompiling `SunHaven.Core.dll` / `Assembly-CSharp.dll` with `ilspycmd` and reading the actual game logic — not guessed. File/method references point at the decompiled source, not this mod.

## Sun Haven Loading Fixes

`mods/SunHavenLoadingFixes` — `com.pedrofranca.sunhaven.loadingfixes`

Two loading-time mitigations that don't touch sprite data at all — they work by tracking/timeout, unlike Sprite Consolidation below, which fixes the same broad symptom (visual pop-in) by replacing how sprites are loaded. Split out because they're independent enough to keep, disable, or replace without touching the (much larger and riskier) consolidation pipeline.

### Item icons pop in gradually the first time you visit a crafting building
**Problem:** Crafting queue/notification icons stay blank for a few seconds before rendering, most noticeable on the first load of a save.
**Root cause:** Item icons are fetched asynchronously via `PSS.Database.GetData<ItemData>()` (Unity Addressables under the hood, with an LRU cache). The game already has an anti-pop-in mechanism — the loading screen waits on `VisualAssetLoadTracker` before releasing control to the player (`ScenePortalManager.WaitForDecorationVisuals`) — but `PSS.Database` never reports its loads to that tracker, only decoration prefab loads do.
**Fix** (`Patches/ItemIconLoadTrackingFix.cs`): subscribes to `Database.OnDataStartedLoading`/`OnDataFinishedLoading` and forwards them into `VisualAssetLoadTracker.BeginLoad()`/`EndLoad()`.
**Status: still under investigation.** Diagnostic logging confirms the hook fires correctly and the tracker count does reach zero, but the pop-in was still reported after this fix. Current suspicion is that the recipe-list icons in the crafting UI panel load on first UI *interaction* (not on scene load), which happens after the loading screen has already closed and isn't gated by it at all — meaning this fix may only help the queue/notification icons, not the full recipe list. Not resolved yet.

### Decoration-heavy scenes can exceed the loading screen's wait timeout
**Problem:** Sun Haven's own anti-pop-in mechanism (`ScenePortalManager.WaitForDecorationVisuals`, which the loading screen waits on before releasing control) has a timeout — scenes with a lot of pending decoration visual loads at once could exceed it and let the player in before things settle. The Tier1 workshop scene, for example, logs ~1042 pending visual asset loads for its 32 decorations at once.
**Root cause:** the timeout was too tight for decoration-dense scenes like crafting workshops.
**Fix** (`Patches/DecorationVisualSettleTimeoutFix.cs`): raises the timeout from 20s to 60s. This only widens the window the game already waits within — it doesn't reduce how many assets need to load, which is what Sprite Consolidation (below) addresses instead.

## Sun Haven Sprite Consolidation

`mods/SunHavenSpriteConsolidation` — `com.pedrofranca.sunhaven.spriteconsolidation`

### Decoration visuals pop in after the loading screen closes
**Problem:** Sprites for placed decorations (furnaces, crafting tables, anvils, etc.) visibly pop in a few seconds after a scene's loading screen has already closed, worst in decoration-dense scenes.
**Root cause:** Sun Haven ships each decoration's visuals as many separate, tiny Addressables bundles — the anvil alone pulls in 15 bundles for 3 static sprite layers plus 1 animator and its animation clips. Scenes with a lot of decorations end up queuing hundreds to over a thousand pending async loads simultaneously.
**Fix** (`Patches/ConsolidatedSpriteReplacementPatch.cs`, `Patches/ConsolidatedAssetBundleLoader.cs`, `Patches/ConsolidatedSpriteMap.Generated.cs`): `Wish.AssetLoader<T,U>.LoadAsset()` (the base class `MeshGenSpriteLoader` uses) already checks a static in-memory cache before ever calling `assetReference.LoadAssetAsync<T>()`. A Harmony prefix on that method hooks exactly there: if the requested GUID+SubObjectName is one we've consolidated, it injects a `Sprite` from our own classic (non-Addressables) `AssetBundle` — built ourselves via `BuildPipeline.BuildAssetBundles` in Unity batch mode — and returns early, so the game never touches the original Addressables bundle for that asset. Any GUID+SubObjectName not in our mapping falls through to the original method unchanged, so unmapped assets are completely unaffected.

**Current coverage:** the mapping is no longer hand-curated. `tools/discover_sprite_loaders.py` scans all 13,584 of the game's own `items_assets_*`/`otherassets_*` bundle files directly (no game process needed) and finds every `MeshGenSpriteLoader`/`PlaceableSpriteLoader` reference in the shipped game data (both subclass `AssetLoader<Sprite, AssetReferenceSprite>` and are served identically by the Harmony patch below) — 4,372 raw references, deduplicating to 1,579 unique sprites. Each unique sprite is checked against the pipeline's fixed validation (pixels-per-unit = 24, pivot = (0,0), Full Rect mesh); 999 pass and are consolidated into the bundle, 580 are skipped (logged with a reason in `tools/discovered_sprites_skipped.json` — mostly a non-matching pivot). `tools/verify_bundle.py` confirms all 999 field-for-field *and* pixel-for-pixel against the original game bundles: `999 sprites verificadas, 0 falha(s)`. Confirmed working in-game: substitutions fire cleanly (log shows 29 firing in one test session), zero fallback errors, tested across multiple areas of the game, not just one hand-picked scene.

Because the scanner reads the game's own shipped bundles rather than depending on which decorations a developer happened to walk past, coverage is no longer tied to how thoroughly anyone played the game — it's a byte-for-byte read of everything the game *could* place, and it's fully re-runnable (e.g. after a game content update) with zero manual GUID capture.

**Performance note:** this phase's goal was correctness and generality, not a measured loading-time win, and it should be read that way — a specific scene's pop-in improvement depends on how many of *that scene's* decorations happen to be in the consolidated set of 999, not on the total sprite count. Testing so far (the Tier1 workshop scene) showed no perceptible loading-time improvement yet, since only a fraction of the covered sprites are actually placed there. Measuring/improving a specific scene's load time is a separate follow-up, not yet done.

**How to consolidate more decorations (fully automatic — no in-game GUID capture needed):**
1. Run `python3 tools/discover_sprite_loaders.py` — rescans every game bundle for `MeshGenSpriteLoader`/`PlaceableSpriteLoader` references and regenerates `tools/discovered_sprites.json`. This is the one step to re-run after any game content update; it replaces the old "play the game and capture GUIDs" workflow entirely. It depends on `tools/catalog_parser.py` to resolve each GUID to the physical bundle that actually contains the Sprite (usually different from the bundle the loader component lives in) and to type-check GUIDs found via external script references.
2. Run `python3 tools/extract_sprite_manifest.py` — reads ground-truth rect/pivot/pixels-per-unit/mesh-type straight from the game's own bundles via UnityPy, applies the fixed validation, writes the source PNGs plus `UnityProject/manifest.json` (and `tools/discovered_sprites_used.json` / `tools/discovered_sprites_skipped.json`), and regenerates `mods/SunHavenSpriteConsolidation/Patches/ConsolidatedSpriteMap.Generated.cs`.
3. Build the consolidated bundle with the Unity batchmode command in `docs/superpowers/plans/2026-08-15-asset-consolidation-scaling.md` (runs `UnityProject/Assets/Editor/BuildConsolidatedBundle.cs`, which imports/slices every sprite from the manifest and packs them into one `AssetBundle`).
4. Run `python3 tools/verify_bundle.py` — confirms the built bundle's sprites match the original game's rect/pivot/PPU/meshType field-for-field before testing in-game.
5. Deploy the built bundle and rebuild the mod:
   ```bash
   cp UnityProject/AssetBundleOutput/decorations_consolidated mods/SunHavenSpriteConsolidation/AssetBundles/decorations_consolidated
   cd mods/SunHavenSpriteConsolidation && dotnet build
   ```
   The `dotnet build` command invokes the `CopyToPlugins` MSBuild target, which copies the bundle into the game's deployed plugin folder automatically, making the new decoration consolidation live in-game.

**Historical note:** an earlier phase captured GUIDs by hand, one decoration at a time, by visiting it in-game while `Patches/AssetReferenceGuidDumpPatch.cs` logged every `MeshGenSpriteLoader`/`AnimatorLoader` `Awake()` to `guid_dump.tsv`, and hand-curating the results into `tools/sprite_targets.json`. That workflow (and `sprite_targets.json`) is no longer how coverage is produced — step 1 above replaces it. The diagnostic patch itself is still in the codebase and still builds into the mod; it's harmless and remains useful for spot-checking what GUID a specific loader resolves to, but it's no longer part of the documented process for adding coverage.

**Known limitation:** only static sprite layers are consolidated (via `MeshGenSpriteLoader`/`PlaceableSpriteLoader`). `AnimatorController`/`AnimationClip` consolidation is out of scope for this mechanism — those still load through the original small bundles. Sprites whose pivot isn't (0,0) are currently skipped rather than consolidated (580 of the 1,579 discovered), since the pipeline's validation is fixed rather than per-sprite-aware.

## Sun Haven Save Tools

`mods/SunHavenSaveTools` — `com.pedrofranca.sunhaven.savetools`

### Loading a save always drops you at home with full stats, regardless of where you saved
**Problem:** Save & exit inside a dungeon, cave, or anywhere away from home — the next load always puts you back at your farmhouse (or region apartment), which is also usable as a free escape from any dangerous situation.
**Root cause:** Two separate bugs stacked on top of each other:
1. `CharacterData.position`/`.sceneID` exist in the save schema but are never written anywhere — nothing captures the player's live position/scene when the game saves.
2. `MainMenuController.PlayGame()` never reads position/scene at all; it always routes to one of a handful of hardcoded "home" spawn points based on which broad region (`CharacterData.map`) you were last in.

Health and mana, by contrast, were already saved and restored correctly (`GameSave.SavePlayerStats`/`LoadPlayerStats`) — the "full mana" impression very likely came from always waking up at home rather than from a missing restore.
**Fix** (`Patches/ExactResumePatch.cs`): `GameSave.SavePlayerStats` now also captures the player's exact position and current scene index into the save data. `ScenePortalManager.StartGame` — the single choke point all of `PlayGame()`'s branches funnel through — is patched to redirect to that saved position/scene instead of the hardcoded default, for any character that's already past the intro. Health/mana are re-applied once more right after the scene loads, as a safety net. Not covered: NPC/monster state around the player isn't restored, because the game doesn't persist that anywhere for any other system either (wild enemies are respawned fresh by a scene-local spawner every time a scene loads) — reproducing it would mean building an entirely new persistence layer, out of scope here.

### No way to have multiple save slots for the same character, and no Continue button
**Problem:** Two related gaps: no supported way to keep an isolated duplicate of a save for testing, and no "Continue" option on the main menu — you have to go through Load Game and pick your save from the list every time.
**Root cause (multiple saves):** the save system already supports multiple files per character name via `characterIndex` (`Name.save`, `Name1.save`, `Name2.save`, ...), but nothing exposes a way to *duplicate* the currently active save into a new slot — that machinery only runs for genuinely new characters.
**Root cause (Continue):** the game has a fully-built backend for a Continue button (`Wish.LastCharacterPlayed` — `ShouldShowContinueButton()`, `GetLastCharacterPlayedIndex()`) that's never wired to any UI, and never even called: `SetLastCharacterPlayedIndex()`, the method that should record "you just played this character," has an empty body. On top of that, `LastCharacterPlayed.LastTimePlayedDetails` (a static property) is never initialized anywhere, so the very first call to `ShouldShowContinueButton()` in any session throws a `NullReferenceException` before it can even check for a save file — the feature couldn't have worked even if something had called the setter.
**Fix:**
- `Patches/SaveSlotCommands.cs` + `Patches/FileTriggerCommandsPatch.cs`: duplicates the current save into the next free `characterIndex` slot, using the game's own `SaveLoadingSystem.WriteCharacterToFile(data, newCharacter: true)`. Exposed as a Quantum Console command (`/duplicatesave`) and as a file-based trigger (drop a file in `BepInEx/plugins/SunHavenSaveTools/commands/`) for reliability — see note below on why file triggers exist.
- `Patches/ContinuePatch.cs`: makes `SetLastCharacterPlayedIndex()` actually record the last-played character on every `PlayGame()` call; patches `ShouldShowContinueButton()`/`GetLastCharacterPlayedIndex()` to lazily initialize `LastTimePlayedDetails` so they stop crashing; and adds a real "Continue" button to the main menu, cloned from the existing "Play" button (same visual style), that jumps straight into the last-played character.

An earlier iteration also added a "Duplicate" button directly on the Load Game screen (`SavePanelDuplicateButtonPatch.cs`); it was removed as unreliable and hasn't been rebuilt. `/duplicatesave` and the file trigger are the supported way to duplicate a save today.

### Why file-trigger commands exist at all
BepInEx plugin GameObjects in this game get destroyed partway through the "start game" scene transition (confirmed by instrumenting `OnDisable`/`OnDestroy`) — so a plugin's own `Update()` loop can't be relied on to still be running once you're actually in-game, which broke an earlier keybind-based approach entirely (no key press was ever seen, at any binding). Harmony patches on the *game's own* long-lived objects (`Player.Update()`, `MainMenuController.HomeMenu()`) don't have this problem, since they're IL-level modifications to methods that keep running regardless of our own plugin's object lifetime. `Patches/FileTriggerCommandsPatch.cs` checks for trigger files from inside `Player.Update()` for exactly this reason.

## Sun Haven House Fixes

`mods/SunHavenHouseFixes` — `com.pedrofranca.sunhaven.housefixes`

### Demolishing a house duplicates the default starter furniture
**Problem:** Remove the starter furniture from a house, demolish it, rebuild elsewhere — the default window/table/bed/candles reappear, for free, every time.
**Root cause:** `WorldController.SetPrePlacedDecorations(int scene)` — the method that seeds a house interior with default furniture — sets a `"Preplaced" + scene` progress flag when it's done, but never *checks* that same flag before running. `HouseDemoKit.DestroyHouse()` calls it again after every demolition, so it always reseeds the furniture regardless of whether that scene already got its set. (The sibling logic for "extra" pre-placed decorations a few lines below does check first — this one method was just missed.)
**Fix** (`Patches/HouseDemolitionDupeFix.cs`): adds the missing check. This method has exactly one caller in the whole game (`HouseDemoKit`), so the patch is narrowly scoped and can't affect anything else.

### Demolishing a building destroys everything inside and resets upgrades
**Problem:** The game explicitly warns "all contents will be lost and [it] will lose all upgrades" before letting you demolish — described as unavoidable, but functionally it means demolition can't be used to relocate a building without losing everything built inside it. This applies to all 9 demolishable building types, not just the player's house — `HouseDemoKit` (despite the name) is the single, generic demolition mechanism the game uses for `PlayerHouse`, `Workshop`, `Coop`, `Barn`, `Warehouse`, `Garden`, `Shed`, `WithergateWorkshop`, and `NelvariWorkshop` alike; it only ever touches the shared `Building` base type. An earlier version of this fix patched `PlayerHouse` specifically, which meant every other building type still hit the original lose-everything behavior — confirmed live (demolishing a Workshop showed the original warning text and would have reset it) and fixed by generalizing all three patches below to the `Building` base type instead.
**Fix** (`Patches/HouseRelocationPatch.cs`): demolition no longer deletes the interior's decorations at all (`HouseDemoKit.DeleteHouseObjects` is now a no-op — this part was always generic, it's a type-agnostic static method). Each building type's own tier/customization data (`HouseData`, `WorkshopData`, etc. — whatever the concrete subclass serializes) is captured at demolition time, keyed by `BuildingName`, and silently injected into the next building of the *same type* placed, using the exact same serialization (`ZeroFormatterSerializer`) the game already uses for its own save data — a `Decoration.SetMeta` Prefix fires for every subclass because each one's own `SetMeta` override explicitly calls `base.SetMeta(...)` as its first line. The demolition warning text is rewritten dynamically per building type (`Building.BuildingName`) via a Harmony `TargetMethods()` patch — necessary because none of the 9 subclasses' `DemolitionText` getters call their base, so no single Harmony target can intercept all of them; confirmed via direct .NET reflection against the game's own `SunHaven.Core.dll` that all 9 getters are distinct, own-class overrides, not shared/inherited. Limitation: the pending-snapshot cache holds one entry per building type — demolishing two buildings of the *same* type before placing either replacement means only the more recently demolished one's data survives (matches the previous, PlayerHouse-only version's identical single-pending-slot assumption, now correctly scoped per type instead of incorrectly shared across all types).

Two more gaps surfaced testing this live: first, `Building.CurrentlyPlacedBuildings` (the slot-number tracker `EnsureNewBuilding` uses, in 7 of the 9 types) is only ever cleared wholesale on world load, never releases one building's number on demolition — so replacing a building in the *same session* (no reload) landed the new instance on a different number, and therefore a different scene index, than the preserved content, which stayed keyed to the old one. Content was correctly preserved but never visible. Fixed by releasing the building's number from that tracker at demolition time. Second, the game's own "can't demolish with an animal/pet inside" safety check (which exists because vanilla demolition really did strand it in an unreachable scene) now blocks unnecessarily, since the scene index is stable and pets/animals — confirmed via `NPCManager`'s per-frame graphics loop — are `DontDestroyOnLoad` and keyed by scene index only for an active/inactive toggle, never destroyed or repositioned. The patch temporarily removes any animal/pet from the demolished building's scene(s) out of `NPCManager`'s tracking dictionaries before the original method's check runs, then restores them immediately after (`DestroyHouse` is fully synchronous, so there's no frame boundary where this is observable) — letting demolition proceed without actually reimplementing or bypassing any of the game's own logic.

## Sun Haven Progress Fixes

`mods/SunHavenProgressFixes` — `com.pedrofranca.sunhaven.progressfixes`

### Snaccoons re-block paths every season
**Problem:** Snaccoon path blockers (farm, beach, quarry, etc.) reappear every time the season changes, even after you've paid to clear them.
**Root cause:** `WorldController.cs` explicitly resets the `BlockFarmSnaccoon` progress flag to `false` on every non-Winter season change, and the same pattern applies to the other ~13 location flags (all following the naming convention `<Location>Snaccoon`). This looks intentional in the code, not a bug in the traditional sense — but it means "solving" a Snaccoon blocker is never permanent.
**Fix** (`Patches/SnaccoonPersistencePatch.cs`): patches `GameSave.SetProgressBoolWorld`/`SetProgressBoolCharacter` to block any write that would set a `*Snaccoon`-suffixed flag back to `false` once it's ever been `true`. Flags belonging to the separate Snaccoon Festival event (`SnaccoonFestival*`, `SnaccoonMail*`, `SnaccoonDLC`) don't match the suffix and are untouched, since that event is meant to repeat yearly.

### Nel'Vari mine keys are consumed every single visit
**Problem:** Wilt (the Nel'Vari mine gatekeeper) always demands an Adamant/Mithril/Sunite key to enter, no matter how many times you've already paid.
**Root cause:** `WiltMinesCutscene.cs` treats every mine visit as a fresh transaction — `DetermineMineSize()` removes the key item from inventory unconditionally on every entry.
**Fix** (`Patches/WiltKeyOncePerTierPatch.cs`): the first time a key tier is spent, it's marked permanently unlocked (own progress flag, doesn't touch the game's save schema). On later visits, the key requirement is skipped for that tier — the mine floor is topped up with a key right before it gets consumed, so the floor-size roll still happens normally but nets zero cost. The dialogue was also rewritten: instead of re-asking "which key will you give me," Wilt now asks "which vein do you want to enter," since re-litigating a payment that's already been made didn't make sense once the tier is free.

## Sun Haven Dev Tools

`mods/SunHavenDevTools` — `com.pedrofranca.sunhaven.devtools`

Not a fix — diagnostic-only. `Patches/MenuHierarchyDump.cs` dumps the live UI hierarchy (names, RectTransform values, sprites, button/text components) of the main menu screens to a text file. Built because adding real UI elements (the Continue button in Save Tools) requires knowing the actual scene layout, which isn't visible in decompiled C# — only Unity Editor or a running instance shows it. Runs automatically whenever the home menu is shown; writes to `BepInEx/plugins/SunHavenDevTools/commands/menu_dump.txt`.

## Known limitations

- Item icon pop-in fix (Loading Fixes) is unconfirmed (see above).
- Building relocation snapshot (House Fixes) holds only one pending entry per building type — demolishing two buildings of the same type before placing either replacement loses the older snapshot.
- Decoration visual pop-in fix (Sprite Consolidation) covers 999 of the 1,579 sprites discovered by scanning the game's own bundles (580 skipped, mostly non-matching pivot), and only static sprites, not animators — no perceptible per-scene loading-time improvement has been measured yet (see above).
- Everything here was tested manually on macOS against one save file; no automated tests.
