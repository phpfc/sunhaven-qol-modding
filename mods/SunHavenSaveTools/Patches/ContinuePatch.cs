using System.Reflection;
using HarmonyLib;
using QFSW.QC;
using TMPro;
using UnityEngine;
using Wish;

namespace SunHavenSaveTools.Patches;

// O jogo já tem toda a infraestrutura de um botão "Continue" pronta em Wish.LastCharacterPlayed
// (ShouldShowContinueButton/GetLastCharacterPlayedIndex leem um arquivo "LastCharacterPlayed.info"
// e funcionam perfeitamente) -- só que NADA no jogo chama SetLastCharacterPlayedIndex() pra
// escrever esse arquivo (o método é um corpo vazio), e nenhuma tela usa esse dado. Ou seja: o
// "Continue" foi implementado pela metade e nunca ligado a lugar nenhum.
// Três patches:
//  1) Toda vez que MainMenuController.PlayGame() termina (novo personagem OU carregar um
//     existente), gravamos "esse foi o último jogado" -- reaproveitando os métodos privados
//     que já existem e já fazem isso certinho, só nunca eram chamados.
//  2) Um botão "Continue" de verdade na tela inicial, clonado do botão "Play" já existente
//     (mesmo estilo visual do jogo), inserido antes dele na lista PlayButtons. Fica
//     escondido quando não há personagem recente pra continuar.
//  3) O comando de console /continue continua existindo como atalho alternativo.
[HarmonyPatch(typeof(MainMenuController), nameof(MainMenuController.PlayGame), new System.Type[0])]
internal static class MainMenuController_PlayGame_TrackLastPlayed_Patch
{
	private static readonly MethodInfo CreateNewLastPlayDetailsMethod =
		AccessTools.Method(typeof(LastCharacterPlayed), "CreateNewLastPlayDetails");

	private static void Postfix()
	{
		CreateNewLastPlayDetailsMethod.Invoke(null, null);
	}
}

// Bug próprio do jogo: LastCharacterPlayed.LastTimePlayedDetails (propriedade estática) nunca
// é inicializada com uma instância -- ShouldShowContinueButton()/GetLastCharacterPlayedIndex()
// escrevem "LastTimePlayedDetails.characterIndex = -1" como primeira linha, o que estoura
// NullReferenceException toda vez que roda antes de qualquer outra coisa ter inicializado essa
// propriedade (ou seja: sempre, já que nada no jogo faz isso). Garante uma instância antes de
// deixar os métodos originais rodarem.
[HarmonyPatch(typeof(LastCharacterPlayed))]
internal static class LastCharacterPlayed_EnsureInitialized_Patch
{
	private static readonly PropertyInfo LastTimePlayedDetailsProperty =
		AccessTools.Property(typeof(LastCharacterPlayed), "LastTimePlayedDetails");

	private static void EnsureInitialized()
	{
		if (LastTimePlayedDetailsProperty.GetValue(null) == null)
		{
			LastTimePlayedDetailsProperty.SetValue(null, new LastPlayDetails());
		}
	}

	[HarmonyPrefix]
	[HarmonyPatch(nameof(LastCharacterPlayed.ShouldShowContinueButton))]
	private static void BeforeShouldShowContinueButton()
	{
		EnsureInitialized();
	}

	[HarmonyPrefix]
	[HarmonyPatch(nameof(LastCharacterPlayed.GetLastCharacterPlayedIndex))]
	private static void BeforeGetLastCharacterPlayedIndex()
	{
		EnsureInitialized();
	}
}

[HarmonyPatch(typeof(MainMenuController), nameof(MainMenuController.HomeMenu))]
internal static class MainMenuController_HomeMenu_ContinueButtonPatch
{
	private static void Postfix(MainMenuController __instance)
	{
		try
		{
			if (__instance.homeMenu == null)
			{
				Plugin.Log.LogWarning("[Continue] homeMenu é null.");
				return;
			}

			Transform playButtons = __instance.homeMenu.transform.Find("[PCHomeMenu]/PlayButtons");
			if (playButtons == null)
			{
				Plugin.Log.LogWarning("[Continue] Não achei PCHomeMenu/PlayButtons.");
				return;
			}

			Transform continueButton = playButtons.Find("ContinueButton");
			if (continueButton == null)
			{
				Transform playButton = playButtons.Find("PlayButton");
				if (playButton == null)
				{
					Plugin.Log.LogWarning("[Continue] Não achei PlayButton pra clonar.");
					return;
				}

				GameObject clone = UnityEngine.Object.Instantiate(playButton.gameObject, playButtons);
				clone.name = "ContinueButton";
				clone.transform.SetSiblingIndex(playButton.GetSiblingIndex());

				TextMeshProUGUI tmp = clone.GetComponentInChildren<TextMeshProUGUI>();
				if (tmp != null)
				{
					tmp.text = "Continue";
				}

				// RemoveAllListeners() só limpa listeners de script -- os persistentes
				// (configurados no editor, tipo "abrir seleção de modo") vêm junto no clone e
				// continuam disparando. Só dá pra garantir um clique limpo destruindo o
				// componente Button e criando um novo do zero.
				UnityEngine.UI.Image targetImage = clone.GetComponent<UnityEngine.UI.Image>();
				UnityEngine.Object.DestroyImmediate(clone.GetComponent<UnityEngine.UI.Button>());
				UnityEngine.UI.Button button = clone.AddComponent<UnityEngine.UI.Button>();
				button.targetGraphic = targetImage;
				button.onClick.AddListener(ContinueCommand.ContinueLastCharacter);

				// A lista de botões cresce pra baixo a partir do topo do container; um botão
				// a mais empurra o conteúdo pra dentro do espaço dos ícones sociais/Exit, que
				// ficam ancorados embaixo com posição fixa. Aumenta a altura do container pra
				// abrir espaço (o pivot embaixo faz isso crescer pra cima, sem mexer no rodapé).
				RectTransform playButtonsRect = playButtons.GetComponent<RectTransform>();
				RectTransform playButtonRect = playButton.GetComponent<RectTransform>();
				playButtonsRect.sizeDelta += new Vector2(0f, playButtonRect.sizeDelta.y + 8f);

				continueButton = clone.transform;
				Plugin.Log.LogInfo("[Continue] Botão clonado e criado.");
			}

			bool shouldShow = LastCharacterPlayed.ShouldShowContinueButton();
			continueButton.gameObject.SetActive(shouldShow);
			Plugin.Log.LogInfo($"[Continue] Visível={shouldShow}");
		}
		catch (System.Exception ex)
		{
			Plugin.Log.LogError($"[Continue] Erro: {ex}");
		}
	}
}

internal static class ContinueCommand
{
	[Command("continue", "Carrega o último personagem jogado (equivalente a um botão Continue).")]
	public static void ContinueLastCharacter()
	{
		if (Player.Instance)
		{
			Debug.LogError("[SunHavenSaveTools] Já tem um personagem em jogo.");
			return;
		}

		if (!LastCharacterPlayed.ShouldShowContinueButton())
		{
			Debug.LogError("[SunHavenSaveTools] Nenhum personagem jogado recentemente.");
			return;
		}

		int index = LastCharacterPlayed.GetLastCharacterPlayedIndex();
		MainMenuController.Instance.PlayGame(index);
	}
}
