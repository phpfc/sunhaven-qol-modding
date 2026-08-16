# Sun Haven Addressables catalog — reverse-engineering report

**Date:** 2026-08-16
**Game:** Sun Haven, Unity 2022.3.62f2, StandaloneOSX
**Catalog:** `.../Sun Haven/Contents/Resources/Data/StreamingAssets/aa/catalog.json` (34 MB)
**Tooling:** `tools/catalog_parser.py` (this investigation), UnityPy 1.25.3

**Verdict up front:** yes — discovering every decoration's sprite references from
game data alone, without ever running the game, is **feasible and essentially
already done**. All 27 live-captured GUID/SubObjectName pairs were reproduced
from disk with zero manual input, plus ~1800 more that playing never covered.

---

## 1. Binary format of `ContentCatalogData`

All three blobs are base64 in the JSON. Every layout below was confirmed by
**consuming the buffer to the last byte with zero slack** — a wrong field width
or a missing header would desynchronise and overrun. That is the strongest
available structural check, and each parser in `catalog_parser.py` raises
`CatalogFormatError` rather than silently truncating.

### 1.1 `m_KeyDataString` — 3,300,510 bytes decoded

```
[int32 count]                       # 74234
[count x key record]

key record = [uint8 typeTag][payload]
    typeTag 0 (AsciiString)   -> [int32 byteLength][bytes]     (ASCII)
    typeTag 1 (UnicodeString) -> [int32 byteLength][bytes]     (UTF-16LE)
    typeTag 2/3/4 (UInt16/UInt32/Int32) -> raw 2/4/4 bytes, no length prefix
    typeTag 5 (Hash128)       -> raw 16 bytes
```

This matches `SerializationUtilities.ObjectType` from `com.unity.addressables`.

**Evidence:**
- The initial `int32` reads **74234**; reading records from offset 4 yields
  **exactly 74234** records and consumes **exactly 3,300,510 bytes**.
- The important correction to the earlier working hypothesis: the stream does
  **not** start at offset 0 with a type tag. Byte 0 is the start of a 4-byte
  count (`fa 21 01 00` = 74234); the first record's type tag is at offset 4.
  Parsing from 0 fails immediately on a bogus tag of `0xFA`.
- Only tags `0` (73,776 records) and `4` (458 records) occur.
- The known anvil GUID `0b7a1f9d774d956439770e5ea89ceb52` is key index 23132 at
  byte offset 1,837,173, stored as a 32-byte ASCII record, immediately preceded
  by `"Anvil"` (5 bytes) and followed by `"Lucia_wedding_bust"` (18 bytes) —
  matching the byte inspection done before this investigation.

A key's **byte offset**, not its ordinal, is its identity — buckets reference
keys by offset.

### 1.2 `m_BucketDataString` — 1,185,920 bytes decoded

```
[int32 count]                       # 74234
[count x bucket]

bucket = [int32 keyDataOffset][int32 entryCount][entryCount x int32 entryIndex]
```

**Evidence:**
- Consumes **exactly 1,185,920 bytes**, zero slack.
- Bucket count (74234) equals key count exactly — one bucket per key.
- **All 74,234** `keyDataOffset` values land precisely on a key-record start
  boundary (0 misaligned). A wrong bucket layout would scatter these offsets
  into the middle of string payloads.
- Additionally `bucket[i].keyDataOffset == keys[i].offset` for **all i**, so
  buckets are in key order. `catalog_parser.py` verifies this rather than
  assuming it.
- Entry-count histogram is sane: 62,190 buckets with 1 entry, 6,094 with 2, etc.

### 1.3 `m_EntryDataString` — 1,302,060 bytes decoded

```
[int32 count]                       # 46502
[count x 7 x int32]                 # (1302060 - 4) / 46502 == 28 exactly
```

Field order (all little-endian int32):

