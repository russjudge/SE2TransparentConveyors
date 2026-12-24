using System.Text.Json;

namespace SE2TransparentConveyors;

/// <summary>How the glass conveyors behave: settings.json beside the DLL, read again whenever it is saved.</summary>
public sealed record ConveyorSettings
{
    /// <summary>Metres per second. A large straight conveyor is 2.5 m long, a small one 0.5 m.</summary>
    public float Speed { get; init; } = 4f;
    /// <summary>Longer trips go faster, so that none takes longer than this.</summary>
    public float LongestTripSeconds { get; init; } = 10f;
    /// <summary>How many copies of an item a big stack shows, one behind the other.</summary>
    public int ItemsShownPerStack { get; init; } = 5;
    /// <summary>1 fills about three quarters of the tube with a big item.</summary>
    public float ItemSize { get; init; } = 1f;

    public static ConveyorSettings Current { get; private set; } = new();

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    private static DateTime _read;

    /// <summary>Called once a second. Returns what to log, if anything.</summary>
    public static string? Refresh(string file)
    {
        try
        {
            if (!File.Exists(file))
                File.WriteAllText(file, JsonSerializer.Serialize(new ConveyorSettings(), Json));
            var written = File.GetLastWriteTimeUtc(file);
            if (written == _read)
                return null;
            _read = written;
            Current = (JsonSerializer.Deserialize<ConveyorSettings>(File.ReadAllText(file), Json) ?? new()).Sane();
            return "Settings: " + Current;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return $"Settings not read ({e.Message}); keeping the last ones.";
        }
    }

    private ConveyorSettings Sane() => this with
    {
        Speed = Within(Speed, 0.2f, 100f, 4f),
        LongestTripSeconds = Within(LongestTripSeconds, 0.5f, 120f, 10f),
        ItemsShownPerStack = Math.Clamp(ItemsShownPerStack, 1, 20),
        ItemSize = Within(ItemSize, 0.1f, 1.3f, 1f),
    };

    private static float Within(float v, float min, float max, float otherwise) => float.IsFinite(v) ? Math.Clamp(v, min, max) : otherwise;
}
