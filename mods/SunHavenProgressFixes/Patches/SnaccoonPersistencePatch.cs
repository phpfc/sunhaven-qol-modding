using HarmonyLib;
using Wish;

namespace SunHavenProgressFixes.Patches;

// Todo progress flag de bloqueio de caminho por Snaccoon segue o padrão "<Local>Snaccoon"
// (ex: BeachBridgeSnaccoon, BlockFarmSnaccoon, QuarrySnaccoon...) — confirmado em ProgressID.cs.
// Flags do Festival do Snaccoon (SnaccoonFestival*, SnaccoonMail*, SnaccoonDLC) NÃO terminam em
// "Snaccoon" e continuam resetando normalmente todo ano, como pretendido pelo jogo.
internal static class SnaccoonProgress
{
	internal static bool IsPathBlockerFlag(string progressID)
	{
		return progressID != null && progressID.EndsWith("Snaccoon");
	}
}

[HarmonyPatch(typeof(GameSave), nameof(GameSave.SetProgressBoolWorld))]
internal static class GameSave_SetProgressBoolWorld_SnaccoonPatch
{
	private static bool Prefix(GameSave __instance, string progressID, bool value)
	{
		if (value || !SnaccoonProgress.IsPathBlockerFlag(progressID))
			return true;

		if (__instance.CurrentWorld != null && __instance.GetProgressBoolWorld(progressID))
		{
			Plugin.Log.LogInfo($"Bloqueio de Snaccoon mantido liberado (mundo): {progressID}");
			return false;
		}

		return true;
	}
}

[HarmonyPatch(typeof(GameSave), nameof(GameSave.SetProgressBoolCharacter))]
internal static class GameSave_SetProgressBoolCharacter_SnaccoonPatch
{
	private static bool Prefix(GameSave __instance, string progressID, bool value)
	{
		if (value || !SnaccoonProgress.IsPathBlockerFlag(progressID))
			return true;

		if (__instance.GetProgressBoolCharacter(progressID))
		{
			Plugin.Log.LogInfo($"Bloqueio de Snaccoon mantido liberado (personagem): {progressID}");
			return false;
		}

		return true;
	}
}