| # | Field | Range observed | Confirmed by |
|---|-------|----------------|--------------|
| 0 | `internalIdIndex` | 0..22491, **22492 distinct** | `len(m_InternalIds) == 22492` |
| 1 | `providerIndex` | 0..3, **4 distinct** | `len(m_ProviderIds) == 4` |
| 2 | `dependencyKeyIndex` | -1..74233 | index into keys (74234); -1 = none |
| 3 | `depHash` | full int32 range | not an index — a hash, as expected |
| 4 | `dataIndex` | -1..17944118 | `len(m_ExtraDataString) == 17944941` |
| 5 | `primaryKeyIndex` | 0..66841 | index into keys |
| 6 | `resourceTypeIndex` | 0..45, **46 distinct** | `len(m_resourceTypes) == 46` |

The original hypothesised layout turned out to be **correct**, but note it was
confirmed, not assumed: four of the seven columns have a distinct-value count or
max that matches a *known independent array length exactly*, which pins the
column ordering. Column 4 in particular maxes at 17,944,118 against an extra-data
buffer of 17,944,941 bytes — that is a byte offset, not an index, and it could
not be anything else.

### 1.4 Resolution chain

```
key string/int  -> key index (== bucket index)
                -> bucket entry indices
                -> Entry
                -> m_InternalIds[internalIdIndex]      (asset name inside bundle)
                   m_resourceTypes[resourceTypeIndex]  (C# type)
                   m_ProviderIds[providerIndex]
                -> dependencyKeyIndex -> that key's bucket -> those entries'
                   internalIds == the actual .bundle file paths
```

Note the indirection at the end: an asset entry's own `internalId` is a short
dynamic name (`"0"`, `"d"`) because the game builds with Addressables' dynamic
internal-asset naming. The **bundle path** lives on the *dependency* key's
entries. Getting this wrong is the easy silent failure here.

### 1.5 Validation against ground truth

`tools/sprite_targets.json` (27 live-captured GUID -> bundle pairs) resolved
through the parser:

```
VALIDATION: 27 ok / 0 fail of 27
```

Every GUID resolved to `Sprite` + `Texture2D` entries under a sensible address
(`Anvil`, `Elven_Furnace`, `crafting_alchemy`, ...) with the dependency bundle
containing the expected filename. Example:

```
$ python3 tools/catalog_parser.py resolve 0b7a1f9d774d956439770e5ea89ceb52
'Anvil' [UnityEngine.Texture2D] internalId='0' via BundledAssetProvider bundles=['otherassets_assets_anvil.bundle']
'Anvil' [UnityEngine.Sprite]    internalId='0' via BundledAssetProvider bundles=['otherassets_assets_anvil.bundle']
```

### 1.6 Scene resolution — `SunHaven/Scenes/Tier1Workshop0`

This one behaves differently from expectations, and the answer is worth stating
plainly:

- `SunHaven/Scenes/Tier1Workshop0` is **not a key** — it is an *internalId*.
  The key is the bare scene name `Tier1Workshop0`.
- It resolves to a single entry with `resourceType =
  ResourceProviders.SceneInstance`, `providerIndex = 3`, and
  **`dependencyKeyIndex = -1` — no bundle dependency at all.**
- Provider index 3 is the empty-string provider id, i.e. the catalog's
  `m_SceneProviderData` (`ResourceProviders.SceneProvider`), not
  `AssetBundleProvider`.

**Conclusion: Sun Haven's scenes are built into the player, not shipped as
Addressable scene bundles.** There is no `*_scenes_*.bundle` to find — that is
why the naming convention search came up empty. Corroborating evidence:

- All **458** `SceneInstance` entries have `dependencyKeyIndex == -1`.
- The 458 `Int32`-typed keys in KeyData are **scene build indices** (range
  0..457), each mapping 1:1 to one scene entry (e.g. int key `2` ->
  `SunHaven/Scenes/2playerfarm`). Count matches the scene count exactly.
- `Data/` contains no `levelNNN` files but does contain `data.unity3d`, the
  single packed archive holding `globalgamemanagers` + all built-in levels.

So scene contents are reachable only by opening `data.unity3d`, not via the
Addressables catalog. **However — see §2 — this turned out not to matter.**

---

## 2. Where the decoration prefabs actually live

The initial framing assumed the decoration prefabs would be inside whatever
bundle the scene resolves to. That assumption is wrong, and the real answer is
much better for our purposes.

**Decoration prefabs are not in scenes and are not separately addressable.**
They are sub-assets of the *item* bundles:

