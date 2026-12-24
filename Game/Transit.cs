using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Extensions;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.PersistentRequests;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation.GameSystems.FloatingObjects;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Inventories;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using KTask = Keen.VRage.Library.Threading.Task<Keen.VRage.Library.Mathematics.FixedPoint>;
using SE2Core;

namespace SE2TransparentConveyors.Game;

/// <summary>One stack on its way, as the drawing side sees it: never changes once handed over.</summary>
internal sealed record Seen(long Id, ItemDefinition Item, Route Route, float Travelled, float Speed, int Copies, float Gap);

/// <summary>
/// Items on their way through glass (server side). A transfer whose route has glass on it takes the items out of the
/// source at once and puts them in the destination when they have made the trip. What travels is in no inventory, so
/// nothing may ever be dropped here: it ends up at the destination, back at the source, or floating in space.
/// </summary>
internal static class Transit
{
    private const int MostAtOnce = 300;
    private const double RouteGoodFor = 3.0;

    private sealed class Shipment
    {
        public required long Id;
        public required InventoryComponent From, To;
        public required ItemStack Stack;
        public required int? Slot;
        public required Route Route;
        public float Travelled, Speed, Gap;
        public int Copies;
        /// <summary>The last item of the stack has come out.</summary>
        public bool Arrived => Travelled >= Route.Length + (Copies - 1) * Gap;
    }

    private static readonly object Gate = new();
    private static readonly List<Shipment> Moving = new();
    private static readonly Dictionary<(InventoryComponent, InventoryComponent, ItemDefinition), (Route? Route, double At)> Routes = new();
    private static Session? _server;
    private static long _ids;
    private static bool _said;
    private static volatile bool _anyGlass;
    private static int _untilLook;

    /// <summary>What is on its way, when (Stopwatch time) that was so, and where the ships are, whose server side the
    /// drawing side can't read. Replaced whole, so another thread never sees half of it.</summary>
    public sealed record State(ImmutableArray<Seen> Items, long At, ImmutableDictionary<object, (string? Name, WorldTransform At)> Ships)
    {
        public static readonly State Empty = new(ImmutableArray<Seen>.Empty, 0, ImmutableDictionary<object, (string?, WorldTransform)>.Empty);
    }

    private static volatile State _board = State.Empty;
    public static State Board => _board;

    public static void Declare(Feature f)
    {
        f.Prefix(typeof(InventoryComponent), "TransferByIdx", typeof(Transit), nameof(TransferByIdxPrefix));
        f.Prefix(typeof(InventoryComponent), "TransferByDef", typeof(Transit), nameof(TransferByDefPrefix));
        f.Prefix(typeof(InventorySystemComponent), "PullAsync", typeof(Transit), nameof(PullPrefix));
        f.Postfix(typeof(InventorySystemComponent), "PullAsync", typeof(Transit), nameof(PullPostfix));
        f.Prefix(typeof(PersistentRequestPullExact), "Run", typeof(Transit), nameof(OrderPrefix));
        f.Postfix(typeof(PersistentRequestPullExact), "Run", typeof(Transit), nameof(OrderPostfix));
        f.Postfix(typeof(PersistentRequestPullExact), "TryUpdateRequestedAmount", typeof(Transit), nameof(OrderChangedPostfix));
        Feature.Notice += _ => { if (!f.On) DeliverAll("the feature is off"); };
        f.Prefix(typeof(WorldSessionComponent), "Serialize", typeof(Transit), nameof(SavePrefix));
    }

    // ---- hooks ----

    /// <summary>Skips the game's instant transfer only when the items have been sent through glass instead.</summary>
    private static bool TransferByIdxPrefix(InventoryComponent __instance, InventoryComponent to, int itemIdx, int? itemIdxTarget, FixedPoint? amount, bool allowPartial, ref FixedPoint __result)
    {
        if (ReferenceEquals(__instance, to) || itemIdx < 0 || itemIdx >= __instance.Items.Length)
            return true;
        var item = __instance.GetItemDefinition(itemIdx);
        if (RouteFor(__instance, to, item) is not { } route)
            return true;
        return !Launch(__instance, to, item, itemIdx, itemIdxTarget, amount, allowPartial, route, ref __result);
    }

