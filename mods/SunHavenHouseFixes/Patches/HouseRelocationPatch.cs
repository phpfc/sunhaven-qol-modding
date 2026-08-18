using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Wish;

namespace SunHavenHouseFixes.Patches;

// Demolir um building (casa, workshop, celeiro, curral, armazém, jardim, galpão...) deveria
// ser "pegar e mudar de lugar", não "perder tudo e recomeçar do zero".
//
// Isso NÃO é específico de casa, apesar do nome do arquivo: HouseDemoKit é o único mecanismo
// de demolição do jogo pra QUALQUER building (confirmado lendo HouseDemoKit.cs -- ele só
// conhece o tipo base Building, nunca PlayerHouse), e os 9 tipos de building do jogo
// (PlayerHouse, Workshop, Coop, Barn, Warehouse, Garden, Shed, WithergateWorkshop,
// NelvariWorkshop) seguem todos o mesmo padrão: SetMeta/SaveMeta/DemolitionText são virtuais
// em Decoration/Building, e cada subclasse serializa seu próprio struct de dados (HouseData,
// WorkshopData, ...) via ZeroFormatterSerializer. A primeira versão deste patch só cobria
// PlayerHouse -- qualquer outro tipo de building demolido caía direto no comportamento
// original do jogo (perde tudo), porque nada aqui reconhecia essas outras 8 classes.
//
// Três mudanças, encadeadas:
//  1) HouseDemoKit.DeleteHouseObjects nunca roda -- o conteúdo interno (móveis, baús, tudo)
//     sobrevive à demolição, pra qualquer tipo de building. (WorldController.SetPrePlacedDecorations
//     continua sendo chamado logo depois, mas o fix de duplicação de mobília já garante que isso
//     não recoloca nada.) Esse patch já era genérico -- DeleteHouseObjects é um método estático
//     que não sabe nem precisa saber o tipo concreto do building.
//  2) O meta do building (tier, cores, upgrades -- o que a subclasse guardar) é capturado no
//     momento da demolição e reinjetado no próximo building do MESMO TIPO colocado, no ponto
//     em que o jogo decide "isto é um building novo, sem meta anterior". A chave do snapshot
//     pendente é só o nome do tipo (BuildingName) -- não dá pra saber de antemão qual vai ser
//     o "PlayerNumber"/slot do próximo building antes dele ser colocado (o campo só é
//     preenchido quando SetMeta roda), então, como na versão anterior (que assumia sempre o
//     slot 0), isto assume que só há uma demolição pendente por tipo de cada vez: demolir dois
//     workshops antes de colocar qualquer um dos dois de volta faz o segundo snapshot
//     sobrescrever o primeiro.
//  3) O aviso de demolição é reescrito dinamicamente usando Building.BuildingName, então
//     continua nomeando o tipo certo ("Are you sure you want to demolish this workshop?...")
//     em vez de um texto fixo de casa. DemolitionText não pode ser interceptado numa única
//     classe (nenhuma subclasse chama base.DemolitionText -- cada uma substitui o getter
//     inteiro), então este patch usa TargetMethods() pra colar em cada uma das 9 subclasses.
internal static class BuildingRelocation
{
	private static readonly Dictionary<string, byte[]> PendingSnapshots = new Dictionary<string, byte[]>();

	internal static void Stash(string buildingName, byte[] meta)
	{
		if (meta != null && meta.Length > 0)
		{
			PendingSnapshots[buildingName] = meta;
		}
	}

	internal static bool TryConsume(string buildingName, out byte[] meta)
	{
		if (PendingSnapshots.TryGetValue(buildingName, out meta))
		{
			PendingSnapshots.Remove(buildingName);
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
		if (CurrentDecorationField.GetValue(__instance) is Building building)
		{
			building.SaveMeta();
			BuildingRelocation.Stash(building.BuildingName, building.meta);
			Plugin.Log.LogInfo($"Estado do building (tier/cores/upgrades) salvo pra reaplicar no próximo \"{building.BuildingName}\" colocado.");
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

[HarmonyPatch(typeof(Decoration), nameof(Decoration.SetMeta))]
internal static class Decoration_SetMeta_RestorePatch
{
	private static void Prefix(Decoration __instance, DecorationPositionData decorationData)
	{
		if (decorationData.meta != null && decorationData.meta.Length > 0)
		{
			return;
		}
		if (__instance is not Building building)
		{
			return;
		}
		if (BuildingRelocation.TryConsume(building.BuildingName, out var snapshot))
		{
			decorationData.meta = snapshot;
		}
	}
}

// O aviso original diz que tudo será perdido -- não é mais verdade com os patches acima, então
// o texto precisa refletir o novo comportamento, pra qualquer um dos 9 tipos de building.
[HarmonyPatch]
internal static class Building_DemolitionText_Patch
{
	private static readonly Type[] RelocatableBuildingTypes =
	{
		typeof(PlayerHouse), typeof(Workshop), typeof(Coop), typeof(Barn),
		typeof(Warehouse), typeof(Garden), typeof(Shed),
		typeof(WithergateWorkshop), typeof(NelvariWorkshop),
	};

	private static IEnumerable<MethodBase> TargetMethods()
	{
		foreach (Type type in RelocatableBuildingTypes)
		{
			yield return AccessTools.PropertyGetter(type, nameof(Building.DemolitionText));
		}
	}

	private static void Postfix(Building __instance, ref string __result)
	{
		string name = string.IsNullOrEmpty(__instance.BuildingName) ? "building" : __instance.BuildingName.ToLowerInvariant();
		__result = $"Are you sure you want to demolish this {name}? It will be picked up and its contents and upgrades will be preserved for the next one you place.";
	}
}
