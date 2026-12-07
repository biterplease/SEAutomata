# Automata: Player Guide

## Current status, what's implemented, what's planned

This mod is still very early in development. While some of its features work, a lot of it still needs polishing, namely:
- Welding and grinding: works 80% of the time, there are times where drones get stuck and need manual rescue, or simply burn all their battery/fuel trying to navigate to a block that they should be able to without issue
- Mining is slow: In order to not accidentally destroy the ore voxels, drones start mining with some distance from the ores. This results in the drone collecting several trips of stone, before the ore starts coming in
- Timing issues: in order to reduce effect on simulation speed, actions are often throttled and deferred, this leads to getting feeling that things are not happening at all.

The above said, welding, grinding, mining, logistic deliveries, ore scouting, combat, as well as the docking, takeoff, navigation, and healthcheck of the drone, work at acceptable levels, but I'm still working to make them better and more reliable.

### Tested, needs more testing:
- Server stuff: multiplayer infrastructure is working. However, it's only been tested in a local server, with a single player. Use with caution. Please report any issues in a comment, or ping me in the KSH discord.
- Moving grids: drones can operate on moving grids, but, since the pathfinding is queued, and deferred, it can't catch up with sudden movements of another ship.
    - OK: a mobile ship moving in a constant, stable vector
    - NOT OK: a mobile ship accelerating, or rotating, or both
    - This does not mean that they don't avoid obstacles. They are good at avoiding other drones, or obstacles. It's when their actual target (connector, weld target) is moving, that it becomes a problem.

### Planned features:

- Rovers: for the really massive cargo move jobs, rovers should be available.
- Mod config menu: live update server settings
- Models: LG drone controller, all computers, still using vanilla models, custom models with custom actions are underway.
