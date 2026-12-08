# Space Engineers Automata Mod: Context & Rulesproject Project

This mod, **Automata**, or **IAI** aims to provide the player with tools to create and automate logistic networks. It features the following elements:
1. **Construction Computer**: Scans an area for unbuilt, damaged and projected blocks and announces the jobs (an Orchestrator auctions them). A block of its own; the only embedding is the **DroneControllerBlock**'s, for its stand-alone weld / grind work.
2. **Logistics Computer**: Required for a grid to take part in logistics: maps its conveyor networks, keeps item Min / Max (terminal lists), announces DeliverMissingInventory / CollectInventorySurplus jobs, bids its items / room on auctions. Never embedded.
3. **Mining Surveyor**: Parses and caches mining data and announces mining jobs. A block of its own, never embedded.
4. **Orchestrator**: Only reads job announcements, builds the task lists, runs the auctions, picks the bidders and announces the winners (asynchronously, over the Virtual Network). It scans nothing itself and embeds nothing.
5. **Drone Controller**: Performs tasks based on its own capabilities. It **embeds** a construction computer for stand-alone operation, allowing it to complete simple construction tasks.
5b. **Target Designator** (`Designator/CLAUDE.md`): a block of its own (`MyProgrammableBlock`, Custom Turret Controller model) that points a camera and sends designator orders to the running orchestrator over the Virtual Network. Never embedded.
6. **Virtual Network**: Simulates a two-layer communication system that allows the other elements of the mod to communicate with each other. Enforces antenna ranges, and ownership and access checks. See [src\Automata.Mod\Data\Scripts\Automata\VirtualNetwork\CLAUDE.md](src\Automata.Mod\Data\Scripts\Automata\VirtualNetwork\CLAUDE.md)

## Repository layout (2026-12-08, biter/refactor)

