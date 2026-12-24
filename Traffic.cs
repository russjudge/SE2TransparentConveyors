using System.Collections.Immutable;
using Keen.VRage.Library.Mathematics;

namespace SE2TransparentConveyors;

/// <summary>One stack on its way, as the drawing side sees it: never changes once handed over.</summary>
public sealed record Seen(long Id, object Item, Route Route, double Started, float Speed, int Copies, float Gap)
{
    public float TravelledAt(double clock) => (float)((clock - Started) * Speed);
}

/// <summary>One stack on its way. Containers, items and their extra data are opaque here.</summary>
public sealed class Trip
{
    public required object From { get; init; }
    public required object To { get; init; }
    public object? Meta { get; init; }
    public int? Slot { get; init; }
    public FixedPoint Amount { get; internal set; }
    public required FixedPoint MassEach { get; init; }
    public required Seen Seen { get; set; }
    internal int Index;

    public object Item => Seen.Item;
    /// <summary>When the last item of the stack comes out.</summary>
    public double Due => Seen.Started + (Seen.Route.Length + (Seen.Copies - 1) * Seen.Gap) / Seen.Speed;
}

/// <summary>
/// Everything on its way. There is no limit to how much that is, so nothing here may look through all of it for one
/// transfer: totals are kept per destination. Not thread-safe; its owner locks.
/// </summary>
public sealed class Traffic
{
    /// <summary>A broken conveyor is noticed within this many ticks. Looking at every stack every tick adds up.</summary>
    private const int LookEvery = 6;

    private sealed class Inbound
    {
        public int Trips;
        public FixedPoint Mass = 0;
        public readonly Dictionary<object, FixedPoint> Amounts = new(ReferenceEqualityComparer.Instance);
    }

    private readonly List<Trip> _trips = new();
    private readonly Dictionary<object, Inbound> _to = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<(object From, object To, object Item), Trip> _latest = new();
    private ImmutableArray<Seen> _seen = ImmutableArray<Seen>.Empty;
    private readonly HashSet<object> _grids = new(ReferenceEqualityComparer.Instance);
    private bool _changed;
    private long _ids, _tick;

    public int Count => _trips.Count;
    /// <summary>Seconds of game time.</summary>
    public double Clock { get; private set; }

    /// <summary>How much mass is on its way to a container: room already promised.</summary>
    public FixedPoint MassTo(object to) => _to.TryGetValue(to, out var i) ? i.Mass : 0;
    public FixedPoint AmountTo(object to, object item) => _to.TryGetValue(to, out var i) && i.Amounts.TryGetValue(item, out var a) ? a : 0;

    /// <summary>
    /// Sends a stack. A steady trickle travels as one stack, not as hundreds of crumbs: it joins the one before it
    /// if that has only just left.
    /// </summary>
    public void Send(object from, object to, object item, FixedPoint amount, FixedPoint massEach, object? meta, int? slot, Route route, float speed, float gap, Func<FixedPoint, int> copies)
    {
        if (!_to.TryGetValue(to, out var inbound))
            _to[to] = inbound = new Inbound();
        inbound.Amounts[item] = AmountTo(to, item) + amount;
        _changed = true;

        if (slot == null && _latest.TryGetValue((from, to, item), out var last) && ReferenceEquals(last.Seen.Route, route)
            && last.Seen.TravelledAt(Clock) < gap && Equals(last.Meta, meta))
        {
            inbound.Mass -= last.Amount * last.MassEach;
            last.Amount += amount;
            inbound.Mass += last.Amount * last.MassEach;
            last.Seen = last.Seen with { Copies = copies(last.Amount) };
            return;
        }
        var trip = new Trip
        {
            From = from, To = to, Meta = meta, Slot = slot, Amount = amount, MassEach = massEach, Index = _trips.Count,
            Seen = new Seen(++_ids, item, route, Clock, speed, copies(amount), gap),
        };
        _trips.Add(trip);
        inbound.Trips++;
        inbound.Mass += amount * massEach;
        if (slot == null)
            _latest[(from, to, item)] = trip;
    }

    /// <summary>Moves everything on, and takes out what has arrived or can't go on. Broken: the conveyor it was in is gone.</summary>
    public void Step(float seconds, Func<object, bool> containerThere, Func<object, bool> blockThere, List<(Trip Trip, bool Broken)> done)
    {
        Clock += seconds;
        _tick++;
        for (int i = _trips.Count - 1; i >= 0; i--)
        {
            var t = _trips[i];
            bool arrived = Clock >= t.Due, broken = false;
            if (!arrived && (t.Seen.Id + _tick) % LookEvery == 0)
            {
                broken = t.Seen.Route.At(t.Seen.TravelledAt(Clock)) is { } here && !blockThere(here.Leg.Block);
                arrived = !broken && !containerThere(t.To);
            }
            if (!arrived && !broken)
                continue;
            Remove(t);
            done.Add((t, broken));
        }
    }

    /// <summary>Takes out everything.</summary>
    public List<Trip> Empty()
    {
        var all = _trips.ToList();
        Clear();
        return all;
    }

    public void Clear()
    {
        _trips.Clear();
        _to.Clear();
        _latest.Clear();
        _changed = true;
    }

    /// <summary>What to draw, and the ships it is on. Made anew only when something set off or arrived.</summary>
    public (ImmutableArray<Seen> Items, IReadOnlyCollection<object> Grids) Look()
    {
        if (_changed)
        {
            _changed = false;
            _grids.Clear();
            var items = ImmutableArray.CreateBuilder<Seen>(_trips.Count);
            foreach (var t in _trips)
            {
                items.Add(t.Seen);
                foreach (var g in t.Seen.Route.Grids)
                    _grids.Add(g);
            }
            _seen = items.MoveToImmutable();
        }
        return (_seen, _grids);
    }

    private void Remove(Trip t)
    {
        _changed = true;
        var last = _trips[^1];
        _trips[last.Index = t.Index] = last;
        _trips.RemoveAt(_trips.Count - 1);
        if (_latest.TryGetValue((t.From, t.To, t.Item), out var latest) && ReferenceEquals(latest, t))
            _latest.Remove((t.From, t.To, t.Item));
        var inbound = _to[t.To];
        if (--inbound.Trips == 0)
        {
            _to.Remove(t.To);
            return;
        }
        inbound.Mass -= t.Amount * t.MassEach;
        if ((inbound.Amounts[t.Item] -= t.Amount) <= 0)
            inbound.Amounts.Remove(t.Item);
    }

    /// <summary>
    /// How many copies each stack may show, so that together they stay within what can be drawn: fewer each when it is
    /// busy, so that as many stacks as possible show at least one.
    /// </summary>
    public static int CopiesEach(ImmutableArray<Seen> items, int most)
    {
        int highest = 1;
        long total = 0;
        foreach (var s in items)
            (highest, total) = (Math.Max(highest, s.Copies), total + s.Copies);
        while (highest > 1 && total > most)
        {
            highest--;
            total = 0;
            foreach (var s in items)
                total += Math.Min(s.Copies, highest);
        }
        return highest;
    }
}
