using Keen.VRage.Core;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2TransparentConveyors.Game;

[FeatureDeclarations]
internal static class Hooks
{
    public static Feature Blocks = null!, Travel = null!, Show = null!;

    public static void Declare()
    {
        Blocks = Feature.Define("Glass conveyor blocks", GlassBlocks.Declare);
        Travel = Feature.Define("Items travel through glass", f =>
        {
            f.Prefix(typeof(Scene), "Tick", typeof(Hooks), nameof(SceneTickPrefix));
            Transit.Declare(f);
        }, Blocks);
        Show = Feature.Define("Items shown inside the glass", f => f.Postfix(typeof(Scene), "Tick", typeof(Hooks), nameof(SceneTickPostfix)), Travel);
    }

    /// <summary>Engine thread, 1 Hz (called by the plugin's pump).</summary>
    public static void Tick()
    {
        if (!_watchingExit)
        {
            _watchingExit = true;
            Singleton<VRageCore>.Instance.OnApplicationExiting += OnExit;
        }
        var file = Path.Combine(Path.GetDirectoryName(typeof(Hooks).Assembly.Location) ?? AppContext.BaseDirectory, "settings.json");
        if (ConveyorSettings.Refresh(file) is { } news)
            Log.Write(news);
        if (Sessions.Client == null || !Show.On)
            ItemView.Leave();
        if (Sessions.Server == null)
            Transit.Forget(null);
        else if (!Travel.On)
            Transit.DeliverAll("the feature is off");
    }

    private static bool _watchingExit;

    /// <summary>The game's own announcement that it quits, before it takes anything apart. Must never stop it from quitting.</summary>
    private static void OnExit()
    {
        try { ItemView.Exit(); }
        catch (Exception e) { Log.Write($"Cleaning up at exit failed: {e.Message}"); }
    }

    /// <summary>Every scene tick (client, server and others). Must stay cheap for scenes that aren't ours.</summary>
    private static void SceneTickPrefix(Scene __instance)
    {
        var server = Sessions.Server;
        if (server != null && ReferenceEquals(__instance, server.Scene))
            Travel.Run(() => Transit.Tick(server, 1f / 60f));
    }

    private static void SceneTickPostfix(Scene __instance)
    {
        var client = Sessions.Client;
        if (client != null && ReferenceEquals(__instance, client.Scene))
            Show.Run(() => ItemView.Tick(client));
    }
}
