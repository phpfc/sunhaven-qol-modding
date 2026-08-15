using System.IO;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using SunHavenQoLFixes.Patches;

namespace SunHavenQoLFixes;

[BepInPlugin(PluginGuid, PluginName, PluginVersion)]
public class Plugin : BaseUnityPlugin
{
	public const string PluginGuid = "com.pedrofranca.sunhavenqolfixes";
	public const string PluginName = "Sun Haven QoL Fixes";
	public const string PluginVersion = "0.1.0";

	internal static ManualLogSource Log;

	// Pasta de gatilhos por arquivo -- ver Patches/FileTriggerCommandsPatch.cs pra entender
	// por que isso é checado via Harmony (Player.Update) em vez do Update() deste MonoBehaviour:
	// o GameObject do próprio plugin (BepInEx_Manager) é destruído no meio da transição de
	// "carregar jogo" -- confirmado com diagnóstico (OnDestroy chamado antes da cena terminar
	// de carregar). Os patches Harmony continuam funcionando porque não dependem desse objeto
	// continuar vivo, só de terem sido aplicados uma vez no Awake.
	internal static string CommandsDir;

	private void Awake()
	{
		Log = Logger;
		Harmony.CreateAndPatchAll(typeof(Plugin).Assembly, PluginGuid);
		ItemIconLoadTrackingFix.Apply();

		CommandsDir = Path.Combine(Path.GetDirectoryName(Info.Location) ?? ".", "commands");
		Directory.CreateDirectory(CommandsDir);

		Log.LogInfo($"{PluginName} v{PluginVersion} carregado. Pasta de comandos: {CommandsDir}");
	}
}
