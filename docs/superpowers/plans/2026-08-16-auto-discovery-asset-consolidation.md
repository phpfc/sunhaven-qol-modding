# Automatic Asset Discovery for Consolidation Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Replace the hand-curated `tools/sprite_targets.json` (27 sprites, captured by playing the game) with an automatic scanner that reads every `MeshGenSpriteLoader` reference directly out of the game's own shipped bundle files, then run the existing consolidation pipeline at that real scale, hardening it to survive edge cases a 27-sprite sample never exercised.

**Architecture:** A new discovery script (`tools/discover_sprite_loaders.py`) opens every `items_assets_*.bundle` and `otherassets_*.bundle`, uses `UnityPy.read_typetree()` to find `MonoBehaviour` objects matching `MeshGenSpriteLoader`'s serialized signature (confirmed by resolving each one's `m_Script` pointer to its `MonoScript.m_ClassName`, not just by field-name signature — `AnimatorLoader` shares the same 3 fields), and writes a flat JSON list of `{decoration, bundle, name, guid}`. `tools/extract_sprite_manifest.py` is changed to consume this list instead of the old hand-picked one, and to *skip and log* any sprite that fails the pivot/PPU/mesh-type checks instead of aborting the whole run — at ~1,800+ sprites, hard failures are certain, not hypothetical (3 are already known: `Barn`, `Heavystone2x2`, `Player_farm_rocks_1_0`, all non-`(0,0)` pivot). `UnityProject/Assets/Editor/BuildConsolidatedBundle.cs` needs no change — it already consumes `manifest.json` generically regardless of scale.

**Tech Stack:** Python 3 + UnityPy (discovery, extraction, verification — same as the prior phase), Unity 2022.3.62f2 batchmode (build — unchanged script), C#/Harmony (runtime injection — unchanged).

**Spec:** `docs/superpowers/specs/2026-08-16-auto-discovery-asset-consolidation.md`

## Global Constraints

- Pixels Per Unit = 24, Pivot = (0, 0) normalized, Sprite Mesh Type = Full Rect — sprites that don't match are skipped and logged, never silently included, and never abort the whole batch.
- Only `MeshGenSpriteLoader` (`Wish` namespace) components are in scope. `AnimatorLoader` shares the exact same 3-field serialized signature (`assetReference`, `loadAssetOnStart`, `loadOnEnableAndDisable`) — the discovery script MUST resolve each component's `m_Script` PPtr to a `MonoScript` and check `m_ClassName == "MeshGenSpriteLoader"` before accepting it; signature matching alone is not sufficient.
- Unity sprite names built by this pipeline must be **globally unique across the entire consolidated bundle**, not just unique within one source texture — at 27 sprites every name happened to be unique by coincidence; at ~1,800 sprites two different decorations having a sprite named e.g. `"Idle_0"` is a real risk, and a silent name collision in `AssetBundle.LoadAllAssets<Sprite>()` would make one decoration silently serve another's sprite. Sprite names are synthesized as `{guid}_{sanitized subobject name}` — guaranteed unique because `(guid, subObjectName)` is already the pipeline's own identity key.
- No behavior change for any GUID+SubObject not produced by this pipeline.

---

### Task 1: Discovery scanner

**Files:**
- Create: `tools/discover_sprite_loaders.py`

