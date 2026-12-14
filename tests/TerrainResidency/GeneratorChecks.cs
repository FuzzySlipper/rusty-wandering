using System.Buffers.Binary;
using System.Security.Cryptography;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Manipulation;
using CraftSurvive.Game.Modules.Rpg;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.WorldGen;

namespace CraftSurvive.Game.Tests;

/// <summary>The generator's identity: golden fingerprints, the structure catalogue, the cache identity, and a world's own border.</summary>
internal static class GeneratorChecks
{
    internal static void Run()
    {
        // The generator's golden fingerprints, one per version, over two seeds. The fingerprint covers
        // heights edge to edge, every site and crossing decision in a 41-cell square, 68 whole chunks
        // including a structure and the border wall, and every structure and crossing shape on synthetic
        // sites, so changing any generation constant or rule moves it. A change that moves it must bump TerrainGeneratorContract.CurrentVersion and add a
        // row here; editing an existing row instead would let two different worlds share a version.
        {
            Dictionary<(uint Version, ulong Seed), ulong> golden = new()
            {
                [(20, TerrainConstants.DefaultSeed)] = 0x5b80fee723f058b0UL,
                [(20, 12345UL)] = 0x3f158bee0cb43999UL,
                [(21, TerrainConstants.DefaultSeed)] = 0x429063959670133aUL,
                [(21, 12345UL)] = 0x6ed561d5a5b32a44UL,
                [(22, TerrainConstants.DefaultSeed)] = 0x42861b90686b4c43UL,
                [(22, 12345UL)] = 0x31bb2a69eaac7036UL,
                [(23, TerrainConstants.DefaultSeed)] = 0xf90b5699e4db2423UL,
                [(23, 12345UL)] = 0x3ab08a04d9294e55UL,
                [(24, TerrainConstants.DefaultSeed)] = 0xb835b9ea15e46a4dUL,
                [(24, 12345UL)] = 0x3baa800362f17ce8UL,
                [(25, TerrainConstants.DefaultSeed)] = 0xe2894e212e08e31bUL,
                [(25, 12345UL)] = 0xd0c45744a5ab158cUL,
                [(26, TerrainConstants.DefaultSeed)] = 0xfe28c40d5683798eUL,
                [(26, 12345UL)] = 0x8d91be1c2436f6acUL,
                [(27, TerrainConstants.DefaultSeed)] = 0xd74a87075f764a66UL,
                [(27, 12345UL)] = 0x1b37cff12575b3f2UL,
                [(28, TerrainConstants.DefaultSeed)] = 0x7d93adf06676f183UL,
                [(28, 12345UL)] = 0x313c2c4e3f6c087fUL,
                [(29, TerrainConstants.DefaultSeed)] = 0x3074bcfd7c86c063UL,
                [(29, 12345UL)] = 0xd7586872aaedc6dbUL,
                [(30, TerrainConstants.DefaultSeed)] = 0x0c85db7c1b05e79dUL,
                [(30, 12345UL)] = 0x2571f694a68653c3UL,
                [(31, TerrainConstants.DefaultSeed)] = 0xdc4a0e3d5c6dc4b4UL,
                [(31, 12345UL)] = 0x2893fb2057ce5f7bUL,
                [(32, TerrainConstants.DefaultSeed)] = 0xbce2ae7f1938e356UL,
                [(32, 12345UL)] = 0x442f2e490ff1a471UL,
                [(33, TerrainConstants.DefaultSeed)] = 0x5f83f6004f45e01aUL,
                [(33, 12345UL)] = 0x21dc24d2d338de53UL,
                [(34, TerrainConstants.DefaultSeed)] = 0xd1a9a830d9cc757cUL,
                [(34, 12345UL)] = 0xd3570d1ace3cc101UL,
                [(35, TerrainConstants.DefaultSeed)] = 0x6c62f19da84637c3UL,
                [(35, 12345UL)] = 0xdd3f52ce555b4f0dUL,
                [(36, TerrainConstants.DefaultSeed)] = 0xa8fa3fdde4079f15UL,
                [(36, 12345UL)] = 0x31f1c6945248d660UL,
                [(37, TerrainConstants.DefaultSeed)] = 0x1b5540a7ca2e68eeUL,
                [(37, 12345UL)] = 0xc085218701c53518UL,
                [(38, TerrainConstants.DefaultSeed)] = 0x2f4e857854c2393fUL,
                [(38, 12345UL)] = 0x320e11444a641a52UL,
                [(39, TerrainConstants.DefaultSeed)] = 0x5a31778e7314210cUL,
                [(39, 12345UL)] = 0xdf5601291dfef668UL,
                [(40, TerrainConstants.DefaultSeed)] = 0xb555239c161854e2UL,
                [(40, 12345UL)] = 0x0f5b93a7c5cbd3f5UL,
                [(41, TerrainConstants.DefaultSeed)] = 0x84ab6b7c29451c5bUL,
                [(41, 12345UL)] = 0x8bf15c141c3f9260UL,
                [(42, TerrainConstants.DefaultSeed)] = 0xc8eaac3bd2944eb4UL,
                [(42, 12345UL)] = 0x31024d47e464efb6UL,
                [(43, TerrainConstants.DefaultSeed)] = 0xf182023aa9f1da38UL,
                [(43, 12345UL)] = 0xc3a51bcc96ab5fe4UL,
                [(44, TerrainConstants.DefaultSeed)] = 0xc3fdc71c53745cfcUL,
                [(44, 12345UL)] = 0x5cde9ad97b024ffbUL,
                [(45, TerrainConstants.DefaultSeed)] = 0xd7e697b64fbf37ebUL,
                [(45, 12345UL)] = 0x2f439c9bd00e1b3fUL,
                [(46, TerrainConstants.DefaultSeed)] = 0x63355913fb7401b3UL,
                [(46, 12345UL)] = 0x017b4cded6aa8518UL,
                [(47, TerrainConstants.DefaultSeed)] = 0xd338ebc4acd6e6b2UL,
                [(47, 12345UL)] = 0xd2a575e52dfa6913UL,
                [(48, TerrainConstants.DefaultSeed)] = 0x9edb9043e92a38e5UL,
                [(48, 12345UL)] = 0x25caa852fae55836UL,
                [(49, TerrainConstants.DefaultSeed)] = 0x9506bed6fd99fcc8UL,
                [(49, 12345UL)] = 0xe6efaae232ab11ffUL,
                [(50, TerrainConstants.DefaultSeed)] = 0xf10afacfc7e642ddUL,
                [(50, 12345UL)] = 0x5df868b3d01285a6UL,
                [(51, TerrainConstants.DefaultSeed)] = 0xfa92c49a57703a90UL,
                [(51, 12345UL)] = 0x3cc5dfeef751cc0bUL,
                [(52, TerrainConstants.DefaultSeed)] = 0xa655225c96e5170bUL,
                [(52, 12345UL)] = 0xd79c2f43969a8908UL,
                [(53, TerrainConstants.DefaultSeed)] = 0x66fec336500ff3deUL,
                [(53, 12345UL)] = 0xbf0d9de04a072c95UL,
                [(54, TerrainConstants.DefaultSeed)] = 0x9bd96e71f308c119UL,
                [(54, 12345UL)] = 0x39f860e520a966a2UL,
                [(55, TerrainConstants.DefaultSeed)] = 0x950ce61fc15e52fcUL,
                [(55, 12345UL)] = 0xceae4399d4844987UL,
                [(56, TerrainConstants.DefaultSeed)] = 0x39a23a57fcf65327UL,
                [(56, 12345UL)] = 0x94e17149aca5ba04UL,
                [(57, TerrainConstants.DefaultSeed)] = 0x97bbf43c74920f6aUL,
                [(57, 12345UL)] = 0x8437c4500d751a11UL,
                [(58, TerrainConstants.DefaultSeed)] = 0xdf96b007ddafbca5UL,
                [(58, 12345UL)] = 0xc4546ff28e397deeUL,
                [(59, TerrainConstants.DefaultSeed)] = 0xb579ab6a9dbe1c38UL,
                [(59, 12345UL)] = 0x3827d263f9695b33UL,
                [(60, TerrainConstants.DefaultSeed)] = 0xc37785af4f6dee73UL,
                [(60, 12345UL)] = 0x08e72a5ca314deb0UL,
                [(61, TerrainConstants.DefaultSeed)] = 0x3490f0c11a7949f2UL,
                [(61, 12345UL)] = 0xa8e3e5a55edd79faUL,
                [(62, TerrainConstants.DefaultSeed)] = 0xde541ef26da311a9UL,
                [(62, 12345UL)] = 0x565fdcbddfb986b9UL,
                [(63, TerrainConstants.DefaultSeed)] = 0x52e884f3b6c4166cUL,
                [(63, 12345UL)] = 0x097f19a6207b0948UL,
                [(64, TerrainConstants.DefaultSeed)] = 0xc0b195dec9f53ce3UL,
                [(64, 12345UL)] = 0xec38c6dc6215cac7UL,
                [(65, TerrainConstants.DefaultSeed)] = 0xc3477fca37fc5646UL,
                [(65, 12345UL)] = 0x7992427d3debafdeUL,
                [(66, TerrainConstants.DefaultSeed)] = 0xd12240851f658c7dUL,
                [(66, 12345UL)] = 0x13fe42d84566a82dUL,
                [(67, TerrainConstants.DefaultSeed)] = 0xd1edb464ffce7b10UL,
                [(67, 12345UL)] = 0xee41748941cbf07cUL,
                [(68, TerrainConstants.DefaultSeed)] = 0xb58da210726da607UL,
                [(68, 12345UL)] = 0x4a7240315d3a16cbUL,
                [(69, TerrainConstants.DefaultSeed)] = 0xbed35eaf59bb989aUL,
                [(69, 12345UL)] = 0x54a09f3afe77a6b2UL,
                [(70, TerrainConstants.DefaultSeed)] = 0x23ed97d6c2773e31UL,
                [(70, 12345UL)] = 0x6b1d9f66e8a878f1UL,
                [(71, TerrainConstants.DefaultSeed)] = 0x2b441e42da916469UL,
                [(71, 12345UL)] = 0xfc960fa154fe87ecUL,
                [(72, TerrainConstants.DefaultSeed)] = 0x8f8ba8a8e202ee0aUL,
                [(72, 12345UL)] = 0xbaa4bf3b89db60c3UL,
                [(73, TerrainConstants.DefaultSeed)] = 0x1348f165ee6192bfUL,
                [(73, 12345UL)] = 0x7cce7fbd0fe4e3baUL,
                [(74, TerrainConstants.DefaultSeed)] = 0xbbc7876cab92c3e8UL,
                [(74, 12345UL)] = 0x737e3091dfacd3e9UL,
                [(75, TerrainConstants.DefaultSeed)] = 0x16644d547d0f4dddUL,
                [(75, 12345UL)] = 0x9cd0641f729e3538UL,
                [(76, TerrainConstants.DefaultSeed)] = 0xeb218373faeff732UL,
                [(76, 12345UL)] = 0xa946adbce50c6800UL,
                [(77, TerrainConstants.DefaultSeed)] = 0x96ffe2fcf0027e77UL,
                [(77, 12345UL)] = 0x950966a4ae55ea39UL,
                [(78, TerrainConstants.DefaultSeed)] = 0x82d26b8ea9f5b028UL,
                [(78, 12345UL)] = 0x471fa2d7c82c97baUL,
                [(79, TerrainConstants.DefaultSeed)] = 0x1b7194247992c2ddUL,
                [(79, 12345UL)] = 0xfcd2c18c5332f3fbUL,
                [(80, TerrainConstants.DefaultSeed)] = 0xb08bbd29f15cbca6UL,
                [(80, 12345UL)] = 0xba444e272866e8dcUL,
                [(81, TerrainConstants.DefaultSeed)] = 0xd5ed9dc66c1e409bUL,
                [(81, 12345UL)] = 0x6ff9627d72ae6f65UL,
                [(82, TerrainConstants.DefaultSeed)] = 0xa16927eb02fe31bcUL,
                [(82, 12345UL)] = 0x4046a766111deb16UL,
                [(83, TerrainConstants.DefaultSeed)] = 0x9675b35133e189e1UL,
                [(83, 12345UL)] = 0xdc14353e25c64737UL,
                [(84, TerrainConstants.DefaultSeed)] = 0x478c527ae683993aUL,
                [(84, 12345UL)] = 0xe2e60d4aac9db788UL,
                [(85, TerrainConstants.DefaultSeed)] = 0xeda1af4a8d8913dfUL,
                [(85, 12345UL)] = 0x547ebe1fd1088ac1UL,
                [(86, TerrainConstants.DefaultSeed)] = 0xef6d12728bdb1f70UL,
                [(86, 12345UL)] = 0xbe9c3f49ec002622UL,
                [(87, TerrainConstants.DefaultSeed)] = 0x94d9d7d0706df3c5UL,
                [(87, 12345UL)] = 0xfbd66f025ba4f483UL,
                [(88, TerrainConstants.DefaultSeed)] = 0x5f8d68069afeda2eUL,
                [(88, 12345UL)] = 0x2d56caf52bd5c964UL,
                [(89, TerrainConstants.DefaultSeed)] = 0x99ebbfd7ea3f66a3UL,
                [(89, 12345UL)] = 0xca082882f7396ccdUL,
                [(90, TerrainConstants.DefaultSeed)] = 0x565f3e0ec77ddfa4UL,
                [(90, 12345UL)] = 0x0b62a974b6436f7eUL,
                [(91, TerrainConstants.DefaultSeed)] = 0x06289942ec498ca9UL,
                [(91, 12345UL)] = 0xf6aa9f947c0c5affUL,
                [(92, TerrainConstants.DefaultSeed)] = 0xe8b3a6d35226ac62UL,
                [(92, 12345UL)] = 0x625e81cbed1296d0UL,
                [(93, TerrainConstants.DefaultSeed)] = 0xbbd6586b03f01fa7UL,
                [(93, 12345UL)] = 0x73c342dd7993b489UL,
                [(94, TerrainConstants.DefaultSeed)] = 0xd10679a5b56f5518UL,
                [(94, 12345UL)] = 0x4ebbc461fdabf3caUL,
                [(95, TerrainConstants.DefaultSeed)] = 0xc29e25d5b959190dUL,
                [(95, 12345UL)] = 0xe4542fe2ccbda14bUL,
                [(96, TerrainConstants.DefaultSeed)] = 0xd217b739d5a38a56UL,
                [(96, 12345UL)] = 0xfe88208a302dceacUL,
                [(97, TerrainConstants.DefaultSeed)] = 0x5a3937fea10f65cbUL,
                [(97, 12345UL)] = 0x7816babe6c39cb35UL,
                [(98, TerrainConstants.DefaultSeed)] = 0x746e1326d140d32cUL,
                [(98, 12345UL)] = 0xa6866d2d4bc21e26UL,
                [(99, TerrainConstants.DefaultSeed)] = 0x4d1bdb9dc9747651UL,
                [(99, 12345UL)] = 0xd605fdaed2b68547UL,
                [(100, TerrainConstants.DefaultSeed)] = 0x3a761bec21bec22aUL,
                [(100, 12345UL)] = 0x22b5de18ff9e60d8UL,
                [(101, TerrainConstants.DefaultSeed)] = 0x75ec2d2b3beadf8fUL,
                [(101, 12345UL)] = 0x6854c038bddc1751UL,
                [(102, TerrainConstants.DefaultSeed)] = 0xbd2a8613cc1d37e0UL,
                [(102, 12345UL)] = 0xcf342033d9dc9ff2UL,
                [(103, TerrainConstants.DefaultSeed)] = 0xdd345a44124fdc75UL,
                [(103, 12345UL)] = 0x7f38b5f7fa319e53UL,
                [(104, TerrainConstants.DefaultSeed)] = 0x4050d515b48ce5deUL,
                [(104, 12345UL)] = 0xd6772f4eef8541b4UL,
                [(105, TerrainConstants.DefaultSeed)] = 0xed0648a0760a8693UL,
                [(105, 12345UL)] = 0xe29166e4996dd85dUL,
                [(106, TerrainConstants.DefaultSeed)] = 0x1eecc1b52f278414UL,
                [(106, 12345UL)] = 0xbc8f2ac0f0fb2fceUL,
                [(107, TerrainConstants.DefaultSeed)] = 0xb28e328cf584f459UL,
                [(107, 12345UL)] = 0x19a225ccbd02130fUL,
                [(108, TerrainConstants.DefaultSeed)] = 0x2ff54c61dc3e9566UL,
                [(108, 12345UL)] = 0x53a9a703086777fcUL,
                [(109, TerrainConstants.DefaultSeed)] = 0x0be7e5467c2b4f6dUL,
                [(109, 12345UL)] = 0xbb6cb082bd54589bUL,
                [(110, TerrainConstants.DefaultSeed)] = 0x2fed31decd6397f6UL,
                [(110, 12345UL)] = 0x523e97306517a344UL,
                [(111, TerrainConstants.DefaultSeed)] = 0x67794857b18501fbUL,
                [(111, 12345UL)] = 0xb24df98b5349ece5UL,
                [(19, TerrainConstants.DefaultSeed)] = 0xe808453fe4c8386cUL,
                [(19, 12345UL)] = 0xf439dc53c78a57d1UL,
                [(18, TerrainConstants.DefaultSeed)] = 0x8780952811978cd6UL,
                [(18, 12345UL)] = 0x2a0d018c5f4a8184UL,
                [(17, TerrainConstants.DefaultSeed)] = 0xd2278bad4e00b244UL,
                [(17, 12345UL)] = 0x75a45035a5557fc5UL,
                [(16, TerrainConstants.DefaultSeed)] = 0x4c024e23973f0a81UL,
                [(16, 12345UL)] = 0x91f6ecedc0505ef4UL,
                [(15, TerrainConstants.DefaultSeed)] = 0x6691638c856c2cc5UL,
                [(15, 12345UL)] = 0xf15c8a71097f20b0UL,
                [(12, TerrainConstants.DefaultSeed)] = 0x04ce381c4bc1ec87UL,
                [(12, 12345UL)] = 0x8a9c21d06e49334bUL,
                [(13, TerrainConstants.DefaultSeed)] = 0x5bd56a7343bb75d1UL,
                [(13, 12345UL)] = 0x7295b23670915ba5UL,
                [(14, TerrainConstants.DefaultSeed)] = 0xe41634f42355d93cUL,
                [(14, 12345UL)] = 0x413df3e94ad58c97UL,
            };
            List<string> mismatches = [];
            foreach (ulong seed in new[] { TerrainConstants.DefaultSeed, 12345UL })
            {
                TerrainConfiguration config = new(seed, TerrainConstants.DefaultSize);
                ulong actual = TerrainGenerationFingerprint.Compute(config.CreateRecipe(new TestDraws(seed)), TerrainGenerationFingerprint.Golden);
                if (!golden.TryGetValue((TerrainGeneratorContract.CurrentVersion, seed), out ulong expected) || expected != actual)
                {
                    mismatches.Add($"version {TerrainGeneratorContract.CurrentVersion} seed {seed:x16}: 0x{actual:x16}");
                }
            }

            Check.That(mismatches.Count == 0,
                $"the generator's output changed without a version bump (or a new version has no golden row): {string.Join("; ", mismatches)}");
            Check.That(golden.Values.Distinct().Count() == golden.Count, "two golden rows share a fingerprint");

            // The fingerprint answers to the world's identity, not only to its tuning.
            TerrainConfiguration baseline = new(TerrainConstants.DefaultSeed, TerrainConstants.DefaultSize);
            ulong startup = TerrainGenerationFingerprint.Compute(baseline.CreateRecipe(new TestDraws(baseline.Seed)), TerrainGenerationFingerprint.Startup);
            Check.That(startup == TerrainGenerationFingerprint.Compute(baseline.CreateRecipe(new TestDraws(baseline.Seed)), TerrainGenerationFingerprint.Startup),
                "a fingerprint must repeat for the same world");
            Check.That(startup != TerrainGenerationFingerprint.Compute((baseline with { Seed = baseline.Seed + 1 }).CreateRecipe(new TestDraws(baseline.Seed + 1)), TerrainGenerationFingerprint.Startup),
                "a different seed must move the fingerprint");
            Check.That(startup != TerrainGenerationFingerprint.Compute((baseline with { GeneratorVersion = baseline.GeneratorVersion + 1 }).CreateRecipe(new TestDraws(baseline.Seed)), TerrainGenerationFingerprint.Startup),
                "a different recipe version must move the complete terrain fingerprint");

            // A structure's geometry is part of the identity even when this seed's probe holds no site of
            // its kind: each kind that still writes voxels (the holes and the vantage lamp; places moved
            // to meshes in #9992 and crossings in #11186), changed on its own moves the catalogue,
            // and a changed catalogue moves the fingerprint the chunk cache keys on.
            ulong catalogue = TerrainGenerationFingerprint.StructureCatalogue(PoiStructures.MaterialAt);
            foreach (PoiKind changed in new[] { PoiKind.CaveMouth, PoiKind.DungeonEntrance, PoiKind.VantagePoint })
            {
                ulong mutated = TerrainGenerationFingerprint.StructureCatalogue(
                    (site, x, y, z) => PoiStructures.MaterialAt(site, site.Kind == changed ? x + 1 : x, y, z));
                Check.That(mutated != catalogue, $"a change to the {changed} builder must move the structure catalogue");
            }

            Check.That(startup == TerrainGenerationFingerprint.Compute(baseline.CreateRecipe(new TestDraws(baseline.Seed)), TerrainGenerationFingerprint.Startup, catalogue),
                "the fingerprint must be taken over the shipped builders");
            Check.That(startup != TerrainGenerationFingerprint.Compute(baseline.CreateRecipe(new TestDraws(baseline.Seed)), TerrainGenerationFingerprint.Startup, catalogue + 1),
                "a changed structure catalogue must move the fingerprint");

            // The cache keys on more than the sampled output: the stamp of the generator's sources moves
            // the identity for a change that shows only far from the probe, and so does the output.
            ulong identity = TerrainGenerationFingerprint.CacheIdentity(startup, 0x1111UL);
            Check.That(identity != TerrainGenerationFingerprint.CacheIdentity(startup, 0x1112UL), "a changed generator source must move the cache identity");
            Check.That(identity != TerrainGenerationFingerprint.CacheIdentity(startup + 1, 0x1111UL), "a changed output must move the cache identity");
            Check.That(TerrainChunkCacheKey.GeneratorPrefix(baseline.Contract, identity)
                    != TerrainChunkCacheKey.GeneratorPrefix(baseline.Contract, TerrainGenerationFingerprint.CacheIdentity(startup, 0x1112UL)),
                "chunks cached by one generator source must not be readable under another");
            Console.WriteLine($"Generator golden fingerprints hold for version {TerrainGeneratorContract.CurrentVersion}; seed, version and every structure builder each move the fingerprint; source and output each move the cache identity.");
        }

        // A world of any size has its border wall at its own edge, not at the default world's.
        {
            const int SmallSize = 256;
            TerrainRecipe small = new TerrainConfiguration(TerrainConstants.DefaultSeed, SmallSize).CreateRecipe(new TestDraws(TerrainConstants.DefaultSeed));
            long edge = SmallSize / 2;
            ushort bedrock = (ushort)BlockId.Bedrock;
            Check.That(small.MaterialAt(new VoxelAddress(edge, GenerationConstants.WaterLevel, 0)) == bedrock,
                "a small world's wall must stand at its own edge");
            long wallTop = Math.Max(small.SurfaceAt(edge, 0), GenerationConstants.WaterLevel) + GenerationConstants.WorldWallRise;
            Check.That(small.MaterialAt(new VoxelAddress(edge, wallTop, 0)) == bedrock
                && small.MaterialAt(new VoxelAddress(edge, wallTop + 1, 0)) != bedrock,
                "a small world's wall rises its stated height above its own ground");
            long inside = edge - GenerationConstants.WorldWallThickness - 1;
            Check.That(small.MaterialAt(new VoxelAddress(inside, wallTop, 0)) != bedrock || small.SurfaceAt(inside, 0) >= wallTop,
                "a small world's wall must not extend inward past its thickness");
            Check.That(small.ChunkHasContent(new VoxelAddress(edge, wallTop, 0).Chunk),
                "the content predicate must see a small world's wall");
            TerrainRecipe large = TerrainConfiguration.Default.CreateRecipe(new TestDraws(TerrainConstants.DefaultSeed));
            Check.That(large.MaterialAt(new VoxelAddress(edge, large.SurfaceAt(edge, 0) + 1, 0)) != bedrock,
                "the default world must have no wall where a small world's edge would be");
            Console.WriteLine($"A {SmallSize}-voxel world has its border at its own edge.");
        }
    }
}