```
items_assets_<itemID>.bundle
   Wish.ItemData (addressable; primary key = the item id as a string,
                  secondary key = the item's asset GUID)
      .useItem  -> PPtr -> Wish.Placeable MonoBehaviour
                            -> its GameObject == the placeable prefab root
                               -> child GameObjects carry
                                  MeshGenSpriteLoader / AnimatorLoader
```

Confirmations:
- The 383 addressable `UnityEngine.GameObject` entries in the catalog are tools,
  weapons and seasonal scene props (`Mithril_Axe`, `SuniteHoe`,
  `ForestG_SeasonalDecorations_Fall`, ...). No `new_Anvil`. Decoration prefabs
  are genuinely *not* addressable in their own right.
- `items_assets_9352.bundle` contains `ItemData { id: 9352, name: "Anvil (Old)" }`
  whose `useItem` PPtr points at the `Wish.Placeable` on GameObject
  `Anvil_placeable`. This is the legacy anvil, whose `MeshGenerator` holds a
  *direct* sprite PPtr and therefore has no loader component.
- The **current** anvil is item **10689**, in `items_assets_10689.bundle`, whose
  prefab root GameObject is named **`new_Anvil`** — exactly matching the runtime
  `new_Anvil(Clone)` observed in the `[DECORATIONS]` hierarchy. Found purely
  from disk, with no game running.

Crucially, **the sprite bundle is not a catalog dependency of the item bundle.**
`items_assets_10689.bundle` does not list `otherassets_assets_anvil.bundle`
among its dependencies, because `MeshGenSpriteLoader` loads the sprite through a
soft `AssetReference` GUID at runtime. That is precisely why the GUID had to be
recovered from the prefab's serialized fields rather than from the dependency
graph.

---

## 3. Does `read_typetree()` work? — **Yes, fully**

**TypeTree metadata is embedded in these bundles; it was not stripped.** This is
the single most important finding, because it makes everything else easy.

`obj.read_typetree()` on custom `Wish.*` MonoBehaviours returns complete,
correctly-named C# fields. Cross-checked against the decompiled source: the
typetree for `Wish.ItemData` yields exactly
`name, keyDisplayName, description, ..., decorationType, hearts`, matching
`Source/SunHaven.Core/Wish/ItemData.cs` field-for-field and in declaration order.

`AssetLoader<T,U>` subclasses have a uniform, unambiguous serialized signature —
its three public fields, in order:

```
assetReference { m_AssetGUID, m_SubObjectName, m_SubObjectType }
loadAssetOnStart
loadOnEnableAndDisable
```

All **2,974** loader components found across the scan had this exact signature
(2974/2974), so it is a reliable discriminator.

This also enables a very cheap detection pass: the `SerializedFile` **type
table** carries the typetrees, so a bundle can be tested for loader components by
inspecting `serialized_type.node`'s level-1 child names — **without reading a
single object**. That header-only probe runs at ~190 bundles/sec.

### Worked example (no game running, straight from disk)

`items_assets_10689.bundle` -> `ItemData { id: 10689, name: "Anvil" }`,
prefab root `new_Anvil`:

| GameObject | `m_AssetGUID` | `m_SubObjectName` |
|---|---|---|
| `Graphics` | `0b7a1f9d774d956439770e5ea89ceb52` | `Anvil_0` |
| `Graphics_Underglow` | `b3cc1594a31b17147a54745bf3545304` | `Anvil_light_10` |
| `Graphics_Floor` | `16b04cfb4c9f24b4ba1a72f9b549a337` | `Anvil_Floor` |
| `new_Anvil_placeable` | (icon ref) | `icon_anvil` |

These are byte-identical to the three anvil entries in `sprite_targets.json`
that were captured by playing the game.

---

## 4. Full-scale extraction result

A scan of all **9,010** `items_assets_*.bundle` files:

- **40 seconds**, **0 errors**, peak memory modest (one bundle open at a time).
- **1,012** bundles contain `AssetLoader` components; all 1,012 also contain an
  `ItemData`, so every hit is attributable to a named, id'd item.
- **2,974** loader components, **1,075** distinct GUIDs, **1,826** distinct
  `(GUID, SubObjectName)` pairs.

