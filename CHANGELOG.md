# Change log

What changed with each commit, newest first. Changes that are not in a commit yet are under "Not committed yet".
A commit can't contain its own id, so the newest entry gets its id with the next update of this file.

## Not committed yet

- Added this change log.

## 2026-12-24 - Fixed License copyright (`adef523`)

- `LICENSE.txt`: filled in the year and the name, which were still the template's placeholders.

## 2026-12-24 - Fix crash on exit issue (`a98abed`)

- Fixed a crash when quitting the game. The models of the travelling items are now given back as soon as the game
  announces that it is quitting, while the renderer is still running. Nothing is drawn in the glass after that.
- If the renderer has already closed when the items are cleaned up, the plugin just forgets the models, because
  giving them back at that point crashes the game.
- The plugin log now says how many item models were given back at exit, or that the renderer had closed first.

## 2026-12-24 - Merge branch 'master' (`26c7820`)

- Brought together the two commits below. No changes of its own.

## 2026-12-24 - Changed so that all items move slowly through the conveyors (`40b843e`)

- Removed the limit of 300 stacks on their way at once, above which further stacks arrived instantly. Now everything
  travels, however much there is.
- At most 400 items are still drawn at once, but they are now shared out: when it gets busy each stack shows fewer
  items, so that as many stacks as possible still show at least one.
- New `Traffic.cs` keeps track of everything on its way, with running totals for each destination, so that a
  transfer doesn't have to look through all the other stacks.
- Items stand still while the game is paused.
- An item whose model can't be read or built stays invisible and is named in the log. The other items are still drawn.
- README: replaced the 300-stack limit with the drawing limit, and added that containers with a fixed number of slots
  still get their items at once.

## 2026-12-24 - Update README to include Claude Code mention (`6e02c2b`)

- README: added that the plugin was made with Claude Code.

## 2026-12-23 - Add project files (`49b3288`)

First version of the plugin.

- Eight glass conveyor blocks: straight, curve, T-junction and cross junction, each large and small, with their own
  models (including damaged ones), icons and recipes.
- Items that go through glass take time and are visible on their way. Ordinary conveyors still move items instantly.
- If a conveyor breaks, or the destination is full or gone, the items go back to where they came from. If there is no
  room there, they float beside the conveyor.
- Items on their way are delivered at once when the game saves.
- `settings.json` for the speed, the longest trip time, the number of items shown per stack and their size. Changes
  apply while the game runs.
- `launch.cmd` to start the game with the plugin, and scripts to build, deploy and package it.
- The Blender script and the converters that make the models and block definitions, in `Art\`.
- README.

## 2026-12-23 - Add .gitattributes and LICENSE.txt (`6f48d28`)

- Set up the repository, with an MIT licence.
