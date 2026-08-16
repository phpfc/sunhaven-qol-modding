using System.Collections;
using HarmonyLib;
using UnityEngine;
using Wish;

namespace SunHavenAssetOptimization.Patches;

// ScenePortalManager.WaitForDecorationVisuals calcula quanto tempo esperar por sprites ainda
// carregando com base na CONTAGEM DE DECORAÇÕES da cena (Mathf.Clamp(decorationCount * 0.0025f,
// 1.5f, 20f)) -- assumindo que decoração e carga visual pendente crescem junto. Não é verdade
// pra cenas como oficinas de crafting: cada máquina (fornalha, bigorna, mesa élfica de
// crafting, mesa de alquimia, composteira...) dispara dezenas de sub-sprites via
// MeshGenSpriteLoader (AssetReferenceSprite, carregamento paralelo ao PSS.Database, fora do
// alcance do ItemIconLoadTrackingFix). Confirmado em log:
//   "Waiting up to 1.5s for decoration visuals (32 decorations)"
//   "settle timed out after 1.5s with 1042 visual loads still pending"
// Inflar decorationCount (tentativa anterior) só empurra até o teto de 20s, que é um literal
// (20f) embutido na fórmula -- não dá pra passar disso só mexendo no parâmetro. Mesmo nesse
// teto máximo, sobraram 183 cargas pendentes. Este patch substitui o método inteiro por uma
// cópia com a mesma lógica (mesmo período de graça, mesma checagem de "quieto por 0.5s"), só
// com um teto bem mais folgado (60s) -- alto o bastante pra cenas carregadas de máquinas, mas
// ainda finito, pra não travar pra sempre se algum asset realmente nunca resolver.
[HarmonyPatch(typeof(ScenePortalManager), "WaitForDecorationVisuals")]
internal static class ScenePortalManager_WaitForDecorationVisuals_Patch
{
	private const float GraceSeconds = 0.35f;
	private const float QuietSeconds = 0.5f;
	private const float MaxSettleSeconds = 60f;

	private static bool Prefix(int decorationCount, ref IEnumerator __result)
	{
		__result = Replacement(decorationCount);
		return false;
	}

	private static IEnumerator Replacement(int decorationCount)
	{
		if (decorationCount <= 0)
		{
			yield break;
		}

		float graceDeadline = Time.realtimeSinceStartup + GraceSeconds;
		while (Time.realtimeSinceStartup < graceDeadline && !VisualAssetLoadTracker.HasPendingLoads)
		{
			yield return null;
		}

		float startTime = Time.realtimeSinceStartup;
		float deadline = startTime + MaxSettleSeconds;
		float quietSince = -1f;
		Plugin.Log.LogInfo($"[SunHavenAssetOptimization] Esperando até {MaxSettleSeconds:F1}s por sprites de decoração ({decorationCount} decorações).");

		while (Time.realtimeSinceStartup < deadline)
		{
			if (!VisualAssetLoadTracker.HasPendingLoads)
			{
				if (quietSince < 0f)
				{
					quietSince = Time.realtimeSinceStartup;
				}
				else if (Time.realtimeSinceStartup - quietSince >= QuietSeconds)
				{
					float elapsed = Time.realtimeSinceStartup - startTime;
					Plugin.Log.LogInfo($"[SunHavenAssetOptimization] Sprites de decoração prontos após {elapsed:F1}s ({decorationCount} decorações).");
					yield break;
				}
			}
			else
			{
				quietSince = -1f;
			}

			yield return null;
		}

		if (VisualAssetLoadTracker.HasPendingLoads)
		{
			Plugin.Log.LogWarning($"[SunHavenAssetOptimization] Ainda restam {VisualAssetLoadTracker.PendingLoads} cargas visuais pendentes após {MaxSettleSeconds:F1}s ({decorationCount} decorações).");
		}
	}
}