**Interfaces:**
- Consumes: nothing (reads directly from the game's `.bundle` files via UnityPy)
- Produces: `tools/discovered_sprites.json` — a JSON array of `{"decoration": str, "bundle": str, "name": str, "guid": str}`, one per discovered `MeshGenSpriteLoader`. Consumed by Task 2.

- [ ] **Step 1: Write the discovery script**

`tools/discover_sprite_loaders.py`:
```python
#!/usr/bin/env python3
"""Descobre todo MeshGenSpriteLoader do jogo direto dos bundles shipados, sem
precisar rodar o jogo -- le o AssetGUID/SubObjectName de cada um via
UnityPy.read_typetree() (TypeTree sobreviveu ao build de release, confirmado
em tools/catalog_investigation_report.md).

Uso: python3 tools/discover_sprite_loaders.py
Escreve tools/discovered_sprites.json.
"""
import json
import os
import UnityPy

GAMEDIR = "/Users/pedrofranca/Library/Application Support/Steam/steamapps/common/Sun Haven/Contents/Resources/Data/StreamingAssets/aa/StandaloneOSX"
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUTPUT_PATH = os.path.join(ROOT, "tools", "discovered_sprites.json")

LOADER_SIGNATURE = {"assetReference", "loadAssetOnStart", "loadOnEnableAndDisable"}
TARGET_CLASS = "MeshGenSpriteLoader"


def find_item_name(env):
    """Acha o nome legivel do item (ItemData), se o bundle tiver um -- so pra
    contexto/depuracao, nao afeta a logica de descoberta."""
    for obj in env.objects:
        if obj.type.name != "MonoBehaviour":
            continue
        try:
            tree = obj.read_typetree()
        except Exception:
            continue
        if "keyDisplayName" in tree and "id" in tree:
            return tree.get("name") or tree.get("keyDisplayName")
    return None


def scan_bundle(path, filename):
    results = []
    try:
        env = UnityPy.load(path)
    except Exception as e:
        return results, str(e)

    scripts_by_pathid = {}
    for obj in env.objects:
        if obj.type.name == "MonoScript":
            scripts_by_pathid[obj.path_id] = obj

    item_name = find_item_name(env)

    for obj in env.objects:
        if obj.type.name != "MonoBehaviour":
            continue
        try:
            tree = obj.read_typetree()
        except Exception:
            continue
        if not LOADER_SIGNATURE <= set(tree.keys()):
            continue

        script_ptr = tree.get("m_Script") or {}
        if script_ptr.get("m_FileID", -1) != 0:
            continue  # script fora do bundle, nao da pra resolver a classe aqui
        script_obj = scripts_by_pathid.get(script_ptr.get("m_PathID"))
        if script_obj is None:
            continue
        try:
            script_tree = script_obj.read_typetree()
        except Exception:
            continue
        if script_tree.get("m_ClassName") != TARGET_CLASS:
            continue

        ref = tree.get("assetReference") or {}
        guid = ref.get("m_AssetGUID", "")
        sub_object = ref.get("m_SubObjectName", "")
        if not guid or not sub_object:
            continue

        results.append({
            "decoration": item_name or filename.replace(".bundle", ""),
            "bundle": filename,
            "name": sub_object,
            "guid": guid,
        })
    return results, None


def main():
    targets = sorted(
        f for f in os.listdir(GAMEDIR)
        if (f.startswith("items_assets_") or f.startswith("otherassets_")) and f.endswith(".bundle")
    )
    print(f"escaneando {len(targets)} bundles (items_assets_* + otherassets_*)...")

    all_results = []
    errors = []
    for i, fn in enumerate(targets):
        results, err = scan_bundle(os.path.join(GAMEDIR, fn), fn)
        all_results.extend(results)
        if err:
            errors.append((fn, err))
        if i % 2000 == 0 and i > 0:
            print(f"  {i}/{len(targets)}, achados ate agora={len(all_results)}")

    print(f"TOTAL: {len(all_results)} loaders MeshGenSpriteLoader em {len(targets)} bundles, {len(errors)} erro(s) de leitura")
    if errors:
        print("bundles com erro de leitura (ignorados, nao interrompem o scan):")
        for fn, err in errors[:20]:
            print(f"  {fn}: {err}")

    with open(OUTPUT_PATH, "w") as f:
        json.dump(all_results, f, indent=2)
    print(f"{OUTPUT_PATH} escrito com {len(all_results)} entradas")


if __name__ == "__main__":
    main()
```

- [ ] **Step 2: Run it**

Run: `python3 tools/discover_sprite_loaders.py`
Expected: completes without raising, prints a total in the thousands (the investigation found 1,826 pairs scanning `items_assets_*` alone; adding `otherassets_*` will find more), writes `tools/discovered_sprites.json`.

- [ ] **Step 3: Verify it's a superset of the known-good hand-captured data**

Run:
```bash
python3 -c "
import json
discovered = {(d['guid'], d['name']) for d in json.load(open('tools/discovered_sprites.json'))}
known = []
for dec in json.load(open('tools/sprite_targets.json')):
    for s in dec['sprites']:
        known.append((s['guid'], s['name']))
missing = [k for k in known if k not in discovered]
print(f'{len(known)} conhecidos, {len(missing)} ausentes do scan automatico')
for m in missing:
    print(' faltando:', m)
"
```
Expected: `0 ausentes do scan automatico`. If any are missing, that is a real gap in the scanner's coverage (wrong bundle prefix filter, a script-resolution edge case, etc.) — investigate and fix before moving on; do not proceed with a scanner that misses known-good data.

- [ ] **Step 4: Commit**

```bash
git add tools/discover_sprite_loaders.py tools/discovered_sprites.json
git commit -m "feat: scan game bundles directly for every MeshGenSpriteLoader reference"
```

---

### Task 2: Resilient extraction + unique naming

**Files:**
- Modify: `tools/extract_sprite_manifest.py`
- Modify: `tools/verify_bundle.py`

**Interfaces:**
- Consumes: `tools/discovered_sprites.json` (from Task 1)
- Produces: `UnityProject/manifest.json` (unchanged shape, consumed by `BuildConsolidatedBundle.cs` — no changes needed there), `SunHavenQoLFixes/Patches/ConsolidatedSpriteMap.Generated.cs` (unchanged shape), `tools/discovered_sprites_skipped.json` (new — entries that failed validation and why), `tools/discovered_sprites_used.json` (new — the filtered subset that made it into the manifest, consumed by the updated `tools/verify_bundle.py`)

- [ ] **Step 1: Rewrite `extract_sprite_manifest.py`'s `main()` to read the new input and skip failures instead of asserting**

Replace the existing `main()` function (keep `find_sprite_and_texture()` unchanged) with:

```python
def synthetic_sprite_name(guid, sub_object):
    """Unico por construcao: (guid, sub_object) ja e a chave de identidade do
    pipeline inteiro. Nao usar o sub_object original sozinho como nome da
    sprite no Unity -- em ~1800 sprites duas decoracoes diferentes podem ter
    uma sprite com o mesmo nome curto (ex.: duas com frame "Idle_0"), e
    AssetBundle.LoadAllAssets<Sprite>() indexa por nome: uma sobrescreveria a
    outra silenciosamente."""
    safe = "".join(c if c.isalnum() else "_" for c in sub_object) or "sprite"
    return f"{guid}_{safe}"


def main():
    with open(TARGETS_PATH) as f:
        targets = json.load(f)

    infos_by_texture = {}
    guid_map_entries = []
    skipped = []
    used = []
    seen_keys = set()

    for sprite_ref in targets:
        key = (sprite_ref["guid"], sprite_ref["name"])
        if key in seen_keys:
            continue  # mesma (guid, subobject) descoberta em mais de um bundle -- so processa uma vez
        seen_keys.add(key)

        try:
            info = find_sprite_and_texture(sprite_ref["bundle"], sprite_ref["name"])
        except Exception as e:
            skipped.append({**sprite_ref, "reason": f"erro ao ler do bundle: {e}"})
            continue

        if info["ppu"] != 24.0:
            skipped.append({**sprite_ref, "reason": f"PPU inesperado ({info['ppu']})"})
            continue
        if info["pivot"]["x"] != 0.0 or info["pivot"]["y"] != 0.0:
            skipped.append({**sprite_ref, "reason": f"pivot inesperado ({info['pivot']})"})
            continue
        if info["meshTypeTight"]:
            skipped.append({**sprite_ref, "reason": "usa Tight mesh"})
            continue

        asset_name = synthetic_sprite_name(sprite_ref["guid"], sprite_ref["name"])
        info["asset_name"] = asset_name
        infos_by_texture.setdefault(info["textureName"], []).append(info)
        guid_map_entries.append((sprite_ref["guid"], sprite_ref["name"], asset_name))
        used.append(sprite_ref)

    os.makedirs(SOURCE_TEXTURES_DIR, exist_ok=True)

    textures_by_name = {}
    for tex_name, infos in infos_by_texture.items():
        min_x = min(i["rect"]["x"] for i in infos)
        min_y = min(i["rect"]["y"] for i in infos)
        max_x = max(i["rect"]["x"] + i["rect"]["width"] for i in infos)
        max_y = max(i["rect"]["y"] + i["rect"]["height"] for i in infos)

        tex_w = infos[0]["textureWidth"]
        tex_h = infos[0]["textureHeight"]
        crop_box = (min_x, tex_h - max_y, max_x, tex_h - min_y)
        cropped = infos[0]["textureImage"].crop(crop_box)

        png_path = os.path.join(SOURCE_TEXTURES_DIR, f"{tex_name}.png")
        cropped.save(png_path)

        sprites = []
        for info in infos:
            rect = info["rect"]
            sprites.append({
                "name": info["asset_name"],
                "x": rect["x"] - min_x,
                "y": rect["y"] - min_y,
                "width": rect["width"],
                "height": rect["height"],
            })

        textures_by_name[tex_name] = {
            "textureName": tex_name,
            "path": f"Assets/SourceTextures/{tex_name}.png",
            "single": False,  # sempre Multiple -- ver Global Constraints do plano anterior
            "sprites": sprites,
        }

    manifest = {"textures": list(textures_by_name.values())}
    with open(MANIFEST_PATH, "w") as f:
        json.dump(manifest, f, indent=2)
    total_sprites = sum(len(t["sprites"]) for t in manifest["textures"])
    print(f"manifest.json escrito com {len(manifest['textures'])} texturas, {total_sprites} sprites")

    cs_lines = [
        "// GERADO AUTOMATICAMENTE por tools/extract_sprite_manifest.py -- nao edite a mao.",
        "// Rode tools/discover_sprite_loaders.py de novo depois de um update do jogo.",
        "using System.Collections.Generic;",
        "",
        "namespace SunHavenQoLFixes.Patches;",
        "",
        "internal static class ConsolidatedSpriteMap",
        "{",
        "\tinternal static readonly Dictionary<(string guid, string subObject), string> Entries = new()",
        "\t{",
    ]
    for guid, sub_object, asset_name in guid_map_entries:
        cs_lines.append(f'\t\t[("{guid}", "{sub_object}")] = "{asset_name}",')
    cs_lines.append("\t};")
    cs_lines.append("}")
    cs_lines.append("")

    with open(GENERATED_CS_PATH, "w") as f:
        f.write("\n".join(cs_lines))
    print(f"{GENERATED_CS_PATH} escrito com {len(guid_map_entries)} entradas")

    skipped_path = os.path.join(ROOT, "tools", "discovered_sprites_skipped.json")
    with open(skipped_path, "w") as f:
        json.dump(skipped, f, indent=2)
    used_path = os.path.join(ROOT, "tools", "discovered_sprites_used.json")
    with open(used_path, "w") as f:
        json.dump(used, f, indent=2)
    print(f"{len(used)} sprites processadas, {len(skipped)} puladas (ver {skipped_path})")
```

- [ ] **Step 2: Point `TARGETS_PATH` at the new discovery output**

In `tools/extract_sprite_manifest.py`, change:
```python
TARGETS_PATH = os.path.join(ROOT, "tools", "sprite_targets.json")
```
to:
```python
TARGETS_PATH = os.path.join(ROOT, "tools", "discovered_sprites.json")
```

- [ ] **Step 3: Run it and inspect the skip log**

Run: `python3 tools/extract_sprite_manifest.py`
Expected: prints a used/skipped summary. Read `tools/discovered_sprites_skipped.json` — every entry must have a `reason` that is one of the three known validation failures (or a read error), never a silent/unexplained drop. Spot check that `Barn_0`, `Heavystone2x2`, and `Player_farm_rocks_1_0` appear in the skipped list with a pivot-related reason (these are the three already-known non-`(0,0)`-pivot outliers from the prior phase).

- [ ] **Step 4: Update `verify_bundle.py` to read the filtered "used" list instead of the old hand-picked targets**

In `tools/verify_bundle.py`, change:
```python
TARGETS_PATH = os.path.join(ROOT, "tools", "sprite_targets.json")
```
to:
```python
TARGETS_PATH = os.path.join(ROOT, "tools", "discovered_sprites_used.json")
```
And change `main()`'s iteration from the nested `for decoration in targets: for sprite_ref in decoration["sprites"]:` shape to a flat `for sprite_ref in targets:` (the new file is already a flat list, matching `discovered_sprites.json`'s shape) — keep the rest of the function (the `name`/`original`/`ours`/`failures` logic) unchanged.

