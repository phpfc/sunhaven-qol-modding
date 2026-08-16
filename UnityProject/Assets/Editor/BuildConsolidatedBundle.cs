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
	// garante essa premissa com skip-and-log antes de qualquer sprite chegar aqui:
	// sprite com PPU diferente vai pra discovered_sprites_skipped.json e nunca entra no
	// manifest (o pipeline nao aborta mais no primeiro outlier, como fazia com assert).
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
		// Sempre Multiple, mesmo quando a textura só tem 1 sprite: no modo Single o Unity
		// nomeia a sprite pelo nome do ARQUIVO, não pelo nome real -- com 27 decorações
		// isso silenciosamente quebrou 15 delas (qualquer sprite cujo nome tem sufixo tipo
		// "_0"/"_17" diferente do nome do arquivo). Multiple sempre respeita
		// SpriteMetaData.name explicitamente, então nunca depende dessa coincidência.
		importer.spriteImportMode = SpriteImportMode.Multiple;
		importer.filterMode = FilterMode.Point;
		importer.textureCompression = TextureImporterCompression.Uncompressed;
		importer.mipmapEnabled = false;
		importer.spritePixelsPerUnit = PixelsPerUnit;
		// Sem isso, o default de 2048 recorta/reescala atlas PNGs mais largos (ex.: Elven_Furnace
		// a 2112px, Elven_Crafting_Table a 2700px), corrompendo rect/ppu vs o jogo original --
		// achado via verify_bundle.py (TDD), nao estava no script original.
		importer.maxTextureSize = 8192;

		// Full Rect + pivot (0,0) explicito pros dois modos -- ver Global Constraints.
		TextureImporterSettings settings = new TextureImporterSettings();
		importer.ReadTextureSettings(settings);
		settings.spriteMeshType = SpriteMeshType.FullRect;
		settings.spriteAlignment = (int)SpriteAlignment.Custom;
		settings.spritePivot = new Vector2(0f, 0f);
		importer.SetTextureSettings(settings);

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

		importer.assetBundleName = "decorations_consolidated";

		EditorUtility.SetDirty(importer);
		importer.SaveAndReimport();
	}
}
