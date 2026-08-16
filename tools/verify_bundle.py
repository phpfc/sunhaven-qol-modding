#!/usr/bin/env python3
"""Verifica que o AssetBundle construido tem, pra cada sprite listada em
tools/discovered_sprites_used.json, o mesmo tamanho/pivot/ppu/meshType E o mesmo
conteudo de pixel do sprite original do jogo.

Uso: python3 tools/verify_bundle.py
Sai com codigo != 0 se qualquer checagem falhar ou se alguma sprite estiver ausente.

Nota: extract_sprite_manifest.py recorta cada textura de origem pro retangulo minimo
necessario (evita estourar o limite de tamanho de textura do dispositivo grafico em tiras
de animacao enormes) -- por isso x/y do rect NAO sao comparados aqui, so mudam de proposito
com o recorte. width/height/pivot/ppu/meshType tem que bater exatamente.

Geometria sozinha NAO garante que o pixel certo foi preservado: duas texturas fisicas
diferentes podem ter exatamente as mesmas dimensoes (ex.: as tres variantes de cor do
furniture_directional_couch_side). Por isso comparamos tambem o md5 do conteudo RGBA de
sprite.image nos dois lados -- essa e a unica checagem que pega troca de textura.

CUIDADO: nao usar PIL.Image.getbbox() como teste de diferenca -- em imagens RGBA o
Pillow usa alpha_only=True por padrao e retorna None ("sem diferenca") mesmo pra duas
imagens de cores completamente distintas, exatamente a classe de bug que isso caca.
"""
import hashlib
import json
import os
import sys
import UnityPy
from PIL import Image

from extract_sprite_manifest import synthetic_sprite_name

GAMEDIR = "/Users/pedrofranca/Library/Application Support/Steam/steamapps/common/Sun Haven/Contents/Resources/Data/StreamingAssets/aa/StandaloneOSX"
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
TARGETS_PATH = os.path.join(ROOT, "tools", "discovered_sprites_used.json")
BUNDLE_PATH = os.path.join(ROOT, "UnityProject", "AssetBundleOutput", "decorations_consolidated")


def image_hash(image):
    """Hash estavel do conteudo de pixel visivel.

    RGB de pixel totalmente transparente e zerado antes do hash: o importer de textura
    do Unity reescreve o RGB dos pixels com alpha==0 (alpha dilation / "Alpha Is
    Transparency"), entao esses bytes diferem do original do jogo em ~15% das sprites
    sem NENHUMA diferenca visivel (filterMode Point, alpha 0 nunca e amostrado).
    Comparar o RGBA cru marcaria essas como falha e afogaria a corrupcao de verdade.
    O canal alpha em si continua comparado byte a byte, e todo pixel com alpha>0
    (tudo que o jogador ve) tambem."""
    img = image.convert("RGBA")
    r, g, b, a = img.split()
    opaque = a.point(lambda v: 255 if v > 0 else 0)
    black = Image.new("L", img.size, 0)
    normalized = Image.merge("RGBA", (
        Image.composite(r, black, opaque),
        Image.composite(g, black, opaque),
        Image.composite(b, black, opaque),
        a,
    ))
    return hashlib.md5(normalized.tobytes()).hexdigest()


def sprite_fields(tree, image):
    return {
        "size": (tree["m_Rect"]["width"], tree["m_Rect"]["height"]),
        "pivot": (tree["m_Pivot"]["x"], tree["m_Pivot"]["y"]),
        "ppu": tree["m_PixelsToUnits"],
        "meshTypeTight": bool((tree["m_RD"]["settingsRaw"] >> 6) & 1),
        "pixels": image_hash(image),
    }


def index_sprites(env):
    """{nome da sprite: campos} pra todo Sprite de um env ja carregado."""
    out = {}
    for obj in env.objects:
        if obj.type.name != "Sprite":
            continue
        tree = obj.read_typetree()
        name = tree["m_Name"]
        if name in out:
            continue  # primeiro vence; colisao de nome no bundle original do jogo nao importa aqui
        out[name] = sprite_fields(tree, obj.read().image)
    return out


class OriginalIndex:
    """Cache por bundle -- os 893 alvos vem de ~490 bundles, e reparsear o bundle
    do jogo por sprite custaria minutos."""

    def __init__(self):
        self._cache = {}

    def get(self, bundle_filename, sprite_name):
        if bundle_filename not in self._cache:
            env = UnityPy.load(os.path.join(GAMEDIR, bundle_filename))
            self._cache[bundle_filename] = index_sprites(env)
        return self._cache[bundle_filename].get(sprite_name)


def main():
    with open(TARGETS_PATH) as f:
        targets = json.load(f)

    if not os.path.exists(BUNDLE_PATH):
        print(f"bundle construido nao existe: {BUNDLE_PATH}")
        sys.exit(1)

    # Parseia o bundle construido UMA vez (antes era uma vez por sprite: ~3min pra 893).
    ours_by_name = index_sprites(UnityPy.load(BUNDLE_PATH))

    originals = OriginalIndex()
    failures = []
    checked = 0
    for sprite_ref in targets:
        name = sprite_ref["name"]
        # No bundle construido a sprite foi renomeada por synthetic_sprite_name()
        # (extract_sprite_manifest.py) pra garantir nome unico -- o bundle original do
        # jogo ainda usa o nome curto de sempre.
        asset_name = synthetic_sprite_name(sprite_ref["guid"], name)
        checked += 1

        original = originals.get(sprite_ref["bundle"], name)
        if original is None:
            failures.append(f"{name} ({asset_name}): ausente do bundle original {sprite_ref['bundle']}")
            continue

        ours = ours_by_name.get(asset_name)
        if ours is None:
            failures.append(f"{name} ({asset_name}): ausente do bundle construido ({BUNDLE_PATH})")
            continue

        if ours["pixels"] != original["pixels"]:
            failures.append(
                f"{name} ({asset_name}): conteudo de pixel diferente "
                f"(original md5={original['pixels']} nosso md5={ours['pixels']}) "
                f"[bundle de origem: {sprite_ref['bundle']}]"
            )
            continue

        if ours != original:
            failures.append(f"{name} ({asset_name}): original={original} nosso={ours}")

    print(f"{checked} sprites verificadas, {len(failures)} falha(s)")
    for failure in failures:
        print("FALHOU:", failure)

    sys.exit(1 if failures else 0)


if __name__ == "__main__":
    main()
