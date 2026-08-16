# Automatic Asset Discovery for Consolidation — Spec

## Problem with the previous approach

The `2026-08-15-asset-consolidation-scaling` plan built a real, working sprite-consolidation
pipeline, but its input (`tools/sprite_targets.json`) was curated by hand from
`guid_dump.tsv` — a log of GUIDs a Harmony diagnostic patch captured while the developer
played the game. This only covers decorations the developer happened to visit in one
session, on one save. It does not generalize to a different player, a different save, a
decoration nobody on the dev team has built yet, or the next content patch. The user
correctly rejected this as not a real fix for "optimize asset loading in general."

## What changed

An investigation (`tools/catalog_investigation_report.md`, `tools/catalog_parser.py`)
confirmed that every decoration's sprite/animator references can be read directly out of
the game's own shipped files, with the game never running:

- Decoration prefabs live as sub-assets of `items_assets_<id>.bundle` files (reached via
  `ItemData.useItem` → `Placeable` → prefab root → child GameObjects), or, for
  non-player-placeable scene props (e.g. the snaccoon decorations), inside `otherassets_*`
  bundles.
- TypeTree metadata survived this release build, so `UnityPy`'s `read_typetree()` returns
  fully-named C# fields on `Wish.*` MonoBehaviours — including
  `AssetLoader<T,U>.assetReference.m_AssetGUID` / `m_SubObjectName`, the exact two values
  the whole consolidation pipeline needs.
- A 40-second scan of the 9,010 `items_assets_*` bundles alone found 1,826 distinct
  `(GUID, SubObjectName)` pairs across 1,012 items — reproducing all 27 hand-captured
  pairs exactly, plus ~1,800 more that playing the game never reached.
- `tools/catalog_parser.py` resolves any GUID to its physical `.bundle` filename by parsing
  `catalog.json` directly (validated 27/27 against known-good data) — this replaces the
  ad-hoc bundle-filename-guessing / full-corpus-scanning used to build `sprite_targets.json`
  by hand in the previous phase.

## Goal of this phase

Replace the manual `sprite_targets.json` curation step with an automatic discovery step
that scans the game's own shipped bundle files and produces the same downstream shape,
covering every decoration the game ships — not just ones a developer happened to visit.
The existing downstream pipeline (`extract_sprite_manifest.py`'s crop-and-validate logic,
`BuildConsolidatedBundle.cs`'s manifest-driven Unity import, `verify_bundle.py`'s
field-by-field ground-truth check, the Harmony cache-injection runtime mechanism) already
proved itself at 27 sprites and needs no architectural change — it needs a bigger, honest,
auto-generated input instead of a hand-picked one, and it needs to survive that bigger
input without crashing on the first sprite that doesn't fit its assumptions (we already know
of at least 3 real outliers — `Barn`, `Heavystone2x2`, `Player_farm_rocks_1_0` — that use a
non-`(0,0)` pivot; at ~1,800 entries there will be more of every kind of edge case).

## In scope

- A discovery scanner that finds every `MeshGenSpriteLoader` component (the `Sprite`-typed
  loader; **not** `AnimatorLoader`/animator consolidation, still explicitly out of scope —
  see Global Constraints) across `items_assets_*.bundle` and `otherassets_*.bundle` files,
  and extracts each one's owning decoration/item name, `AssetGUID`, and `SubObjectName`.
  > **Correção (revisão final):** o escopo real ficou um pouco maior e agora é deliberado.
  > A assinatura de 3 campos do componente é compartilhada por *três* classes
  > (`MeshGenSpriteLoader`, `PlaceableSpriteLoader`, `AnimatorLoader`), então o scanner
  > resolve a classe real do `MonoScript` e aceita as duas subclasses de
  > `AssetLoader<Sprite, AssetReferenceSprite>` (`MeshGenSpriteLoader` e
  > `PlaceableSpriteLoader`) — que é exatamente o que o patch Harmony intercepta.
  > `AnimatorLoader` continua fora.
  Because the scanner opens each bundle directly to find the loader, it already knows which
  physical `.bundle` file each GUID came from — no separate GUID→bundle resolution step is
  needed for this pipeline. (`catalog_parser.py` remains independently useful as a
  general-purpose Addressables catalog reader and was how the discovery approach itself was
  validated, but it is not a dependency of the production pipeline built in this phase.)
  > **Correção (durante a implementação):** as duas frases acima se mostraram falsas e o
  > código diverge delas de propósito. O bundle onde o loader mora quase nunca é o bundle
  > que contém a Sprite referenciada (ela vem de um `otherassets_*.bundle` carregado como
  > dependência), então a resolução GUID→bundle **é** necessária e `catalog_parser.py`
  > virou dependência de runtime de `discover_sprite_loaders.py`: `resolve_sprite_bundle()`
  > usa o catálogo tanto pra achar o bundle certo quanto pra confirmar que o GUID é mesmo
  > de uma `UnityEngine.Sprite`. Um catálogo ausente/ilegível agora derruba o scan na hora,
  > de propósito (ver `main()`).
