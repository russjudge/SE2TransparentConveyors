# SE2TransparentConveyors

Made with Claude Code.

Space Engineers 2 prototype plugin. Conveyors made of glass: you see every item glide through
them on its way.

## Before you run it

This is a prototype plugin, not part of the game. A plugin is code that runs inside Space
Engineers 2 with the same access to your PC as any program you start, and it is not signed or
checked by anyone. Only run it if you trust the person who gave you this zip, and back up any
save you care about first.

## Try it

1. Unzip anywhere.
2. Double-click `launch.cmd`. It finds Space Engineers 2 through Steam and starts it with the plugin.
   If it can't find Steam, run `.\find-game.ps1 -SteamDir "<folder containing steam.exe>"` once in PowerShell.
3. Load a world. Open the block menu and look for *Transparent Conveyors* under
   Logistics, in both the large and the small conveyors. Build a line of them between two cargo
   containers, then move something from one container to the other in the terminal's inventory screen
   and watch the glass.

In the project folder instead of the zip? `launch.cmd` there does the same with the plugin as last built
(`deploy.cmd` builds it first). Either one loads this plugin only.

Prefer starting from Steam? Add this to the game's Launch Options instead. The game reads only one `-plugins:`
argument, so list several plugins in it with `;` between them:
`-plugins:"C:\full\path\to\SE2TransparentConveyors.dll"`

## What it does

- Eight new blocks: straight, curve, T-junction and cross junction, each large and small. They are the
  size and weight of the ordinary ones, connect to them, and need glass where those need steel plates.
- An item that goes through glass takes time: it leaves its container, slides through each glass
  conveyor, and only then arrives. A big stack shows as up to five items in a row.
- Ordinary conveyors are unchanged. On a mixed line only the glass part takes time.
- It works for everything conveyors do: drills, refineries, assemblers, sorters and moving things by hand.
- If the way is broken while something is in it, the items go back to where they came from. If the
  destination is full or gone, likewise; and if there is no room there either, they float beside the conveyor.
- Settings: `settings.json` next to the DLL, made the first time you play. Changes apply as soon as you save it.
  `Speed` (metres per second, 4), `LongestTripSeconds` (long lines go faster to keep to it, 10),
  `ItemsShownPerStack` (5) and `ItemSize` (1).

## Keys

None.

## Known limits

- Prototype: single player only unless stated otherwise.
- Items on their way are delivered at once when the game saves, so nothing is lost if you quit mid-trip.
- A world with these blocks opened without the plugin loses the blocks (the rest of the ship is fine).
- They look dented when damaged, but don't break into pieces like the ordinary ones.
- However much is on its way, all of it travels, but at most 400 items are drawn at once. When it gets busy each
  stack shows fewer items, so that as many stacks as possible still show one.
- Containers with a fixed number of slots still get their items at once, as in the unmodded game.
- Built against Space Engineers 2 4.1.1.97 (Steam). A game update can break it.

## Logs

- Plugin: `%APPDATA%\SpaceEngineers2\TransparentConveyors\`
- Game: `%APPDATA%\SpaceEngineers2\Temp\Logs\` (search for "Plugin NOT loaded" if nothing happens)

## Third-party

Uses [Harmony](https://github.com/pardeike/Harmony) (`0Harmony.dll`), MIT licence - see
`0Harmony-LICENSE.txt`.

## Build from source

`run-game.ps1` builds, deploys a copy to `bin\Deploy` and launches the game.
`package.ps1` makes the shareable zip in `dist\`.
