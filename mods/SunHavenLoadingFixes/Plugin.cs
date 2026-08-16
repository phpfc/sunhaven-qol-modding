using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using SunHavenLoadingFixes.Patches;

namespace SunHavenLoadingFixes;

[BepInPlugin(PluginGuid, PluginName, PluginVersion)]
public class Plugin : BaseUnityPlugin
{
	public const string PluginGuid = "com.pedrofranca.sunhaven.loadingfixes";
	public const string PluginName = "Sun Haven Loading Fixes";
	public const string PluginVersion = "1.0.0";

	internal static ManualLogSource Log;

	private void Awake()
	{
		Log = Logger;
		Harmony.CreateAndPatchAll(typeof(Plugin).Assembly, PluginGuid);
		ItemIconLoadTrackingFix.Apply();

		Log.LogInfo($"{PluginName} v{PluginVersion} carregado.");
	}
}
