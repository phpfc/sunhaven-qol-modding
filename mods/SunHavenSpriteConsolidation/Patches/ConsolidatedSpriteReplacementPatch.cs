using HarmonyLib;
using UnityEngine;
using UnityEngine.AddressableAssets;
using Wish;

namespace SunHavenSpriteConsolidation.Patches;

// O coração da otimização de carregamento: AssetLoader<T,U>.LoadAsset() (base do
// MeshGenSpriteLoader) checa um cache estático ANTES de chamar
// assetReference.LoadAssetAsync<T>() -- ou seja, antes de disparar o carregamento do bundle
// original do Addressables. Interceptamos exatamente nesse ponto: se o GUID+SubObject
// pedido é um dos que consolidamos no nosso próprio AssetBundle (ver
// ConsolidatedAssetBundleLoader), injetamos o sprite direto e pulamos o método inteiro --
// o jogo nunca chega a carregar o bundle pequeno original pra esse asset específico.
//
// loadedAsset e SetAsset() são protected na classe base, então precisam de reflection --
// mesmo padrão já usado em AssetReferenceGuidDumpPatch pra ler o campo assetReference.
[HarmonyPatch(typeof(AssetLoader<Sprite, AssetReferenceSprite>), "LoadAsset")]
internal static class MeshGenSpriteLoader_LoadAsset_ConsolidatedReplacementPatch
{
	private static readonly System.Reflection.FieldInfo LoadedAssetField =
		AccessTools.Field(typeof(AssetLoader<Sprite, AssetReferenceSprite>), "loadedAsset");

	private static readonly System.Reflection.MethodInfo SetAssetMethod =
		AccessTools.Method(typeof(AssetLoader<Sprite, AssetReferenceSprite>), "SetAsset");

	private static bool Prefix(AssetLoader<Sprite, AssetReferenceSprite> __instance)
	{
		try
		{
			if (__instance.assetReference == null)
			{
				return true;
			}
			Sprite replacement = ConsolidatedAssetBundleLoader.TryGetSprite(
				__instance.assetReference.AssetGUID, __instance.assetReference.SubObjectName);
			if (replacement == null)
			{
				return true;
			}

			LoadedAssetField.SetValue(__instance, replacement);
			SetAssetMethod.Invoke(__instance, null);
			__instance.OnLoadedAsset?.Invoke(replacement);
			Plugin.Log.LogInfo($"[ConsolidatedSpriteReplacement] Substituído: GUID={__instance.assetReference.AssetGUID} SubObject={__instance.assetReference.SubObjectName}");
			return false;
		}
		catch (System.Exception ex)
		{
			Plugin.Log.LogError($"[ConsolidatedSpriteReplacement] Erro ao substituir sprite, caindo de volta pro carregamento original: {ex}");
			return true;
		}
	}
}
