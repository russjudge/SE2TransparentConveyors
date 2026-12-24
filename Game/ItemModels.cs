using Keen.VRage.Core.Render;
using Keen.VRage.Core.Render.Data;
using Keen.VRage.Core.Model;
using Keen.Game2.Simulation.WorldObjects.FloatingObjects;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.VRage.Core.Model.Data;
using Keen.VRage.Core.Model.Serialization;
using Keen.VRage.Core.Render.Materials;
using Keen.VRage.Game.Components.Models;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Render.Contracts;
using Keen.VRage.Render.Data;
using Keen.VRage.Render.Data.VertexFormat;
using Keen.VRage.Render.EngineComponents;
using SE2Core;

namespace SE2TransparentConveyors.Game;

/// <summary>
/// The model a loose item has, resized to fit a tube and centred. The renderer can't scale a model, so this makes
/// smaller copies: read once (about a millisecond, one per tick), handed to the renderer once, shared by all items of a kind.
/// </summary>
internal sealed class ItemModels
{
    private const float LargeTube = 1.12f, SmallTube = 0.37f;   // how big a ball fits, in metres
    private const int EnoughTriangles = 2500;

    private sealed record Mesh(Vector3[] Points, Byte4[] Normals, Byte4[] Tangents, HalfVector2[] Uv, int[] Indices, (int Start, int Count, Guid Material)[] Parts, BoundingBox Box, float Diagonal);
    private readonly record struct Key(ItemDefinition Item, bool Large);

    private readonly Dictionary<Key, RuntimeModel> _ready = new();
    private readonly Dictionary<ItemDefinition, Mesh?> _read = new();
    private bool _readThisTick;
    private float _size = -1;

    /// <summary>Null if it can't be read, or if another was read this tick: ask again.</summary>
    public RuntimeModel? Get(ItemDefinition item, bool large)
    {
        if (_ready.TryGetValue(new Key(item, large), out var model))
            return model.IsValid ? model : null;
        if (!_read.TryGetValue(item, out var mesh))
        {
            // Only on the game's own threads: its model reader uses memory that ordinary .NET worker threads don't have,
            // and the game then files a crash report when it closes.
            if (_readThisTick)
                return null;
            _readThisTick = true;
            _read[item] = null;   // if this one fails, don't try it again every tick
            _read[item] = mesh = Try(item, () => ModelOf(item) is { } file ? Read(file, item) : null);
        }
        var built = _ready[new Key(item, large)] = mesh != null ? Try(item, () => Build(mesh, item, large, _size)) : default;
        return built.IsValid ? built : null;
    }

    /// <summary>One item with an odd model stays invisible; the others are still drawn.</summary>
    private static T? Try<T>(ItemDefinition item, Func<T?> make)
    {
        try
        {
            return make();
        }
        catch (Exception e)
        {
            Log.Write($"No model for {item}: {e.GetType().Name}: {e.Message}");
            return default;
        }
    }

    public void NextTick() => _readThisTick = false;

    /// <summary>True if the size changed and every model handed out is gone.</summary>
    public bool SizeChanged(float size) => size != _size;

    public void Clear(float size)
    {
        foreach (var m in _ready.Values)
            if (m.IsValid)
                m.Dispose();
        Forget(size);
    }

    public int Count => _ready.Values.Count(m => m.IsValid);

    public void Forget(float size)
    {
        _ready.Clear();
        _size = size;
    }

    private static ResourceHandle<ModelAsset>? ModelOf(ItemDefinition item) =>
        Singleton<DefinitionManager>.Instance.GetConfiguration<FloatingObjectPrefabsConfiguration>().GetPrefab(item)?
            .Composition.Definitions.OfType<ModelComponentDefinition>().FirstOrDefault()?.Model;

    private static Mesh? Read(ResourceHandle<ModelAsset> file, ItemDefinition item)
    {
        try
        {
            using var reader = ModelSerializationHelper.GetModelReader(file);
            var model = reader.ReadModelData();
            for (int i = 0; ; i++)
            {
                using var lod = reader.ReadLOD(i);
                var v = lod.ReadVertexData();
                if (v.TriangleIndices.Length / 3 > EnoughTriangles && i < model.LODs.Length - 1)
                    continue;   // it is small and behind glass: a coarser one will do
                var parts = new List<(int, int, Guid)>();
                int at = 0;
                foreach (var p in lod.ReadMeshData().Parts)
                {
                    if (model.MaterialAssignments.TryGetValue(p.Material, out var material))
                        parts.Add((at, p.IndicesCount, material));
                    at += p.IndicesCount;
                }
                if (parts.Count == 0 || v.Vertices.Length == 0)
                    return null;
                Vector3 min = v.Vertices[0], max = min;
                foreach (var p in v.Vertices)
                    (min, max) = (Vector3.Min(min, p), Vector3.Max(max, p));
                return new Mesh(v.Vertices, v.Normals, v.Tangents, v.TexCoords, v.TriangleIndices, parts.ToArray(), new BoundingBox(min, max), (max - min).Length());
            }
        }
        catch (Exception e)
        {
            Log.Write($"No model for {item}: {e.GetType().Name}: {e.Message}");
            return null;
        }
    }

    private static RuntimeModel Build(Mesh m, ItemDefinition item, bool large, float size)
    {
        float scale = Math.Min((large ? LargeTube : SmallTube) * size / Math.Max(m.Diagonal, 0.001f), 1.5f);
        var middle = (m.Box.Min + m.Box.Max) * 0.5f;
        var data = new RuntimeMeshData<VertexFormatPositionUV0Packed, VertexFormatNormalTangentPacked, VertexFormatNull>($"Conveyor item {item.Guid}", m.Points.Length, m.Indices.Length, m.Points.Length);
        var points = data.VertexStream0;
        var normals = data.VertexStream1;
        for (int i = 0; i < m.Points.Length; i++)
        {
            points.Add(new VertexFormatPositionUV0Packed((m.Points[i] - middle) * scale, i < m.Uv.Length ? m.Uv[i] : default));
            normals.Add(new VertexFormatNormalTangentPacked(m.Normals[i], m.Tangents[i]));
        }
        var indices = data.Indices;
        foreach (int i in m.Indices)
            indices.Add(i);
        var parts = data.SubParts;
        for (int i = 0; i < m.Parts.Length; i++)
        {
            var (start, count, material) = m.Parts[i];
            if (Singleton<DefinitionManager>.Instance.TryGetDefinition<MaterialDefinition>(material, out var found))
                parts.Add(new IRuntimeMeshData.SubPart { Name = StringId.Get("Part" + i), IndexStart = start, IndicesCount = count, Material = found, CullingCone = BackfaceCullingCone.CullNone });
        }
        if (parts.Count == 0)
            return default;
        var half = (m.Box.Max - m.Box.Min) * (0.5f * scale);
        data.AABB = new BoundingBox(-half, half);
        return RenderEngineComponent.Instance.RenderContracts.CreateRuntimeModel(data, RenderRuntimeDataType.Unknown);
    }
}
