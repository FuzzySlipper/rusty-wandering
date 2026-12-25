using Rusty.Engine;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// The versioned identity of a generated world, and the source of every random value
/// generation uses: feature draws go through the Engine's keyed RNG under
/// <see cref="DrawLong"/>, and the height field's noise is seeded from
/// <see cref="GeographyNoiseSeed"/>. Feature draws mix in the recipe version;
/// geographic noise keeps its own stable seed revision.
///
/// Two properties matter for the keyed draws:
/// <list type="bullet">
/// <item>A draw is a pure function of (seed, version, scope, key). It holds no
/// stream position, so a chunk produces the same voxels no matter which chunks
/// were generated before it.</item>
/// <item>Every draw names its purpose and its coordinates, so a feature that
/// overhangs a chunk boundary is decided once, by the cell that owns it, and every
/// chunk that overlaps it reads the same answer.</item>
/// </list>
/// A change to generation is a version bump, which changes every draw key and so
/// regenerates the world deliberately rather than silently.
/// </summary>
internal readonly record struct TerrainGeneratorContract(ulong Seed, uint Version, int Extent)
{
    /// <summary>
    /// The current generation version. Version 2 was the pre-registry height field
    /// with hand-placed landmarks; version 3 added surface features drawn from the
    /// Engine's keyed RNG; version 4 placed them; version 5 adds water bodies at a
    /// water level that is part of this contract; version 6 gives the finite world
    /// an authored bedrock floor and border wall; version 7 replaces the hand-placed
    /// landmark pillars with seed-drawn points of interest, which are also the first pass
    /// allowed to cut into the ground, because a way in is a hole rather than a building;
    /// version 8 adds crossings, which span narrow water so a route is never gated on swimming;
    /// version 9 bounds how deep a structure may cut, so a way in is never a pit a character
    /// with no climb reach cannot step out of; version 10 measures the relief a cave mouth or a
    /// descent is cut into across a distance rather than as a single step, because a one-block
    /// step is not a hillside and gating on it left two kinds unplaced in the real world;
    /// version 11 ramps each end of a crossing down to its bank, because a deck laid at the
    /// higher bank left the lower one unclimbable; version 12 seeds the height field through the
    /// contract, so a version bump redraws the ground as well as what stands on it; version 20
    /// replaces the templated map with simulated geography (stream-power erosion, terrain-driven
    /// climate and biomes) and rivers that carry water through local terrain; version 21 adds the
    /// continental scale (#9549): a world's size selects its <see cref="MapScale"/>, and a continent
    /// is simulated on a kilometre lattice with scaled lengths, its own peak, ceiling and river sources;
    /// version 22 walks a continent on its region tiles (#9550, #9551): 32 m refinements of the continent
    /// over one continental drainage network, instead of the kilometre lattice; version 23 gives each
    /// region tile a 16 km square of its own (#9550 review); version 24 plants trees as meshes on an
    /// invisible trunk core, with a kind per biome and a drawn variant, size and turn (#9665); version 25
    /// shapes the landmarks - dungeon gates, ruins, standing stones and cave arches - as stone distance
    /// fields reconstructed by dual contouring instead of stacked blocks (#9671); version 26 did the
    /// same for the vantage points' stepped courses (#9671); version 27 sets every shaped landmark on
    /// a foundation three metres into the ground, so none overhangs ground that falls away, and
    /// returns the vantage points to cube courses, which the player can step up (#9669); version 28 draws
    /// every continent to a design (#9815): the frontier peninsula, its coast resolved in a band, its ranges
    /// and massif calibrated under erosion, and an absolute climate; version 29 stands a designed continent
    /// at its real heights under a 9 km ceiling (#9816), its belts and areas calibrated by their higher
    /// ground, its passes to their saddles, and its belts broken as far as each is rugged; version 30 sizes
    /// rivers by their flow under a water budget, realistic widths and depths, and tilts the frontier
    /// peninsula's interior west so its great river reaches the start's sea port on every seed (#9874); version
    /// 31 carves lakes after erosion - valleys behind rock sills, closed basins in dry country at their
    /// evaporation balance - kept as hollows in the saved heights (#9876); version 32 takes water out of the
    /// voxels: the sea, rivers and lakes are surfaces at their own heights (WaterRules), region tiles hold
    /// lake beds below their level, and the air over a submerged column stays air (#9877); version 33 sums a
    /// closed lake's inflow over every sink its water stops at, and splits the walked rivers where they enter
    /// and leave a lake, so a lake's storage lies between them (#9876 review); version 34 saves the sinks the
    /// discharge was routed into with the map's fields, so a fresh or restored map finds its closed lakes on the
    /// inflow generation summed (#9876 review); version 35 seats each town beside its water and flattens its
    /// pad into the ground, with no trees on it (#9895); version 36 grows the flora catalog's forests: canopy
    /// from each species' climate range, forest floor under a closed canopy, trees of many species in stands
    /// on 4 m cells, sparse open-country trees, in dry and cold country too (#10032); version 37 fingerprints only
    /// the flora catalog's trees, since its plants and deadwood are presentation (#10034); version 38 gives open
    /// ground a lush, dry or (in deep desert only) sand topsoil by climate, adds the dry grass block, and makes the
    /// arrival wet lowland (#10041); version 39 takes the places out of the voxels - standing stones, ruins,
    /// arches, entrance platforms and vantage courses are kit meshes now, and the voxels keep only the cave
    /// recess, the shaft and the vantage lamp (#9992); version 40 sits small rivers in the land (#10180): the walked
    /// network's water stands at an open lake's own level over its bed and its outflow cuts the sill to it, region
    /// tiles raise their ground to the floors the network filled and hold a small stream's ground as far out as a
    /// large river's, and local relief stays off a river's bank; version 41 leaves frozen ground no soil (#10629): too
    /// steep for snow, it is bare stone; version 42 carves each cave mouth's tendril down into its hill, smooth-walled, to
    /// the way in of the cave under it, and reads a cave generated there into the overworld's own chunks (#10889); version 43
    /// fades the walking ground's local relief out under the sea, so the open sea raises no island the map does not have; version
    /// 44 lets rising relief lift no ground the map has under water, coming in over the shore's first metres instead (#11148); version
    /// 45 adopts worker-callable managed KeyedRng (rusty-engine #11177), decouples per-subsystem feature seed versions so future targeted
    /// fixes do not scramble unrelated placements, refuses POIs on submerged columns or town pads, and scales continental vantage height (#11179);
    /// version 46 decouples WorldMap.ComputeFingerprint from feature GeneratorVersion (mixing GeographySeedVersion instead, #11184);
    /// version 47 drives continental POI density and kind weights from biome, karst rock, frontier/neck bounds, and settlement distance (#11185);
    /// version 48 replaces blind axis-aligned continental crossing scans and voxel bridges with hydrology-driven river crossings and parametric textured bridge meshes (#11186);
    /// version 49 deepens the world bedrock floor to y = -80 below every lowland cave box, removes tendril bedrock-to-stone rewrites, and keeps un-admitted cave box chunks cacheable (#11187);
    /// version 50 takes every natural cave from the underground plan, on continents and regional worlds alike: its mouths are the
    /// cave-mouth landmarks (a landmark draw that chose a cave mouth holds nothing, so every other kind stays put), its boxes'
    /// tendrils carve the overworld, and the landmark caves under drawn mouths are retired (#11220);
    /// version 51 cuts natural canyons into continents: where a river crosses high, dry, layered rock well above its base
    /// level (CanyonRule), its walked river is re-graded into a canyon whose walls step up in near-vertical cliffs and
    /// benches; the frontier design's crests feeding the dry plateau are rainier; and landmarks see canyon country (#11227);
    /// version 52 spans a deep canyon's river from rim to rim at its narrowest sound point instead of bridging it on the floor, or
    /// leaves it uncrossed, lands no bridge on a canyon's walls, and keeps every town's pad off a deep canyon's floor and walls (#11247);
    /// version 53 takes the rock off a canyon's benches, so a bench's level top takes the ground its climate gives and only
    /// its cliffs and lips are bare stone (#11246);
    /// version 54 digs out buried Ancient cities: on a river in raised, level country, a city's river is lowered to its floor and
    /// leaves by a gorge, dry fissures radiate from a pit along its avenues, half-filled, and the walls show the burial fill in
    /// bands over the old ground's masonry; ruins and dungeon entrances gather in them (RuinCanyonRule, #11248);
    /// version 55 doubles the continent (about 551 km, with features at the size they were tuned at), re-lays the frontier
    /// design's ranges as one network whose ranges blend where they meet, adds range summits and seven ancient tower peaks
    /// standing apart, opens a gorge through the southern sierra, and lets up to twelve buried cities stand (#11255);
    /// version 56 sets a rim-to-rim canyon bridge's abutments back past every deep canyon's walls, where canyons overlap and the
    /// deepest cut changes from one metre to the next, not only past the first metre clear of them (#11259);
    /// version 57 cuts canyons down, never builds them up: on each side a canyon's rim stands no higher than the land beside
    /// it, so its walls are sunk into the land with no ridge or berm along them, and it is as deep there as that land stands
    /// above its floor (#11267);
    /// version 58 raises three high dry sandstone plateaus on the ranges' lee flanks, about 1,600 m, so the range rivers
    /// crossing them cut deep canyons into land that stands above them (#11270);
    /// version 59 opens river valleys on a continent: its walked rivers may cut below it as far as their catchment and the
    /// land's relief allow, each in a valley whose sides rise to the land, more of its erosion runs at a kilometre with hard
    /// rock giving way along big rivers, and snowmelt floods cut harder below cold country (#11271);
    /// version 60 lets caves meet canyons: a canyon within reach whose floor lies lower is a planned system's base level, its
    /// levels stepping down to it with the spring on its floor; boxes near a canyon are read every 8 m and stop short of its
    /// wall, and a level's mouth that comes out on the wall is a cliff mouth, its passage carved through the rim (#11249);
    /// version 61 gives more of the land's rain back to the air, so rain carries further inland: a continent's interior is a
    /// mix of forest, grass and dry basins rather than desert, while the country behind a range stays dry (#11274);
    /// version 62 moves a planned level whose mouth comes out on a canyon's wall forward to the wall, its port at the height
    /// whose opening is shortest, so its face opens on the cliff where the wall's cliff band allows; the wall is read every 4 m
    /// (#11249);
    /// version 63 lets a planned system's style shape its caves: active-river caves run every sink through more flowing eras,
    /// relict caves are drained (their water table lower) and the most decorated, hypogene caves always open with spongework and
    /// never with a vadose canyon, and an ice system's top level and mouth boxes hold frozen water and ice-glazed formations
    /// (#11234);
    /// version 64 gives canyons their monumental entrances: a natural canyon cut 150 m or more into limestone has a gate point
    /// at each 20 km stretch's deepest, a ruin canyon one at its deepest, and the cliff mouth nearest a gate point within 1.5 km
    /// opens as a 20 m Ancient entrance through the wall, the box's ruin seated behind it, a large one where it fits (#11249);
    /// version 65 joins nearby systems into networks of at most 20 within a region tile, nearest first: where their lowest
    /// levels' boxes come within a kilometre at about one height, through limestone and under no lower valley, a trunk 4 to
    /// 5 m across is carved between them, each system carving its half (#11260);
    /// version 66 gives a ruin canyon whose gate no cliff mouth takes a monumental passage, the opening's size, from its wall to
    /// the nearest cave box within 500 m (#11249);
    /// version 67 joins systems whose lowest levels lie up to two boxes' height apart, and runs an underway from an ancient
    /// tower's buried gate to a cave system ahead of it under cover, a passage the trunks' size carved from the gate's corridor
    /// to a port on the system's lowest level (#11260);
    /// version 68 shapes a canyon's walls by the beds of its rock, laid by the world's height, instead of equal steps: talus at
    /// the foot, hard beds as cliffs, soft beds as slopes over a ledge, each bed's set-back wandering along the canyon, and a
    /// ruin canyon's fill bands of varied height; builds the walls of bedded sandstone or limestone, banded by those beds; and
    /// covers its ledges with bare rock, the beds' dust and sparse patches of the climate's ground instead of a strip of turf
    /// (#11288);
    /// version 69 lays out canyon excavations at ruin canyons' gates that open onto no cave, up to two a buried city out on its
    /// arms: a made portal at the wall's foot carved into the wall, a dug passage to the old ground and a hall dug out of the
    /// burial fill with Ancient buildings standing in it, built as structure boxes from the plan (#11286);
    /// version 70 lays out ripped-through megastructures within half a buried city's radius, its own draw of one to three: a
    /// market hall, house of healing, college or ward house buried whole down to the canyon's floor, its torn face weathered and
    /// carved into the wall, walked from a grown-over talus as artificial caves of halls and rooms (#11287);
    /// version 71 reads a cave system's base level from the walked world's water: every river node of the drainage within the
    /// base level's reach counts at the river's surface beside the ground probes, a probe under a lake or the sea counts at
    /// the water's surface and not its bed, and a base level read from a canyon's own river is that canyon's floor; gives a
    /// level with no mouth a side mouth from any free face of its boxes, where a passage climbing no steeper than a trunk
    /// meets the ground within a hillside tendril's reach; and gives a running system that reaches its base level a spring
    /// in the plan, on its river's bank or the low ground (#11330);
    /// version 72 sinks streams into strong limestone: where the walked drainage's river carries under half a cubic metre a
    /// second over limestone of 0.8 or more, for two nodes or more, its stream dwindles into its bed at a sink, the bed runs
    /// on dry and the water comes back at a rising; a cave system is seated at each sink with its sinkhole where the water
    /// gives out and runs whatever the climate, and a system that drains to a dry bed has its spring at the rising below
    /// (#11330);
    /// version 73 leads every sink into a cave: a stream sinks only where a system can be seated, the sinks that seat systems
    /// are chosen once for the whole world, standing apart by the systems' separation, and each sink left unseated runs by a
    /// passage from where its water gives out to a port on the nearest cave box (#11330 R11330-1);
    /// version 74 generates a planned cave box with its overburden: the walked ground over it, so its rooms and routes keep under
    /// the roof it really has, and the world's beds at its depth, so its partings lie at the heights a canyon's wall shows (#11332);
    /// version 75 keeps a planned box's carved routes under its overburden's ceiling too: what the ports, the widening and the
    /// connectors open over it is closed again, and the walker joins the ways beneath it (#11332 R11332-2);
    /// version 76 stamps the karst on the walked ground from the plan: a doline round each sinkhole and swallet, and where a top
    /// box's roof is thin, at a chance by style, a collapse that opens it to the sky as a tiankeng (#11331);
    /// version 77 gives a spring its look on the ground: a grotto carved into the slope behind it at the water's height where the
    /// slope rises high enough, else a rise pool, and its runnel's sandy bed to its river; a spring with a grotto is a landmark
    /// (#11352);
    /// version 78 runs a low-ground spring's runnel downhill only, stopping in a hollow, and gives a spring with no outlet its rise
    /// pool's bed (#11352 R11352-1, R11352-2);
    /// version 79 drains the limestone's water underground (#11290): deep drains decided once for the whole world from the walked
    /// drainage and every skeleton site, each a streamway carved from the systems it joins down its graded conduit to its
    /// outlet, a feeder from each joined system's lowest level, and the drain's resurgence the one spring of its systems, larger
    /// by its flow and always a landmark; a tower's underway that meets no system meets a drain;
    /// version 80 gives a feeder too steep to walk its pitches (#11290 R11290-1): level rest ledges with a near-vertical pitch of
    /// at most a stamina bar's climb between each, deeper one-way drops only where the run is too short for the ledges;
    /// version 81 shows that an excavation's diggers mined with water (#11327): a sluice channel down its passage from the hall
    /// and out over its portal's steps, its hall's walls scalloped where the jets cut them, and a third box out in the canyon
    /// holding the fan of washed-out spoil over the floor before the portal (no spoil heaps in the hall any more);
    /// version 82 lays a megastructure's lane up its talus as a smooth ramp of rubble no steeper than a body walks, from the
    /// canyon's floor on into the torn storey where the canyon before the face is too short, and banks an excavation's washed-out
    /// spoil into a ramp up to its portal's threshold beside its two cut steps, both drawn as slopes rather than as metre
    /// steps (#11385);
    /// version 83 draws a tendril's carved faces in the cave's own rock where it runs through the ground's soil, so a spring's
    /// grotto or a mouth cut into a meadow's slope shows limestone inside, not the meadow's turf and earth (#11388);
    /// version 84 gives a cliff mouth a lip: a level shelf of rock out from the mouth at its tendril's floor, thickening into the
    /// wall below, so a body stood outside it has room to stand and walks in (#11386);
    /// version 85 seats a town on its measured shore (#10004): its waterfront where the walked geography's water meets dry ground
    /// on the line across its reach, not a half width and a margin from the reach's centre line, the town turned square onto the
    /// shore read on rings about that waterline, and its pad a quay's height over the water measured there;
    /// version 86 cuts a spring's grotto at a cave mouth's full section, so a body walks in standing to its back wall where the
    /// water rises, where its roof used to come down below standing height a few metres in (#11388);
    /// version 87 lays a town's pad as a grid of 32 m blocks (#11402), each flattened to its own ground's level in whole metres, a
    /// metre at most from its neighbours, the grid's water edge on the measured shore and an apron easing it back into the land; a
    /// site too steep for even its least grid is passed over;
    /// version 88 stands a town's waterfront blocks at one level, the mean of the ground under them all, so the composed town
    /// standing across them keeps its buildings and keepers on one floor until town plans stand each block's own (#11402);
    /// version 89 sizes a town's grid from its key (the port three blocks by four, a river town two or three a side) and stands
    /// every block, the waterfront's too, on its own ground's level, as a town's plan of blocks now stands each block's pieces on
    /// it; the plan lays its streets in the terrain as paving and its yards as earth, its grass the country's topsoil (#11403);
    /// version 90 draws a town's lanes, yards and gardens as trodden earth, a ground of their own in the cave silt's map bound as
    /// plain walking ground, so worked town ground reads apart from the country's grass and dirt; a block's lanes lead off its
    /// streets (#11423);
    /// version 91 gives the continent its great central river (#11426): a broad basin about a course the seed draws from the
    /// design's courses, its starting relief tilted to a flat, soft valley floor laid falling to the coast, so one trunk drains a
    /// large share of the interior across a wide floodplain no canyon cuts, no closed salt basin in its basin and no deep valley
    /// cut into its floor, to an estuary where the sea runs inland; a settlement is looked for past a great river's floodplain;
    /// version 92 gives an excavation the diggers' dead water works (#11398) where a stream or a dry gully runs behind its rim: a
    /// dry masonry dam with its sluice gate and silt, a flume down the canyon wall on trestles, broken and sagging in places, and
    /// a dead monitor on the canyon floor below the way in, its plinth and the dam's blocks colliding;
    /// version 93 lays the great river's floodplain waters (#11426), oxbow lakes cut off beside its trunk and backwaters open to
    /// it, each sunk below the floodplain about it, and keeps every river's banks at least at its water across the bank, where
    /// the blended tiles had drawn a spur's held band below it;
    /// version 94 settles the land by the design's settlement field (#11425): the continent has ten river towns, each standing
    /// only where the field says people are, so the towns gather in the river west and none stands in the wild;
    /// version 95 lays trails between the ports, towns and villages (#11454), some villages stand at their crossroads rather than
    /// by rivers, and the walked ground treads each trail's path to earth;
    /// version 96 keeps a planned box's shaft landings and port legs walkable (#11417): the walker carve starts a roof port's
    /// legs where a body dropped through its hole lands, on the first floor under the hole's air, not on the first standing cell
    /// anywhere below it, which lay past rock under a shaft ending in a pocket, and joins every other floor a fall through the
    /// hole can land on to that leg; the touch-up mends a broken leg without touching what the legs that walk need, where two
    /// legs a cell apart had undone each other's mending; and a mended way or a fall's join is kept only once it walks with its own
    /// edits made, since a floor laid for one cell could pinch the head of the next;
    /// version 97 keeps a trail from slipping diagonally past a river it may not cross (#11454 review): a step between two nodes
    /// where one is a big river away from a town's bridge, the sea or a lake and the other carries water is refused, where it had
    /// crossed for nothing; a crossroads village may stand a cell further from its crossroads;
    /// version 98 keeps headroom over a step down (#11479): the cave walker steps down a cell only where the column ahead is
    /// open over the lower stance's head, where its body crosses before it drops, as a step up already needed over its own head,
    /// so the walker carve digs that cell or goes round, and no way steps down under a lip a body cannot pass; and the touch-up
    /// makes rock of every barely open cell a leg stands on, which the walker counted as floor while the collision's surface
    /// lay inside it and the cave's water filled it;
    /// version 99 winds the great river across its floor (#11435): its channel swings kilometres either side of the course in
    /// meanders on its lower course, easing back to it before the estuary, and is laid into the drainage at the floor's lowest
    /// with the floor raised its depth above it, so the trunk is routed down it and winds across its floodplain;
    /// version 100 farms the land about a settlement (#11428): fields in its close, infield and outfield bands are tilled where
    /// ploughed or under roots and stay grass as hay or fallow, field lanes are trodden, no tree stands on farmland, and the
    /// scrub beyond is half cleared;
    /// version 101 places the settlements by their types (#11482): hamlets stand off the trails, set back from the canoe rivers
    /// and lakes, with a path laid to each; a port farms only where its land would bear a farmstead, and a trading post never;
    /// towns stand only on fresh water; farmsteads gather only about farmed places, at least one about each; a post at a pass's
    /// foot or a tower's approach gets a trail where one can climb there;
    /// version 102 walks the villages and further ports (#11452): each stands on levelled town ground like a town, a village
    /// on a grid of one or two blocks a side, a crossroads village inland with its apron on every side, and the farmland keeps
    /// off every walked place's pad;
    /// version 103 lays a mill (#11487): every river town keeps a bank mill on its waterfront and a village beside its water
    /// may keep a race mill in its working yard, so their plans and town ground change;
    /// version 104 lays a mill only where its wheel's water is measured (#11487 review): the depth 2.5 m past each waterfront tile
    /// is read when a town's ground is levelled, and a place with none deep enough lays no mill;
    /// version 105 cuts a pit under each mill's wheel (#11487, Patch: turn every wheel): the walked bed is lowered 0.8 m under the
    /// water there, so the river fills it and the wheel turns;
    /// version 106 builds the hamlets, farmsteads and trading posts on their ground (#11453): each is seated and levelled on a pad
    /// like a village, from farmstead blocks or a post's stockaded block;
    /// version 107 seats the walked places when first needed (#11514 review): a hinterland's index, which seeds its field lanes'
    /// wander, is its place among the farmed places whether or not each stands, so a place passed over as unfit no longer moves
    /// the lanes of those listed after it;
    /// version 108 names the settlements as the wiki's settled naming does (#11519): the capital is Port Lee and every other place
    /// draws from content/game/settlements/names.json; a place's name is its key, which draws its town, farmland and seat;
    /// version 109 aligns settlement names with deterministic valley settler shading (english, french, spanish) and restores
    /// Keld-anchored names (Keldmouth, Keld Crossing, Upper Keld, Keld Ford, Keld Bank) in content/game/settlements/names.json (#11726);
    /// version 110 places Keldmouth on Keld-estuary sites beside Port Lee and aligns TownSite architectural palettes with each
    /// settlement's valley shading (#11726 R11726-1, R11726-2);
    /// version 111 restricts Keldmouth anchoring strictly to the Keld estuary within 25 km of the Keld mouth shore beside
    /// Port Lee so inland Keld tributaries cannot claim it, invalidating earlier version-110 saves (#11726 R11726-5, R11726-7).
    /// </summary>
    internal const uint CurrentVersion = Modules.Terrain.TerrainConfiguration.CurrentGeneratorVersion;

    private const string GenerationScope = "craftsurvive.terrain";

    /// <summary>The width of a one-in-N draw's range: fine enough that N up to a million is exact.</summary>
    private const long UnitScale = 1_000_000;

    /// <summary>Coordinate keys are stable text, so a draw names its own inputs.</summary>
    internal static string CoordinateKey(long x, long z) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{x},{z}");

    /// <summary>
    /// A keyed draw in [minimum, maximum]. The version is mixed into the seed so a
    /// version bump redraws everything, and the key carries the coordinates so two
    /// chunks never disagree about the same feature.
    /// </summary>
    internal long DrawLong(ITerrainDraws draws, string purpose, string key, long minimum, long maximum)
    {
        ArgumentNullException.ThrowIfNull(draws);
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (maximum < minimum)
        {
            throw new ArgumentOutOfRangeException(nameof(maximum), maximum, "A draw range must not be inverted.");
        }

        return draws.Draw($"{GenerationScope}.{purpose}", key, MixVersion(Seed), minimum, maximum);
    }

    /// <summary>
    /// Zero-allocation coordinate keyed draw in [minimum, maximum], using a subsystem seed version
    /// when running at <see cref="CurrentVersion"/> so unrelated fixes do not reshuffle this feature
    /// family while explicit version overrides still move its draws (#11179).
    /// </summary>
    internal long DrawLong(ITerrainDraws draws, ReadOnlySpan<char> purpose, long cellX, long cellZ, long minimum, long maximum, uint featureSeedVersion)
    {
        ArgumentNullException.ThrowIfNull(draws);
        if (purpose.IsEmpty)
        {
            throw new ArgumentException("A draw purpose must not be empty.", nameof(purpose));
        }

        if (maximum < minimum)
        {
            throw new ArgumentOutOfRangeException(nameof(maximum), maximum, "A draw range must not be inverted.");
        }

        Span<char> scope = stackalloc char[GenerationScope.Length + 1 + purpose.Length];
        GenerationScope.AsSpan().CopyTo(scope);
        scope[GenerationScope.Length] = '.';
        purpose.CopyTo(scope[(GenerationScope.Length + 1)..]);

        Span<char> key = stackalloc char[48];
        cellX.TryFormat(key, out int xLength, default, System.Globalization.CultureInfo.InvariantCulture);
        key[xLength] = ',';
        cellZ.TryFormat(key[(xLength + 1)..], out int zLength, default, System.Globalization.CultureInfo.InvariantCulture);
        return draws.Draw(scope, key[..(xLength + 1 + zLength)], MixFeatureVersion(Seed, featureSeedVersion), minimum, maximum);
    }

    /// <summary>
    /// A one-in-N draw, the shape most feature placement needs. It compares against
    /// a fraction of a wide range rather than testing a narrow draw for an exact
    /// value: a narrow modulo is only as uniform as the low bits of whatever
    /// implements the port, and a biased draw here reads as "this feature is never
    /// placed", which is exactly how it presented the first time.
    /// </summary>
    internal bool DrawUnit(ITerrainDraws draws, string purpose, string key, long oneIn)
    {
        if (oneIn < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(oneIn), oneIn, "A one-in-N draw needs N of at least one.");
        }

        return DrawLong(draws, purpose, key, 0, UnitScale - 1) < UnitScale / oneIn;
    }

    /// <summary>Zero-allocation coordinate one-in-N draw scoped to one feature family's seed version (#11179).</summary>
    internal bool DrawUnit(ITerrainDraws draws, ReadOnlySpan<char> purpose, long cellX, long cellZ, long oneIn, uint featureSeedVersion)
    {
        if (oneIn < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(oneIn), oneIn, "A one-in-N draw needs N of at least one.");
        }

        return DrawLong(draws, purpose, cellX, cellZ, 0, UnitScale - 1, featureSeedVersion) < UnitScale / oneIn;
    }

    // Independent seed versions per subsystem (#11179): geography and each feature family bump their
    // own seed version only when their own distribution changes, while CurrentVersion still owns
    // save/cache identity and explicit version overrides (e.g. CurrentVersion + 1) move every draw.
    internal const uint GeographySeedVersion = Modules.Terrain.TerrainConfiguration.GeographySeedVersion;
    internal const uint TreeSeedVersion = 44;
    internal const uint PoiSeedVersion = 47;
    internal const uint CrossingSeedVersion = 48;

    internal ulong GeographyNoiseSeed => Seed ^ unchecked(GeographySeedVersion * VersionSpread);

    /// <summary>Spreads the version across every bit of the seed, so neighbouring versions share nothing.</summary>
    private const ulong VersionSpread = Modules.Terrain.TerrainConfiguration.VersionSpread;

    private ulong MixVersion(ulong seed) => seed ^ (Version * VersionSpread);

    private ulong MixFeatureVersion(ulong seed, uint featureSeedVersion) =>
        seed ^ ((Version == CurrentVersion ? featureSeedVersion : Version) * VersionSpread);
}