    private static bool TransferByDefPrefix(InventoryComponent __instance, InventoryComponent to, ItemDefinition itemDef, int? itemIdxTarget, FixedPoint? amount, bool allowPartial, ref FixedPoint __result)
    {
        if (ReferenceEquals(__instance, to) || RouteFor(__instance, to, itemDef) is not { } route)
            return true;
        return !Launch(__instance, to, itemDef, null, itemIdxTarget, amount, allowPartial, route, ref __result);
    }

    // Machines order by what they hold, so what is already on its way to them must count as delivered, or they would
    // order it again and again. An order that runs twice must not be credited with the same items twice, though:
    // Told remembers how much each order has been given or promised so far.

    [ThreadStatic] private static PersistentRequestPullExact? _asking;
    private static readonly ConditionalWeakTable<PersistentRequestPullExact, StrongBox<FixedPoint>> Told = new();

    private static void OrderPrefix(PersistentRequestPullExact __instance) => _asking = __instance;
    private static void OrderPostfix() => _asking = null;

    /// <summary>The machine worked out afresh what it is short of.</summary>
    private static void OrderChangedPostfix(PersistentRequestPullExact __instance) => Told.Remove(__instance);

    private static void PullPrefix(InventoryComponent invTo, ItemDefinition itemDef, ref FixedPoint? amount, out (FixedPoint Credit, PersistentRequestPullExact? Order) __state)
    {
        __state = (0, _asking);
        _asking = null;
        if (amount is not { } wanted)
            return;
        var credit = OnTheWay(invTo, itemDef);
        if (credit > 0 && __state.Order != null && Told.TryGetValue(__state.Order, out var told))
            credit -= told.Value;
        if (credit <= 0)
            return;
        credit = FixedPoint.Min(credit, wanted);
        amount = wanted - credit;
        __state.Credit = credit;
    }

    private static void PullPostfix(ref KTask __result, (FixedPoint Credit, PersistentRequestPullExact? Order) __state)
    {
        if (_server == null || !__result.TryGetResult(out var pulled))
            return;
        var total = pulled + __state.Credit;
        if (__state.Order != null && total > 0)
            Told.GetValue(__state.Order, _ => new StrongBox<FixedPoint>(0)).Value += total;
        if (__state.Credit > 0)
            __result = new KTask(total);
    }

    /// <summary>A save holds inventories only, so everything on its way arrives just before.</summary>
    private static void SavePrefix(WorldSessionComponent __instance)
    {
        if (!ReferenceEquals(__instance.OwnedSession, Sessions.Client))
            DeliverAll("before saving");
    }

    // ---- sending ----

    private static Route? RouteFor(InventoryComponent from, InventoryComponent to, ItemDefinition item)
    {
        var server = _server;
        if (server == null || !_anyGlass || from.ConveyorSystem == null || to.ConveyorSystem == null || !ReferenceEquals(from.Entity.Scene, server.Scene))
            return null;
        // most attempts fail for these two reasons, which the game sees at once: no need to look for a way
        var (most, current) = to.Mass;
        if (current >= most || !from.HasItem(item))
            return null;
        double now = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        lock (Gate)
        {
            if (Routes.TryGetValue((from, to, item), out var known) && now - known.At < RouteGoodFor)
                return known.Route;
            var route = Router.Find(from, to, item);
            if (Routes.Count > 5000)
                Routes.Clear();
            Routes[(from, to, item)] = (route, now);
            return route;
        }
    }

