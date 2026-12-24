using Keen.VRage.Library.Mathematics;

namespace SE2TransparentConveyors;

/// <summary>The stretch of a route through one glass block, in its ship's own coordinates (metres).</summary>
public sealed class Leg
{
    private readonly Vector3[] _points;
    private readonly float[] _at;

    /// <summary>Which ship it is on. Opaque here; the Game folder knows what it is.</summary>
    public object Grid { get; }
    public object Block { get; }
    public bool Large { get; }
    public float Length => _at[^1];

    private Leg(object grid, object block, bool large, Vector3[] points)
    {
        (Grid, Block, Large, _points) = (grid, block, large, points);
        _at = new float[points.Length];
        for (int i = 1; i < points.Length; i++)
            _at[i] = _at[i - 1] + (points[i] - points[i - 1]).Length();
    }

    /// <summary>
    /// From one opening to another. Straight across when they face each other; otherwise a bend: as wide as it goes in
    /// a curved block, tight around the middle in a junction, whose tubes meet at a corner.
    /// </summary>
    public static Leg Between(object grid, object block, bool large, bool curved, Vector3 from, Vector3 fromOut, Vector3 to, Vector3 toOut)
    {
        if (Vector3.Dot(fromOut, toOut) < -0.7f)
            return new Leg(grid, block, large, [from, to]);
        // where the two tubes' centre lines cross
        var corner = from - fromOut * Vector3.Dot(from - to, fromOut);
        float a = (from - corner).Length(), b = (to - corner).Length(), bend = Math.Min(a, b) * (curved ? 1f : 0.45f);
        Vector3 start = corner + fromOut * bend, end = corner + toOut * bend;
        const int Steps = 12;
        const float Round = 0.5523f;   // makes the curve below a quarter circle
        Vector3 c1 = Vector3.Lerp(start, corner, Round), c2 = Vector3.Lerp(end, corner, Round);
        var points = new List<Vector3>(Steps + 3) { from };
        for (int i = 0; i <= Steps; i++)
        {
            float t = i / (float)Steps, u = 1 - t;
            points.Add(start * (u * u * u) + c1 * (3 * u * u * t) + c2 * (3 * u * t * t) + end * (t * t * t));
        }
        points.Add(to);
        return new Leg(grid, block, large, points.ToArray());
    }

    public Vector3 At(float distance)
    {
        for (int i = 1; i < _at.Length; i++)
            if (distance <= _at[i])
            {
                float step = _at[i] - _at[i - 1];
                return step <= 0 ? _points[i] : Vector3.Lerp(_points[i - 1], _points[i], Math.Max(0, distance - _at[i - 1]) / step);
            }
        return _points[^1];
    }
}

/// <summary>All the glass an item passes on its way. Ordinary conveyors in between take no time, as in the game.</summary>
public sealed class Route
{
    public Leg[] Legs { get; }
    public float Length { get; }
    /// <summary>The ships it crosses, each once.</summary>
    public object[] Grids { get; }

    public Route(Leg[] legs) => (Legs, Length, Grids) = (legs, legs.Sum(l => l.Length), legs.Select(l => l.Grid).Distinct().ToArray());

    /// <summary>The leg at a distance along the route, and how far along it. Null before the start and past the end.</summary>
    public (Leg Leg, float Along)? At(float distance)
    {
        if (distance < 0)
            return null;
        foreach (var l in Legs)
        {
            if (distance < l.Length)
                return (l, distance);
            distance -= l.Length;
        }
        return null;
    }
}
