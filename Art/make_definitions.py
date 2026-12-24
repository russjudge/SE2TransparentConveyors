"""Writes the glass conveyors' definition files and manifest into Content/GlassConveyors.
Usage: make_definitions.py <the game's Vanilla/Content folder> <this plugin's Content folder>

Every definition is a copy of the stock conveyor's of the same shape and size, so ports, conveyor behaviour, sounds and
sparks are the game's own; only what is listed here differs. The GUIDs are part of saved games: never change them."""
import glob, json, os, sys

GAME, OUT = sys.argv[1], os.path.join(sys.argv[2], "GlassConveyors")
STEM = "9c4f2a6e-31b8-4d75-8e0a-5b7d3c61"
V23 = {"Game2": "2.3.0.1331", "System.Runtime": "1.0.0.0", "VRage": "2.3.0.1331"}
V40 = {"Game2": "4.0.0.2306", "System.Runtime": "1.0.0.0", "VRage": "4.0.0.2306"}
CUBE = "Game2:Keen.Game2.Simulation.WorldObjects.CubeBlocks."
MENU = "Game2:Keen.Game2.Simulation.StreamedUI.Categories."
GLASS, TUBE, CONSTRUCTION = "f882a509-434f-4d05-ad2d-41491f6591b5", "b4216d5c-5c05-4788-a737-e6cd42c9f635", "824e331b-a798-479e-9276-5d35dc02df35"
SCAFFOLD, RAW = "4050183d-1340-4643-b8b9-124981f2121d", "03a61f23-40d5-48bf-9fed-f9df6540fdf3"  # construction stage materials
CONVEYOR, AUTOMATIC_NODE = "7676a089-eb82-4d92-af31-6d34ef9d8e3c", "aac92875-aa46-4d0f-af17-4b95e80364c6"
BREAKABLE, MODEL, FUNCTIONAL, SWAPPER = "bc5652a0-1296-4040-adc3-a2b9c35d5afc", "d358358e-30b3-484a-b8b8-2e5568c7298b", "91e12dcf-837b-4bec-8269-cf48c52a1e1f", "abd48067-db5f-4240-a5d3-c37ad253330a"
BREAKABLE_TAGS = ["IBlockPhysicsColliderProvider", "PhysicsColliderProvider", "IMountPointModifier", "IIntegrityModifier", "BreakableBlockComponent"]

# number (part of the GUIDs), name, stock folder, large?, name in the build menu
BLOCKS = [
    (0, "GlassConveyorStraight250", "ConveyorStraight/250", True, "Transparent Conveyor Straight"),
    (1, "GlassConveyorCurve200", "ConveyorCurve/200", True, "Transparent Conveyor Curve"),
    (2, "GlassConveyorT250", "ConveyorJunctionT/250", True, "Transparent Conveyor T-Junction"),
    (3, "GlassConveyorCross250", "ConveyorJunctionCross/250", True, "Transparent Conveyor Cross Junction"),
    (4, "GlassConveyorStraight50", "ConveyorStraight/50", False, "Transparent Conveyor Straight"),
    (5, "GlassConveyorCurve50", "ConveyorCurve/50", False, "Transparent Conveyor Curve"),
    (6, "GlassConveyorT50", "ConveyorJunctionT/50", False, "Transparent Conveyor T-Junction"),
    (7, "GlassConveyorCross50", "ConveyorJunctionCross/50", False, "Transparent Conveyor Cross Junction"),
]
DESCRIPTION = "A conveyor made of glass. Items take a moment to travel through it, and you can watch them go by."
SUBCATEGORY = {True: "359d7f24-e440-4da7-8f39-7440ca12f8ce", False: "50e477ee-1b13-4bd1-8314-e840baf4e5cb"}  # Logistics > Large / Small Conveyors

manifest, needs = [], {GLASS, TUBE, CONSTRUCTION, SCAFFOLD, RAW, *SUBCATEGORY.values()}


def write(guid, file, type_, value, parent, bundles=V23):
    """parent: the stock definition ours is a copy of, or 'kind' / 'group' for a new one."""
    with open(os.path.join(OUT, file), "w", encoding="utf-8", newline="\n") as f:
        json.dump({"$Bundles": bundles, "$Type": type_, "$Value": {"Guid": guid, **value}}, f, indent=1)
    manifest.append((guid, file, parent))


def resource(guid, file):
    manifest.append((guid, file, "file"))


