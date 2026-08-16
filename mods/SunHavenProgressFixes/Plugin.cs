using BepInEx;
using BepInEx.Logging;
using HarmonyLib;

namespace SunHavenProgressFixes;

[BepInPlugin(PluginGuid, PluginName, PluginVersion)]
public class Plugin : BaseUnityPlugin
{
	public const string PluginGuid = "com.pedrofranca.sunhaven.progressfixes";
	public const string PluginName = "Sun Haven Progress Fixes";
	public const string PluginVersion = "1.0.0";

	internal static ManualLogSource Log;

	private void Awake()
	{
		Log = Logger;
		Harmony.CreateAndPatchAll(typeof(Plugin).Assembly, PluginGuid);

		Log.LogInfo($"{PluginName} v{PluginVersion} carregado.");
	}
}
