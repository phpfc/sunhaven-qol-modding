using System;
using System.IO;
using HarmonyLib;
using Wish;

namespace SunHavenSaveTools.Patches;

// Gatilhos por arquivo (em vez de atalho de teclado, que não deu pra confirmar funcionando
// no macOS): cria um arquivo vazio na pasta de comandos do plugin e o mod executa e apaga.
// Isso é checado dentro de Player.Update() via Harmony, e não no Update() do nosso próprio
// MonoBehaviour -- confirmamos com diagnóstico que o GameObject do plugin (BepInEx_Manager)
// é destruído durante a transição de "carregar jogo", então qualquer lógica que dependesse
// dele continuar vivo nunca rodaria depois desse ponto. Player.Update() já é a prova de que
// existe um objeto confiável e vivo durante o gameplay de verdade.
[HarmonyPatch(typeof(Player), "Update")]
internal static class Player_Update_FileTriggerPatch
{
	private static void Postfix()
	{
		if (Plugin.CommandsDir == null)
		{
			return;
		}

		try
		{
			RunIfTriggered("duplicatesave.trigger", "Duplicando save (gatilho por arquivo)...", SaveSlotCommands.DuplicateSave);
			RunIfTriggered("continue.trigger", "Continuando último personagem (gatilho por arquivo)...", ContinueCommand.ContinueLastCharacter);
		}
		catch (Exception ex)
		{
			Plugin.Log.LogError($"Erro checando gatilhos: {ex}");
		}
	}

	private static void RunIfTriggered(string fileName, string logMessage, Action action)
	{
		string path = Path.Combine(Plugin.CommandsDir, fileName);
		if (!File.Exists(path))
		{
			return;
		}

		File.Delete(path);
		Plugin.Log.LogInfo(logMessage);
		action();
	}
}