def stock(folder, ending):
    found = [f for f in glob.glob(os.path.join(GAME, "Blocks/Conveyors", folder, "*.def")) if os.path.basename(f).endswith(ending)]
    if ending == ".def":
        found = [f for f in found if "_" not in os.path.basename(f)]
    assert len(found) == 1, (folder, ending, found)
    return json.load(open(found[0], encoding="utf-8-sig"))


def delta(keys, changed, removed=()):
    return {"$DeltaEncoded": True, "Keys": keys, "Changed": changed, "Removed": list(removed)}


os.makedirs(OUT, exist_ok=True)
for f in glob.glob(os.path.join(OUT, "*.def")):
    os.remove(f)

for number, name, folder, large, title in BLOCKS:
    ours = lambda n: f"{STEM}e{number}{n:02x}"
    key = lambda n: f"{STEM}f{number}{n:02x}"
    binding, server, client, server_comp, client_comp, model, block, swapper, recipe, kind, node = (ours(i) for i in range(1, 12))
    whole, fractured, bent, icon = (ours(i) for i in range(0x10, 0x14))
    ref = lambda g: "{G}" + g

    old = stock(folder, ".def")
    write(binding, f"{name}.def", old["$Type"], {"ServerComposite": server_comp, "ClientPrefab": client}, old["$Value"]["Guid"])

    # The glass models have no separate fracture pieces, so the "breakable" part goes, as in the stock 25 cm Sensor.
    for side, prefab, comp in (("Server", server, server_comp), ("Client", client, client_comp)):
        old_comp, old_prefab = stock(folder, f"_{side}Composition.def"), stock(folder, f"_{side}.def")
        keys = [k for k in old_comp["$Value"]["Components"]["Keys"] if k != BREAKABLE]
        write(prefab, f"{name}_{side}.def", old_prefab["$Type"], {"_entity": {"Definition": comp, "ObjectBuilders": delta(keys, [], [BREAKABLE])}}, old_prefab["$Value"]["Guid"])
        changed = {MODEL: model, FUNCTIONAL: block, CONVEYOR: node, **({SWAPPER: swapper} if side == "Client" else {})}
        write(comp, f"{name}_{side}Composition.def", old_comp["$Type"], {
            "TagSlots": {"$DeltaEncoded": True, "RemovedKeys": BREAKABLE_TAGS, "ModifiedKeys": []},
            "Components": delta(keys, [{"Kind": "Update", "Index": i, "Value": {"Definition": changed[k]}} for i, k in enumerate(keys) if k in changed], [BREAKABLE])}, old_comp["$Value"]["Guid"])

    old = stock(folder, "_BlockModelDefinition.def")["$Value"]
    dummies = old["Dummies"]  # a plain list, or a list of changes to an empty one
    dummies = [(d["Key"], d["Value"]) for d in dummies] if isinstance(dummies, list) else [(dummies["Keys"][c["Index"]], c["Value"]) for c in dummies["Changed"]]
    ports = [i for i, (_, d) in enumerate(dummies) if d.get("SupportingFracture")]
    assert len(ports) == {0: 2, 1: 2, 2: 3, 3: 4}[number % 4], (name, len(ports))
    # Without a breakable part the game would treat a two-port conveyor as a mere line between others. Stock ones are
    # nodes of the conveyor network, so ours say so themselves: one node, one edge per port.
    edges = [{"Key": key(0x60 + i), "Value": {"$Type": "Game2:Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Conveyors.ConveyorSubgraphNode+ExternalEdge", "Id": i, "DummyName": dummies[i][1]["Name"]}} for i in ports]
    write(node, f"{name}_ConveyorComponentDefinition.def", CUBE + "ResourceDistribution.Conveyors.ConveyorComponentDefinitionObjectBuilder", {"ConveyorSubgraph": {"Nodes": {"_data": [
        {"Key": key(0x70), "Value": {"ConnectedEdges": {"_data": edges}, "InventoryTags": {"_data": []}, "FilterTag": None, "FilterOutputEdge": None}}]}}}, AUTOMATIC_NODE)
    part = lambda n, mesh, show, material=None: {"Key": key(n), "Value": {"MeshPart": mesh, "ShowPart": show, "SetMaterial": material, "ResetToSkinMaterial": False, "ApplyOnlyWhenDamaged": False}}
    stage = lambda n, ratio, at, parts: {"Key": key(n), "Value": {"BuildRatioLowerBound": ratio, "Model": at, "PartChanges": {"_data": parts}}}
    metals, others = ["PaintedMetalColorable", "PaintedMetalDarker", "BrushedMetal"], ["EmissiveGreen", "ClearGlass"]
    write(model, f"{name}_BlockModelDefinition.def", CUBE + "Models.BlockModelComponentDefinitionObjectBuilder", {
        "Model": ref(whole),
        "Dummies": delta([k for k, _ in dummies], [{"Kind": "Update", "Index": i, "Value": {"SupportingFracture": None, "HighlightSection": {"Id": "Conveyor"}}} for i in ports]),
        "FractureModel": ref(fractured), "DamagedModel": ref(bent),
        # the small T-junction pairs up its own models here; inherited, those would point at models we don't use
        **{k: {"$DeltaEncoded": True, "RemovedKeys": [m["$Key"] for m in old[k]["ModifiedKeys"]], "ModifiedKeys": []} for k in ("DamagedReplacementModels", "FractureReplacementModels") if k in old},
        "BuildProgressModels": [  # a bare frame, then the metal, then the glass
            stage(0x10, 0, ref(fractured), [part(0x20 + i, p, False) for i, p in enumerate(metals + others)] + [part(0x28, "Scaffold-BrushedMetal", None, SCAFFOLD)]),
            stage(0x11, 0.3, None, [part(0x30, "Scaffold-BrushedMetal", False)] + [part(0x31 + i, p, True, RAW) for i, p in enumerate(metals)]),
            stage(0x12, 1, ref(whole), [])]}, old["Guid"], V40)

    old = stock(folder, "_ConveyorFunctionalBlockDefinition.def")
    write(block, f"{name}_FunctionalBlockDefinition.def", old["$Type"], {"UIData": {"Name": title, "Icon": ref(icon)}, "Recipe": recipe, "BlockKind": kind}, old["$Value"]["Guid"])

    # Glass where the stock block has steel plates (large) or construction components (small).
    item = lambda n, g, a: {"Key": key(n), "Value": {"Item": g, "Amount": a}}
    critical = [item(0x40, TUBE, 2), item(0x41, GLASS, 5)] if large else [item(0x40, CONSTRUCTION, 2), item(0x42, TUBE, 2), item(0x41, GLASS, 3)]
    write(recipe, f"{name}_RecipeDefinition.def", CUBE + "CubeBlockRecipeDefinitionObjectBuilder", {"CriticalItems": critical, "OptionalItems": [item(0x43, GLASS, 3)]}, old["$Value"]["Recipe"])

    old = stock(folder, "_BlockMaterialSwapperDefinition.def")
    write(swapper, f"{name}_MaterialSwapperDefinition.def", old["$Type"], {
        "WorkingReplacementModels": {"$DeltaEncoded": True, "Removed": old["$Value"]["WorkingReplacementModels"]["Added"], "Added": [ref(g) for g in (whole, fractured, bent)]}}, old["$Value"]["Guid"])

    write(kind, f"{name}_BlockKindDefinition.def", MENU + "BlockKindDefinitionObjectBuilder", {
        "Name": title, "Description": DESCRIPTION, "OrderingPriority": 300 + 100 * (number % 4),
        "BlockGroups": [{"Key": key(0x50), "Value": f"{STEM}ef0{1 if large else 2}"}]}, "kind")
    resource(whole, f"Models/{name}.vrm"), resource(fractured, f"Models/{name}_Fractured.vrm"), resource(bent, f"Models/{name}_Deformed.vrm"), resource(icon, f"Icons/{name}_Icon.png")

for n, large in ((1, True), (2, False)):
    write(f"{STEM}ef0{n}", f"GlassConveyors{'Large' if large else 'Small'}_BlockGroupDefinition.def", MENU + "BlockGroupDefinitionObjectBuilder", {
        "Name": "Transparent Conveyors", "Order": 250, "Subcategories": [{"Key": f"{STEM}ff0{n}", "Value": SUBCATEGORY[large]}], "BlockKinds": []}, "group")

with open(os.path.join(OUT, "manifest.txt"), "w", encoding="utf-8", newline="\n") as f:
    f.write("# GUID | file | what it is a copy of (or kind, group, file). Written by Art/make_definitions.py.\n")
    f.writelines(" | ".join(m) + "\n" for m in manifest)
    f.writelines(f"{g} | - | needs\n" for g in sorted(needs))
print(len(manifest), "entries,", len(glob.glob(os.path.join(OUT, "*.def"))), "definition files")