- Making the extraction step resilient: skip and log any sprite whose pivot, PPU, or mesh
  type doesn't match the pipeline's fixed assumptions, instead of aborting the whole run.
- Running the existing build+verify+deploy pipeline at this new scale, fixing whatever new
  category of failure appears (there will very likely be at least one — every previous
  scale-up in this project surfaced a real bug, not a hypothetical one).
- Documenting the new, fully-automatic, re-runnable-after-a-game-update workflow, replacing
  the "play the game to capture GUIDs" description in the README.

## Explicitly out of scope

- `AnimatorController`/`AnimationClip` consolidation — unchanged from the prior phase's
  scope decision.
- Scanning `data.unity3d` (scene-baked content) — the investigation found Sun Haven's scenes
  are built into the player, not shipped as Addressable bundles; decorations placed directly
  by level designers inside a scene (as opposed to player-placeable items) are not reachable
  this way. Not attempted here.
- Scanning `clothingcolors_*` bundles — character clothing rendering is a different system,
  not decoration `MeshGenSpriteLoader` usage; no evidence it's relevant, not scanned.
- Any UI/redesign of how many decorations "should" be consolidated for performance reasons.
  This phase's job is completeness and correctness of discovery, not curation — process
  everything the scan finds that passes validation.

## Global Constraints

- Pixels Per Unit = 24, Pivot = (0, 0) normalized, Sprite Mesh Type = Full Rect — same
  fixed assumptions as the prior phase. Any sprite that doesn't match gets skipped (logged,
  not silently included and not a fatal error for the whole batch).
- Only `MeshGenSpriteLoader` (→ `AssetReferenceSprite`) components are in scope, never
  `AnimatorLoader` (→ `AssetReferenceAnimator`) ones, even though both share the same
  3-field serialized signature (`assetReference`, `loadAssetOnStart`,
  `loadOnEnableAndDisable`) — the discovery scanner must resolve each component's actual
  MonoScript class name to tell them apart, not assume by signature alone.
  > **Correção (revisão final):** a exigência de resolver a classe real continua valendo
  > (e agora vale nos *dois* caminhos de `m_Script`, interno e externo — o externo aceitava
  > por tipo do asset no catálogo, que é mais fraco). O conjunto aceito, porém, é
  > `{MeshGenSpriteLoader, PlaceableSpriteLoader}`: a terceira classe com a mesma
  > assinatura só apareceu na amostragem da revisão final, e as duas são subclasses do
  > mesmo `AssetLoader<Sprite, AssetReferenceSprite>` que o patch Harmony intercepta.
  > `AnimatorLoader` segue fora, como sempre.
- No behavior change for any GUID+SubObject not produced by this pipeline — the existing
  Harmony prefix's fallthrough-to-original-Addressables-path behavior is untouched.
- The whole pipeline (discovery → manifest → Unity build → verify → deploy) must be
  re-runnable as a small number of commands after a game content update, with no manual
  per-decoration curation step anywhere in it.

## Success criteria

- One discovery command, run cold with no game process running and no prior captured data,
  finds a superset of all 27 previously hand-captured `(GUID, SubObjectName)` pairs.
- The resilient extraction step processes the full discovered set and produces a manifest
  covering every sprite that passes the PPU/pivot/mesh-type checks, with a clear log of
  anything skipped and why.
- `verify_bundle.py` (or its successor) reports zero failures against the full discovered,
  validated set after a real Unity build.
- The consolidated bundle deploys and loads in-game with the existing Harmony mechanism,
  confirmed via log inspection (the `[ConsolidatedSpriteReplacement] Substituído` line
  firing for a meaningfully large sample, not just the original 4 decorations).
- README describes the discovery step as the normal way to add coverage — "play the game to
  find GUIDs" is removed as the documented workflow, kept only as historical context if
  useful.
