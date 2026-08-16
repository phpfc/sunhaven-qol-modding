using System.IO;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using SunHavenAssetOptimization.Patches;

namespace SunHavenAssetOptimization;

[BepInPlugin(PluginGuid, PluginName, PluginVersion)]
public class Plugin : BaseUnityPlugin
{
	public const string PluginGuid = "com.pedrofranca.sunhaven.assetoptimization";
	public const string PluginName = "Sun Haven Asset Optimization";
	public const string PluginVersion = "1.0.0";

	internal static ManualLogSource Log;

	// Pasta onde o .dll deste plugin está -- ConsolidatedAssetBundleLoader usa pra achar
	// AssetBundles/decorations_consolidated ao lado dele, e AssetReferenceGuidDumpPatch pra
	// escrever guid_dump.tsv no mesmo lugar.
	internal static string PluginDir;

	private void Awake()
	{
		Log = Logger;
		PluginDir = Path.GetDirectoryName(Info.Location) ?? ".";
		Harmony.CreateAndPatchAll(typeof(Plugin).Assembly, PluginGuid);
		ItemIconLoadTrackingFix.Apply();

		Log.LogInfo($"{PluginName} v{PluginVersion} carregado.");
	}
}