- [ ] **Step 5: Commit**

```bash
git add tools/extract_sprite_manifest.py tools/verify_bundle.py tools/discovered_sprites_skipped.json tools/discovered_sprites_used.json
git commit -m "feat: make extraction resilient to per-sprite failures, use unique synthetic sprite names"
```

---

### Task 3: Build and verify at full scale

**Files:** none created — this task runs the existing (unchanged) `UnityProject/Assets/Editor/BuildConsolidatedBundle.cs` against the new, much larger `manifest.json`.

- [ ] **Step 1: Run the Unity build**

```bash
/Applications/Unity/Hub/Editor/2022.3.62f2/Unity.app/Contents/MacOS/Unity \
  -batchmode -nographics -quit \
  -projectPath "$HOME/Dev/SunHavenModding/UnityProject" \
  -executeMethod BuildConsolidatedBundle.Run \
  -logFile "$HOME/Dev/SunHavenModding/UnityProject_full_scale_build.log"
grep -i "BuildConsolidatedBundle:\|error CS\|too large\|nao achei" "$HOME/Dev/SunHavenModding/UnityProject_full_scale_build.log"
```
Expected: `BuildConsolidatedBundle: build concluido em ...`, no `error CS` lines. This will take meaningfully longer than the 27-sprite build (allow several minutes, not the ~20s of the prior phase) since it imports far more textures — this is expected, not a hang, but if it runs past ~15 minutes with no log growth, treat that as a real problem worth investigating rather than waiting indefinitely.

