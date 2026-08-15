using System.IO;
using UnityEditor;
using UnityEngine;

public static class BuildAnvilBundle
{
	public static void Run()
	{
		SliceSprite("Assets/SourceTextures/Anvil.png", "Anvil_0", 0, 68, 61, 68);
		SliceSprite("Assets/SourceTextures/Anvil_light.png", "Anvil_light_10", 549, 0, 61, 68);
		SliceSprite("Assets/SourceTextures/Anvil_Floor.png", "Anvil_Floor", 0, 0, 61, 68, single: true);

		AssetImporter.GetAtPath("Assets/SourceTextures/Anvil.png").assetBundleName = "decorations_consolidated";
		AssetImporter.GetAtPath("Assets/SourceTextures/Anvil_light.png").assetBundleName = "decorations_consolidated";
		AssetImporter.GetAtPath("Assets/SourceTextures/Anvil_Floor.png").assetBundleName = "decorations_consolidated";

		string outDir = Path.Combine(Application.dataPath, "..", "AssetBundleOutput");
		Directory.CreateDirectory(outDir);

		AssetBundleManifest manifest = BuildPipeline.BuildAssetBundles(outDir, BuildAssetBundleOptions.None, BuildTarget.StandaloneOSX);
		if (manifest == null)
		{
			Debug.LogError("BuildAnvilBundle: BuildAssetBundles retornou null -- build falhou.");
			return;
		}

		Debug.Log("BuildAnvilBundle: build concluído em " + outDir);
	}

	private static void SliceSprite(string path, string spriteName, float x, float y, float w, float h, bool single = false)
	{
		TextureImporter importer = (TextureImporter)AssetImporter.GetAtPath(path);
		importer.textureType = TextureImporterType.Sprite;
		importer.spriteImportMode = single ? SpriteImportMode.Single : SpriteImportMode.Multiple;
		importer.filterMode = FilterMode.Point;
		importer.textureCompression = TextureImporterCompression.Uncompressed;
		importer.mipmapEnabled = false;
		// Valor real capturado via UnityPy direto do Sprite.m_PixelsToUnits original do jogo --
		// o padrão do Unity (100) deixava tudo ~4x menor que deveria.
		importer.spritePixelsPerUnit = 24f;
		// Causa raiz do bug "base da anvil invisível": o padrão do Unity é Tight (malha só ao
		// redor de pixels não-transparentes). O MeshGenerator do jogo (Wish.MeshGenerator)
		// mapeia UVs interpolando entre os limites de sprite.vertices e uma geometria
		// pré-autorada no prefab original, assumindo Full Rect -- confirmado via UnityPy que os
		// 3 sprites originais têm settingsRaw=0 (meshType=FullRect). Com Tight, o bounding box
		// de vértices fica menor que o retângulo cheio (pior ainda pra texturas esparsas como
		// Anvil_Floor), distorcendo esse mapeamento e deixando a maior parte fora da área
		// amostrada (aparentando "invisível").
		TextureImporterSettings settings = new TextureImporterSettings();
		importer.ReadTextureSettings(settings);
		settings.spriteMeshType = SpriteMeshType.FullRect;
		// Causa raiz do bug "corrente/chão completamente ausente": isso só cobria o modo
		// Multiple (via SpriteMetaData.pivot abaixo). Anvil_Floor usa Single e nunca tinha o
		// pivot setado, então o Unity usava o padrão (0.5,0.5) em vez de (0,0) -- confirmado
		// comparando m_Pivot original (0,0) vs o nosso (0.5,0.5) via UnityPy. Isso desloca a
		// malha gerada inteira, jogando o conteúdo pra fora da área visível.
		settings.spriteAlignment = (int)SpriteAlignment.Custom;
		settings.spritePivot = new Vector2(0f, 0f);
		importer.SetTextureSettings(settings);

		if (!single)
		{
			SpriteMetaData meta = default;
			meta.name = spriteName;
			meta.rect = new Rect(x, y, w, h);
			meta.pivot = new Vector2(0f, 0f);
			meta.alignment = (int)SpriteAlignment.Custom;
			importer.spritesheet = new[] { meta };
		}

		EditorUtility.SetDirty(importer);
		importer.SaveAndReimport();
	}
}
