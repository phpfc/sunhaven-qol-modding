#!/usr/bin/env python3
"""Descobre todo MeshGenSpriteLoader do jogo direto dos bundles shipados, sem
precisar rodar o jogo -- le o AssetGUID/SubObjectName de cada um via
UnityPy.read_typetree() (TypeTree sobreviveu ao build de release, confirmado
em tools/catalog_investigation_report.md).

Uso: python3 tools/discover_sprite_loaders.py
Escreve tools/discovered_sprites.json.
"""
from __future__ import annotations

import json
import os
import UnityPy
from catalog_parser import Catalog

GAMEDIR = "/Users/pedrofranca/Library/Application Support/Steam/steamapps/common/Sun Haven/Contents/Resources/Data/StreamingAssets/aa/StandaloneOSX"
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUTPUT_PATH = os.path.join(ROOT, "tools", "discovered_sprites.json")

LOADER_SIGNATURE = {"assetReference", "loadAssetOnStart", "loadOnEnableAndDisable"}
TARGET_CLASS = "MeshGenSpriteLoader"

# Initialize catalog for verifying external sprite references
_catalog_instance = None

def get_catalog():
    """Lazy-load the catalog on first use."""
    global _catalog_instance
    if _catalog_instance is None:
        _catalog_instance = Catalog()
    return _catalog_instance

def is_sprite_reference(guid: str) -> bool:
    """Check if a GUID resolves to a Sprite in the catalog."""
    try:
        cat = get_catalog()
        locations = cat.resolve(guid)
        return any("UnityEngine.Sprite" in loc.resource_type for loc in locations)
    except Exception:
        return False


def resolve_sprite_bundle(guid: str) -> str | None:
    """Acha o bundle que REALMENTE contem a Sprite (guid), via catalogo Addressables.

    O bundle onde um MeshGenSpriteLoader (o componente que referencia a sprite) mora
    -- normalmente items_assets_*.bundle -- quase nunca e o mesmo bundle que contem a
    Sprite referenciada em si (normalmente um otherassets_assets_*.bundle separado,
    carregado como dependencia). Usar o bundle do loader direto (como o scan fazia antes)
    faz find_sprite_and_texture() nao achar a sprite quase sempre. Resolve pelo catalogo,
    que e a fonte de verdade pro mapeamento guid -> bundle (ver catalog_parser.py)."""
    try:
        cat = get_catalog()
        locations = cat.resolve(guid)
    except Exception:
        return None
    bundle_names = set()
    for loc in locations:
        if "UnityEngine.Sprite" in loc.resource_type:
            bundle_names.update(loc.bundle_names)
    if not bundle_names:
        return None
    # Em raros casos o mesmo guid aparece duplicado em bundles diferentes (ex.: variantes
    # sazonais que empacotam o mesmo asset em mais de um grupo) -- o conteudo e identico,
    # entao qualquer um serve; escolhe deterministicamente pra reprodutibilidade.
    return sorted(bundle_names)[0]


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
        file_id = script_ptr.get("m_FileID", -1)

        # If script is internal to bundle, verify the class name
        if file_id == 0:
            script_obj = scripts_by_pathid.get(script_ptr.get("m_PathID"))
            if script_obj is None:
                continue
            try:
                script_tree = script_obj.read_typetree()
            except Exception:
                continue
            if script_tree.get("m_ClassName") != TARGET_CLASS:
                continue
        # If script is external (FileID != 0), verify the referenced asset is a Sprite
        elif file_id != 0:
            ref = tree.get("assetReference") or {}
            guid = ref.get("m_AssetGUID", "")
            # Verify that this GUID resolves to a Sprite in the catalog
            # (this ensures the component is actually referencing sprite assets, not other types)
            if not guid or not is_sprite_reference(guid):
                continue
        else:
            continue  # Unknown FileID

        ref = tree.get("assetReference") or {}
        guid = ref.get("m_AssetGUID", "")
        sub_object = ref.get("m_SubObjectName", "")
        if not guid or not sub_object:
            continue

        # O bundle que contem a Sprite referenciada quase nunca e o bundle atual
        # (filename) -- esse e so onde o MeshGenSpriteLoader mora. Resolve o bundle
        # de verdade pelo catalogo; sem isso, quase toda entrada aponta pro bundle
        # errado e find_sprite_and_texture() (extract_sprite_manifest.py) nao acha
        # a sprite.
        sprite_bundle = resolve_sprite_bundle(guid)
        if sprite_bundle is None:
            continue

        results.append({
            "decoration": item_name or filename.replace(".bundle", ""),
            "bundle": sprite_bundle,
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
