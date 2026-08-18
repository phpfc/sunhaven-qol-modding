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
//
// Mais duas mudanças, descobertas investigando o pedido de mover animais/pets junto:
//  4) Building.CurrentlyPlacedBuildings (o HashSet que EnsureNewBuilding usa, em 7 dos 9 tipos,
//     pra escolher um número/slot livre -- confirmado por grep, só PlayerHouse e Barn não usam)
//     nunca libera um número individual na demolição, só é zerado inteiro em ScenePortalManager
//     (no load do mundo). Sem isso, colocar o mesmo tipo de volta NA MESMA sessão (sem
//     recarregar o save) pega um número -- e portanto um índice de cena, já que
//     Decorations/animals/pets são todos indexados por cena -- diferente do que tinha o
//     conteúdo salvo. Ou seja: sem este fix, os patches 1-2 preservam os dados certinho, mas o
//     jogador nunca vê o resultado, porque o building novo aponta pra uma cena vazia enquanto
//     o conteúdo salvo fica preso na cena antiga, órfã. O patch libera o número no início da
//     demolição -- remover de um HashSet que talvez nem contenha o número (tipos que não usam
//     EnsureNewBuilding) é inofensivo.
//  5) Só com a cena garantida estável (item 4) faz sentido reconsiderar o bloqueio "não pode
//     demolir com animal/pet dentro" (NPCManager.Instance.animals/.pets, checados dentro do
//     próprio HouseDemoKit.DestroyHouse antes de mais nada rodar): ele existe porque, no jogo
//     original, demolir realmente perdia tudo -- incluindo o bicho, que ficaria preso numa cena
//     inacessível pra sempre. Com os fixes acima esse risco não existe mais: o animal/pet só
//     precisa continuar registrado com o mesmo índice de cena, que volta a existir assim que o
//     mesmo tipo de building for colocado de novo -- igual às decorações, sem precisar
//     reposicionar nada (confirmado lendo NPCManager.ManageGraphicsForAllAnimalNPC/PetNPC: a
//     única coisa que a comparação de cena controla é ativar/desativar o GameObject, que já é
//     DontDestroyOnLoad e nunca é recriado). O patch esconde temporariamente qualquer
//     animal/pet da(s) cena(s) do building sendo demolido (Prefix, antes do método original
//     rodar, pra ele não achar nada pra bloquear) e devolve os dois dicionários ao estado
//     normal logo depois (Postfix) -- não reimplementa a lógica de demolição do jogo nem
//     mexe na posição deles, só evita que a checagem original barre uma demolição que agora é
//     seguro completar.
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

	// As mesmas 3 chamadas de Building.SceneToLoad(i, playerNumber) que HouseDemoKit.DestroyHouse
	// já faz pra achar quais cenas checar animais/pets -- replicado aqui porque esse cálculo é
	// só uma variável local dentro do método original, não dá pra interceptar isolado.
	internal static HashSet<int> SceneIndices(Building building)
	{
		var indices = new HashSet<int>();
		for (int tier = 1; tier <= 3; tier++)
		{
			string key = building.SceneToLoad(tier, building.PlayerNumber);
			if (SceneSettingsManager.Instance.sceneIndexDictionary.TryGetValue(key, out int index))
			{
				indices.Add(index);
			}
		}
		return indices;
	}
}

[HarmonyPatch(typeof(HouseDemoKit), "DestroyHouse")]
internal static class HouseDemoKit_DestroyHouse_SnapshotPatch
{
	private static readonly FieldInfo CurrentDecorationField =
		AccessTools.Field(typeof(Selectable<Building>), "_currentDecoration");

	// Preenchido no Prefix, consumido e limpo no Postfix -- DestroyHouse é síncrono (sem
	// coroutine/await no meio, confirmado lendo o método inteiro), então não tem risco de
	// outro código (ex.: o Update() que ativa/desativa gráficos de animais/pets) rodar entre
	// os dois e ver esse estado intermediário.
	private static Dictionary<AnimalPositionData, Animal> _hiddenAnimals;
	private static Dictionary<PetPositionData, Pet> _hiddenPets;

	private static void Prefix(HouseDemoKit __instance)
	{
		_hiddenAnimals = null;
		_hiddenPets = null;

		if (CurrentDecorationField.GetValue(__instance) is not Building building)
		{
			return;
		}

		building.SaveMeta();
		BuildingRelocation.Stash(building.BuildingName, building.meta);
		Plugin.Log.LogInfo($"Estado do building (tier/cores/upgrades) salvo pra reaplicar no próximo \"{building.BuildingName}\" colocado.");

		if (Building.CurrentlyPlacedBuildings.TryGetValue(building.BuildingName, out HashSet<int> placedNumbers))
		{
			placedNumbers.Remove(building.PlayerNumber);
		}

		HashSet<int> sceneIndices = BuildingRelocation.SceneIndices(building);
		if (sceneIndices.Count == 0)
		{
			return;
		}

		_hiddenAnimals = ExtractMatchingScene(SingletonBehaviour<NPCManager>.Instance.animals, sceneIndices, a => a.scene);
		_hiddenPets = ExtractMatchingScene(SingletonBehaviour<NPCManager>.Instance.pets, sceneIndices, p => p.scene);
		if (_hiddenAnimals.Count > 0 || _hiddenPets.Count > 0)
		{
			Plugin.Log.LogInfo($"{_hiddenAnimals.Count} animal(is) e {_hiddenPets.Count} pet(s) temporariamente ocultos da checagem de demolição (permanecem na mesma cena, preservados).");
		}
	}

	private static void Postfix()
	{
		RestoreAll(SingletonBehaviour<NPCManager>.Instance.animals, _hiddenAnimals);
		RestoreAll(SingletonBehaviour<NPCManager>.Instance.pets, _hiddenPets);
		_hiddenAnimals = null;
		_hiddenPets = null;
	}

	private static Dictionary<TKey, TValue> ExtractMatchingScene<TKey, TValue>(Dictionary<TKey, TValue> source, HashSet<int> sceneIndices, Func<TKey, int> sceneOf)
	{
		var extracted = new Dictionary<TKey, TValue>();
		foreach (TKey key in new List<TKey>(source.Keys))
		{
			if (sceneIndices.Contains(sceneOf(key)))
			{
				extracted[key] = source[key];
				source.Remove(key);
			}
		}
		return extracted;
	}

	private static void RestoreAll<TKey, TValue>(Dictionary<TKey, TValue> destination, Dictionary<TKey, TValue> extracted)
	{
		if (extracted == null)
		{
			return;
		}
		foreach (KeyValuePair<TKey, TValue> pair in extracted)
		{
			destination[pair.Key] = pair.Value;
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