- [ ] **Step 2: Run the verification script**

Run: `python3 tools/verify_bundle.py`
Expected in the ideal case: `N sprites verificadas, 0 falha(s)`. **If there are failures, do not blind-fix them.** Re-enter `superpowers:systematic-debugging` Phase 1: read what specifically differs (the script already prints `original=... nosso=...` per failure), form a single hypothesis, and verify it the same way every real bug in this project so far was root-caused — by diffing the full Sprite typetree of one failing case against the original game data via UnityPy, not by guessing. Every previous scale-up in this project (4→22 decorations, 3→27 sprites) surfaced at least one genuine bug this way; expect the same here rather than being surprised by it.

- [ ] **Step 3: Commit whatever fix was needed (if any), and the resulting generated files**

If Step 2 required a code fix, commit it as its own commit with a message describing the root cause (matching the style of `fix: crop source textures to needed sprite bounds, always use Multiple sprite mode` from the prior phase). Then, regardless:

```bash
git add UnityProject/manifest.json UnityProject/Assets/SourceTextures/ SunHavenQoLFixes/Patches/ConsolidatedSpriteMap.Generated.cs
git commit -m "feat: consolidate every discovered decoration sprite at full scale"
```

---

### Task 4: Deploy and in-game verification (manual, user-run)

