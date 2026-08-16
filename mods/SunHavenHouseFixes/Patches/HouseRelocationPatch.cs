using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Wish;

namespace SunHavenHouseFixes.Patches;

// Demolir uma casa deveria ser "pegar e mudar de lugar", não "perder tudo e recomeçar do
// zero". Duas mudanças, encadeadas:
//  1) HouseDemoKit.DeleteHouseObjects nunca roda -- o conteúdo interno (móveis, baús, tudo)
//     sobrevive à demolição. (WorldController.SetPrePlacedDecorations continua sendo chamado
//     logo depois, mas o fix de duplicação de mobília já garante que isso não recoloca nada.)
//  2) O meta da casa (tier de upgrade, cores customizadas, NPC casado) é capturado no momento
//     da demolição e reinjetado na próxima casa colocada, no exato ponto em que o jogo decide
//     "esta é uma casa nova, sem meta anterior" -- ela passa a carregar o meta salvo como se
//     fosse a casa antiga sendo restaurada.
// Assume o slot de casa padrão (playerNumber 0), que é o caso single-player.
internal static class HouseRelocation
{
	private static readonly Dictionary<int, byte[]> PendingSnapshots = new Dictionary<int, byte[]>();

	internal static void Stash(int playerNumber, byte[] meta)
	{
		if (meta != null && meta.Length > 0)
		{
			PendingSnapshots[playerNumber] = meta;
		}
	}

	internal static bool TryConsume(int playerNumber, out byte[] meta)
	{
		if (PendingSnapshots.TryGetValue(playerNumber, out meta))
		{
			PendingSnapshots.Remove(playerNumber);
			return true;
		}
		meta = null;
		return false;
	}
}

[HarmonyPatch(typeof(HouseDemoKit), "DestroyHouse")]
internal static class HouseDemoKit_DestroyHouse_SnapshotPatch
{
	private static readonly FieldInfo CurrentDecorationField =
		AccessTools.Field(typeof(Selectable<Building>), "_currentDecoration");

	private static void Prefix(HouseDemoKit __instance)
	{
		if (CurrentDecorationField.GetValue(__instance) is PlayerHouse playerHouse)
		{
			playerHouse.SaveMeta();
			HouseRelocation.Stash(playerHouse.PlayerNumber, playerHouse.meta);
			Plugin.Log.LogInfo($"Estado da casa (tier/cores) salvo pra reaplicar na próxima que for colocada: playerNumber={playerHouse.PlayerNumber}");
		}
	}
}

[HarmonyPatch(typeof(HouseDemoKit), "DeleteHouseObjects", new[] { typeof(int) })]
internal static class HouseDemoKit_DeleteHouseObjects_Patch
{
	private static bool Prefix()
	{
		return false;
	}
}

[HarmonyPatch(typeof(PlayerHouse), nameof(PlayerHouse.SetMeta))]
internal static class PlayerHouse_SetMeta_RestorePatch
{
	private static void Prefix(DecorationPositionData decorationData)
	{
		if (decorationData.meta != null && decorationData.meta.Length > 0)
		{
			return;
		}
		if (HouseRelocation.TryConsume(0, out var snapshot))
		{
			decorationData.meta = snapshot;
		}
	}
}

// O aviso original diz que tudo será perdido e os upgrades zerados -- não é mais verdade
// com os patches acima, então o texto precisa refletir o novo comportamento.
[HarmonyPatch(typeof(PlayerHouse), nameof(PlayerHouse.DemolitionText), MethodType.Getter)]
internal static class PlayerHouse_DemolitionText_Patch
{
	private static void Postfix(ref string __result)
	{
		__result = "Are you sure you want to demolish this house? It will be picked up and its contents and upgrades will be preserved for the next one you place.";
	}
}
