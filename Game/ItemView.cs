using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Extensions;
using System.Diagnostics;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Render.Contracts;
using Keen.VRage.Render.Data;
using Keen.VRage.Render.EngineComponents;
using SE2Core;

namespace SE2TransparentConveyors.Game;

/// <summary>Shows what <see cref="Transit"/> says is on its way (client side): real models gliding through the tubes.</summary>
internal static class ItemView
{
    private const int MostModels = 400;
    private const float Frame = 1f / 60f;

    /// <summary>One ship as the player sees it, with a drawing root of our own that follows it.</summary>
    private sealed class Ship
    {
        public Entity? Seen;
        public RootEntity Root;
        public long LookAgain, LastUsed;
    }

    private sealed record Shown(Ship Ship, bool Large, ModelEntity Model);

    private sealed class Moving
    {
        public float At;
        public long LastUsed;
        public readonly List<Shown?> Copies = new();
    }

    private static readonly Dictionary<object, Ship> Ships = new();
    private static readonly Dictionary<long, Moving> Items = new();
    private static readonly ItemModels Models = new();
    private static Session? _client;
    private static long _tick;
    private static int _count;
    private static bool _said, _exiting;

    /// <summary>Every client tick, after it: the ships are where they will be drawn.</summary>
    public static void Tick(Session client)
    {
        if (_exiting)
            return;
        if (!ReferenceEquals(client, _client))
            Clear();
        _client = client;
        var news = Transit.Board;
        var (board, at) = (news.Items, news.At);
        int most = Traffic.CopiesEach(board, MostModels);
        if (board.IsEmpty && Items.Count == 0 && Ships.Count == 0)
            return;
        _tick++;
        Models.NextTick();
        if (Models.SizeChanged(ConveyorSettings.Current.ItemSize))
        {
            Clear();
            _client = client;
            Models.Clear(ConveyorSettings.Current.ItemSize);
        }

        // the server ticks on its own: carry on smoothly between its reports, but not while the game is paused
        float since = Math.Max((float)((Stopwatch.GetTimestamp() - at) / (double)Stopwatch.Frequency), 0);
        bool paused = since > 0.25f;
        since = Math.Min(since, 0.1f);
        foreach (var s in board)
        {
            float now = s.TravelledAt(news.Clock + since);
            if (!Items.TryGetValue(s.Id, out var item))
                Items[s.Id] = item = new Moving { At = now };
            else if (!paused)
            {
                item.At += s.Speed * Frame;
                float off = now - item.At;
                item.At += Math.Abs(off) > 0.25f * s.Speed ? off : off * 0.15f;
            }
            item.LastUsed = _tick;
            int copies = Math.Min(s.Copies, most);
            for (; item.Copies.Count > copies; item.Copies.RemoveAt(item.Copies.Count - 1))
                Remove(item.Copies[^1]);
            while (item.Copies.Count < copies)
                item.Copies.Add(null);
            for (int i = 0; i < item.Copies.Count; i++)
                item.Copies[i] = Place(s, item.At - i * s.Gap, i, item.Copies[i]);
        }

        foreach (var (id, item) in Items.Where(x => x.Value.LastUsed != _tick).ToList())
        {
            foreach (var c in item.Copies)
                Remove(c);
            Items.Remove(id);
        }
        // a ship's root goes once nothing has used it for a while, so a busy line doesn't make one over and over
        foreach (var (key, ship) in Ships.Where(x => _tick - x.Value.LastUsed > 120).ToList())
        {
            if (ship.Root.Id.IsValid)
                ship.Root.Dispose();
            Ships.Remove(key);
        }
    }