/// <summary>
/// The generation draw port. Generation needs one thing from a random source - a
/// stateless, keyed, reproducible value - and nothing else, so this is the whole
/// contract rather than the Engine's stream API.
/// </summary>
internal interface ITerrainDraws
{
    long Draw(string scope, string key, ulong seed, long minimum, long maximum);

    long Draw(ReadOnlySpan<char> scope, ReadOnlySpan<char> key, ulong seed, long minimum, long maximum) =>
        Draw(scope.ToString(), key.ToString(), seed, minimum, maximum);
}

/// <summary>
/// The Engine-backed implementation: every draw uses the SDK's pure, stateless, thread-safe
/// <see cref="KeyedRng"/> (rusty-engine #11177), so workers and the update thread draw identically
/// with zero allocation and no pre-draw coordination (#11179).
/// </summary>
internal sealed class EngineTerrainDraws : ITerrainDraws
{
    internal static EngineTerrainDraws Shared { get; } = new();

    private EngineTerrainDraws() { }

    public long Draw(string scope, string key, ulong seed, long minimum, long maximum) =>
        KeyedRng.Draw(seed, scope, key, minimum, maximum);

    public long Draw(ReadOnlySpan<char> scope, ReadOnlySpan<char> key, ulong seed, long minimum, long maximum) =>
        KeyedRng.Draw(seed, scope, key, minimum, maximum);
}
