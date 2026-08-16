using HarmonyLib;
using Wish;

namespace SunHavenHouseFixes.Patches;

// WorldController.SetPrePlacedDecorations(int scene) espalha a mobília padrão da casa
// (janela, mesa, cama, velas) sem nunca checar a flag "Preplaced"+cena que ele mesmo seta
// no final -- diferente dos blocos de decorações "extras" logo abaixo, que checam certinho.
// Esse método só é chamado de um lugar no jogo inteiro: HouseDemoKit.DestroyHouse(), que roda
// toda vez que o jogador demole uma casa. Como a flag nunca é resetada na demolição, cada
// demolição + reconstrução espalha um conjunto novo de mobília padrão de graça.
// O patch reintroduz a mesma checagem que os blocos de "extras" já fazem: se a cena já
// recebeu a mobília padrão alguma vez, não espalha de novo.
[HarmonyPatch(typeof(WorldController), nameof(WorldController.SetPrePlacedDecorations), new[] { typeof(int) })]
internal static class WorldController_SetPrePlacedDecorations_Patch
{
	private static bool Prefix(int scene)
	{
		if (!SceneSettingsManager.Instance.sceneDictionary.TryGetValue(scene, out var settings) || !settings)
			return true;

		string version = (settings.version == 0) ? "" : settings.version.ToString();
		string progressId = "Preplaced" + scene + version;

		if (SingletonBehaviour<GameSave>.Instance.GetProgressBoolWorld(progressId))
		{
			Plugin.Log.LogInfo($"Mobília padrão da cena {scene} já existia -- duplicação evitada.");
			return false;
		}

		return true;
	}
}
