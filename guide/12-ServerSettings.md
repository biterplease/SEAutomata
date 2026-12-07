
## Server settings

Server admins can tune the mod in its ini files, in the mod's own folder (for a Workshop install, the mod's folder under `steamapps\workshop\content\244850\`, or the dedicated server's `content` folder). Keep a copy of your edited file: a Workshop update replaces it.

- **Automata.server.ini**: read by dedicated servers. Same settings as Automata.ini, with tighter pathfinding limits (shorter searches, fewer remembered routes). A dedicated server without it reads Automata.ini.
- **Automata.ini**: read in single player and when a player hosts the game. The defaults below are this file's.
- Values outside the allowed range are clamped to it. Missing or unreadable values use the default.

### [Pathfinding]

How drones plan their routes and see obstacles. These are the main CPU settings for flying.

A route is planned in stages, each tried when the ones before it find no way: the player's custom routes, a straight line (with a few detours), the route memory, the block lattice (inside a static grid), Lazy Theta* (on worker threads), the asteroid lattice, and last a reposition. A plan that fails at the full clearance is tried again with less room, down to 0.1 m.

| Setting | Default | What it does |
| --- | --- | --- |
| MaxRepositionAttempts | 15 | How many detours one route may take around obstacles, and how many times a drone re-plans a blocked route before the task fails. |
| AllowLazyTheta | true | The Lazy Theta* stage: when the earlier stages find no way, a search looks for one around the obstacle (out of asteroid pockets and caves, through cluttered bases). Off: those routes fail and the drone repositions. |
| ThetaSearchRadius | 600 | Metres the search covers around the stretch that failed (50 to 2000). Further goals are searched for part of the way. |
| ThetaMaxExpansions | 6000 | Most cells one search on the main thread looks at (100 to 100000). A worker search looks at as many cells per millisecond, for up to PathSearchMaxMs. |
| ThetaMaxMs | 20 | Most milliseconds one search on the main thread may take (1 to 500). |
| PathSearchWorkers | 2 | Lazy Theta* searches run on this many worker threads (0 to 8; 0 = on the main thread). The drone waits for the answer ("Pending"). |
| PathSearchMaxMs | 100 | Most milliseconds one worker search may take (1 to 1000). Worker time doesn't affect simulation speed. |
| StraightMaxMs | 40 | Most milliseconds the straight-line stage (detours) may take before the later stages take over (0 to 1000; 0 = no limit). |
| MemoryMaxMs | 40 | Most milliseconds the route-memory stage may take (0 to 1000; 0 = no limit). |
| RealShapeConfirm | true | A static grid's blocks count by their real shape (a railing, a half block, a window, an open door) instead of their whole cell: drones fit through gaps narrower than a cell. Each kind of block is measured once with rays and remembered. Off (also when the setting is missing from the file): every block is its whole cell, which is cheaper. |
| LatticeSearch | true | The block lattice stage: inside a static grid (a tunnel, a maze, a hangar), a search on the grid's own block lattice that turns the drone to fit. Off: such routes are left to Lazy Theta*, which sees cell boxes only. |
| LatticeMaxMs | 40 | Most milliseconds one lattice search may take (1 to 500). The work is also spread over ticks, a few milliseconds each. |
| MaxPathNodes | 2000 | Most points in one route (at least 100). Very long planet routes use wider steps to stay within it. |
| RequireCamerasForPathfinding | true | On: drones only see far-off obstacles through working, switched-on cameras, each looking along its facing from where it is mounted (six cameras cover every direction). Turn off if your server doesn't allow cameras. Off: every drone sees as if it had one camera on the front of its hull, looking forward. |
| RequireSensorsForPathfinding | true | On: drones only see close obstacles within range of a working, switched-on sensor block, around where that sensor is mounted (the sensor's own range settings don't matter): a long ship with one sensor at an end only senses around that end. Turn off if your server doesn't allow sensors. Off: every drone senses that range all around its hull. |
| CameraRange | 1500 | How far a camera sees, in metres (10 to 5000). |
| SimulatedSensorRange | 100 | How far a sensor sees, in metres (1 to 500). |
| RaysPerTick | 120 | Obstacle checks per tick, shared by all drones on the server (5 to 1000). Lower uses less CPU, but drones notice obstacles later when many are flying. |
| ArcMinDistance | 300 | On planets, routes longer than this (metres) follow the planet's curve (50 to 100000). |
| PathMemoryMaxNodes | 10000 | Most remembered points (100 to 100000); the least recently used are forgotten first. The route memory is shared by all drones and saved with the world. |
| PathMemoryMaxAgeHours | 24 | Hours a remembered way may go unused before it is forgotten (1 to 8760). Custom routes recorded by players never expire. |
| FlightLaneExpirationMinutes | 1440 | Minutes a flight lane may go unused before it is dropped (5 to 525600). Lanes are always on. |

### [Drone]

| Setting | Default | What it does |
| --- | --- | --- |
| TaskTimeoutSeconds | 30 | The highest **Task timeout** a player can set on a drone (10 to 600). A task that stops making progress for that long fails. |
| DebugDrawTimeoutSeconds | 300 | The debug overlays (drone construction field and navigation targets, construction computer field, orchestrator parking area and lanes, `/automata debugdraw`) switch themselves off after this many seconds (10 to 3600). |
| ComponentCheckIntervalSeconds | 600 | How often a drone re-checks all of its own blocks (60 to 86400). Adding or removing blocks triggers a check anyway. |
| CombatMaxDetectionRange | 2000 | Enemies the AI Defensive block reports farther away than this (metres) are ignored (100 to 50000). The vanilla block sees 2000 m; raise it only for modded AI blocks. |

### [ConstructionComputer]

| Setting | Default | What it does |
| --- | --- | --- |
| DroneMaxJobsPerScan | 125 | Stand-alone drones: most blocks taken from one scan of the construction field (1 to 1000). |
| DroneScanIntervalSeconds | 30 | Stand-alone drones: seconds between scans while idle, and the pause after a failed trip (5 to 3600). |
| MaxPublishedJobs | 10 | Construction Computers: jobs open at once that no drone has taken yet (1 to 100). Higher lets more drones start at the same time, at the cost of more auctions. |

### [Orchestrator]

| Setting | Default | What it does |
| --- | --- | --- |
| MaxConcurrentAuctions | 10 | Auctions one Orchestrator runs at once (1 to 100). Further jobs wait in its queue. |
| NoBidTimeoutSeconds | 60 | An auction with no drone bid for this long is dropped, and the computer that announced it is told (10 to 600). |
| FailedJobHoldSeconds | 60 | How long that computer then waits before announcing the job again (10 to 7200). The **Retry jobs** buttons skip the wait. |

### [Mining]

| Setting | Default | What it does |
| --- | --- | --- |
| ScanCellsPerUpdate | 8 | How much of the voxel world one ore scan reads at a time (32 m cells, every 10 ticks; 1 to 128). The CPU cap of ore scanning: higher finishes scans faster but costs more. |
| MaxScanRadius | 300 | Ore scans reach at most this far, in metres, whatever the ore detector's range (50 to 2000). |
| DepositMergeMeters | 50 | The same ore found within this distance of a known deposit counts as that deposit (10 to 500). |
| MaxDepositsPerSurveyor | 500 | Deposits one Mining Surveyor remembers; the farthest are forgotten first (10 to 5000). |
| MaxPublishedJobs | 5 | Mining jobs one surveyor has open at once that no drone has taken yet (1 to 50). |
| SurveyorScanIntervalSeconds | 120 | Seconds between a Mining Surveyor's scans with the ore detector on its own grid (10 to 3600). |
| DroneSurveyIntervalSeconds | 10 | Seconds between a surveying drone's scans; it must also have moved half a scan radius (2 to 600). |
| MaxGpsMarkers | 30 | Most deposit markers **Show known deposits** puts on the GPS, nearest first (1 to 200). |

### [MessageQueue]

The virtual network the Automata blocks talk over.

| Setting | Default | What it does |
| --- | --- | --- |
| MessageRetentionTicks | 600 | How long a message lives on the network: readers in range that look within this time get it (at least 600). |
| MessageCleanupIntervalTicks | 600 | How often expired messages are cleaned up (at least 60). |

### [Logging]

| Setting | Default | What it does |
| --- | --- | --- |
| LogLevel | Error, Warning | What goes into the mod's log file: any combination of `Verbose`, `Info`, `Debug`, `Warning`, `Error`, or `Quiet` for nothing. `Debug` logs every auction, bid and drone decision: useful to find out why a drone doesn't take a job, but the file grows fast. |

The log is **Automata.log**, in `%AppData%\SpaceEngineers\Storage\<mod id>.sbm_Automata\` (on a dedicated server, the same `Storage` folder of the server's instance).
