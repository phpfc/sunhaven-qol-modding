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
