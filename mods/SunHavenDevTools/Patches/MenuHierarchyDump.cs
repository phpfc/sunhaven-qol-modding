using System;
using System.IO;
using System.Text;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Wish;

namespace SunHavenDevTools.Patches;

// Utilitário de diagnóstico: escreve a hierarquia real da UI do menu principal num arquivo
// de texto, pra dar pra entender o layout de verdade (nomes, posições, botões, textos) sem
// precisar do editor do Unity -- só temos os scripts decompilados, não a cena. Disparado sem
// gatilho por arquivo de propósito: confirmamos que o Update() do nosso próprio plugin não é
// confiável (o GameObject dele é destruído cedo -- ver FileTriggerCommandsPatch), então esse
// dump roda incondicionalmente, direto de dentro de MainMenuController.HomeMenu() via Harmony,
// toda vez que a tela inicial é mostrada.
[HarmonyPatch(typeof(MainMenuController), nameof(MainMenuController.HomeMenu))]
internal static class MainMenuController_HomeMenu_DumpPatch
{
	private static void Postfix()
	{
		string outputPath = Path.Combine(Plugin.CommandsDir, "menu_dump.txt");
		try
		{
			MenuHierarchyDump.DumpMainMenu(outputPath);
			Plugin.Log.LogInfo($"Dump do menu escrito em {outputPath}");
		}
		catch (Exception ex)
		{
			Plugin.Log.LogError($"Erro no dump do menu: {ex}");
		}
	}
}

internal static class MenuHierarchyDump
{
	internal static void DumpMainMenu(string outputPath)
	{
		var sb = new StringBuilder();
		MainMenuController controller = MainMenuController.Instance;
		if (controller == null)
		{
			sb.AppendLine("MainMenuController.Instance é null.");
		}
		else
		{
			DumpNamedField(sb, "homeMenu", controller.homeMenu);
			DumpNamedField(sb, "loadCharacterMenu", controller.loadCharacterMenu);
			DumpNamedField(sb, "singlePlayerMenu", controller.singlePlayerMenu);
			DumpNamedField(sb, "newCharacterMenu", controller.newCharacterMenu);
		}

		File.WriteAllText(outputPath, sb.ToString());
	}

	private static void DumpNamedField(StringBuilder sb, string label, GameObject go)
	{
		sb.AppendLine($"=== {label} ===");
		if (go == null)
		{
			sb.AppendLine("(null)");
			sb.AppendLine();
			return;
		}
		DumpTransform(go.transform, 0, sb);
		sb.AppendLine();
	}

	private static void DumpTransform(Transform t, int depth, StringBuilder sb)
	{
		string indent = new string(' ', depth * 2);
		var rt = t as RectTransform;
		var line = new StringBuilder();
		line.Append(indent).Append(t.name);
		line.Append(t.gameObject.activeSelf ? " [active]" : " [inactive]");
		if (rt != null)
		{
			line.Append($" pos={rt.anchoredPosition} size={rt.sizeDelta} anchorMin={rt.anchorMin} anchorMax={rt.anchorMax} pivot={rt.pivot}");
		}
		UnityEngine.UI.Button button = t.GetComponent<UnityEngine.UI.Button>();
		if (button != null)
		{
			line.Append(" [Button]");
		}
		TextMeshProUGUI tmp = t.GetComponent<TextMeshProUGUI>();
		if (tmp != null)
		{
			line.Append($" [TMP:\"{tmp.text}\" font={(tmp.font ? tmp.font.name : "null")} size={tmp.fontSize}]");
		}
		Image image = t.GetComponent<Image>();
		if (image != null)
		{
			line.Append($" [Image sprite={(image.sprite ? image.sprite.name : "null")} color={image.color}]");
		}
		sb.AppendLine(line.ToString());

		for (int i = 0; i < t.childCount; i++)
		{
			DumpTransform(t.GetChild(i), depth + 1, sb);
		}
	}
}
