# Asset Consolidation Scaling — Spec

## Problem

Sun Haven ships each decoration's visuals as many separate, tiny Unity Addressables bundles (e.g. the anvil alone loads 15 bundles for 3 static sprite layers + 1 animator + its animation clips). Scenes with many decorations (the Tier1 workshop has ~32) end up with hundreds to over a thousand pending async asset loads at once, which is the root cause of the "sprites pop in after the loading screen closes" bug (previously mitigated, not fixed, by `DecorationVisualSettleTimeoutFix.cs` raising the wait timeout from 20s to 60s).

## Validated solution (anvil proof of concept)

Confirmed working end-to-end in-game:

1. `Wish.AssetLoader<T,U>.LoadAsset()` (base class of `MeshGenSpriteLoader`) checks a static in-memory cache keyed by `AssetGUID:SubObjectName` **before** calling `assetReference.LoadAssetAsync<T>()`. We Harmony-prefix this method: if the requested GUID+SubObject is one we've consolidated, we inject our own pre-loaded `Sprite` directly (via reflection into the protected `loadedAsset` field and `SetAsset()` method) and return `false`, skipping the Addressables call entirely. Anything not in our mapping falls through to the original method unchanged — zero risk to unmapped assets.
2. Our own sprite comes from a **classic (non-Addressables) Unity AssetBundle** that we build ourselves via `BuildPipeline.BuildAssetBundles` in batch mode (no Unity license/GUI interaction needed beyond the free Personal-tier Editor already installed). We do **not** need to replicate the Addressables catalog or force-match Unity GUIDs — our own bundle's internal asset names are looked up via a mapping table we fully control in C#.
3. GUID+SubObjectName pairs (the lookup keys) are captured live from the running game via `AssetReferenceGuidDumpPatch.cs`, which has been logging every `MeshGenSpriteLoader`/`AnimatorLoader` Awake call all session to `guid_dump.tsv`. This file already contains data for many more decorations than just the anvil (see Task 4+ below) — no further in-game data-gathering is required for this phase.
4. Ground-truth per-sprite import settings (rect, pivot, pixels-per-unit, mesh type) are read directly from the game's own `Sprite` typetree via UnityPy — never guessed. Confirmed identical across every decoration checked so far (anvil x3, elven_furnace, composter_table, elven_crafting_table):
   - **Pixels Per Unit = 24** (Unity's default of 100 is wrong and renders ~4x too small)
   - **Pivot = (0, 0)** normalized, i.e. bottom-left — must be set explicitly for **both** Sprite Import Mode Single (via `TextureImporterSettings.spritePivot`/`spriteAlignment`) and Multiple (via `SpriteMetaData.pivot`); Unity's Single-mode default is (0.5, 0.5) and silently produces a fully-offscreen/invisible generated mesh under this game's custom `Wish.MeshGenerator`, which maps UVs by interpolating the sprite's own vertex bounds against pre-baked scene mesh geometry it assumes is pivot-(0,0)-relative.
   - **Sprite Mesh Type = Full Rect** — Unity's default "Tight" traces a mesh only around non-transparent pixels, which corrupts the same vertex-bounds-to-UV interpolation, worst for sparse-content sprites (confirmed via the anvil's "Floor" chain-and-posts decal, which was fully invisible under Tight).

Root causes for the last two were confirmed by diffing the full `Sprite` typetree (via UnityPy) of our built bundle against the original game bundle field-by-field, not guessed.

## Scope of this phase

Generalize the anvil proof-of-concept's one-off, hand-written script (`Assets/Editor/BuildAnvilBundle.cs`, values hardcoded per sprite) into a reusable, data-driven pipeline, then apply it to three more decorations already fully covered by existing `guid_dump.tsv` data:

- `elven_furnace` (GUID `43b792280f14c1b4f829185d51964f82`, sprite `Elven_Furnace_0`)
- `composter_table` (GUID `c270d8489c7c86c4c97cf72737eb7590`, sprite `Compost_Crafting_Table_17`)
- `elven_crafting_table` (GUID `339c649d93e074d4bb62059d649188b8`, sprite `Elven_Crafting_Table_0`)

Each of these has exactly **one** static sprite layer (`Graphics`) plus one `AnimatorController` (out of scope, see below) — simpler than the anvil's 3-layer case, and a good generalization test.

## Explicitly out of scope

- **AnimatorController / AnimationClip consolidation.** These still load from the original small bundles. Replacing them is a materially harder problem (no straightforward "just re-import" path for a state machine asset) and is not attempted here.
- **The remaining decorations already visible in `guid_dump.tsv`** (`bakers_station`, `new_furnace`, `oven`, `new_CookingPot`, `sushi_table`, `fish_grill`, `seed_maker`, `new_loom`, `new_crafting_table`, `construction_table`, `basic_furniture_table`, `alchemy_table`). Once the pipeline built in this phase is proven on 3 more decorations, repeating it for these is mechanical (same script, new inputs) and deliberately left for a follow-up pass rather than bloating this plan.
- **Any decoration not yet visited in-game this session** (nothing to extract yet — `guid_dump.tsv` only has data for scenes actually loaded).

## Success criteria

- A single Python command, given a list of `(bundle filename, sprite name)` pairs, produces a `manifest.json` plus copies the needed source textures into the Unity project — no manual per-sprite Editor script edits.
- A single Unity batchmode command, given `manifest.json`, produces one consolidated `AssetBundle` with every sprite's import settings (PPU, pivot, mesh type) applied uniformly and correctly, without hand-editing per sprite.
- An automated verification script confirms (before any in-game test) that the built bundle's sprites match the original game's ground-truth rect/pivot/PPU/meshType exactly.
- Harmony's GUID→asset mapping is generated from the same manifest, not hand-maintained.
- All 4 decorations (anvil regenerated + 3 new) render correctly in-game (user-confirmed) with the `[ConsolidatedSpriteReplacement] Substituído` log line firing for every one of their static sprite layers and zero errors.
