#!/usr/bin/env python3
"""Extrai sprites do jogo (retangulo, pivot, PPU, mesh type) via UnityPy e monta o
manifest.json + arquivo C# gerado consumidos pelo pipeline de consolidacao de assets.

Uso: python3 tools/extract_sprite_manifest.py

Le tools/discovered_sprites.json (gerado por tools/discover_sprite_loaders.py), escreve:
  - UnityProject/Assets/SourceTextures/<Textura>.png (uma por textura de origem)
  - UnityProject/manifest.json
  - mods/SunHavenSpriteConsolidation/Patches/ConsolidatedSpriteMap.Generated.cs
  - tools/discovered_sprites_used.json + tools/discovered_sprites_skipped.json
"""
import json
import os
import UnityPy

GAMEDIR = "/Users/pedrofranca/Library/Application Support/Steam/steamapps/common/Sun Haven/Contents/Resources/Data/StreamingAssets/aa/StandaloneOSX"
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
TARGETS_PATH = os.path.join(ROOT, "tools", "discovered_sprites.json")
SOURCE_TEXTURES_DIR = os.path.join(ROOT, "UnityProject", "Assets", "SourceTextures")
MANIFEST_PATH = os.path.join(ROOT, "UnityProject", "manifest.json")
GENERATED_CS_PATH = os.path.join(ROOT, "mods", "SunHavenSpriteConsolidation", "Patches", "ConsolidatedSpriteMap.Generated.cs")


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


def synthetic_sprite_name(guid, sub_object):
    """Unico por construcao: (guid, sub_object) ja e a chave de identidade do
    pipeline inteiro. Nao usar o sub_object original sozinho como nome da
    sprite no Unity -- em ~1800 sprites duas decoracoes diferentes podem ter
    uma sprite com o mesmo nome curto (ex.: duas com frame "Idle_0"), e
    AssetBundle.LoadAllAssets<Sprite>() indexa por nome: uma sobrescreveria a
    outra silenciosamente."""
    safe = "".join(c if c.isalnum() else "_" for c in sub_object) or "sprite"
    return f"{guid}_{safe}"


def sanitize(value):
    return "".join(c if c.isalnum() else "_" for c in value)


def output_texture_names(group_keys):
    """(bundle, textureName) -> nome de arquivo unico pra textura de saida.

    Texture2D.m_Name NAO e unico entre bundles: furniture_directional_couch_side, por
    exemplo, e o nome da textura em tres bundles diferentes, com as mesmas dimensoes e
    tres cores de sofa diferentes. Agrupar so por nome fundia os tres grupos e recortava
    todas as sprites da PRIMEIRA textura vista -- duas das tres variantes iam pro jogo
    com a cor errada (8 sprites, achadas pelo check de pixel de verify_bundle.py).

    Entao o grupo e (bundle, nome) e o nome de saida so ganha sufixo quando ha colisao,
    pra que as ~490 texturas nao afetadas mantenham o PNG que ja esta commitado."""
    keys_by_name = {}
    for key in group_keys:
        keys_by_name.setdefault(key[1], []).append(key)

    names = {}
    for tex_name, keys in keys_by_name.items():
        for bundle, _ in keys:
            if len(keys) == 1:
                names[(bundle, tex_name)] = tex_name
            else:
                # nome do bundle e unico por construcao (e um arquivo num diretorio)
                stem = bundle[:-len(".bundle")] if bundle.endswith(".bundle") else bundle
                names[(bundle, tex_name)] = f"{tex_name}__{sanitize(stem)}"

    if len(set(names.values())) != len(names):
        raise RuntimeError("nome de textura de saida duplicado -- dois grupos fundiriam de novo")
    return names


def previous_sprite_count():
    """Quantas sprites o manifest.json ja commitado cobre (0 se ainda nao existe)."""
    try:
        with open(MANIFEST_PATH) as f:
            return sum(len(t["sprites"]) for t in json.load(f)["textures"])
    except Exception:
        return 0


def prune_stale_textures(keep_names):
    """Apaga PNG (e .meta) de execucoes antigas que nao estao mais no manifest.

    Sem isso, uma textura renomeada/removida continua com assetBundleName gravado no
    .meta e o Unity a inclui no bundle mesmo assim -- reintroduzindo sprites obsoletas
    com os mesmos nomes sinteticos das corretas."""
    removed = 0
    for entry in sorted(os.listdir(SOURCE_TEXTURES_DIR)):
        if not entry.endswith(".png") and not entry.endswith(".png.meta"):
            continue
        base = entry[:-len(".png.meta")] if entry.endswith(".png.meta") else entry[:-len(".png")]
        if base not in keep_names:
            os.remove(os.path.join(SOURCE_TEXTURES_DIR, entry))
            removed += 1
    return removed


