using System.Reflection;
using HarmonyLib;
using Keen.Game2.Simulation.StreamedUI.Categories;
using Keen.VRage.Core.EngineComponents;
using Keen.VRage.DCS.Definitions;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Filesystem;
using Keen.VRage.Library.Filesystem.StorageManagers;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2TransparentConveyors.Game;

/// <summary>
/// The eight glass conveyors: real blocks, added while the game runs. No game file is touched. Their definitions,
/// models and icons sit in Content\GlassConveyors beside this DLL and are merged into the list of world definitions
/// when the game asks for it. A bad entry in that list would stop every world from loading, so if a stock definition
/// they build on is gone the blocks are left out and the log says why. Saves refer to these GUIDs: never change them.
/// </summary>
internal static class GlassBlocks
{
    private const string WorldSet = "World", Mount = "se2transparentconveyors", FolderName = "GlassConveyors";

    /// <summary>One line of the manifest. Origin: the stock definition's GUID, or kind / group / file / needs.</summary>
    private readonly record struct Entry(Guid Id, string File, string Origin)
    {
        public Guid? Parent => Guid.TryParse(Origin, out var g) ? g : null;
    }

    private static readonly object Gate = new();
    private static Entry[] _entries = [];
    private static HashSet<Guid> _blocks = [], _compositions = [];
    private static MethodBase? _fileHandle;
    private static PropertyInfo? _nativeFiles;
    private static FieldInfo? _mountedLists, _locatorList;

    private static string Folder => Path.Combine(Path.GetDirectoryName(typeof(GlassBlocks).Assembly.Location) ?? AppContext.BaseDirectory, "Content", FolderName);
    private static IEnumerable<Entry> Files => _entries.Where(e => e.Origin != "needs");
    private static IEnumerable<Entry> Definitions => Files.Where(e => e.Origin != "file");

    /// <summary>Is this the block definition of one of ours?</summary>
    public static bool IsGlass(Guid blockDefinition) => _blocks.Contains(blockDefinition);

    public static void Declare(Feature f)
    {
        f.Postfix(typeof(ProjectBasedDefinitionSetManagerComponent), "GetDefinitionLocator", typeof(GlassBlocks), nameof(LocatorPostfix));
        f.Postfix("Keen.Game2.Simulation.GameSystems.Progression.ProgressionSessionComponent", "IsBlockUnlocked", typeof(GlassBlocks), nameof(UnlockedPostfix));
        _mountedLists = f.NeedField(typeof(ProjectBasedDefinitionSetManagerComponent), "_mountedLists");
        _fileHandle = f.NeedMethod(typeof(FileHandle), "CreateNormalizedFileHandle", new[] { typeof(RootPath), typeof(string) });
        _nativeFiles = f.NeedProperty("Keen.VRage.Library.Filesystem.NativeFileSystem", "Instance");
        _locatorList = typeof(DefinitionListLocator).GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).FirstOrDefault(x => x.FieldType == typeof(DefinitionList));
        f.Need("the list inside DefinitionListLocator", () => _locatorList != null);

        var manifest = Path.Combine(Folder, "manifest.txt");
        f.Need($"file Content\\{FolderName}\\manifest.txt", () => File.Exists(manifest));
        if (!File.Exists(manifest))
            return;
        _entries = File.ReadAllLines(manifest).Where(l => l.Length > 0 && l[0] != '#').Select(l => l.Split(" | ")).Select(p => new Entry(Guid.Parse(p[0]), p[1], p[2])).ToArray();
        _blocks = Files.Where(e => e.File.EndsWith("_FunctionalBlockDefinition.def")).Select(e => e.Id).ToHashSet();
        _compositions = Files.Where(e => e.File.EndsWith("Composition.def")).Select(e => e.Id).ToHashSet();
        foreach (var e in Files)
            f.Need($"file Content\\{FolderName}\\{e.File}", () => File.Exists(Path.Combine(Folder, e.File)));
    }

    /// <summary>Runs after every other plugin's patch and adds to their result, so that all their blocks stay.</summary>
    [HarmonyPriority(Priority.Last)]
    private static void LocatorPostfix(string setName, ProjectBasedDefinitionSetManagerComponent __instance, ref IDefinitionObjectBuilderLocator __result)
    {
        if (setName != WorldSet)
            return;
        var before = __result;
        __result = Hooks.Blocks.Run(() => { lock (Gate) return WithOurs(__instance, before) ?? before; }, before);
    }

    /// <summary>In survival the blocks need no research.</summary>
    private static void UnlockedPostfix(EntityCompositeDefinition block, ref bool __result)
    {
        if (!__result && block != null && _compositions.Contains(block.Guid))
            __result = true;
    }

    private static IDefinitionObjectBuilderLocator? WithOurs(ProjectBasedDefinitionSetManagerComponent manager, IDefinitionObjectBuilderLocator before)
    {
        var world = before is DefinitionListLocator l
            ? (DefinitionList)_locatorList!.GetValue(l)!
            : ((Dictionary<string, DefinitionList>)_mountedLists!.GetValue(manager)!)[WorldSet];
        var known = world.Definitions;
        var missing = _entries.Where(e => e.Origin == "needs").Select(e => e.Id).Concat(Definitions.Where(e => e.Parent != null).Select(e => e.Parent!.Value)).Where(g => !known.ContainsKey(g)).Distinct().ToList();
        if (missing.Count > 0)
        {
            Log.Write($"Glass conveyors left out: this game build no longer has {string.Join(", ", missing)}.");
            return null;
        }
        if (known.ContainsKey(_blocks.First()))
            return null; // already in the list

        RegisterFiles();
        var list = new List<DefinitionLoadingData>();
        foreach (var e in Definitions.Where(e => e.Parent == null))
            list.Add(new DefinitionLoadingData(e.Id, e.Origin == "kind" ? typeof(BlockKindDefinition) : typeof(BlockGroupDefinition)));
        // Each of ours is a copy of a stock definition, and the stock one has to list its copies.
        foreach (var family in Definitions.Where(e => e.Parent != null).GroupBy(e => e.Parent!.Value))
        {
            var parent = known[family.Key];
            foreach (var e in family)
                list.Add(new DefinitionLoadingData(e.Id, parent.Type, PartialDefinitionKind.Copy, parent.Guid));
            list.Add(new DefinitionLoadingData(parent.Guid, parent.Type, [], [.. family.Select(e => e.Id)], parent.PartialKind, parent.BaseGuid, parent.Flags));
        }
        var merged = world.MergeWith(new DefinitionList(list.ToArray()), out _);
        Log.Write($"{_blocks.Count} glass conveyors added to the world's blocks ({known.Count} -> {merged.Definitions.Count} definitions).");
        return new DefinitionListLocator(merged);
    }

    /// <summary>Makes our folder readable through the game's own file system and names each file's GUID.</summary>
    private static void RegisterFiles()
    {
        var content = ContentStorageManager.Instance;
        var cache = Singleton<FileSystem>.Instance.ContentCache;
        if (!content.FileExists(Path.Combine(Mount, "manifest.txt")))
            content.MountPath(Mount, new LocalFileReader(Folder, (IFileReader)_nativeFiles!.GetValue(null)!), ignoreCaches: true);
        foreach (var e in Files)
        {
            Guid guid = e.Id;
            var handle = new ResourceHandle(in guid);
            if (!cache.TryTranslateResourceHandle(handle, out _))
                cache.SetMapping(handle, (FileHandle)_fileHandle!.Invoke(null, new object[] { RootPath.Content, Path.Combine(Mount, e.File) })!);
        }
    }
}
