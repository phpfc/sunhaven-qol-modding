using PSS;
using Wish;

namespace SunHavenQoLFixes.Patches;

// A tela de loading já espera as decorações "assentarem" visualmente antes de sumir
// (ScenePortalManager.WaitForDecorationVisuals, via VisualAssetLoadTracker), mas o
// PSS.Database -- usado pelos ícones de item dentro de casas de crafting, filas de
// fabricação e bolhas de notificação -- nunca registra suas cargas nesse tracker.
// Resultado: a tela de loading fecha achando que terminou, e os ícones (ainda buscando
// o ItemData via Addressables) aparecem aos poucos depois -- principalmente no primeiro
// load de uma save, quando o cache do Database ainda está frio e há muitos ícones em voo
// ao mesmo tempo. O fix é só ligar os dois eventos públicos que o Database já expõe ao
// tracker que a tela de loading já respeita.
internal static class ItemIconLoadTrackingFix
{
	private static int pendingCount;

	internal static void Apply()
	{
		Database.OnDataStartedLoading += id =>
		{
			pendingCount++;
			VisualAssetLoadTracker.BeginLoad();
			Plugin.Log.LogInfo($"[IconTrack] Início id={id} pendentes={pendingCount} trackerPendentes={VisualAssetLoadTracker.PendingLoads}");
		};
		Database.OnDataFinishedLoading += id =>
		{
			pendingCount--;
			VisualAssetLoadTracker.EndLoad();
			Plugin.Log.LogInfo($"[IconTrack] Fim id={id} pendentes={pendingCount} trackerPendentes={VisualAssetLoadTracker.PendingLoads}");
		};
		Plugin.Log.LogInfo("[IconTrack] Hooks do Database registrados.");
	}
}