    /// <summary>False: nothing done, let the game move them. True: handled, with the amount sent (maybe none) in result.</summary>
    private static bool Launch(InventoryComponent from, InventoryComponent to, ItemDefinition item, int? index, int? slot, FixedPoint? amount, bool allowPartial, Route route, ref FixedPoint result)
    {
        lock (Gate)
        {
            if (!item.CanFitInventoryFilter(to))
                return false;
            ref readonly var all = ref to.Data.GetReadPtr<InventoryComponent.InventoryData>();
            var room = all.PerInventoryData[to.InventoryIndex];
            if (room.StackMax.HasValue)
                return false;   // a container with numbered slots: leave those to the game
            foreach (var s in Moving)
                if (ReferenceEquals(s.To, to))
                    room.MassCurrent += s.Stack.Amount * s.Stack.Definition.MassPerUnit;

            var there = index is { } i ? from.CountItemAtIndex(i) : from.CountItem(item);
            var fits = InventoryDataExtensions.GetValidItemAmount(ref room, amount is { } a ? FixedPoint.Min(a, there) : there, item);
            if (fits <= 0 || !InventoryDataExtensions.IsTransferValid(amount, fits, allowPartial))
            {
                result = 0;
                return true;
            }

            // a steady trickle travels as one stack, not as hundreds of crumbs
            float gap = route.Legs[0].Large ? 0.95f : 0.32f;
            var same = slot == null ? Moving.FindLast(s => ReferenceEquals(s.From, from) && ReferenceEquals(s.To, to) && s.Stack.Definition == item && s.Slot == null) : null;
            if (same != null && !(same.Travelled < gap && ReferenceEquals(same.Route, route)))
                same = null;
            if (same == null && Moving.Count >= MostAtOnce)
                return false;

            var taken = index is { } at ? from.RemoveItemByIndex(at, fits) : from.RemoveItemByDef(item, fits);
            if (taken is not { } stack || stack.Amount <= 0)
            {
                result = 0;
                return true;
            }
            var settings = ConveyorSettings.Current;
            if (same != null && Equals(same.Stack.MetaData, stack.MetaData))
            {
                same.Stack = new ItemStack(item, same.Stack.Amount + stack.Amount, stack.MetaData);
                same.Copies = CopiesOf(same.Stack.Amount, settings);
            }
            else
            {
                Moving.Add(new Shipment
                {
                    Id = ++_ids, From = from, To = to, Stack = stack, Slot = slot, Route = route, Gap = gap,
                    Speed = Math.Max(settings.Speed, route.Length / settings.LongestTripSeconds), Copies = CopiesOf(stack.Amount, settings),
                });
            }
            result = stack.Amount;
            if (!_said)
            {
                _said = true;
                Log.Write($"First items sent through glass: {(float)stack.Amount:0.##} x {item}, {route.Legs.Length} glass block(s), {route.Length:0.0} m.");
            }
            return true;
        }
    }

    private static int CopiesOf(FixedPoint amount, ConveyorSettings s) => Math.Clamp((int)(float)FixedPoint.Min(amount, 100), 1, s.ItemsShownPerStack);

    private static FixedPoint OnTheWay(InventoryComponent to, ItemDefinition item)
    {
        FixedPoint sum = 0;
        lock (Gate)
            foreach (var s in Moving)
                if (ReferenceEquals(s.To, to) && s.Stack.Definition == item)
                    sum += s.Stack.Amount;
        return sum;
    }

    // ---- travelling and arriving ----