**Files:** none — deployment only.

- [ ] **Step 1: Deploy**

```bash
cp "$HOME/Dev/SunHavenModding/UnityProject/AssetBundleOutput/decorations_consolidated" "$HOME/Dev/SunHavenModding/SunHavenQoLFixes/AssetBundles/decorations_consolidated"
cd "$HOME/Dev/SunHavenModding/SunHavenQoLFixes" && dotnet build
ls -la "/Users/pedrofranca/Library/Application Support/Steam/steamapps/common/Sun Haven/BepInEx/plugins/SunHavenQoLFixes/AssetBundles/"
```
Expected: `Compilação com êxito`, `0 Erro(s)`, updated bundle timestamp in the deployed plugin folder.

- [ ] **Step 2: Restart the game and check the log**

Ask the user to restart the game and visit a few different areas (not just the Tier1 workshop this time — the discovered set now spans many more item categories).

Run:
```bash
LOG="/Users/pedrofranca/Library/Application Support/Steam/steamapps/common/Sun Haven/BepInEx/LogOutput.log"
grep -c "\[ConsolidatedSpriteReplacement\] Substituído" "$LOG"
grep "\[ConsolidatedSpriteReplacement\] Erro" "$LOG"
```
Expected: a substitution count meaningfully larger than the prior phase's 6 (proportional to which decorations the user actually encounters), zero `Erro` lines.

- [ ] **Step 3: Visual confirmation**

Ask the user to confirm whatever decorations they encountered render correctly. If anything looks wrong, follow the same non-blind-fixing discipline as Task 3 Step 2 — screenshot, identify the exact decoration/layer, diff against ground truth.

---

### Task 5: Documentation

**Files:**
- Modify: `README.md`

- [ ] **Step 1: Update the asset-consolidation section**

Read the current README section documenting the consolidation pipeline (added in the prior phase). Rewrite the "how to add more decorations" procedure to describe the new automatic workflow:

1. Run `python3 tools/discover_sprite_loaders.py` (re-run after any game content update — this is the one step that replaces "play the game and capture GUIDs").
2. Run `python3 tools/extract_sprite_manifest.py`.
3. Run the Unity batchmode build command (unchanged from before).
4. Run `python3 tools/verify_bundle.py`.
5. Deploy: `cp UnityProject/AssetBundleOutput/decorations_consolidated SunHavenQoLFixes/AssetBundles/decorations_consolidated && cd SunHavenQoLFixes && dotnet build`.

State plainly that this no longer depends on which decorations a developer happened to visit in-game — remove or clearly mark as historical the description of `guid_dump.tsv`/`AssetReferenceGuidDumpPatch.cs` as "the way" GUIDs are found; that diagnostic patch can stay in the codebase (it's harmless and still useful for spot-checking), but it is no longer the documented workflow. Update the "current coverage" figures to reflect the real scale reached by Task 3/4 (whatever `verify_bundle.py`'s final "N sprites verificadas" count was).

- [ ] **Step 2: Commit**

```bash
git add README.md
git commit -m "docs: document the fully-automatic discovery-based consolidation workflow"
```