Split like SERF: a tested core and a game-coupled mod.
- `src/Automata` (`Automata.Core.csproj`, namespaces `Automata.Core.*`): strict C# 6, no references, no game types; fully unit-tested. Holds the pathfinder (`Pathfinding/`, see its CLAUDE.md), the scene DTOs it reads (`Pathfinding/Scene`: `SceneEntry`, `SceneBlock`, `IVoxelStorage`, `ISceneView` / `ILiveScene`), the world services it asks (`Pathfinding/World`: `IPathWorld` rays / gravity / planets / owners / workers, `IPathStorage`), `Config/PathfindingConfig`, `Util/Log` (sink set by the mod), `Util/Text` (player text by resx key) and `Util/PerfStats`. Next to move in: virtual network, inventory, block logic.
- `Geometry/` and `Collections/` mirror VRageMath (same names and API: `Vector3D`, `MatrixD`, `BoundingBoxD`, `MyDynamicAABBTreeD`, ...). Core files switch with `#if AUTOMATA_CORE` usings (`Automata.Core.Geometry` / `Collections`, else `using VRageMath;`; nothing else in those blocks, a test checks): the core project defines AUTOMATA_CORE, the game and the mod project don't, so in game the core runs on VRageMath's own types (no conversions). Only use members VRageMath has; the mod build is the check.
- `src/Automata.Mod` (`Automata.csproj`): the mod (ModAPI, VRage): blocks, sessions, `Data`, `Models`, ... It compiles the core's sources as links (not Geometry / Collections / Threading); `deploy_common.ps1` copies them to `Data\Scripts\Automata\Core` in the staged mod. `Adapters/`: the core's interfaces over the game (`GameScene`: the live scene, blocks as `SceneBlock` with doors / build state kept current; `GameWorld`: rays, planets, owners, `MyAPIGateway.Parallel`, storage; `GameVoxelStorage`). `Pathfinding/Pathfinder.cs`: the session's planner (load / update / save / unload), the core log and text hooked to the mod's, conversions (`Entry(grid)`, `EntityOf(entry)`, `SlimOf(block)`, `Views(cameras)`, `Ids(grids)`) and overloads answering checks with the game entity. Flight lanes and sweep cache stay in the mod.
- `tests/Automata.Tests` (MSTest, net48): core tests (math, tree, scene builder, shape measurer, planner scenarios, core constraints: no IO / reflection / Linq / threads / VRage usings / C# 7). `tests/Automata.Simulation`: scenes as data (`SceneBuilder`: grids of blocks, voxel asteroids), `SimulatedWorld` (rays against block boxes and voxels; queued searches run inline), `Scenarios` (named routes with the answer each must get), `PlanRun`. `tests/Automata.Benchmarks`: the pathfinder benchmark (see `benchmark.md`).
- Build: `dotnet build Automata.sln`; tests: `dotnet test tests/Automata.Tests`. Every pathfinder change: `dotnet run -c Release --project tests/Automata.Benchmarks -- --label "what changed"` and compare with the last run in `benchmark.md` (more than 10% slower: look at it).
- Core text: the core can't use `MyStringId`; it names strings by resx key (`Automata.Core.Util.CoreStrings`) and calls `Text.T` / `Text.F`; the keys are still declared in the mod's `Util/Strings` (the resx generator reads them; `CoreStringsTests` checks every core key is there).

## Code structure

Each entity is defined in a set of files, as follows:
- **<Entity-directory>**: Usually a directory contanining entity files
  - **<Entity>.cs**: A file with same name as directory`.cs`, defines enums and classes relevant to the entity.
- **<Entity>.cs**: Defines the core logic of the entity. If the entity is an embeddable entity, i.e. its class will be embedded in a different block type, this file should be present.
- **<Entity>Block.cs**: The ModAPI hooks to the game (`MyGameLogicComponent`) AND the entity's logic: LogisticsComputerBlock, OrchestratorBlock and ConstructionComputerBlock hold their logic directly (no separate logic class). `ConstructionComputer.cs` stays a class: the scanning / job engine, embedded by the drone and used by ConstructionComputerBlock. Blocks with player settings derive from `Util/SettingsBlockLogic` (XML in mod storage, synced whole with `BlockSettingsPacket`).
- **<Entity>Settings.cs**: Player-controlled settings for the block/entity. These settings must be displayed in the blocks' terminal.
- **<Entity>TerminalControls.cs**: Hooks for hiding default controls, and setting up specific controls for each block.
- **Other files**: there may be other files that don't adapt to this convention, grouped simply because its relevant to the entity in question.

## Core Constraints
- **Language**: C# 6.0 features ONLY (No records, no top-level statements).
- **Communication**: Internal-to-the-mod message queue, that simulates antenna communications by checking signal ranges and antenna ownership.

## Space Engineers coordinate system
- **Up/Down**: +Y / -Y
- **Right/Left**: +X / -X
- **Back/Forward**: +Z / -Z

## Gyroscope Control (Relative to IShipController)
- **Yaw**: Negative = CounterClockwise (towards -X); Positive = Clockwise (towards +X).
- **Pitch**: Negative = Nose Down (-Y); Positive = Nose Up (+Y).
- **Roll**: Negative = CounterClockwise around Z; Positive = Clockwise around Z.


## SE Virtual Networking vs Multiplayer Sync
This mod uses a two-layer communication system. You must distinguish between **Simulation Logic** (Gameplay) and **Multiplayer Syncing** (Technical).


## Reference Docs

The [`./docs`](./docs/) directory contains several useful reference repos:
- **ModAPI**: Keens official Mod API documentation is cloned locally at `docs/SpaceEngineersModAPI/api/`. Each type  as its own HTML file named after its fully-qualified type name (e.g., `VRage.Game.ModAPI.IMyCubeGrid.html`). To look up an API type, read the corresponding HTML file in that folder. Use `xrefmap.yml` in the same directory to find the filename for a given type UID.
- **SEInventorySorter**: A different mod implemented as a client-only plugin. Cloned locally at `docs/SEInvontorySorter`.
- **Nanobot-Build-and-Repair-System**: is a wildly successful mod that implements the Space Engineers client/server protocol, and a large amount of features. Cloned locally at `docs/211SE-Nanobot-Build-and-Repair-System`
- **SE-ModScript-Examples**: A collection of ModScript examples. Cloned locally at `docs/SE-ModScript-Examples`

## Performance-First Development (Server-Side)

Because this mod will be dealing with expensive logic (**pathfinding**) efficiency is the absolute priority. Code must be written to minimize GC pressure, CPU spikes, and main-thread blocking.

### 1. Zero-Allocation & GC Management
- **Avoid Linq**: Never use `.Where()`, `.Select()`, or `.Any()` in update loops. Use `for` or `foreach` on pooled lists.
- **No String Interpolation in Loops**: Do not use `$"Value: {x}"` inside `UpdateAfterSimulation`. Use cached `StringBuilder` or pre-defined strings.
- **Ref Structs & Passing by Ref**: Use `ref` or `in` for large structs like `Vector3D`, `MatrixD`, and `PathfindingContext` to avoid copying data on the stack.
- **Primitive Collections**: Prefer `MyConcurrentDictionary` or `MyConcurrentQueue` from `VRage.Collections` for thread-safe operations.

### 2. API Specific Optimizations
- **Square the Distances**: Always use `Vector3D.DistanceSquared` instead of `Vector3D.Distance` for comparisons to avoid unnecessary `Math.Sqrt` calls.
- **Self Throttling**: The **UpdateAI** method of each entity, should consist of state-machine that decides the next action based on its current state, and should avoid bundling too many actions together.
- **Caching**: Entity classes should cache and reuse its own locals, to prevent unnecessary allocations.

### 3. Logic Branching & Shortcuts
- **Early Exits**: Place the cheapest checks (booleans, enums) at the top of a method. If `!IsEnabled`, return immediately before doing any math.
- **Instruction Counting**: If logic is complex, spread it across multiple frames using a state machine or a counter (`if (tick++ % 10 == 0)`).
- **Bitwise Enums**: Use `[Flags]` enums for `WorkModes` and `Capabilities` to perform lightning-fast capability checks using `&` operators.

### 4. Serialization
- **Serialization formats**: all entities should be serializable to both **XML** and **ProtoBuf**: **XML** would be used to debug, but **Protobuf** must be default, to optimize read/writes.
- **All Entities** should have the proper decorators, in order to be saved/loaded when the game engine requires it, this includes:
  - Entity state
  - Entity player configuration
  - Entity server configuration
  - Entity's MessageQueue inboxes and outboxes
- **Non-entities that need to be saved**: The **IAISession** component, **MessageQueue**, and **Config** are implemented as singletons, and need to be serialized and saved/loaded as well.
- **Pathfinding**: **Pathfinding** is unique to **Drone Controller**s, but pathfinding results of a series of expensive operations, and the results must be cached, and serialized for save/load, in order to avoid recomputing.

## Blocks (2026-10-02)
- Drone controller: `RemoteControl` subtype, large and small. Every remote control control / action is hidden on it except On / Off and the generic terminal fields (whitelist in DroneControllerTerminalControls).
- Target Designator: `MyProgrammableBlock` subtypes `AutomataLargeTargetDesignator` / `AutomataSmallTargetDesignator` (vanilla turret controller model and mount points, `BlockPairName` `AutomataTargetDesignator`), terminal controls via `Designator/TargetDesignatorTerminalControls`.
- Orchestrator, Logistics Computer, Construction Computer, Mining Surveyor: `MyProgrammableBlock` subtypes (LCD support) with the broadcast controller model (`Models\Cubes\Large\Broadcast.mwm`), large grid only. The programmable block's Edit / Argument / Run / Recompile controls and Run actions are hidden on them (`Util/AutomataProgrammableBlocks`, subtype prefix "Automata"); On / Off, generic fields and LCD controls stay. SBC ScreenAreas: `AutomataScreen_01` / `AutomataScreen_02` (the custom model's screen materials must use these names). Changing the orchestrator from BroadcastController to MyProgrammableBlock breaks orchestrators placed in older saves.
- Only standard connectors are ports: `ConveyorNetwork.IsStandardConnector` (vanilla small subtypes, or a 1-cell small-grid connector, are small). A drone with a small connector is in error; a logistics computer ignores small connectors (warning).

