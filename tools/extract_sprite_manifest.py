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

    infos_by_texture = {}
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

            infos_by_texture.setdefault(info["textureName"], []).append(info)
            guid_map_entries.append((sprite_ref["guid"], sprite_ref["name"], sprite_ref["name"]))

    # Algumas texturas de origem sao tiras de animacao enormes (uma chegou a 5550px de
    # largura) das quais so precisamos de UM frame pequeno -- importar a tira inteira
    # estourava o limite de tamanho de textura do dispositivo grafico (4096px), fazendo o
    # Unity cair num "dummy texture" silencioso em vez do conteudo real. Recortamos cada
    # textura pro retangulo minimo (uniao dos sprites necessarios daquela textura) antes de
    # salvar, e deslocamos os rects de cada sprite pra continuarem batendo com o recorte.
    textures_by_name = {}
    for tex_name, infos in infos_by_texture.items():
        min_x = min(i["rect"]["x"] for i in infos)
        min_y = min(i["rect"]["y"] for i in infos)
        max_x = max(i["rect"]["x"] + i["rect"]["width"] for i in infos)
        max_y = max(i["rect"]["y"] + i["rect"]["height"] for i in infos)

        tex_w = infos[0]["textureWidth"]
        tex_h = infos[0]["textureHeight"]
        # Unity mede y a partir de baixo; PIL mede a partir de cima.
        crop_box = (min_x, tex_h - max_y, max_x, tex_h - min_y)
        cropped = infos[0]["textureImage"].crop(crop_box)

        png_path = os.path.join(SOURCE_TEXTURES_DIR, f"{tex_name}.png")
        cropped.save(png_path)

        sprites = []
        for info in infos:
            rect = info["rect"]
            new_x = rect["x"] - min_x
            new_y = rect["y"] - min_y
            is_single = (
                new_x == 0 and new_y == 0
                and rect["width"] == cropped.width
                and rect["height"] == cropped.height
            )
            sprites.append({
                "name": info["name"],
                "x": new_x,
                "y": new_y,
                "width": rect["width"],
                "height": rect["height"],
                "_single": is_single,
            })

        # single so faz sentido quando a textura recortada contem exatamente 1 sprite --
        # com 2+, o recorte da uniao quase nunca bate exato com nenhum sprite individual.
        single = len(sprites) == 1 and sprites[0].pop("_single")
        for s in sprites:
            s.pop("_single", None)

        textures_by_name[tex_name] = {
            "textureName": tex_name,
            "path": f"Assets/SourceTextures/{tex_name}.png",
            "single": single,
            "sprites": sprites,
        }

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
