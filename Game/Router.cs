using Keen.VRage.Core.Game.Data;
using Keen.VRage.DCS.CoreData;
using Keen.VRage.Core.Game.Extensions;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Models;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Conveyors;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Conveyors;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;

namespace SE2TransparentConveyors.Game;

/// <summary>Finds the way an item takes through the conveyors, by the same rules the game uses to see whether there is one.</summary>
internal static class Router
{
    private const float Cell = 0.25f;

    /// <summary>The glass on the shortest way between two inventories. Null: no glass on it, or no way.</summary>
    public static Route? Find(InventoryComponent from, InventoryComponent to, ItemDefinition item)
    {
        if (from.ConveyorSystem is not { } first || to.ConveyorSystem is not { } last
            || !first.ConveyorGraph.IsInventoryRegistered(from) || !last.ConveyorGraph.IsInventoryRegistered(to))
            return null;
        var path = Path((first.ConveyorGraph.GetNodeByInventory(from), first), (last.ConveyorGraph.GetNodeByInventory(to), last), item);
        if (path == null)
            return null;

        var blocks = new List<CubeBlockComponent>(path.Count);
        foreach (var (node, system) in path)
            if (BlockOf(system, node) is { } b && (blocks.Count == 0 || !ReferenceEquals(blocks[^1], b)))
                blocks.Add(b);
        var legs = new List<Leg>();
        for (int i = 1; i < blocks.Count - 1; i++)
            if (GlassBlocks.IsGlass(blocks[i].Definition.Guid) && Through(blocks[i - 1], blocks[i], blocks[i + 1]) is { } leg)
                legs.Add(leg);
        return legs.Count == 0 ? null : new Route(legs.ToArray());
    }

    private static CubeBlockComponent? BlockOf(ConveyorSystemComponent system, int node) =>
        new DEntityContext(system.Entity.Scene, system.ConveyorGraph.GetNode(node).Owner).TryGet<InstanceBind<CubeBlockComponent>>(out var b) ? b.Instance : null;

    private static List<(int, ConveyorSystemComponent)>? Path((int Node, ConveyorSystemComponent System) start, (int Node, ConveyorSystemComponent System) end, ItemDefinition item)
    {
        if (start == end)
            return null;
        var cameFrom = new Dictionary<(int, ConveyorSystemComponent), (int, ConveyorSystemComponent)> { [start] = start };
        var queue = new Queue<(int Node, ConveyorSystemComponent System)>();
        queue.Enqueue(start);
        while (queue.TryDequeue(out var at))
        {
            var graph = at.System.ConveyorGraph;
            var node = graph.GetNode(at.Node);
            if (!node.IsEnabled)
                continue;
            if (at == end)
            {
                var path = new List<(int, ConveyorSystemComponent)> { at };
                for (var p = at; p != start; path.Add(p))
                    p = cameFrom[p];
                path.Reverse();
                return path;
            }
            var filter = node.FilterDecoration is { } f ? graph.GetFilter(f) : null;
            int? oneWay = filter is { IsDirectionActive: true } ? filter.Direction : null;
            foreach (var (next, edge) in node.Edges)
            {
                if (edge.IsEnabledMultiplicity <= 0 || cameFrom.ContainsKey((next, at.System)))
                    continue;
                // out of a sorter's front goes only what it lets through
                if (oneWay == next && edge.Multiplicity == 1 && filter!.Items.Contains(item) != filter.IsWhitelist)
                    continue;
                // and into its front goes nothing, unless it allows that
                var other = graph.GetNode(next);
                if (other.FilterDecoration is { } of && graph.GetFilter(of) is { IsDirectionActive: true, AllowUnfilteredOppositeFlow: false } g
                    && g.Direction == at.Node && other.Edges.TryGetValue(at.Node, out var back) && back.Multiplicity == 1)
                    continue;
                cameFrom[(next, at.System)] = at;
                queue.Enqueue((next, at.System));
            }
            if (node.LinkDecoration is { } l && graph.GetLink(l) is { } link && cameFrom.TryAdd((link.OtherNodeId, link.OtherSystem), at))
                queue.Enqueue((link.OtherNodeId, link.OtherSystem));
        }
        return null;
    }

    private static Leg? Through(CubeBlockComponent before, CubeBlockComponent glass, CubeBlockComponent after)
    {
        var edges = glass.Entity.TryGet<ConveyorComponent>()?.ConveyorSubgraph?.ExternalEdges;
        var model = glass.Entity.TryGet<BlockModelComponent>();
        if (edges == null || model == null)
            return null;
        var placed = glass.Entity.Data.GetRelativeTransform();
        var ports = new List<(Vector3 At, Vector3 Out)>(4);
        foreach (var d in model.Definition.Dummies)
            if (d.Name != null && edges.ContainsKey(d.Name))
            {
                var t = placed * d.Transform.Transform;
                ports.Add((t.Position, Vector3.Transform(Vector3.Forward, t.Orientation)));
            }
        int a = PortTo(ports, glass, before, -1);
        int b = PortTo(ports, glass, after, a);
        if (a < 0 || b < 0)
            return null;
        bool large = glass.Definition.BoundingBox is var box && box.Max.X - box.Min.X > 2;
        return Leg.Between(glass.Grid.Entity, glass.Entity, large, ports.Count == 2, ports[a].At, ports[a].Out, ports[b].At, ports[b].Out);
    }

    /// <summary>The opening that leads to a neighbour: the one it sits in front of, else (another ship) the nearest.</summary>
    private static int PortTo(List<(Vector3 At, Vector3 Out)> ports, CubeBlockComponent glass, CubeBlockComponent neighbour, int except)
    {
        int best = -1;
        double nearest = double.MaxValue;
        var ship = glass.Grid.Entity.Data.GetWorldTransform();
        var there = neighbour.Entity.Data.GetWorldTransform().Position;
        for (int i = 0; i < ports.Count; i++)
        {
            if (i == except)
                continue;
            var (at, outward) = ports[i];
            if (ReferenceEquals(glass.Grid, neighbour.Grid) && ReferenceEquals(glass.Grid.GetBlock(Vector3I.Round(at / Cell + outward * 0.5f)), neighbour.Entity))
                return i;
            double distance = ((ship * new RelativeTransform(at, Quaternion.Identity)).Position - there).LengthSquared();
            if (distance < nearest)
                (best, nearest) = (i, distance);
        }
        return best;
    }
}