def cs_string(value):
    """Escapa uma string vinda do jogo pra dentro de um literal C#.

    Hoje nenhum dos nomes descobertos tem aspas ou barra invertida, mas isso agora e
    dado auto-descoberto do jogo: um update que introduza um nome com aspas quebraria a
    compilacao do arquivo gerado."""
    return (
        value.replace("\\", "\\\\")
        .replace('"', '\\"')
        .replace("\n", "\\n")
        .replace("\r", "\\r")
    )


def main():
    with open(TARGETS_PATH) as f:
        targets = json.load(f)

    # Guarda anti-apagao: uma falha de descoberta (ex.: catalog.json mudou de formato)
    # produzia um discovered_sprites.json vazio, e este script alegremente sobrescrevia
    # manifest.json e ConsolidatedSpriteMap.Generated.cs com nada -- zerando as ~893
    # mapeamentos sem nenhum erro em lugar nenhum da cadeia.
    if not targets:
        raise RuntimeError(
            f"{TARGETS_PATH} esta vazio -- rode tools/discover_sprite_loaders.py de novo. "
            "Recusando sobrescrever manifest.json/ConsolidatedSpriteMap.Generated.cs."
        )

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
        rect = info["rect"]
        if any(float(rect[k]) != int(rect[k]) for k in ("x", "y", "width", "height")):
            # O importer do Unity nao fatia rect fracionario ("rect lies (partially)
            # outside of texture. Will not generate Sprite for this slice") e a sprite
            # sumiria do bundle sem aviso nenhum -- arredondar tambem nao serve, mudaria
            # a geometria em relacao ao jogo. Fica com o carregamento normal do jogo.
            skipped.append({**sprite_ref, "reason": f"rect nao inteiro ({rect})"})
            continue

        asset_name = synthetic_sprite_name(sprite_ref["guid"], sprite_ref["name"])
        info["asset_name"] = asset_name
        # Chave (bundle, nome): o nome da Texture2D vem do jogo e NAO e unico entre
        # bundles -- ver output_texture_names().
        infos_by_texture.setdefault((sprite_ref["bundle"], info["textureName"]), []).append(info)
        guid_map_entries.append((sprite_ref["guid"], sprite_ref["name"], asset_name))
        used.append(sprite_ref)

    previous = previous_sprite_count()
    if len(used) < previous * 0.9 and not os.environ.get("SUNHAVEN_ALLOW_SHRINK"):
        raise RuntimeError(
            f"cobertura despencou: {len(used)} sprites agora vs {previous} no manifest.json atual. "
            "Recusando sobrescrever. Se a queda for esperada (ex.: o jogo removeu decoracoes), "
            "rode de novo com SUNHAVEN_ALLOW_SHRINK=1."
        )

    os.makedirs(SOURCE_TEXTURES_DIR, exist_ok=True)
    texture_names = output_texture_names(infos_by_texture.keys())

    textures_by_name = {}
    for group_key, infos in infos_by_texture.items():
        tex_name = texture_names[group_key]
        min_x = min(i["rect"]["x"] for i in infos)
        min_y = min(i["rect"]["y"] for i in infos)
        max_x = max(i["rect"]["x"] + i["rect"]["width"] for i in infos)
        max_y = max(i["rect"]["y"] + i["rect"]["height"] for i in infos)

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

    removed = prune_stale_textures(set(textures_by_name))
    if removed:
        print(f"{removed} arquivo(s) obsoleto(s) removido(s) de {SOURCE_TEXTURES_DIR}")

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
        "namespace SunHavenSpriteConsolidation.Patches;",
        "",
        "internal static class ConsolidatedSpriteMap",
        "{",
        "\tinternal static readonly Dictionary<(string guid, string subObject), string> Entries = new()",
        "\t{",
    ]
    for guid, sub_object, asset_name in guid_map_entries:
        cs_lines.append(
            f'\t\t[("{cs_string(guid)}", "{cs_string(sub_object)}")] = "{cs_string(asset_name)}",'
        )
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


if __name__ == "__main__":
    main()