## Item keys (2026-10-02)
`Inventory/ItemKeys`: a component's key is its subtype ("SteelPlate"); anything else is "Type/Subtype" ("Ingot/Iron", "Ore/Iron", "PhysicalGunObject/WelderItem", "AmmoMagazine/NATO_25x184mm"). `DiscreteInventory.AddItems(IMyInventory)`, `AutomataSession.componentLookup` (all physical items, mass / volume), the drone's load / unload, logistics jobs and Min / Max entries all use these keys. `AutomataSession.itemCatalog`: listed items sorted Components, Tools, PlayerWeapons, PlayerAmmo, BlockAmmo, Ingots, Ores; `TryResolveItem` finds an item by key, subtype or display name (ambiguous names such as "Iron" need the key).

## UI strings (2026-10-22)
Every user-facing string is a `MyStringId` in `src/Automata.Mod/Data/Scripts/Automata/Util/Strings/` (`partial class MyStrings`), nowhere else (the core: by key, see Repository layout): no string fields in the blocks. Keen's way: one id per string and block, `<Block>_<Name>` (`Drone_EnableAI`), so the same English word in two blocks is two ids and can be translated differently. One file per block (`DroneControllerStrings.cs` `Drone_`, `DesignatorStrings.cs` `Designator_`, `OrchestratorStrings.cs` `Orchestrator_`, `ConstructionComputerStrings.cs` `Construction_`, `MiningSurveyorStrings.cs` `Mining_`, `LogisticsComputerStrings.cs` `Logistics_`), everything else in `Strings.cs` (`Common_`; `BLANK` = ""). `KeenStrings.cs`: `Keen_*` = strings the game already has (resx key = Keen's own, e.g. "Stop", "None"): reuse those for context-free words, they come translated.