    private static Shown? Place(Seen s, float distance, int copy, Shown? shown)
    {
        if (s.Route.At(distance) is not { } here || ShipOf(here.Leg.Grid) is not { } ship)
        {
            Remove(shown);
            return null;
        }
        // a slow tumble, different for each
        float turn = distance * 0.9f + (s.Id * 1.7f + copy * 2.3f) % 6.28f;
        var pose = new RelativeTransform(here.Leg.At(here.Along), Quaternion.CreateFromAxisAngle(Vector3.Normalize(new Vector3(0.35f, 1f, 0.2f)), turn));
        if (shown != null && ReferenceEquals(shown.Ship, ship) && shown.Large == here.Leg.Large)
        {
            shown.Model.UpdateTransform(pose);
            return shown;
        }
        Remove(shown);
        if (_count >= MostModels || Models.Get((ItemDefinition)s.Item, here.Leg.Large) is not { } model)
            return null;
        var entity = RenderEngineComponent.Instance.RenderContracts.CreateModelEntity("Conveyor item", model, pose, ship.Root, RenderFlags.Visible);
        _count++;
        if (!_said)
        {
            _said = true;
            Log.Write($"First item drawn in a conveyor: {s.Item}.");
        }
        return new Shown(ship, here.Leg.Large, entity);
    }

    private static void Remove(Shown? shown)
    {
        if (shown == null)
            return;
        shown.Model.Dispose();
        _count--;
    }

    /// <summary>The player's copy of a server ship. The two share no id, so: the same name, the nearest place.</summary>
    private static Ship? ShipOf(object serverGrid)
    {
        if (!Ships.TryGetValue(serverGrid, out var ship))
            Ships[serverGrid] = ship = new Ship();
        if (ship.LastUsed == _tick)
            return ship.Seen == null ? null : ship;
        ship.LastUsed = _tick;
        if (ship.Seen?.CompositionData == null)
        {
            ship.Seen = null;
            if (_tick < ship.LookAgain || !Transit.Board.Ships.TryGetValue(serverGrid, out var real))
                return null;
            ship.LookAgain = _tick + 30;
            double nearest = 10 * 10;
            foreach (var e in _client!.GetEntitiesOfType<CubeGridComponent>())
            {
                if (e.CompositionData == null || e.Get<CubeGridComponent>().DisplayName.RawText != real.Name)
                    continue;
                double d = (e.Data.GetWorldTransform().Position - real.At.Position).LengthSquared();
                if (d < nearest)
                    (nearest, ship.Seen) = (d, e);
            }
            if (ship.Seen == null)
                return null;
        }
        var at = ship.Seen.Data.GetWorldTransform();
        if (ship.Root.Id.IsValid)
            ship.Root.UpdateTransform(in at);
        else
            ship.Root = RenderEngineComponent.Instance.RenderContracts.CreateRootEntity("Conveyor items", in at);
        return ship;
    }

    private static void Clear()
    {
        foreach (var item in Items.Values)
            foreach (var c in item.Copies)
                Remove(c);
        foreach (var ship in Ships.Values)
            if (ship.Root.Id.IsValid)
                ship.Root.Dispose();
        Forget();
    }

    private static void Forget()
    {
        Items.Clear();
        Ships.Clear();
        _count = 0;
        _client = null;
    }

    /// <summary>The game is about to quit. The renderer still listens now; soon it is closed, and then giving the models
    /// back crashes the game, and so does not having given them back.</summary>
    public static void Exit()
    {
        if (_exiting)
            return;
        _exiting = true;
        int models = Models.Count;
        Leave();
        if (models > 0)
            Log.Write($"The game is quitting: {models} item models given back.");
    }

    /// <summary>The world was left, or drawing is switched off.</summary>
    public static void Leave()
    {
        if (_client == null)
            return;
        if (RenderEngineComponent.Instance is not { CommandBuffer.IsCommitted: false })
        {
            // Too late to tell the renderer anything (see Exit), so just forget them.
            Forget();
            Models.Forget(-1);
            Log.Write("The renderer was closed before the items were cleaned up.");
            return;
        }
        Clear();
        Models.Clear(-1);
    }
}
