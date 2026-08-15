# Asset Consolidation Scaling Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Turn the anvil proof-of-concept's hand-written, one-off Unity import script into a reusable, data-driven pipeline, and use it to consolidate 3 more decorations' static sprites (`elven_furnace`, `composter_table`, `elven_crafting_table`) into the same replacement AssetBundle, eliminating their Addressables async loads.

**Architecture:** A Python extraction step reads ground-truth sprite data (rect/pivot/PPU/mesh type) directly from the game's own bundles via UnityPy, writes a `manifest.json` plus the source PNGs into the Unity project, and generates the Harmony GUID→asset-name mapping as a C# file. A generic Unity Editor script consumes `manifest.json` to import and slice every sprite with the correct settings and build one consolidated `AssetBundle`. A Python verification script confirms the built bundle's sprites match the originals field-by-field before any in-game test.

**Tech Stack:** Python 3 + UnityPy (extraction/verification), Unity 2022.3.62f2 batchmode + `UnityEditor.TextureImporter`/`BuildPipeline.BuildAssetBundles` (build), C#/Harmony (runtime injection, already built in the anvil POC).

**Spec:** `docs/superpowers/specs/2026-08-15-asset-consolidation-scaling.md`

## Global Constraints

- Pixels Per Unit = 24 for every consolidated sprite (confirmed via UnityPy against the original game data for every sprite checked so far).
- Pivot = (0, 0) normalized, set explicitly for both Sprite Import Mode Single and Multiple — Unity's Single-mode default (0.5, 0.5) silently breaks this game's custom mesh generator.
- Sprite Mesh Type = Full Rect for every consolidated sprite — Unity's default "Tight" corrupts this game's custom UV-mapping mesh generator, worst for sparse-content textures.
- The extraction script must assert these three ground-truth values before trusting a new sprite; if a future decoration doesn't match, the script must fail loudly rather than silently building a wrong bundle.
- No behavior change for any GUID+SubObject not in `ConsolidatedSpriteMap.Entries` — the Harmony prefix must fall through to the original Addressables path unchanged.

---

### Task 1: Data-driven extraction script

**Files:**
- Create: `tools/sprite_targets.json`
- Create: `tools/extract_sprite_manifest.py`

