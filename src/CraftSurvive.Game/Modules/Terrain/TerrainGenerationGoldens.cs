namespace CraftSurvive.Game.Modules.Terrain;

/// <summary>
/// The live generator fingerprint recorded for each generator version, taken through the
/// Engine's keyed draws over <see cref="TerrainGenerationFingerprint.Startup"/>. A run whose
/// fingerprint differs from its version's entry is generating a different world under the same
/// version - a tuning change without a bump, or an Engine draw change - and CI's serve check
/// refuses it. Record a new entry only with a version bump.
/// </summary>
internal static class TerrainGenerationGoldens
{
    internal static IReadOnlyDictionary<uint, ulong> Live { get; } = new Dictionary<uint, ulong>
    {
        [12] = 0x5be1df75e73f58b7UL,
        [13] = 0x8f58f123a8572be0UL,
        [14] = 0xf3b43051f222d0d6UL,
        [15] = 0x6c0b940b85d1f8beUL,
        [16] = 0xd5e257893c70a6cbUL,
        [18] = 0x78e4e675451e0a55UL,
        [19] = 0xedfc74c2b0ad26a5UL,
        [17] = 0x89a5cc63c5e6f43cUL,
        [20] = 0xb981bc3d44a22541UL,
        [21] = 0x6f2f0647802a2f89UL,
        [22] = 0xbfe37c3489364fe5UL,
        [23] = 0xe1d15c74e240cf6dUL,
        [24] = 0x6dbc72c52af828fcUL,
        [25] = 0xd3fe285a3b8b8dacUL,
        [26] = 0x90bbe34175422fc1UL,
        [27] = 0xe22785d9f062f365UL,
        [28] = 0x5944e1a3698e393bUL,
        [29] = 0x31f6ef9e4347791aUL,
        [30] = 0x9721ac4ae13062f3UL,
        [31] = 0x91acf71c7d5b14b1UL,
        [32] = 0x3a000cf960d3e81eUL,
        [33] = 0x0d614f5dd9ab5d69UL,
        [34] = 0x4e267a55d9815768UL,
        [35] = 0x7b6eadcc02677c59UL,
        [36] = 0xe031915fdddb7a57UL,
        [37] = 0x6e1aa5c6be21491fUL,
        [38] = 0xe9145c4264179c8cUL,
        [39] = 0xee111d9633adc994UL,
        [40] = 0xfd15c0f80d29fa71UL,
        [41] = 0xf5ade0e86eef040dUL,
        [42] = 0xfeefcd99106960e6UL,
        [43] = 0xa41bf76813a285a6UL,
        [44] = 0x7817f45b7dce7a21UL,
        [45] = 0x29bd8071f562e0b0UL,
        [46] = 0xbf220bf10e59e478UL,
        [47] = 0xa5077e6daa396083UL,
        [48] = 0x7fb7f9774a4592caUL,
        [49] = 0x90dcaa91f3433d87UL,
        [50] = 0xcbf5f0c29b1dffe0UL,
        [51] = 0x8c7b05f32aedf0b5UL,
        [52] = 0xf4f730d0e3f613e6UL,
        [53] = 0xe80f326675a09363UL,
        [54] = 0x0b20eb110731ae1cUL,
        [55] = 0xe4efab2986839911UL,
        [56] = 0xc3f626c2046e3f32UL,
        [57] = 0x7b9377a33205e94fUL,
        [58] = 0x409ab2a2692b6008UL,
        [59] = 0x59fbc3cdfe08757dUL,
        [60] = 0x07d4c570ca45e14eUL,
        [61] = 0xfac33ae58f4ecb7fUL,
        [62] = 0xaacfa68e8b87b0a0UL,
        [63] = 0x6c2bdc897f5cb6fdUL,
        [64] = 0x3030baf41b80eb9eUL,
        [65] = 0x5d0a0953bed64fdbUL,
        [66] = 0xc38ec76ffc471d3cUL,
        [67] = 0x3b585c03fd863fe9UL,
        [68] = 0xf50e69808cb43f8aUL,
        [69] = 0xf330b4ae7c7c7d27UL,
        [70] = 0xba5223bed38e3fc8UL,
        [71] = 0xc1e4cc269a91f5c5UL,
        [72] = 0x3d483523dbd91ce6UL,
        [73] = 0x295413338f6fa323UL,
        [74] = 0x363c1e68fc1051a4UL,
        [75] = 0xe95b7be0998ba3f1UL,
    };
}
