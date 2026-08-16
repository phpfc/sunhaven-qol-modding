#!/usr/bin/env python3
"""Verifica que o AssetBundle construido tem, pra cada sprite listada em
tools/sprite_targets.json, o mesmo tamanho/pivot/ppu/meshType do sprite original do jogo.

Uso: python3 tools/verify_bundle.py
Sai com codigo != 0 se qualquer checagem falhar ou se alguma sprite estiver ausente.

Nota: extract_sprite_manifest.py recorta cada textura de origem pro retangulo minimo
necessario (evita estourar o limite de tamanho de textura do dispositivo grafico em tiras
de animacao enormes) -- por isso x/y do rect NAO sao comparados aqui, so mudam de proposito
com o recorte. width/height/pivot/ppu/meshType continuam tendo que bater exatamente, e sao
o que realmente garante que o conteudo de pixel certo foi preservado.
"""
import json
import os
import sys
import UnityPy

from extract_sprite_manifest import synthetic_sprite_name

GAMEDIR = "/Users/pedrofranca/Library/Application Support/Steam/steamapps/common/Sun Haven/Contents/Resources/Data/StreamingAssets/aa/StandaloneOSX"
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
TARGETS_PATH = os.path.join(ROOT, "tools", "discovered_sprites_used.json")
BUNDLE_PATH = os.path.join(ROOT, "UnityProject", "AssetBundleOutput", "decorations_consolidated")


def sprite_fields(tree):
    return {
        "size": (tree["m_Rect"]["width"], tree["m_Rect"]["height"]),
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
    for sprite_ref in targets:
        name = sprite_ref["name"]
        # No bundle construido a sprite foi renomeada por synthetic_sprite_name()
        # (extract_sprite_manifest.py) pra garantir nome unico -- o bundle original do
        # jogo ainda usa o nome curto de sempre.
        asset_name = synthetic_sprite_name(sprite_ref["guid"], name)
        original = load_original(sprite_ref["bundle"], name)
        ours = load_ours(asset_name)
        checked += 1
        if ours is None:
            failures.append(f"{name} ({asset_name}): ausente do bundle construido ({BUNDLE_PATH})")
            continue
        if ours != original:
            failures.append(f"{name} ({asset_name}): original={original} nosso={ours}")

    print(f"{checked} sprites verificadas, {len(failures)} falha(s)")
    for failure in failures:
        print("FALHOU:", failure)

    sys.exit(1 if failures else 0)


if __name__ == "__main__":
    main()