Each line: `public static readonly MyStringId Drone_EnableAI = MyStringId.GetOrCompute("{LOC:Drone_EnableAI}"); // "Enable AI"`. The id inside the `{LOC:...}` tag is the resx key, the C# literal in the comment is the English text. The tag is required: a mod's resx lives in the game's `MyLocalization` "Common" context, which `MyTexts.GetString` only reaches through `{LOC:key}` tags; a bare `GetOrCompute("Drone_X")` shows the raw id in game. A tooltip is the title's symbol + `Tooltip`; the top of each block file has the block's `DisplayName_Automata_X` / `Description_Automata_X` (used by the .sbc); symbols are sorted by name below them. Whole phrases are one string each (no `Loc.Compose`, which is gone): a toolbar action "Toggle Draw Construction field On" is its own string.

`Data/Localization/MyTexts.resx` is generated, never edited: after changing a string run `python tools/generate_mytexts_resx.py` (rewrites the whole file, so keys not in Util/Strings disappear; prints `insert <line>: <key>` / `remove: <key>`; `--check` tells whether it is out of date). A missing resx entry shows the raw id in game. Not moved (not text): the `*Material` ids ("Square", "WhiteDot") and ids built at runtime (block names, item names, list rows, `Loc.Id`).

## Debug logging
Debug level (server config) logs the virtual network (registrations, every broadcast with its recipient count and why others were skipped, reads), the orchestrator (announcements, bids, why an auction waits, trips, winners), logistics computers (networks, jobs, bids per network, awards), construction computers (scans, jobs, awards) and the drone's loads / unloads. Prefixes: `VNet:`, `Orchestrator <id>:`, `LC <id>:`, `CC <id>:`, `MS <id>:`, `Drone <id>:` (combat: `Drone <id>: combat:`).
- **Every `Log.Debug` call is gated on its own line: `if (Log.DebugEnabled) Log.Debug(...);`** (arguments are not built or boxed when debug is off). Keep the guard and the call on the same line (the call's arguments may continue on the next lines): `deploy_local_nolog.ps1` (`tools/LogStripper.cs`) turns `Log.DebugEnabled` into `false` and each `Log.*` statement into `{}`. A multi-statement block under one `if (Log.DebugEnabled)` is fine too. After a braceless `if (x)` write `if (x) if (Log.DebugEnabled) Log.Debug(...)`, unless an `else` follows: then use braces.
- `Automata.ini` keeps the shipped default log level (`Error|Warning`); `deploy_local.ps1` sets the level in the DEPLOYED copy only: every level by default, or `-LogLevel 'Error|Warning'` (any of Verbose, Info, Debug, Warning, Error, Quiet; `-LogLevel Shipped` keeps the ini's own).
- `deploy_dedicated_local.bat` / `.ps1`: fast solo DS testing - the mod goes to the local dedicated server's workshop cache (`%APPDATA%\SpaceEngineersDedicated\content\244850\<WorkshopId>`) and this PC's client workshop cache under the WorkshopId of `src/Automata.Mod/modinfo.sbmi`, and the server world's mod list gets the workshop entry instead of the local one: the client joins (Direct connect 127.0.0.1:27016) without publishing. `-Restart` / `-Start` (re)start the server, `-LogLevel` as above, `-SkipClient`, `-SkipWorld`.
- `mod_version_debug.bat` / `.ps1`: watches those deployed copies (server, client) and, when their scripts change, writes their fingerprint into `Data/Scripts/Automata/AutomataSession.ModVersion.cs` of the copy (`AutomataSession.MOD_VERSION_DEBUG`: hash, time, files, branch@commit, "repo build" or "NOT the repository's scripts" - Steam replaced it with the published version). The repository's copy of that file stays `""`; the deploy runs it with `-Once`. In debug mode (server LogLevel includes Debug) the mod announces the server's and the client's builds in the chat after load (`AutomataSession.Build.cs`).

## Persistence through a world save (2026-10-02)
One save struct per block, protobuf, base64, prefix `AS1:` (`Util/BlockSave`), in the block's mod storage under `AutomataSession.MOD_GUID` (the only storage key). Written whenever the game builds the block's object builder (IsSerialized: world save, streaming, copies) and when settings change; runtime parts are the server's only. Applied at load once item keys are indexed and the message queue is up (`BlockSave.CanRestore`); times stored relative (ticks ago / seconds left). Storage without the prefix is the older settings-only format (read as settings).
- `LogisticsComputerSaveData`: settings; state = request / push jobs, bid promises per network, counters.
- `ConstructionComputerSaveData`: settings; state = cached jobs (blocks, announcement, awarded / hold), counters, planner sweep frames of its grids.
- `MiningSurveyorSaveData`: settings (orders, server-written known-ore list); state = deposits, deposits found depleted (1 h), order progress, jobs, counters.
- `OrchestratorSaveData`: state = inbox (queued announcements, bids of open auctions), open auctions, known jobs, unsent winners / failures, counters.
- `DroneSaveData` (also the custom component data): settings; job (task list + index, resumed at the start of its task group; outstanding bid); operating state (learnt work tilt, thruster baseline, refuel flags, unreachable blocks, planner sweep frames, ore scans not delivered); combat handover state; the award behind its job and job reports not heard yet.
- Every save struct records the block's `EntityId`: a copy (paste, blueprint, projection) has a new id and drops the runtime state (`BlockSave.OwnState`). Settings are never written before the storage was read (`SettingsBlockLogic`). Members whose default is not 0 / false are `IsRequired`.
- Messages in flight are saved by the virtual network, not by the blocks: `MessageQueue.Serialize()` / `Deserialize()` from the session's `SaveData` / `Init` (server), file `Automata_Messages.bin`, ages kept; payloads are never encoded otherwise (shared read-only objects, `VirtualNetwork/CLAUDE.md`). Inbox = received but not yet processed (only the orchestrator has one: its queue and auction bids; the others act on what they read at once). Messages whose sender isn't registered (yet) stay queued until they expire.
- Not saved, rebuilt: routes (re-planned on resume: 0.08 ms median, 0.8 ms p95 over 1261 logged routes) and the pathfinding scene (`GameScene`: ~1 us per block to build, kept 30 min unused within a session).

## Job handshake (2026-10-02)
See `TODO/10-handshake.md`: announce, queue (orchestrators dedupe between them), auction, winner / failure (no bid, dropped, refused: all told), drone outcome reports (`JobStatusReport` on TASKS_COMPLETED / TASKS_ABORTED) that close or reopen the announcer's job. Messages live 10 s; a reader takes what is alive and in range when it reads (no subscriptions; out of range = missed); delivery is told afterwards (`Message<T>.Delivered`) and the senders that need it resend. See `VirtualNetwork/CLAUDE.md`.
