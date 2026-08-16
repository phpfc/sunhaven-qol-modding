#!/usr/bin/env python3
"""Descobre todo loader de sprite de decoracao do jogo direto dos bundles shipados,
sem precisar rodar o jogo -- le o AssetGUID/SubObjectName de cada um via
UnityPy.read_typetree() (TypeTree sobreviveu ao build de release, confirmado
em tools/catalog_investigation_report.md).

Uso: python3 tools/discover_sprite_loaders.py
Escreve tools/discovered_sprites.json.

Variavel de ambiente SUNHAVEN_CATALOG sobrescreve o caminho do catalog.json
(mesma convencao do CLI do catalog_parser.py).
"""
from __future__ import annotations

import json
import os
import UnityPy
from catalog_parser import Catalog, DEFAULT_CATALOG

GAMEDIR = "/Users/pedrofranca/Library/Application Support/Steam/steamapps/common/Sun Haven/Contents/Resources/Data/StreamingAssets/aa/StandaloneOSX"
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUTPUT_PATH = os.path.join(ROOT, "tools", "discovered_sprites.json")

LOADER_SIGNATURE = {"assetReference", "loadAssetOnStart", "loadOnEnableAndDisable"}

# A assinatura de 3 campos acima NAO identifica a classe: numa amostra de 700 bundles
# ela aparece em tres classes distintas -- MeshGenSpriteLoader, PlaceableSpriteLoader e
# AnimatorLoader. Por isso a classe real e sempre resolvida pelo MonoScript (nos dois
# caminhos, interno e externo) e comparada com este conjunto.
#
# Escopo deliberado: os dois loaders de sprite entram, o AnimatorLoader nao.
# MeshGenSpriteLoader e PlaceableSpriteLoader sao subclasses do mesmo
# AssetLoader<Sprite, AssetReferenceSprite> e usam a base de forma identica -- e e
# exatamente essa base que ConsolidatedSpriteReplacementPatch.cs intercepta, entao o
# patch ja serve as duas na pratica. AnimatorLoader deriva de outra instanciacao
# (RuntimeAnimatorController) e nao tem sprite nenhuma pra consolidar.
TARGET_CLASSES = {"MeshGenSpriteLoader", "PlaceableSpriteLoader"}


def catalog_path() -> str:
    return os.environ.get("SUNHAVEN_CATALOG", DEFAULT_CATALOG)


def resolve_sprite_bundle(catalog: Catalog, guid: str) -> str | None:
    """Acha o bundle que REALMENTE contem a Sprite (guid), via catalogo Addressables.

    O bundle onde um loader (o componente que referencia a sprite) mora -- normalmente
    items_assets_*.bundle -- quase nunca e o mesmo bundle que contem a Sprite
    referenciada em si (normalmente um otherassets_assets_*.bundle separado, carregado
    como dependencia). Usar o bundle do loader direto (como o scan fazia antes) faz
    find_sprite_and_texture() nao achar a sprite quase sempre. Resolve pelo catalogo,
    que e a fonte de verdade pro mapeamento guid -> bundle (ver catalog_parser.py).

    Retornar None tambem serve de checagem de tipo: se o guid nao resolve pra nenhuma
    UnityEngine.Sprite, a entrada e descartada. Isso vale igual pros dois caminhos de
    resolucao de script (interno e externo)."""
    locations = catalog.resolve(guid)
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


def external_cab(assets_file, file_id: int) -> str | None:
    """CAB do arquivo serializado referenciado por um PPtr com m_FileID != 0.

    Num PPtr, m_FileID N > 0 e indice 1-based na lista de externals do arquivo, e cada
    external tem path 'archive:/CAB-<hash>/CAB-<hash>'. Esse CAB e o nome interno do
    arquivo serializado dentro de ALGUM outro bundle -- e como se acha o MonoScript de
    verdade (ver resolve_pending_externals)."""
    externals = getattr(assets_file, "externals", None) or []
    if file_id < 1 or file_id > len(externals):
        return None
    path = externals[file_id - 1].path or ""
    return path.rsplit("/", 1)[-1] or None


def monoscript_classes(env) -> dict[int, str]:
    """{path_id: m_ClassName} de todo MonoScript de um env ja carregado."""
    out = {}
    for obj in env.objects:
        if obj.type.name != "MonoScript":
            continue
        try:
            out[obj.path_id] = obj.read_typetree().get("m_ClassName")
        except Exception:
            continue
    return out


