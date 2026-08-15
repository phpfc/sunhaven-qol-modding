using System.IO;
using HarmonyLib;
using UnityEngine;
using Wish;

namespace SunHavenQoLFixes.Patches;

// Diagnóstico temporário: MeshGenSpriteLoader.assetReference guarda o GUID do sprite
// original (do projeto Unity de origem) que o AssetLoader carrega via Addressables. Esse
// GUID é exatamente o que precisamos preservar/reutilizar caso a gente construa um bundle
// de substituição -- em vez de tentar decifrar o formato binário do catalog.json, lemos ele
// direto da memória do próprio jogo, onde já está resolvido com certeza.
[HarmonyPatch(typeof(MeshGenSpriteLoader), "Awake")]
internal static class MeshGenSpriteLoader_Awake_GuidDumpPatch
{
	private static void Postfix(MeshGenSpriteLoader __instance)
	{
		try
		{
			var assetReferenceField = AccessTools.Field(typeof(AssetLoader<Sprite, UnityEngine.AddressableAssets.AssetReferenceSprite>), "assetReference");
			var assetReference = assetReferenceField.GetValue(__instance) as UnityEngine.AddressableAssets.AssetReferenceSprite;
			if (assetReference == null)
			{
				return;
			}

			string hierarchyPath = GetHierarchyPath(__instance.transform);
			string line = $"{hierarchyPath}\tGUID={assetReference.AssetGUID}\tSubObject={assetReference.SubObjectName}\tScene={SceneAsset()}";

			string path = Path.Combine(Plugin.CommandsDir, "..", "guid_dump.tsv");
			File.AppendAllText(path, line + "\n");
		}
		catch
		{
			// diagnóstico best-effort -- não deve nunca quebrar o carregamento real
		}
	}

	private static string GetHierarchyPath(Transform t)
	{
		string path = t.name;
		Transform current = t.parent;
		while (current != null)
		{
			path = current.name + "/" + path;
			current = current.parent;
		}
		return path;
	}

	private static string SceneAsset()
	{
		return ScenePortalManager.ActiveSceneName;
	}
}

// Mesma ideia, mas pro AnimatorController -- carregar ele via Addressables puxa
// automaticamente as bundles dos AnimationClips que ele referencia (idle/active/
// finished/start), sem precisar de mais nenhum loader explícito por clipe.
[HarmonyPatch(typeof(AnimatorLoader), "Awake")]
internal static class AnimatorLoader_Awake_GuidDumpPatch
{
	private static void Postfix(AnimatorLoader __instance)
	{
		try
		{
			var assetReferenceField = AccessTools.Field(typeof(AssetLoader<RuntimeAnimatorController, AssetReferenceAnimator>), "assetReference");
			var assetReference = assetReferenceField.GetValue(__instance) as AssetReferenceAnimator;
			if (assetReference == null)
			{
				return;
			}

			string hierarchyPath = GetHierarchyPathFor(__instance.transform);
			string line = $"[ANIMATOR] {hierarchyPath}\tGUID={assetReference.AssetGUID}\tSubObject={assetReference.SubObjectName}\tScene={ScenePortalManager.ActiveSceneName}";

			string path = Path.Combine(Plugin.CommandsDir, "..", "guid_dump.tsv");
			File.AppendAllText(path, line + "\n");
		}
		catch
		{
			// diagnóstico best-effort -- não deve nunca quebrar o carregamento real
		}
	}

	private static string GetHierarchyPathFor(Transform t)
	{
		string path = t.name;
		Transform current = t.parent;
		while (current != null)
		{
			path = current.name + "/" + path;
			current = current.parent;
		}
		return path;
	}
}
