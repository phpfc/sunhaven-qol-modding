using System.IO;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;

namespace SunHavenDevTools;

[BepInPlugin(PluginGuid, PluginName, PluginVersion)]
public class Plugin : BaseUnityPlugin
{
	public const string PluginGuid = "com.pedrofranca.sunhaven.devtools";
	public const string PluginName = "Sun Haven Dev Tools";
	public const string PluginVersion = "1.0.0";

	internal static ManualLogSource Log;

	// Pasta onde MenuHierarchyDump escreve menu_dump.txt.
	internal static string CommandsDir;

	private void Awake()
	{
		Log = Logger;
		CommandsDir = Path.Combine(Path.GetDirectoryName(Info.Location) ?? ".", "commands");
		Directory.CreateDirectory(CommandsDir);

		Harmony.CreateAndPatchAll(typeof(Plugin).Assembly, PluginGuid);

		Log.LogInfo($"{PluginName} v{PluginVersion} carregado.");
	}
}