**Interfaces:**
- Consumes: nothing (reads directly from the game's `.bundle` files via UnityPy)
- Produces: `UnityProject/Assets/SourceTextures/<TextureName>.png` (one per unique source texture), `UnityProject/manifest.json` (shape consumed by Task 2's `Manifest`/`ManifestTextureEntry`/`ManifestSpriteEntry` classes), `SunHavenQoLFixes/Patches/ConsolidatedSpriteMap.Generated.cs` (defines `SunHavenQoLFixes.Patches.ConsolidatedSpriteMap.Entries`, a `Dictionary<(string guid, string subObject), string>`, consumed by Task 3)

- [ ] **Step 1: Write the input data file**

`tools/sprite_targets.json`:
```json
[
  {
    "decoration": "anvil",
    "sprites": [
      { "bundle": "otherassets_assets_anvil.bundle", "name": "Anvil_0", "guid": "0b7a1f9d774d956439770e5ea89ceb52" },
      { "bundle": "otherassets_assets_anvil_light.bundle", "name": "Anvil_light_10", "guid": "b3cc1594a31b17147a54745bf3545304" },
      { "bundle": "otherassets_assets_anvil_floor.bundle", "name": "Anvil_Floor", "guid": "16b04cfb4c9f24b4ba1a72f9b549a337" }
    ]
  },
  {
    "decoration": "elven_furnace",
    "sprites": [
      { "bundle": "otherassets_assets_elven_furnace.bundle", "name": "Elven_Furnace_0", "guid": "43b792280f14c1b4f829185d51964f82" }
    ]
  },
  {
    "decoration": "composter_table",
    "sprites": [
      { "bundle": "otherassets_assets_compost_crafting_table.bundle", "name": "Compost_Crafting_Table_17", "guid": "c270d8489c7c86c4c97cf72737eb7590" }
    ]
  },
  {
    "decoration": "elven_crafting_table",
    "sprites": [
      { "bundle": "otherassets_assets_elven_crafting_table.bundle", "name": "Elven_Crafting_Table_0", "guid": "339c649d93e074d4bb62059d649188b8" }
    ]
  }
]
```

- [ ] **Step 2: Write the extraction script**

`tools/extract_sprite_manifest.py`:
```python
#!/usr/bin/env python3
"""Extrai sprites do jogo (retangulo, pivot, PPU, mesh type) via UnityPy e monta o
manifest.json + arquivo C# gerado consumidos pelo pipeline de consolidacao de assets.

Uso: python3 tools/extract_sprite_manifest.py

Le tools/sprite_targets.json, escreve:
  - UnityProject/Assets/SourceTextures/<Textura>.png (uma por textura de origem)
  - UnityProject/manifest.json
  - SunHavenQoLFixes/Patches/ConsolidatedSpriteMap.Generated.cs
"""
import json
import os
import UnityPy

GAMEDIR = "/Users/pedrofranca/Library/Application Support/Steam/steamapps/common/Sun Haven/Contents/Resources/Data/StreamingAssets/aa/StandaloneOSX"
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
TARGETS_PATH = os.path.join(ROOT, "tools", "sprite_targets.json")
SOURCE_TEXTURES_DIR = os.path.join(ROOT, "UnityProject", "Assets", "SourceTextures")
MANIFEST_PATH = os.path.join(ROOT, "UnityProject", "manifest.json")
GENERATED_CS_PATH = os.path.join(ROOT, "SunHavenQoLFixes", "Patches", "ConsolidatedSpriteMap.Generated.cs")


def find_sprite_and_texture(bundle_filename, sprite_name):
    env = UnityPy.load(os.path.join(GAMEDIR, bundle_filename))
    sprite_tree = None
    for obj in env.objects:
        if obj.type.name == "Sprite":
            tree = obj.read_typetree()
            if tree["m_Name"] == sprite_name:
                sprite_tree = tree
                break
    if sprite_tree is None:
        raise ValueError(f"Sprite {sprite_name!r} nao encontrada em {bundle_filename}")

    tex_path_id = sprite_tree["m_RD"]["texture"]["m_PathID"]
    texture_data = None
    for obj in env.objects:
        if obj.type.name == "Texture2D" and obj.path_id == tex_path_id:
            texture_data = obj.read()
            break
    if texture_data is None:
        raise ValueError(f"Texture2D da sprite {sprite_name!r} nao encontrada em {bundle_filename}")

    mesh_type_tight = bool((sprite_tree["m_RD"]["settingsRaw"] >> 6) & 1)
    return {
        "name": sprite_name,
        "rect": sprite_tree["m_Rect"],
        "pivot": sprite_tree["m_Pivot"],
        "ppu": sprite_tree["m_PixelsToUnits"],
        "meshTypeTight": mesh_type_tight,
        "textureName": texture_data.m_Name,
        "textureWidth": texture_data.m_Width,
        "textureHeight": texture_data.m_Height,
        "textureImage": texture_data.image,
    }


def main():
    with open(TARGETS_PATH) as f:
        targets = json.load(f)

    os.makedirs(SOURCE_TEXTURES_DIR, exist_ok=True)

    textures_by_name = {}
    guid_map_entries = []

    for decoration in targets:
        for sprite_ref in decoration["sprites"]:
            info = find_sprite_and_texture(sprite_ref["bundle"], sprite_ref["name"])

            assert info["ppu"] == 24.0, (
                f"PPU inesperado ({info['ppu']}) pra {sprite_ref['name']} -- "
                "pipeline assume 24 fixo (ver Global Constraints do plano), revisar antes de continuar"
            )
            assert info["pivot"]["x"] == 0.0 and info["pivot"]["y"] == 0.0, (
                f"Pivot inesperado ({info['pivot']}) pra {sprite_ref['name']} -- pipeline assume (0,0) fixo"
            )
            assert not info["meshTypeTight"], (
                f"Sprite original {sprite_ref['name']} usa Tight mesh -- pipeline assume Full Rect fixo, revisar"
            )

            tex_name = info["textureName"]
            if tex_name not in textures_by_name:
                png_path = os.path.join(SOURCE_TEXTURES_DIR, f"{tex_name}.png")
                info["textureImage"].save(png_path)
                rect = info["rect"]
                is_single = (
                    rect["x"] == 0 and rect["y"] == 0
                    and rect["width"] == info["textureWidth"]
                    and rect["height"] == info["textureHeight"]
                )
                textures_by_name[tex_name] = {
                    "textureName": tex_name,
                    "path": f"Assets/SourceTextures/{tex_name}.png",
                    "single": is_single,
                    "sprites": [],
                }
            textures_by_name[tex_name]["sprites"].append({
                "name": info["name"],
                "x": info["rect"]["x"],
                "y": info["rect"]["y"],
                "width": info["rect"]["width"],
                "height": info["rect"]["height"],
            })

            guid_map_entries.append((sprite_ref["guid"], sprite_ref["name"], sprite_ref["name"]))

    manifest = {"textures": list(textures_by_name.values())}
    with open(MANIFEST_PATH, "w") as f:
        json.dump(manifest, f, indent=2)
    total_sprites = sum(len(t["sprites"]) for t in manifest["textures"])
    print(f"manifest.json escrito com {len(manifest['textures'])} texturas, {total_sprites} sprites")

    cs_lines = [
        "// GERADO AUTOMATICAMENTE por tools/extract_sprite_manifest.py -- nao edite a mao.",
        "// Rode o script novamente depois de adicionar entradas em tools/sprite_targets.json.",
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


if __name__ == "__main__":
    main()
```

- [ ] **Step 3: Run it and check the output**

Run: `python3 tools/extract_sprite_manifest.py`
Expected: prints `manifest.json escrito com 6 texturas, 6 sprites` and `... escrito com 6 entradas`, no `AssertionError`. Then inspect `UnityProject/manifest.json` — it must contain exactly these 6 texture entries: `Anvil` (single=false), `Anvil_light` (single=false), `Anvil_Floor` (single=true), `Elven_Furnace` (single=false), `Compost_Crafting_Table` (single=false), `Elven_Crafting_Table` (single=false). Confirm `UnityProject/Assets/SourceTextures/` has 6 new PNGs and `SunHavenQoLFixes/Patches/ConsolidatedSpriteMap.Generated.cs` has 6 dictionary entries with the exact GUIDs from `sprite_targets.json`.

- [ ] **Step 4: Commit**

```bash
git add tools/sprite_targets.json tools/extract_sprite_manifest.py UnityProject/manifest.json UnityProject/Assets/SourceTextures SunHavenQoLFixes/Patches/ConsolidatedSpriteMap.Generated.cs
git commit -m "feat: data-driven sprite extraction pipeline"
```

---

### Task 2: Generic Unity build script + verification test

**Files:**
- Create: `tools/verify_bundle.py`
- Create: `UnityProject/Assets/Editor/BuildConsolidatedBundle.cs`
- Delete: `UnityProject/Assets/Editor/BuildAnvilBundle.cs` (superseded by the generic, manifest-driven script)

**Interfaces:**
- Consumes: `UnityProject/manifest.json` (from Task 1), `tools/sprite_targets.json` (from Task 1)
- Produces: `UnityProject/AssetBundleOutput/decorations_consolidated` (consumed by Task 3's deployment step)

- [ ] **Step 1: Write the verification script (the test) first**

`tools/verify_bundle.py`:
```python
#!/usr/bin/env python3
"""Verifica que o AssetBundle construido tem, pra cada sprite listada em
tools/sprite_targets.json, o mesmo rect/pivot/ppu/meshType do sprite original do jogo.

Uso: python3 tools/verify_bundle.py
Sai com codigo != 0 se qualquer checagem falhar ou se alguma sprite estiver ausente.
"""
import json
import os
import sys
import UnityPy

GAMEDIR = "/Users/pedrofranca/Library/Application Support/Steam/steamapps/common/Sun Haven/Contents/Resources/Data/StreamingAssets/aa/StandaloneOSX"
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
TARGETS_PATH = os.path.join(ROOT, "tools", "sprite_targets.json")
BUNDLE_PATH = os.path.join(ROOT, "UnityProject", "AssetBundleOutput", "decorations_consolidated")


def sprite_fields(tree):
    return {
        "rect": (tree["m_Rect"]["x"], tree["m_Rect"]["y"], tree["m_Rect"]["width"], tree["m_Rect"]["height"]),
        "pivot": (tree["m_Pivot"]["x"], tree["m_Pivot"]["y"]),
        "ppu": tree["m_PixelsToUnits"],
        "meshTypeTight": bool((tree["m_RD"]["settingsRaw"] >> 6) & 1),
    }


def load_original(bundle_filename, sprite_name):
    env = UnityPy.load(os.path.join(GAMEDIR, bundle_filename))
    for obj in env.objects:
        if obj.type.name == "Sprite":
            tree = obj.read_typetree()
            if tree["m_Name"] == sprite_name:
                return sprite_fields(tree)
    raise ValueError(f"{sprite_name} nao encontrada em {bundle_filename}")


def load_ours(sprite_name):
    if not os.path.exists(BUNDLE_PATH):
        return None
    env = UnityPy.load(BUNDLE_PATH)
    for obj in env.objects:
        if obj.type.name == "Sprite":
            tree = obj.read_typetree()
            if tree["m_Name"] == sprite_name:
                return sprite_fields(tree)
    return None


def main():
    with open(TARGETS_PATH) as f:
        targets = json.load(f)

    failures = []
    checked = 0
    for decoration in targets:
        for sprite_ref in decoration["sprites"]:
            name = sprite_ref["name"]
            original = load_original(sprite_ref["bundle"], name)
            ours = load_ours(name)
            checked += 1
            if ours is None:
                failures.append(f"{name}: ausente do bundle construido ({BUNDLE_PATH})")
                continue
            if ours != original:
                failures.append(f"{name}: original={original} nosso={ours}")

    print(f"{checked} sprites verificadas, {len(failures)} falha(s)")
    for failure in failures:
        print("FALHOU:", failure)

    sys.exit(1 if failures else 0)


if __name__ == "__main__":
    main()
```

- [ ] **Step 2: Run it to verify it fails**

Run: `rm -rf UnityProject/AssetBundleOutput && python3 tools/verify_bundle.py`
Expected: exits non-zero, prints `6 falha(s)`, every line `FALHOU: <nome>: ausente do bundle construido`.

- [ ] **Step 3: Write the generic Unity build script**

`UnityProject/Assets/Editor/BuildConsolidatedBundle.cs`:
```csharp
using System;
using System.IO;
using UnityEditor;
using UnityEngine;

[Serializable]
public class ManifestSpriteEntry
{
	public string name;
	public float x;
	public float y;
	public float width;
	public float height;
}

[Serializable]
public class ManifestTextureEntry
{
	public string textureName;
	public string path;
	public bool single;
	public ManifestSpriteEntry[] sprites;
}

[Serializable]
public class Manifest
{
	public ManifestTextureEntry[] textures;
}

// Le manifest.json (gerado por tools/extract_sprite_manifest.py) e importa/fatia/builda
// TODAS as sprites consolidadas numa unica passada -- generaliza o que
// BuildAnvilBundle.cs fazia manualmente, sprite por sprite, so pra anvil.
public static class BuildConsolidatedBundle
{
	// Confirmado via UnityPy contra os dados originais do jogo, igual em toda decoracao
	// checada ate agora (ver Global Constraints do plano). extract_sprite_manifest.py
	// garante essa premissa com assert antes de qualquer sprite chegar aqui.
	private const float PixelsPerUnit = 24f;

	public static void Run()
	{
		string manifestPath = Path.Combine(Application.dataPath, "..", "manifest.json");
		Manifest manifest = JsonUtility.FromJson<Manifest>(File.ReadAllText(manifestPath));

		foreach (ManifestTextureEntry texture in manifest.textures)
		{
			ImportTexture(texture);
		}

		string outDir = Path.Combine(Application.dataPath, "..", "AssetBundleOutput");
		Directory.CreateDirectory(outDir);

		AssetBundleManifest result = BuildPipeline.BuildAssetBundles(outDir, BuildAssetBundleOptions.None, BuildTarget.StandaloneOSX);
		if (result == null)
		{
			Debug.LogError("BuildConsolidatedBundle: BuildAssetBundles retornou null -- build falhou.");
			return;
		}

		Debug.Log("BuildConsolidatedBundle: build concluido em " + outDir);
	}

	private static void ImportTexture(ManifestTextureEntry texture)
	{
		TextureImporter importer = (TextureImporter)AssetImporter.GetAtPath(texture.path);
		if (importer == null)
		{
			Debug.LogError("BuildConsolidatedBundle: nao achei o importer pra " + texture.path);
			return;
		}

		importer.textureType = TextureImporterType.Sprite;
		importer.spriteImportMode = texture.single ? SpriteImportMode.Single : SpriteImportMode.Multiple;
		importer.filterMode = FilterMode.Point;
		importer.textureCompression = TextureImporterCompression.Uncompressed;
		importer.mipmapEnabled = false;
		importer.spritePixelsPerUnit = PixelsPerUnit;

		// Full Rect + pivot (0,0) explicito pros dois modos -- ver Global Constraints.
		TextureImporterSettings settings = new TextureImporterSettings();
		importer.ReadTextureSettings(settings);
		settings.spriteMeshType = SpriteMeshType.FullRect;
		settings.spriteAlignment = (int)SpriteAlignment.Custom;
		settings.spritePivot = new Vector2(0f, 0f);
		importer.SetTextureSettings(settings);

		if (!texture.single)
		{
			SpriteMetaData[] metas = new SpriteMetaData[texture.sprites.Length];
			for (int i = 0; i < texture.sprites.Length; i++)
			{
				ManifestSpriteEntry sprite = texture.sprites[i];
				SpriteMetaData meta = default;
				meta.name = sprite.name;
				meta.rect = new Rect(sprite.x, sprite.y, sprite.width, sprite.height);
				meta.pivot = new Vector2(0f, 0f);
				meta.alignment = (int)SpriteAlignment.Custom;
				metas[i] = meta;
			}
			importer.spritesheet = metas;
		}

		importer.assetBundleName = "decorations_consolidated";

		EditorUtility.SetDirty(importer);
		importer.SaveAndReimport();
	}
}
```

- [ ] **Step 4: Delete the superseded one-off script**

```bash
rm "$HOME/Dev/SunHavenModding/UnityProject/Assets/Editor/BuildAnvilBundle.cs"
```

- [ ] **Step 5: Run the Unity build**

Run:
```bash
/Applications/Unity/Hub/Editor/2022.3.62f2/Unity.app/Contents/MacOS/Unity \
  -batchmode -nographics -quit \
  -projectPath "$HOME/Dev/SunHavenModding/UnityProject" \
  -executeMethod BuildConsolidatedBundle.Run \
  -logFile "$HOME/Dev/SunHavenModding/UnityProject_buildbundle.log"
grep "BuildConsolidatedBundle:\|error CS" "$HOME/Dev/SunHavenModding/UnityProject_buildbundle.log"
```
Expected: `BuildConsolidatedBundle: build concluido em ...`, no `error CS` lines.

- [ ] **Step 6: Run the verification test again to confirm it passes**

Run: `python3 tools/verify_bundle.py`
Expected: exits zero, prints `6 sprites verificadas, 0 falha(s)`.

- [ ] **Step 7: Commit**

```bash
git add tools/verify_bundle.py UnityProject/Assets/Editor/BuildConsolidatedBundle.cs
git rm UnityProject/Assets/Editor/BuildAnvilBundle.cs
git commit -m "feat: generic manifest-driven AssetBundle build script"
```

---

### Task 3: Wire the generated mapping into the mod, deploy

**Files:**
- Modify: `SunHavenQoLFixes/Patches/ConsolidatedAssetBundleLoader.cs`

**Interfaces:**
- Consumes: `SunHavenQoLFixes.Patches.ConsolidatedSpriteMap.Entries` (from Task 1's generated file)
- Produces: `ConsolidatedAssetBundleLoader.TryGetSprite(string guid, string subObject)` (unchanged signature, already consumed by `ConsolidatedSpriteReplacementPatch.cs` — no changes needed there)

- [ ] **Step 1: Remove the hand-maintained dictionary, reference the generated one**

In `SunHavenQoLFixes/Patches/ConsolidatedAssetBundleLoader.cs`, delete the `SpriteAssetNames` field declaration (the hardcoded `Dictionary<(string guid, string subObject), string>` with the 3 anvil entries), and change the lookup in `TryGetSprite` from `SpriteAssetNames.TryGetValue(key, out string assetName)` to `ConsolidatedSpriteMap.Entries.TryGetValue(key, out string assetName)`.

- [ ] **Step 2: Compile**

Run: `cd "$HOME/Dev/SunHavenModding/SunHavenQoLFixes" && dotnet build`
Expected: `Compilação com êxito`, `0 Erro(s)`.

- [ ] **Step 3: Deploy the new bundle**

```bash
cp "$HOME/Dev/SunHavenModding/UnityProject/AssetBundleOutput/decorations_consolidated" "$HOME/Dev/SunHavenModding/SunHavenQoLFixes/AssetBundles/decorations_consolidated"
cd "$HOME/Dev/SunHavenModding/SunHavenQoLFixes" && dotnet build
ls -la "/Users/pedrofranca/Library/Application Support/Steam/steamapps/common/Sun Haven/BepInEx/plugins/SunHavenQoLFixes/AssetBundles/"
```
Expected: `decorations_consolidated` present in the deployed plugin folder, updated timestamp.

- [ ] **Step 4: Commit**

```bash
git add SunHavenQoLFixes/Patches/ConsolidatedAssetBundleLoader.cs
git commit -m "refactor: consume generated GUID map instead of hardcoded dictionary"
```

---

### Task 4: In-game verification (manual, user-run)

**Files:** none (verification only)

- [ ] **Step 1: Restart the game and visit the Tier1 workshop scene** (where the anvil, elven furnace, composter, and elven crafting table are all placed)

- [ ] **Step 2: Check the BepInEx log for clean substitution**

Run:
```bash
LOG="/Users/pedrofranca/Library/Application Support/Steam/steamapps/common/Sun Haven/BepInEx/LogOutput.log"
grep -n "\[ConsolidatedSpriteReplacement\]\|\[ConsolidatedAssetBundleLoader\]" "$LOG" | tail -20
```
Expected: one `Bundle consolidado carregado com sucesso (6 sprites: ...)` line, and one `Substituído` line per sprite for each of the 4 decorations visited (`Anvil_0`, `Anvil_light_10`, `Anvil_Floor`, `Elven_Furnace_0`, `Compost_Crafting_Table_17`, `Elven_Crafting_Table_0`), no `[ConsolidatedSpriteReplacement] Erro` lines.

- [ ] **Step 3: Visual confirmation**

Confirm the anvil still renders correctly (regression check against the already-fixed appearance), and that the elven furnace, composter table, and elven crafting table all render with no missing/misplaced/invisible parts.

- [ ] **Step 4: If anything looks wrong**

Stop. Do not attempt a blind fix. Re-enter `superpowers:systematic-debugging` Phase 1: screenshot the issue, identify exactly which decoration/layer is affected, and diff that specific sprite's full typetree (original vs ours) via UnityPy the same way Task work above did for the anvil's pivot bug — this has caught every real bug in this pipeline so far and should catch the next one too.

---

### Task 5: Cleanup and documentation

**Files:**
- Modify: `README.md`
- Delete: `UnityProject_create.log`, `UnityProject_packages.log`, `UnityProject_buildbundle*.log` (stray build logs left in the repo root from manual iteration)

- [ ] **Step 1: Remove stray log files**

```bash
cd "$HOME/Dev/SunHavenModding"
rm -f UnityProject_create.log UnityProject_packages.log UnityProject_buildbundle*.log
```

- [ ] **Step 2: Update README.md**

Add a section describing the asset-consolidation mechanism (what problem it solves, which decorations are covered so far, how to add more by editing `tools/sprite_targets.json` and re-running the two scripts), matching the doc style of the existing QoL-fixes sections.

- [ ] **Step 3: Commit**

```bash
git add README.md
git commit -m "docs: document the asset consolidation pipeline"
```