Validation against the 27 hand-captured pairs:

- **24/27** found in the item-bundle scan, **24/24 with exact `SubObjectName`
  match** and the correct owning item name (`Anvil`, `Elven Furnace`,
  `Composter`, `Alchemy Table`, `Baker's Station`, ...).
- The **3 misses** were not failures of the method but of scan *scope*: the
  snaccoon decorations are scene props, not player-placeable items, so they live
  in `otherassets_*` bundles. A targeted 40-bundle scan there found all three
  immediately, with exact `SubObjectName` matches:
  - `f2b5b49f...` -> `otherassets_assets_snaccoon_wheatfield.bundle` -> `snaccoon_wearing_ghost_costume_0`
  - `adda4591...` -> `otherassets_assets_snaccoon_wheatfield.bundle` -> `snaccoon_wearing_ghost_costume_light_0`
  - `f452f0fd...` -> `otherassets_assets_snaccoon_beachbridge.bundle` -> `snaccoon_wearing_beach_shirt_0`

**Net: 27/27 of the live-captured ground truth reproduced from game files alone**,
alongside ~1,800 additional pairs that playing the game never reached.

---

## 5. Verdict and next steps

**Is full auto-discovery feasible? Yes — decisively.** The blocking unknown was
whether TypeTrees survived the release build, and they did. Nothing about the
approach depends on running the game, on a particular save, or on which
decorations a player happens to visit.

Scale comparison: playing the game yielded **27** pairs across **22**
decorations. One 40-second offline scan yielded **1,826** pairs across **1,012**
item bundles — roughly **68x** coverage — and that is before including the
`otherassets_*` scene props.

To build the production auto-discovery pipeline on top of this, the remaining
work is modest and mostly bookkeeping:

1. **Widen the scan to all 21,833 bundles**, not just `items_assets_*`. Based on
   measured throughput this is ~2-3 minutes. Needed to catch scene-prop
   decorations like the snaccoons.
2. **Emit the manifest in `sprite_targets.json` shape.** The scan already
   captures everything required — item id, item name, prefab/GameObject name,
   GUID, SubObjectName. The one field still needing a join is the physical
   **bundle filename** for each GUID, which is exactly what `catalog_parser.py`
   resolves (`Catalog.resolve(guid)` -> `Location.bundle_names`). This step is a
   dictionary join, already proven correct on all 27 targets.
3. **Decide scope/filtering.** 1,826 pairs is far more than the current
   consolidated bundle carries. Filter by `ItemData.decorationType` /
   `category`, or by which sprites actually cause the stutter, rather than
   consolidating everything blindly.
4. **Re-run on game update.** The whole pipeline is derived from shipped files,
   so regenerating after a patch is a single command — this is the real win over
   the play-to-capture approach.

### Caveats worth recording

- `dataIndex` (`m_ExtraDataString`) was **not** decoded. It is unnecessary for
  GUID -> bundle resolution (it carries per-provider extra data such as
  `AssetBundleRequestOptions` — crc, hash, sizes, retry counts). If bundle CRC or
  size metadata is ever needed, that blob is the place to look, and it is
  serialized with the same `SerializationUtilities` JSON-object encoding.
- Scene-embedded decorations placed by level designers (as opposed to
  player-placeable items) live in `data.unity3d` and were not enumerated here.
  The `otherassets_*` prop bundles cover the ones referenced addressably; a
  genuinely exhaustive sweep would also need to open `data.unity3d`.
- The 543 "unresolved script" MonoBehaviours seen per bundle are just PPtrs into
  *other* bundles (mostly TMP/UI). They are irrelevant to loader discovery, since
  every `AssetLoader` MonoScript stub is local to the bundle that uses it.

---

## Appendix: files produced

- `tools/catalog_parser.py` — validated, standalone catalog parser. CLI:
  `resolve <key>`, `bundle <name-substring>`, `stats`. Importable as
  `from catalog_parser import Catalog`. Raises `CatalogFormatError` on any
  layout desync rather than returning wrong data.
- `tools/catalog_investigation_report.md` — this document.

No game files were modified; all inspection was read-only. No existing mod code,
pipeline scripts, or committed files were touched.
