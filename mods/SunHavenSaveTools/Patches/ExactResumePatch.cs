using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;
using Wish;

namespace SunHavenSaveTools.Patches;

// Ao carregar um personagem existente, MainMenuController.PlayGame() nunca olha pra posição
// real salva -- ele sempre manda o jogador pra um de poucos pontos fixos ("home") com base
// só na região (CharacterData.map), caindo na fazenda por padrão. Além disso,
// CharacterData.position/sceneID existem no esquema de save mas NUNCA são preenchidos com a
// posição real do jogador em nenhum lugar do jogo -- ninguém escreve neles.
// Dois patches:
//  1) GameSave.SavePlayerStats passa a gravar a cena e posição exatas a cada save.
//  2) ScenePortalManager.StartGame (o único método por onde PlayGame() manda o jogador pra
//     algum lugar) redireciona pra essa posição salva quando é um personagem que já passou do
//     tutorial -- em vez do ponto fixo que o jogo escolheria. Vida/mana já eram salvos e
//     restaurados corretamente (GameSave.SavePlayerStats/LoadPlayerStats); reforçamos a
//     chamada de LoadPlayerStats logo depois do load pra garantir que nada sobrescreve isso
//     no caminho até a fazenda.
// NPCs e mobs ao redor não são cobertos por este fix -- o jogo não persiste esse estado em
// lugar nenhum (nem inimigos "selvagens" fazem parte do sistema de save), então recriá-lo
// exigiria uma camada de persistência nova, fora do escopo de um patch pontual.
internal static class ExactResume
{
	internal static bool TryGetResumePoint(out Vector2 location, out string sceneToLoad)
	{
		location = default;
		sceneToLoad = null;

		if (!SingletonBehaviour<GameSave>.Instance.GetProgressBoolCharacter("Intro"))
		{
			return false;
		}

		CharacterData characterData = GameSave.CurrentCharacter;
		if (characterData == null)
		{
			return false;
		}

		if (characterData.position.x == 0f && characterData.position.y == 0f)
		{
			return false;
		}

		if (!SceneSettingsManager.Instance.sceneDictionary.TryGetValue(characterData.sceneID, out SceneSettings settings) || !settings)
		{
			return false;
		}

		location = new Vector2(characterData.position.x, characterData.position.y);
		sceneToLoad = settings.sceneName;
		return true;
	}
}

[HarmonyPatch(typeof(GameSave), nameof(GameSave.SavePlayerStats))]
internal static class GameSave_SavePlayerStats_CapturePositionPatch
{
	private static void Postfix(GameSave __instance)
	{
		if (!Player.Instance)
		{
			return;
		}

		Vector3 position = Player.Instance.transform.position;
		__instance.CurrentSave.characterData.sceneID = ScenePortalManager.ActiveSceneIndex;
		__instance.CurrentSave.characterData.position = new SerializedVector2(position.x, position.y);
	}
}

[HarmonyPatch(typeof(ScenePortalManager), nameof(ScenePortalManager.StartGame))]
internal static class ScenePortalManager_StartGame_ResumePatch
{
	private static void Prefix(ref Vector2 location, ref string sceneToLoad, ref UnityAction onComplete)
	{
		if (!ExactResume.TryGetResumePoint(out Vector2 resumeLocation, out string resumeScene))
		{
			return;
		}

		location = resumeLocation;
		sceneToLoad = resumeScene;
		UnityAction previousOnComplete = onComplete;
		onComplete = delegate
		{
			SingletonBehaviour<GameSave>.Instance.LoadPlayerStats();
			previousOnComplete?.Invoke();
		};
		Plugin.Log.LogInfo($"Retomando na posição salva: cena \"{resumeScene}\" @ {resumeLocation}");
	}
}
