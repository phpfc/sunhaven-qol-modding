using HarmonyLib;
using UnityEngine;
using Wish;

namespace SunHavenQoLFixes.Patches;

// Botão "Duplicar" de verdade em cada linha da tela de Load Game, ao lado do botão de
// deletar (mesmo prefab/estilo, só clonado e tingido de outra cor pra não confundir com
// apagar). Clona o save daquela linha específica pro próximo slot livre, do mesmo jeito que
// o comando /duplicatesave faz em jogo -- só que aqui dá pra duplicar qualquer save da lista,
// não só o que está ativo no momento.
[HarmonyPatch(typeof(SavePanel), nameof(SavePanel.SetupAsRegularPanel))]
internal static class SavePanel_SetupAsRegularPanel_DuplicateButtonPatch
{
	private static void Postfix(SavePanel __instance, GameSaveData saveData)
	{
		if (__instance.deleteButton == null)
		{
			return;
		}

		Transform existing = __instance.deleteButton.transform.parent.Find("DuplicateButton");
		if (existing != null)
		{
			UnityEngine.Object.DestroyImmediate(existing.gameObject);
		}

		GameObject clone = UnityEngine.Object.Instantiate(__instance.deleteButton.gameObject, __instance.deleteButton.transform.parent);
		clone.name = "DuplicateButton";

		RectTransform rt = clone.GetComponent<RectTransform>();
		RectTransform deleteRt = __instance.deleteButton.GetComponent<RectTransform>();
		rt.anchorMin = deleteRt.anchorMin;
		rt.anchorMax = deleteRt.anchorMax;
		rt.pivot = deleteRt.pivot;
		rt.sizeDelta = deleteRt.sizeDelta;
		rt.anchoredPosition = deleteRt.anchoredPosition + new Vector2(-24f, 0f);

		UnityEngine.UI.Image image = clone.GetComponent<UnityEngine.UI.Image>();
		if (image != null)
		{
			image.color = new Color(0.55f, 0.75f, 1f, 1f);
		}

		// RemoveAllListeners() não limpa listeners persistentes (configurados no editor, tipo
		// "abrir confirmação de deletar") -- eles vêm junto no clone. Destrói o Button e cria
		// um novo do zero pra garantir que só o nosso listener dispara.
		UnityEngine.Object.DestroyImmediate(clone.GetComponent<UnityEngine.UI.Button>());
		UnityEngine.UI.Button button = clone.AddComponent<UnityEngine.UI.Button>();
		button.targetGraphic = image;
		button.onClick.AddListener(delegate
		{
			SaveSlotCommands.DuplicateSaveEntry(saveData);
			SingletonBehaviour<GameSave>.Instance.SetupGameSaves(checkIfSetupGameSaves: false);
			__instance.GetComponentInParent<LoadCharacterMenu>()?.SetupSavePanels();
		});
	}
}
