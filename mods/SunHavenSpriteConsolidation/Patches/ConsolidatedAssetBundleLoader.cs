using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace SunHavenSpriteConsolidation.Patches;

// Carrega, uma única vez, o AssetBundle clássico (não-Addressables) que construímos no Unity
// com os sprites/animators consolidados -- e expõe uma tabela GUID+SubObject -> asset pra os
// patches de substituição consultarem. Ver ConsolidatedSpriteReplacementPatch.cs pra onde isso
// é usado de fato.
internal static class ConsolidatedAssetBundleLoader
{
	private static AssetBundle _bundle;
	private static bool _attempted;

	// AssetBundle indexa objetos pelo CAMINHO do arquivo de origem (ex.: "assets/sourcetextures/
	// anvil.png"), não pelo nome de cada sprite dentro dele -- LoadAsset<Sprite>("Anvil_0") só
	// funciona por coincidência quando o nome do sprite bate com o nome curto do arquivo (caso
	// de sprite única). Pra sprites múltiplas de uma spritesheet, carregamos tudo de uma vez com
	// LoadAllAssets e indexamos pelo nome de verdade de cada uma.
	private static Dictionary<string, Sprite> _spritesByName;

	internal static Sprite TryGetSprite(string guid, string subObject)
	{
		var key = (guid, subObject ?? string.Empty);
		if (!ConsolidatedSpriteMap.Entries.TryGetValue(key, out string assetName))
		{
			return null;
		}
		if (!EnsureLoaded())
		{
			Plugin.Log.LogWarning($"[ConsolidatedAssetBundleLoader] Bundle indisponível pra GUID={guid} SubObject={subObject}");
			return null;
		}
		if (!_spritesByName.TryGetValue(assetName, out Sprite sprite))
		{
			// Só a contagem: são ~900 sprites, despejar a lista inteira aqui enche o log
			// com dezenas de KB por miss.
			Plugin.Log.LogWarning($"[ConsolidatedAssetBundleLoader] Sprite \"{assetName}\" não encontrado no bundle ({_spritesByName.Count} sprites disponíveis).");
			return null;
		}
		return sprite;
	}

	private static bool EnsureLoaded()
	{
		if (_bundle != null)
		{
			return true;
		}
		if (_attempted)
		{
			return false;
		}
		_attempted = true;
		try
		{
			string path = Path.Combine(Plugin.PluginDir, "AssetBundles", "decorations_consolidated");
			if (!File.Exists(path))
			{
				Plugin.Log.LogWarning($"[ConsolidatedAssetBundleLoader] Bundle não encontrado em {path}.");
				return false;
			}
			_bundle = AssetBundle.LoadFromFile(path);
			if (_bundle == null)
			{
				Plugin.Log.LogError("[ConsolidatedAssetBundleLoader] AssetBundle.LoadFromFile retornou null.");
				return false;
			}

			_spritesByName = new Dictionary<string, Sprite>();
			foreach (Sprite sprite in _bundle.LoadAllAssets<Sprite>())
			{
				_spritesByName[sprite.name] = sprite;
			}

			Plugin.Log.LogInfo($"[ConsolidatedAssetBundleLoader] Bundle consolidado carregado com sucesso ({_spritesByName.Count} sprites).");
			return true;
		}
		catch (Exception ex)
		{
			Plugin.Log.LogError($"[ConsolidatedAssetBundleLoader] Erro ao carregar bundle: {ex}");
			return false;
		}
	}
}
