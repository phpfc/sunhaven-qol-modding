using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine.Events;
using Wish;

namespace SunHavenProgressFixes.Patches;

// Uma vez que o jogador dá uma chave de um tier (Adamant/Mithril/Sunite) pra Wilt, aquele tier
// fica liberado pra sempre: a Wilt para de pedir a chave e passa a perguntar direto qual veio
// o jogador quer entrar. A conversa de abertura da Wilt (D05, "quero entrar" / "o que é este
// lugar" / "até mais") não é tocada -- só o sub-menu de escolha de chave (D08) é substituído
// por um menu de escolha de veio, que reaproveita o mecanismo real de diálogo do jogo
// (Cutscene.DialogueSingle via reflexão, já que é protected) em vez de reescrever a UI.
internal static class WiltKeyOncePerTier
{
	private static readonly int[] KeyItemIds = { ItemID.AdamantKey, ItemID.MithrilKey, ItemID.SuniteKey };
	private static readonly string[] VeinNames = { "Adamant Vein", "Mithril Vein", "Sunite Vein" };

	private static readonly MethodInfo DialogueSingleMethod = AccessTools.Method(
		typeof(Cutscene), "DialogueSingle", new[] { typeof(string), typeof(List<(string, UnityAction)>), typeof(bool) });

	private static readonly MethodInfo DialogueSingleNoResponseMethod = AccessTools.Method(
		typeof(Cutscene), "DialogueSingleNoResponse", new[] { typeof(string), typeof(bool) });

	private static readonly MethodInfo EnterMinesMethod =
		AccessTools.Method(typeof(WiltMinesCutscene), "EnterMines", new[] { typeof(int) });

	private static readonly FieldInfo WiltInteractField =
		AccessTools.Field(typeof(WiltMinesCutscene), "wiltInteract");

	private static string ProgressIdFor(int keyType) => $"QoLFixes_NelVariKeyTier{keyType}Unlocked";

	internal static bool IsTierUnlocked(int keyType) =>
		SingletonBehaviour<GameSave>.Instance.GetProgressBoolCharacter(ProgressIdFor(keyType));

	internal static void UnlockTier(int keyType) =>
		SingletonBehaviour<GameSave>.Instance.SetProgressBoolCharacter(ProgressIdFor(keyType), true);

	internal static int KeyItemFor(int keyType) => KeyItemIds[keyType];

	private static bool CanEnter(int keyType) =>
		IsTierUnlocked(keyType) || Player.Instance.Inventory.HasEnough(KeyItemFor(keyType), 1);

	internal static IEnumerator LevelSelectDialogue(WiltMinesCutscene instance)
	{
		int selected = -1;
		var options = new List<(string, UnityAction)>();
		for (int i = 0; i < 3; i++)
		{
			int keyType = i;
			string label = VeinNames[keyType];
			if (!CanEnter(keyType))
			{
				label = "<color=\"red\">" + label;
			}
			options.Add((label, () => selected = keyType));
		}
		options.Add(("Not today.", () => selected = 3));

		yield return DialogueSingleMethod.Invoke(instance, new object[]
		{
			"Pick a vein, and I'll open the way.", options, false
		});

		if (selected < 0 || selected == 3)
		{
			yield break;
		}

		if (!CanEnter(selected))
		{
			yield return DialogueSingleNoResponseMethod.Invoke(instance, new object[]
			{
				$"You'll need an {VeinNames[selected].Replace(" Vein", " Key")} for that vein.", false
			});
			yield return LevelSelectDialogue(instance);
			yield break;
		}

		var wiltInteract = (WiltMinesInteract)WiltInteractField.GetValue(instance);
		wiltInteract.EndInteract(0);
		EnterMinesMethod.Invoke(instance, new object[] { selected });
	}
}

[HarmonyPatch(typeof(WiltMinesCutscene), "GiveKey")]
internal static class WiltMinesCutscene_GiveKey_Patch
{
	private static bool Prefix(WiltMinesCutscene __instance, ref IEnumerator __result)
	{
		__result = WiltKeyOncePerTier.LevelSelectDialogue(__instance);
		return false;
	}
}

[HarmonyPatch(typeof(WiltMinesCutscene), "DetermineMineSize")]
internal static class WiltMinesCutscene_DetermineMineSize_Patch
{
	// private string DetermineMineSize(int keyType)
	private static void Prefix(int keyType)
	{
		if (!WiltKeyOncePerTier.IsTierUnlocked(keyType))
			return;

		// sendNotification: false -- não queremos um popup de "+1 Chave" aparecendo do nada
		// um instante antes dela ser consumida de volta pelo método original.
		Player.Instance.Inventory.AddItem(WiltKeyOncePerTier.KeyItemFor(keyType), 1, sendNotification: false);
	}
}

[HarmonyPatch(typeof(WiltMinesCutscene), "EnterMines")]
internal static class WiltMinesCutscene_EnterMines_Patch
{
	// private void EnterMines(int keyType)
	private static void Postfix(int keyType)
	{
		if (WiltKeyOncePerTier.IsTierUnlocked(keyType))
			return;

		WiltKeyOncePerTier.UnlockTier(keyType);
		Plugin.Log.LogInfo($"Veio da mina Nel'Vari liberado permanentemente: {keyType}");
	}
}
