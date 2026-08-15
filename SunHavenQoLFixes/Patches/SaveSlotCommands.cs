using QFSW.QC;
using UnityEngine;
using Wish;

namespace SunHavenQoLFixes.Patches;

// A pasta de saves já suporta N arquivos por nome de personagem: characterIndex > 0 vira
// "Nome1.save", "Nome2.save" etc (SaveLoadingSystem.HandleNewCharacterPath, usado quando
// newCharacter=true). O jogo só nunca expôs uma forma de duplicar o save ATUAL como um novo
// slot carregável -- só cria índices novos ao criar um personagem do zero.
// Este comando (usa o Quantum Console que já vem no jogo -- normalmente aberto com "~" ou "/")
// escreve o save atual como se fosse um personagem novo (o próprio jogo escolhe o próximo
// índice livre e serializa tudo), e então devolve o characterIndex/fileName em memória pro
// valor original -- assim a sessão atual continua salvando no arquivo de sempre, e só a cópia
// em disco fica com o índice novo.
internal static class SaveSlotCommands
{
	[Command("duplicatesave", "Clona o save atual num novo slot carregável (mesmo progresso, arquivo separado).")]
	public static void DuplicateSave()
	{
		GameSave gameSave = SingletonBehaviour<GameSave>.Instance;
		if (gameSave == null || gameSave.CurrentSave == null)
		{
			Debug.LogError("[SunHavenQoLFixes] Nenhum save carregado -- entre no jogo antes de usar /duplicatesave.");
			return;
		}

		gameSave.SaveGame();
		DuplicateSaveEntry(gameSave.CurrentSave);
	}

	// Usado tanto pelo comando acima (save da sessão atual) quanto pelo botão "Duplicar" na
	// tela de Load Game (save de qualquer linha da lista, mesmo sem estar em jogo).
	internal static void DuplicateSaveEntry(GameSaveData data)
	{
		byte originalIndex = data.characterData.characterIndex;
		string originalFileName = data.fileName;
		try
		{
			SaveLoadingSystem.WriteCharacterToFile(data, newCharacter: true);
			Debug.Log($"[SunHavenQoLFixes] Save duplicado como slot {data.characterData.characterIndex} (arquivo: {data.fileName}). Vai aparecer como um save separado na tela de Load Game.");
		}
		finally
		{
			data.characterData.characterIndex = originalIndex;
			data.fileName = originalFileName;
		}
	}
}