def scan_bundle(catalog, path, filename, cab_index, pending, results):
    """Varre um bundle. Entradas com script interno ja saem decididas; as com script
    externo entram em `pending` e sao resolvidas depois (resolve_pending_externals),
    quando o indice CAB -> bundle estiver completo. Em ambos os casos o registro ja e
    anexado a `results` na ordem de descoberta -- os rejeitados sao filtrados no fim."""
    try:
        env = UnityPy.load(path)
    except Exception as e:
        return str(e)

    for cab in getattr(env.file, "files", {}) or {}:
        cab_index.setdefault(cab, filename)

    internal_scripts = None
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
        script_path_id = script_ptr.get("m_PathID")

        deferred_cab = None
        if file_id == 0:
            # Script no proprio bundle: resolve a classe direto.
            if internal_scripts is None:
                internal_scripts = monoscript_classes(env)
            if internal_scripts.get(script_path_id) not in TARGET_CLASSES:
                continue
        elif file_id > 0:
            # Script em outro bundle: so da pra resolver a classe depois de saber qual
            # bundle contem aquele CAB. Adia -- NAO aceita pela assinatura, que e
            # ambigua entre tres classes.
            deferred_cab = external_cab(obj.assets_file, file_id)
            if deferred_cab is None:
                continue
        else:
            continue  # m_FileID negativo/ausente: referencia invalida

        ref = tree.get("assetReference") or {}
        guid = ref.get("m_AssetGUID", "")
        sub_object = ref.get("m_SubObjectName", "")
        if not guid or not sub_object:
            continue

        sprite_bundle = resolve_sprite_bundle(catalog, guid)
        if sprite_bundle is None:
            continue

        record = {
            "decoration": item_name or filename.replace(".bundle", ""),
            "bundle": sprite_bundle,
            "name": sub_object,
            "guid": guid,
        }
        results.append(record)
        if deferred_cab is not None:
            pending.append((deferred_cab, script_path_id, record))
    return None


def resolve_pending_externals(pending, cab_index, results):
    """Resolve a classe real de cada loader cujo m_Script aponta pra outro bundle.

    Marca em `results` (por identidade do dict) os que nao sao classe alvo, pra serem
    filtrados. Retorna (aceitos, rejeitados, cabs nao encontrados)."""
    rejected = set()
    unresolved_cabs = {}
    by_cab = {}
    for cab, path_id, record in pending:
        by_cab.setdefault(cab, []).append((path_id, record))

    accepted = 0
    for cab, items in sorted(by_cab.items()):
        bundle_fn = cab_index.get(cab)
        classes = {}
        if bundle_fn is None:
            unresolved_cabs[cab] = len(items)
        else:
            try:
                classes = monoscript_classes(UnityPy.load(os.path.join(GAMEDIR, bundle_fn)))
            except Exception as e:
                unresolved_cabs[cab] = f"{len(items)} (erro lendo {bundle_fn}: {e})"
        for path_id, record in items:
            if classes.get(path_id) in TARGET_CLASSES:
                accepted += 1
            else:
                rejected.add(id(record))

    kept = [r for r in results if id(r) not in rejected]
    return kept, accepted, len(pending) - accepted, unresolved_cabs


def main():
    # Construido AQUI, fora de qualquer try/except: se o catalogo sumiu, mudou de
    # formato ou de lugar (exatamente o cenario que esse pipeline existe pra sobreviver),
    # o script tem que morrer alto e na hora. Antes cada funcao construia o seu
    # preguicosamente engolindo excecao, entao uma falha de catalogo virava
    # "TOTAL: 0 loaders" com exit 0 e um discovered_sprites.json vazio.
    catalog = Catalog(catalog_path())
    print(f"catalogo carregado de {catalog.path} ({len(catalog.entries)} entradas)")

    targets = sorted(
        f for f in os.listdir(GAMEDIR)
        if (f.startswith("items_assets_") or f.startswith("otherassets_")) and f.endswith(".bundle")
    )
    print(f"escaneando {len(targets)} bundles (items_assets_* + otherassets_*)...")

    all_results = []
    pending = []
    cab_index = {}
    errors = []
    for i, fn in enumerate(targets):
        err = scan_bundle(catalog, os.path.join(GAMEDIR, fn), fn, cab_index, pending, all_results)
        if err:
            errors.append((fn, err))
        if i % 2000 == 0 and i > 0:
            print(f"  {i}/{len(targets)}, achados ate agora={len(all_results)}")

    print(f"resolvendo {len(pending)} referencia(s) de script externa(s)...")
    all_results, ext_ok, ext_rejected, unresolved = resolve_pending_externals(pending, cab_index, all_results)
    print(f"  {ext_ok} aceita(s), {ext_rejected} rejeitada(s) (classe fora de {sorted(TARGET_CLASSES)})")
    if unresolved:
        print("  ATENCAO: CAB nao encontrado em nenhum bundle escaneado (entradas descartadas):")
        for cab, count in unresolved.items():
            print(f"    {cab}: {count}")

    print(f"TOTAL: {len(all_results)} loaders {sorted(TARGET_CLASSES)} em {len(targets)} bundles, {len(errors)} erro(s) de leitura")
    if errors:
        print("bundles com erro de leitura (ignorados, nao interrompem o scan):")
        for fn, err in errors[:20]:
            print(f"  {fn}: {err}")

    with open(OUTPUT_PATH, "w") as f:
        json.dump(all_results, f, indent=2)
    print(f"{OUTPUT_PATH} escrito com {len(all_results)} entradas")


if __name__ == "__main__":
    main()