    /// <summary>Every server tick.</summary>
    public static void Tick(Session server, float seconds)
    {
        lock (Gate)
        {
            if (!ReferenceEquals(_server, server))
                Forget(server);
            if (!_anyGlass && --_untilLook <= 0)
            {
                _untilLook = 60;
                _anyGlass = LookForGlass(server);
            }
            if (Moving.Count == 0 && Board.Items.IsEmpty)
                return;
            for (int i = Moving.Count - 1; i >= 0; i--)
            {
                var s = Moving[i];
                s.Travelled += s.Speed * seconds;
                bool broken = !s.Arrived && s.Route.At(s.Travelled) is { } here && !Alive((Entity)here.Leg.Block);
                if (!s.Arrived && !broken && Alive(s.To.Entity))
                    continue;
                Moving.RemoveAt(i);
                Finish(s, home: broken);
            }
            var ships = ImmutableDictionary.CreateBuilder<object, (string?, WorldTransform)>();
            foreach (var s in Moving)
                foreach (var leg in s.Route.Legs)
                    if (!ships.ContainsKey(leg.Grid) && leg.Grid is Entity grid && Alive(grid))
                        ships[grid] = (grid.Get<CubeGridComponent>().DisplayName.RawText, grid.Data.GetWorldTransform());
            _board = new State(Moving.Select(s => new Seen(s.Id, s.Stack.Definition, s.Route, s.Travelled, s.Speed, s.Copies, s.Gap)).ToImmutableArray(), Stopwatch.GetTimestamp(), ships.ToImmutable());
        }
    }

    private static bool LookForGlass(Session server)
    {
        foreach (var e in server.GetEntitiesOfType<CubeBlockComponent>())
            if (e.TryGet<CubeBlockComponent>() is { } b && GlassBlocks.IsGlass(b.Definition.Guid))
                return true;
        return false;
    }

    public static void DeliverAll(string why)
    {
        lock (Gate)
        {
            if (Moving.Count == 0)
                return;
            Log.Write($"{Moving.Count} stack(s) on their way delivered at once: {why}.");
            while (Moving.Count > 0)
            {
                var s = Moving[^1];
                Moving.RemoveAt(Moving.Count - 1);
                Finish(s, home: false);
            }
            _board = State.Empty;
        }
    }

    /// <summary>Another world, or none: what was on its way belonged to the old one.</summary>
    public static void Forget(Session? server)
    {
        lock (Gate)
        {
            _server = server;
            Moving.Clear();
            Routes.Clear();
            _anyGlass = false;
            _untilLook = 0;
            _board = State.Empty;
        }
    }

    /// <summary>Into the destination; what doesn't fit goes back to the source; what fits nowhere floats.</summary>
    private static void Finish(Shipment s, bool home)
    {
        var left = s.Stack;
        left = Put(home ? s.From : s.To, left, home ? null : s.Slot);
        left = Put(home ? s.To : s.From, left, null);
        if (left.Amount <= 0)
            return;
        try
        {
            var leg = s.Route.At(s.Travelled)?.Leg ?? s.Route.Legs[^1];
            var ship = new[] { (Entity)leg.Grid, s.To.Entity, s.From.Entity }.FirstOrDefault(Alive);
            if (ship == null || _server == null)
            {
                Log.Write($"LOST {(float)left.Amount:0.##} x {left.Definition}: both ends and the conveyor are gone.");
                return;
            }
            var at = ReferenceEquals(ship, leg.Grid) ? new RelativeTransform(leg.At(leg.Length * 0.5f), Quaternion.Identity) : RelativeTransform.Identity;
            _server.SessionComponents.Components.OfType<IFloatingObjectSpawner>().First().SpawnItem(new IFloatingObjectSpawner.Parameters(left, ship.Data.GetWorldTransform() * at));
            Log.Write($"{(float)left.Amount:0.##} x {left.Definition} had nowhere to go and now floats beside the conveyor.");
        }
        catch (Exception e)
        {
            Log.Write($"LOST {(float)left.Amount:0.##} x {left.Definition}: {e}");
        }
    }

    private static ItemStack Put(InventoryComponent into, ItemStack stack, int? slot)
    {
        if (stack.Amount <= 0 || !Alive(into.Entity))
            return stack;
        try
        {
            var added = into.AddItemByDef(stack, slot, allowPartial: true);
            return new ItemStack(stack.Definition, stack.Amount - added, stack.MetaData);
        }
        catch (Exception e)
        {
            Log.Write($"Could not add {stack.Definition} to an inventory: {e.Message}");
            return stack;
        }
    }

    private static bool Alive(Entity? e) => e?.CompositionData != null;
}
