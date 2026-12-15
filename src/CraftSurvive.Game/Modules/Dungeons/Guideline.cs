using System.Globalization;
using System.Numerics;

namespace CraftSurvive.Game.Modules.Dungeons;

/// <summary>Lifecycle status of the player's mist-sump guideline (#10173).</summary>
internal enum GuidelineStatus
{
    Inactive = 0,
    Laying = 1,
    Secured = 2,
    Severed = 3,
}

/// <summary>Discrete events emitted by <see cref="GuidelineSimulation"/> for audio, particles, and HUD feedback (#10173).</summary>
[Flags]
internal enum GuidelineEvent
{
    None = 0,
    Anchored = 1 << 0,
    PitonPlaced = 1 << 1,
    Tugged = 1 << 2,
    Severed = 1 << 3,
    Secured = 1 << 4,
    Reeled = 1 << 5,
    AnchorBlocked = 1 << 6,
}

/// <summary>One exposed mist target point on the active guideline that a fade-ribbon can swim to and gnaw (#10173).</summary>
internal readonly record struct GuidelineAttackTarget(int NodeIndex, Vector3 Point);

/// <summary>One physical rope node along the guideline (#10173).</summary>
internal sealed class GuidelineNode
{
    internal GuidelineNode(Vector3 position, float floorY, bool pinned, bool inMist, bool isPiton = false)
    {
        Position = position;
        Previous = position;
        FloorY = floorY;
        Pinned = pinned;
        InMist = inMist;
        IsPiton = isPiton;
    }

    internal Vector3 Position;
    internal Vector3 Previous;
    internal float FloorY;
    internal bool Pinned;
    internal bool InMist;
    internal bool IsPiton;
    internal float Fray;
    internal float TugWave;
}

/// <summary>Named tuning constants for the mist-sump guideline physics and enemy pacing (#10173).</summary>
internal static class GuidelineConstants
{
    internal const float AnchorHeightMetres = 0.85f;
    internal const float HandHeightMetres = 0.92f;
    internal const float FloorClearanceMetres = 0.08f;
    internal const float NodeSpacingMetres = 0.85f;
    internal const float PitonSpacingMetres = 5.5f;
    internal const float SlackRatio = 1.035f;
    internal const float Gravity = 11.0f;
    internal const float VerletDamping = 0.92f;
    internal const int ConstraintIterations = 6;
    internal const int MaximumNodes = 180;
    internal const float MaximumIntegrity = 100f;
    /// <summary>Continuous gnaw DPS per fade-ribbon: ~20.8 s to sever uninterrupted, giving real urgency without sudden unfair snaps.</summary>
    internal const float GnawDamagePerSecond = 4.8f;
    internal const float TugPulseIntervalSeconds = 0.72f;
    internal const float TugImpulseVelocity = 3.8f;
    internal const float TugWaveSpeedNodesPerSecond = 20f;
    internal const float TugWaveDecayPerSecond = 1.4f;
    internal const float AttackHoldWindowSeconds = 1.15f;
    /// <summary>Minimum rope length strung inside mist before stepping onto far-side dry rock secures the line.</summary>
    internal const float MinimumMistCrossingMetres = 6.0f;
    /// <summary>Minimum separation from the start anchor before stepping out of mist counts as reaching the far side.</summary>
    internal const float MinimumFarBankDistanceMetres = 8.0f;
    internal const float ReanchorNearStartMetres = 2.2f;
    /// <summary>Radius within which a fade-ribbon can latch onto and gnaw an exposed mist node.</summary>
    internal const float GnawReachMetres = 1.85f;
    /// <summary>Max single physics sub-step to keep Verlet integration unconditionally stable across frame hitches.</summary>
    internal const float MaxSubStepSeconds = 1f / 30f;
    /// <summary>Max trailing loose nodes left at the player's end after a sever so the mist route is genuinely lost.</summary>
    internal const int SeveredTailMaxNodes = 2;
    /// <summary>Sampling interval along candidate dry-bank bridges when testing whether an exit is on the starting bank.</summary>
    internal const float SameBankSampleStepMetres = 0.5f;
    /// <summary>Grid cell size for dry-bank A* connectivity search around bank ribs/boulders.</summary>
    internal const float SameBankSearchGridMetres = 1.25f;
    /// <summary>Max dry walking path length allowed to still count as the same starting bank.</summary>
    internal const float SameBankMaxPathMetres = 42.0f;
    /// <summary>Max A* node expansions per dry-bank connectivity query.</summary>
    internal const int SameBankMaxExpansions = 650;
    /// <summary>Duration to surface the anchor refusal hint in the HUD.</summary>
    internal const float AnchorBlockedMessageSeconds = 2.5f;
}

/// <summary>
/// Engine-free simulation of the player's mist-sump guideline (#10173): path laying with automatic
/// corner/interval pitons, Verlet catenary rope physics, rhythmic fade-ribbon gnaw damage and
/// travelling tug waves, severing into slack broken tails, and far-side auto-securing.
/// </summary>
internal sealed class GuidelineSimulation
{
    private readonly List<GuidelineNode> nodes = [];
    private readonly Dictionary<int, (int NodeIndex, float LastSeenAge)> activeAttackers = [];
    private int severSplitIndex = -1;
    private float integrity = GuidelineConstants.MaximumIntegrity;
    private float tugPulseCooldown;
    private int tugParity;
    private float distSinceLastPiton;
    private float waveOriginNode = -1f;
    private float waveRadiusNodes;
    private float waveStrength;
    private float lastGnawAge = float.PositiveInfinity;
    private int lastGnawNode = -1;
    private Vector3 lastGnawPoint;
    private bool enteredMist;
    private Vector3? startAnchorFeet;
    private Vector3? lastDryFeet;
    private Vector3? entryDryPoint;
    private Vector3? entryMistPoint;
    private Vector3? lastMistPoint;
    private float anchorBlockedAge = float.PositiveInfinity;
    private Vector3? cachedSameBankQuery;
    private bool cachedSameBankResult;
    private float mistLengthMetres;
    private float totalLengthMetres;
    private float maxTugDeflectionMetres;
    private int tugCount;

    internal GuidelineStatus Status { get; private set; } = GuidelineStatus.Inactive;
    internal IReadOnlyList<GuidelineNode> Nodes => nodes;
    internal int SeverSplitIndex => severSplitIndex;
    internal float Integrity => integrity;
    internal float IntegrityShare => Math.Clamp(integrity / GuidelineConstants.MaximumIntegrity, 0f, 1f);
    internal bool UnderAttack => Status == GuidelineStatus.Laying && lastGnawAge <= GuidelineConstants.AttackHoldWindowSeconds;
    internal bool IsAttackable => Status == GuidelineStatus.Laying && HasExposedMistNodes;
    internal bool EnteredMist => enteredMist;
    internal float TotalLengthMetres => totalLengthMetres;
    internal float MistLengthMetres => mistLengthMetres;
    internal int ActiveAttackerCount => activeAttackers.Count;
    internal int LastGnawNodeIndex => lastGnawNode;
    internal Vector3 LastGnawPoint => lastGnawPoint;
    internal float MaxTugDeflectionMetres => maxTugDeflectionMetres;
    internal int TugCount => tugCount;
    internal float ActiveWaveStrength => waveStrength;

    internal bool HasExposedMistNodes
    {
        get
        {
            for (int i = 0; i < nodes.Count; i++)
            {
                if (nodes[i].InMist) return true;
            }
            return false;
        }
    }

    internal Vector3? StartAnchor => nodes.Count > 0 ? nodes[0].Position : null;
    internal bool AnchorBlockedHintActive => anchorBlockedAge <= GuidelineConstants.AnchorBlockedMessageSeconds;

    /// <summary>Resets and clears any active or severed guideline.</summary>
    internal void Reset()
    {
        nodes.Clear();
        activeAttackers.Clear();
        Status = GuidelineStatus.Inactive;
        severSplitIndex = -1;
        integrity = GuidelineConstants.MaximumIntegrity;
        tugPulseCooldown = 0f;
        tugParity = 0;
        distSinceLastPiton = 0f;
        waveOriginNode = -1f;
        waveRadiusNodes = 0f;
        waveStrength = 0f;
        lastGnawAge = float.PositiveInfinity;
        lastGnawNode = -1;
        lastGnawPoint = Vector3.Zero;
        enteredMist = false;
        startAnchorFeet = null;
        lastDryFeet = null;
        entryDryPoint = null;
        entryMistPoint = null;
        lastMistPoint = null;
        anchorBlockedAge = float.PositiveInfinity;
        cachedSameBankQuery = null;
        cachedSameBankResult = false;
        mistLengthMetres = 0f;
        totalLengthMetres = 0f;
        maxTugDeflectionMetres = 0f;
        tugCount = 0;
    }

    /// <summary>
    /// Handles the player's guideline toggle key (<c>L</c>): anchors a fresh line on dry rock outside mist,
    /// pins an intermediate piton while laying, secures on far dry rock after crossing mist, or reels in when
    /// back at the start anchor. Refuses anchoring inside mist, and after a sever requires returning to the
    /// starting bank so a cut cannot be bypassed in place or abandoned on the far bank.
    /// </summary>
    internal GuidelineEvent ToggleAt(
        Vector3 playerFeet,
        bool playerInMist,
        Func<Vector3, bool>? inMist = null,
        Func<Vector3, Vector3, bool>? lineBlocked = null)
    {
        if (Status is GuidelineStatus.Inactive or GuidelineStatus.Severed)
        {
            if (!StartAt(playerFeet, playerInMist, inMist, lineBlocked))
                return GuidelineEvent.AnchorBlocked;
            return GuidelineEvent.Anchored;
        }

        if (Status == GuidelineStatus.Secured)
        {
            // Pressing L near either end reels/resets so the player can lay a fresh line.
            Reset();
            return GuidelineEvent.Reeled;
        }

        // Status == Laying:
        if (!playerInMist && CanSecureAt(playerFeet, inMist, lineBlocked))
        {
            SecureAt(playerFeet);
            return GuidelineEvent.Secured;
        }

        if (nodes.Count > 0 && HorizontalDistance(playerFeet, nodes[0].Position) <= GuidelineConstants.ReanchorNearStartMetres)
        {
            Reset();
            return GuidelineEvent.Reeled;
        }

        // Otherwise drop an explicit tie-off piton at the player's current spot (useful around corners!).
        PinCurrentPiton(playerFeet, playerInMist);
        return GuidelineEvent.PitonPlaced;
    }

    /// <summary>
    /// Starts laying a fresh guideline anchored on dry rock at <paramref name="playerFeet"/>.
    /// Refuses inside mist, and while <see cref="GuidelineStatus.Severed"/> requires the player to have returned
    /// to the starting bank (preserving the severed state and original anchor if tried on the far bank).
    /// </summary>
    internal bool StartAt(
        Vector3 playerFeet,
        bool playerInMist,
        Func<Vector3, bool>? inMist = null,
        Func<Vector3, Vector3, bool>? lineBlocked = null)
    {
        if (playerInMist)
        {
            anchorBlockedAge = 0f;
            return false;
        }

        if (Status == GuidelineStatus.Severed && !IsOnStartingBank(playerFeet, inMist, lineBlocked))
        {
            anchorBlockedAge = 0f;
            return false;
        }

        Reset();
        Vector3 anchor = playerFeet + (Vector3.UnitY * GuidelineConstants.AnchorHeightMetres);
        Vector3 hand = playerFeet + (Vector3.UnitY * GuidelineConstants.HandHeightMetres);
        nodes.Add(new GuidelineNode(anchor, playerFeet.Y, pinned: true, inMist: false, isPiton: true));
        nodes.Add(new GuidelineNode(hand, playerFeet.Y, pinned: true, inMist: false, isPiton: false));
        Status = GuidelineStatus.Laying;
        enteredMist = false;
        startAnchorFeet = playerFeet;
        lastDryFeet = playerFeet;
        return true;
    }

    /// <summary>Pins a manual intermediate piton just behind the trailing hand node.</summary>
    internal void PinCurrentPiton(Vector3 playerFeet, bool playerInMist)
    {
        if (Status != GuidelineStatus.Laying || nodes.Count < 2) return;
        Vector3 pitonPos = playerFeet + (Vector3.UnitY * GuidelineConstants.AnchorHeightMetres);
        int insertAt = nodes.Count - 1;
        nodes.Insert(insertAt, new GuidelineNode(pitonPos, playerFeet.Y, pinned: true, inMist: playerInMist, isPiton: true));
        distSinceLastPiton = 0f;
        RecomputeLengths();
    }

    /// <summary>Manually secures the active line on dry ground (no longer attackable).</summary>
    internal bool SecureAt(Vector3 playerFeet)
    {
        if (Status != GuidelineStatus.Laying || nodes.Count < 2) return false;
        GuidelineNode end = nodes[^1];
        end.Position = playerFeet + (Vector3.UnitY * GuidelineConstants.AnchorHeightMetres);
        end.Previous = end.Position;
        end.FloorY = playerFeet.Y;
        end.Pinned = true;
        end.IsPiton = true;
        end.InMist = false;
        Status = GuidelineStatus.Secured;
        activeAttackers.Clear();
        lastGnawAge = float.PositiveInfinity;
        waveStrength = 0f;
        RecomputeLengths();
        return true;
    }

    /// <summary>
    /// Picks an exposed mist node along the active guideline for a fade-ribbon at <paramref name="creaturePosition"/>
    /// to swim toward and gnaw. Returns null when the line is inactive, secured, severed, or has no exposed mist nodes.
    /// </summary>
    internal GuidelineAttackTarget? SelectTargetFor(Vector3 creaturePosition)
    {
        if (!IsAttackable || nodes.Count < 2) return null;

        int bestIdx = -1;
        float bestDistSq = float.PositiveInfinity;
        // Prefer exposed mist nodes (skipping the player's own held end node so ribbons gnaw the line behind them).
        int lastCandidate = Math.Max(0, nodes.Count - 2);
        for (int i = 0; i <= lastCandidate; i++)
        {
            if (!nodes[i].InMist) continue;
            float dSq = HorizontalDistanceSquared(creaturePosition, nodes[i].Position);
            if (dSq < bestDistSq)
            {
                bestDistSq = dSq;
                bestIdx = i;
            }
        }

        if (bestIdx < 0) return null;
        return new GuidelineAttackTarget(bestIdx, nodes[bestIdx].Position);
    }

    /// <summary>
    /// Applies continuous gnawing from a fade-ribbon at <paramref name="nodeIndex"/>: reduces line integrity,
    /// raises visible local fray, fires rhythmic lateral/downward tug waves along the Verlet rope, and severs
    /// the line when integrity reaches zero.
    /// </summary>
    internal GuidelineEvent ApplyGnaw(int attackerId, int nodeIndex, float deltaSeconds)
    {
        if (Status != GuidelineStatus.Laying || nodes.Count < 2 || deltaSeconds <= 0f)
            return GuidelineEvent.None;

        int clamped = Math.Clamp(nodeIndex, 0, nodes.Count - 1);
        activeAttackers[attackerId] = (clamped, 0f);
        lastGnawAge = 0f;
        lastGnawNode = clamped;
        lastGnawPoint = nodes[clamped].Position;

        integrity = MathF.Max(0f, integrity - (GuidelineConstants.GnawDamagePerSecond * deltaSeconds));
        float wear = 1f - IntegrityShare;
        nodes[clamped].Fray = MathF.Max(nodes[clamped].Fray, Math.Clamp(0.25f + (wear * 0.75f), 0f, 1f));
        if (clamped > 0)
            nodes[clamped - 1].Fray = MathF.Max(nodes[clamped - 1].Fray, nodes[clamped].Fray * 0.55f);
        if (clamped + 1 < nodes.Count)
            nodes[clamped + 1].Fray = MathF.Max(nodes[clamped + 1].Fray, nodes[clamped].Fray * 0.55f);

        if (integrity <= 0f)
        {
            SeverAt(clamped);
            return GuidelineEvent.Severed;
        }

        tugPulseCooldown -= deltaSeconds;
        if (tugPulseCooldown <= 0f)
        {
            tugPulseCooldown = GuidelineConstants.TugPulseIntervalSeconds;
            PulseTugAt(clamped, GuidelineConstants.TugImpulseVelocity);
            return GuidelineEvent.Tugged;
        }

        return GuidelineEvent.None;
    }

    /// <summary>Injects a physical lateral + downward Verlet yank and travelling wave at <paramref name="nodeIndex"/>.</summary>
    internal GuidelineEvent PulseTugAt(int nodeIndex, float velocity = GuidelineConstants.TugImpulseVelocity)
    {
        if (Status != GuidelineStatus.Laying || nodes.Count < 2)
            return GuidelineEvent.None;

        int center = Math.Clamp(nodeIndex, 0, nodes.Count - 1);
        // Compute a perpendicular horizontal direction to the rope tangent at center.
        Vector3 prev = nodes[Math.Max(0, center - 1)].Position;
        Vector3 next = nodes[Math.Min(nodes.Count - 1, center + 1)].Position;
        Vector3 tangent = next - prev;
        Vector2 horiz = new(tangent.X, tangent.Z);
        Vector2 side2 = horiz.LengthSquared() > 1e-5f ? Vector2.Normalize(new Vector2(-horiz.Y, horiz.X)) : Vector2.UnitX;
        float sign = (tugParity++ % 2 == 0) ? 1f : -1f;
        Vector3 impulse = new(side2.X * sign * velocity, -velocity * 0.45f, side2.Y * sign * velocity);

        // Apply impulse to the nearest unpinned nodes around center so the yank visually whips the span!
        float stepDt = GuidelineConstants.MaxSubStepSeconds;
        for (int offset = -2; offset <= 2; offset++)
        {
            int idx = center + offset;
            if (idx <= 0 || idx >= nodes.Count - 1) continue;
            GuidelineNode node = nodes[idx];
            if (node.Pinned) continue;
            float falloff = 1f - (MathF.Abs(offset) * 0.30f);
            node.Previous -= impulse * (falloff * stepDt);
            node.TugWave = MathF.Max(node.TugWave, falloff);
        }

        waveOriginNode = center;
        waveRadiusNodes = 0f;
        waveStrength = 1f;
        lastGnawAge = 0f;
        lastGnawNode = center;
        lastGnawPoint = nodes[center].Position;
        tugCount++;
        return GuidelineEvent.Tugged;
    }

    /// <summary>
    /// Severs the guideline at <paramref name="nodeIndex"/>: swallows the mist-submerged span so the player
    /// genuinely loses the route home, leaving only the frayed dry-bank anchor stub and a short limp loose
    /// end collapsing at the player's feet.
    /// </summary>
    internal GuidelineEvent SeverAt(int nodeIndex)
    {
        if (Status != GuidelineStatus.Laying || nodes.Count < 2)
            return GuidelineEvent.None;

        int cut = Math.Clamp(nodeIndex, 0, nodes.Count - 2);
        integrity = 0f;
        Status = GuidelineStatus.Severed;
        activeAttackers.Clear();
        lastGnawNode = cut;
        lastGnawPoint = nodes[cut].Position;

        // Keep only the dry starting-bank stub before mist entry; everything strung through the mist is lost.
        int lastDryBeforeMist = 0;
        for (int i = 0; i <= cut; i++)
        {
            if (nodes[i].InMist) break;
            lastDryBeforeMist = i;
        }

        // Keep at most a short limp snippet at the player's end so the cut reads physically without tracing the route back.
        int tailStart = Math.Max(lastDryBeforeMist + 1, nodes.Count - GuidelineConstants.SeveredTailMaxNodes);
        int removeCount = tailStart - (lastDryBeforeMist + 1);
        if (removeCount > 0)
            nodes.RemoveRange(lastDryBeforeMist + 1, removeCount);

        severSplitIndex = lastDryBeforeMist;
        lastGnawNode = Math.Min(severSplitIndex, nodes.Count - 1);

        nodes[severSplitIndex].Fray = 1f;
        if (severSplitIndex > 0)
        {
            nodes[severSplitIndex].Pinned = false;
            nodes[severSplitIndex].IsPiton = false;
        }

        // Compute a perpendicular horizontal kick so the limp loose snippet flops off-axis onto the cave floor.
        Vector3 tailDir = nodes.Count - 1 > severSplitIndex + 1
            ? nodes[^1].Position - nodes[severSplitIndex + 1].Position
            : Vector3.UnitZ;
        Vector2 tailHoriz = new(tailDir.X, tailDir.Z);
        Vector2 scatter = tailHoriz.LengthSquared() > 1e-5f
            ? Vector2.Normalize(new Vector2(-tailHoriz.Y, tailHoriz.X))
            : Vector2.UnitX;

        float stepDt = GuidelineConstants.MaxSubStepSeconds;
        if (severSplitIndex > 0)
            nodes[severSplitIndex].Previous -= new Vector3(0f, 1.4f, 0f) * stepDt;

        for (int i = severSplitIndex + 1; i < nodes.Count; i++)
        {
            nodes[i].Pinned = false;
            nodes[i].IsPiton = false;
            nodes[i].Fray = 1f;
            float side = ((i - severSplitIndex) % 2 == 1 ? 1f : -0.6f) * 1.1f;
            nodes[i].Previous -= new Vector3(scatter.X * side, 1.5f, scatter.Y * side) * stepDt;
        }

        waveStrength = 0f;
        cachedSameBankQuery = null;
        RecomputeLengths();
        return GuidelineEvent.Severed;
    }

    /// <summary>
    /// Advances laying path sampling, Verlet rope physics, travelling tug waves, attacker aging,
    /// and far-side auto-securing.
    /// </summary>
    internal GuidelineEvent Step(
        double elapsedSeconds,
        Vector3 playerFeet,
        bool playerInMist,
        Func<Vector3, bool> inMist,
        Func<Vector3, Vector3, bool>? lineBlocked = null)
    {
        if (elapsedSeconds <= 0d)
            return GuidelineEvent.None;

        float dt = (float)Math.Min(elapsedSeconds, 0.25d);
        if (!float.IsPositiveInfinity(anchorBlockedAge))
            anchorBlockedAge += dt;

        if (Status == GuidelineStatus.Inactive || nodes.Count < 2)
            return GuidelineEvent.None;

        GuidelineEvent events = GuidelineEvent.None;

        // Age active attackers so stale/killed/driven-off ribbons drop off cleanly.
        if (activeAttackers.Count > 0)
        {
            foreach (int id in activeAttackers.Keys.ToArray())
            {
                (int idx, float age) = activeAttackers[id];
                age += dt;
                if (age > GuidelineConstants.AttackHoldWindowSeconds)
                    activeAttackers.Remove(id);
                else
                    activeAttackers[id] = (idx, age);
            }
        }
        lastGnawAge += dt;

        if (Status == GuidelineStatus.Laying)
        {
            if (playerInMist)
            {
                if (!enteredMist)
                    entryDryPoint ??= lastDryFeet ?? startAnchorFeet;
                enteredMist = true;
                entryMistPoint ??= playerFeet;
                lastMistPoint = playerFeet;
            }
            else if (!enteredMist)
            {
                lastDryFeet = playerFeet;
            }

            Vector3 hand = playerFeet + (Vector3.UnitY * GuidelineConstants.HandHeightMetres);
            GuidelineNode tail = nodes[^1];
            tail.Position = hand;
            tail.Previous = hand;
            tail.FloorY = playerFeet.Y;
            tail.InMist = playerInMist;
            tail.Pinned = true;

            // Append rope nodes as the player walks forward.
            while (nodes.Count < GuidelineConstants.MaximumNodes)
            {
                GuidelineNode prev = nodes[^2];
                Vector3 delta = hand - prev.Position;
                float dist = delta.Length();
                if (dist < GuidelineConstants.NodeSpacingMetres)
                    break;

                Vector3 stepPos = prev.Position + (Vector3.Normalize(delta) * GuidelineConstants.NodeSpacingMetres);
                float stepFloor = prev.FloorY + ((playerFeet.Y - prev.FloorY) * (GuidelineConstants.NodeSpacingMetres / dist));
                bool stepInMist = inMist(stepPos);
                if (stepInMist)
                {
                    if (!enteredMist)
                        entryDryPoint ??= lastDryFeet ?? startAnchorFeet;
                    enteredMist = true;
                    entryMistPoint ??= stepPos;
                    lastMistPoint = stepPos;
                }
                distSinceLastPiton += GuidelineConstants.NodeSpacingMetres;

                bool pinHere = false;
                if (distSinceLastPiton >= GuidelineConstants.PitonSpacingMetres)
                {
                    pinHere = true;
                }
                else if (lineBlocked is not null)
                {
                    int lastPiton = LastPitonIndexBefore(nodes.Count - 1);
                    if (lastPiton >= 0 && lineBlocked(nodes[lastPiton].Position, hand))
                        pinHere = true;
                }

                if (pinHere)
                {
                    stepPos = new Vector3(stepPos.X, stepFloor + GuidelineConstants.AnchorHeightMetres, stepPos.Z);
                    distSinceLastPiton = 0f;
                }

                nodes.Insert(nodes.Count - 1, new GuidelineNode(stepPos, stepFloor, pinned: pinHere, inMist: stepInMist, isPiton: pinHere));
            }

            RecomputeLengths();

            // Auto-secure once the player emerges onto dry far-side rock (not the starting bank) after crossing the mist sump.
            if (!playerInMist && CanSecureAt(playerFeet, inMist, lineBlocked))
            {
                SecureAt(playerFeet);
                events |= GuidelineEvent.Secured;
            }
        }

        // Propagate travelling tug wave from attack site outward along the rope.
        AdvanceTugWave(dt);

        // Run bounded Verlet physics sub-steps.
        float remaining = dt;
        while (remaining > 1e-5f)
        {
            float sub = MathF.Min(remaining, GuidelineConstants.MaxSubStepSeconds);
            StepVerlet(sub);
            remaining -= sub;
        }

        MeasureTugDeflection();
        return events;
    }

    internal bool CanSecureAt(
        Vector3 playerFeet,
        Func<Vector3, bool>? inMist = null,
        Func<Vector3, Vector3, bool>? lineBlocked = null)
    {
        if (Status != GuidelineStatus.Laying
            || !enteredMist
            || startAnchorFeet is not Vector3 anchorFeet
            || entryMistPoint is not Vector3 entry
            || lastMistPoint is not Vector3 exit
            || mistLengthMetres < GuidelineConstants.MinimumMistCrossingMetres
            || HorizontalDistance(exit, entry) < GuidelineConstants.MinimumFarBankDistanceMetres
            || nodes.Count == 0
            || HorizontalDistance(playerFeet, anchorFeet) < GuidelineConstants.MinimumFarBankDistanceMetres)
        {
            return false;
        }

        if (inMist is not null && IsSameDryBankCached(playerFeet, anchorFeet, inMist, lineBlocked))
            return false;

        return true;
    }

    /// <summary>
    /// Returns true when dry position <paramref name="playerFeet"/> lies on the same dry starting bank as the
    /// original anchor (either directly or around dry-bank ribs/obstacles without crossing mist or solid cave walls).
    /// </summary>
    internal bool IsOnStartingBank(
        Vector3 playerFeet,
        Func<Vector3, bool>? inMist = null,
        Func<Vector3, Vector3, bool>? lineBlocked = null)
    {
        if (startAnchorFeet is not Vector3 anchorFeet)
            return true;
        if (inMist is null)
            return HorizontalDistance(playerFeet, anchorFeet) <= GuidelineConstants.MinimumFarBankDistanceMetres;
        return IsSameDryBankCached(playerFeet, anchorFeet, inMist, lineBlocked);
    }

    internal string HudSummary(Vector3 playerFeet, bool playerInMist = false)
    {
        int pct = (int)MathF.Round(IntegrityShare * 100f);
        return Status switch
        {
            GuidelineStatus.Inactive when AnchorBlockedHintActive => "cannot anchor in mist — step onto dry rock first",
            GuidelineStatus.Inactive => string.Empty,
            GuidelineStatus.Secured => string.Create(CultureInfo.InvariantCulture,
                $"SECURED {totalLengthMetres:F1}m (safe)"),
            GuidelineStatus.Severed when AnchorBlockedHintActive => "SEVERED — return to the starting bank to re-anchor",
            GuidelineStatus.Severed when playerInMist => "SEVERED — bearings lost (retreat to the starting bank)",
            GuidelineStatus.Severed => "SEVERED — bearings lost (return to the starting bank & press L)",
            GuidelineStatus.Laying when UnderAttack => string.Create(CultureInfo.InvariantCulture,
                $"UNDER ATTACK {totalLengthMetres:F1}m · {pct}% · {HorizontalDistance(playerFeet, lastGnawPoint):F0}m away!"),
            GuidelineStatus.Laying => string.Create(CultureInfo.InvariantCulture,
                $"laying {totalLengthMetres:F1}m ({mistLengthMetres:F1}m in mist) · {pct}%"),
            _ => string.Empty,
        };
    }

    internal string Readout(Vector3 playerFeet) => string.Create(CultureInfo.InvariantCulture,
        $"status={Status} nodes={nodes.Count} length={totalLengthMetres:F2}m mistLength={mistLengthMetres:F2}m integrity={integrity:F1}/{GuidelineConstants.MaximumIntegrity:F0} underAttack={UnderAttack} attackers={activeAttackers.Count} tugs={tugCount} maxDeflect={maxTugDeflectionMetres:F3}m severAt={severSplitIndex} gnawDist={(lastGnawNode >= 0 ? HorizontalDistance(playerFeet, lastGnawPoint) : 0f):F1}m");

    private void AdvanceTugWave(float dt)
    {
        if (waveStrength > 0f)
        {
            waveRadiusNodes += GuidelineConstants.TugWaveSpeedNodesPerSecond * dt;
            waveStrength = MathF.Max(0f, waveStrength - (GuidelineConstants.TugWaveDecayPerSecond * dt));
        }

        for (int i = 0; i < nodes.Count; i++)
        {
            GuidelineNode node = nodes[i];
            node.TugWave = MathF.Max(0f, node.TugWave - (dt * 2.2f));
            if (waveStrength > 0.01f && waveOriginNode >= 0f)
            {
                float distNodes = MathF.Abs(i - waveOriginNode);
                float band = 1f - MathF.Min(1f, MathF.Abs(distNodes - waveRadiusNodes) / 2.2f);
                if (band > 0f)
                    node.TugWave = MathF.Max(node.TugWave, band * waveStrength);
            }
        }
    }

    private void StepVerlet(float dt)
    {
        float dtSq = dt * dt;
        Vector3 gravity = new(0f, -GuidelineConstants.Gravity, 0f);
        float damping = MathF.Pow(GuidelineConstants.VerletDamping, dt * 60f);

        for (int i = 0; i < nodes.Count; i++)
        {
            GuidelineNode node = nodes[i];
            if (node.Pinned) continue;

            Vector3 velocity = (node.Position - node.Previous) * damping;
            node.Previous = node.Position;
            node.Position += velocity + (gravity * dtSq);
        }

        float restLength = GuidelineConstants.NodeSpacingMetres * GuidelineConstants.SlackRatio;
        for (int iter = 0; iter < GuidelineConstants.ConstraintIterations; iter++)
        {
            for (int i = 0; i < nodes.Count - 1; i++)
            {
                // Do not pull across the severed cut!
                if (Status == GuidelineStatus.Severed && i == severSplitIndex)
                    continue;

                GuidelineNode a = nodes[i];
                GuidelineNode b = nodes[i + 1];
                Vector3 delta = b.Position - a.Position;
                float dist = delta.Length();
                if (dist <= 1e-5f || dist <= restLength) continue;

                Vector3 correction = delta * ((dist - restLength) / dist);
                if (!a.Pinned && !b.Pinned)
                {
                    a.Position += correction * 0.5f;
                    b.Position -= correction * 0.5f;
                }
                else if (!a.Pinned)
                {
                    a.Position += correction;
                }
                else if (!b.Pinned)
                {
                    b.Position -= correction;
                }
            }

            // Floor contact clamp so sagging or severed rope rests cleanly on stone.
            for (int i = 0; i < nodes.Count; i++)
            {
                GuidelineNode node = nodes[i];
                if (node.Pinned) continue;
                float minY = node.FloorY + GuidelineConstants.FloorClearanceMetres;
                if (node.Position.Y < minY)
                {
                    node.Position.Y = minY;
                    // Damp sliding friction when resting on rock.
                    node.Previous.X = node.Position.X + ((node.Previous.X - node.Position.X) * 0.65f);
                    node.Previous.Z = node.Position.Z + ((node.Previous.Z - node.Position.Z) * 0.65f);
                }
            }
        }
    }

    private void MeasureTugDeflection()
    {
        float maxDeflect = 0f;
        int spanStart = 0;
        for (int i = 1; i < nodes.Count; i++)
        {
            bool atCut = Status == GuidelineStatus.Severed && i == severSplitIndex;
            bool endOfSpan = nodes[i].Pinned || i == nodes.Count - 1 || atCut;
            if (!endOfSpan) continue;

            if (i - spanStart >= 2)
            {
                Vector3 a = nodes[spanStart].Position;
                Vector3 b = nodes[i].Position;
                for (int k = spanStart + 1; k < i; k++)
                {
                    float t = (float)(k - spanStart) / (i - spanStart);
                    Vector3 chord = Vector3.Lerp(a, b, t);
                    float d = Vector3.Distance(nodes[k].Position, chord);
                    if (d > maxDeflect) maxDeflect = d;
                }
            }
            spanStart = atCut ? i + 1 : i;
        }
        maxTugDeflectionMetres = MathF.Max(maxTugDeflectionMetres * 0.96f, maxDeflect);
    }

    private void RecomputeLengths()
    {
        float total = 0f, mist = 0f;
        for (int i = 0; i < nodes.Count - 1; i++)
        {
            if (Status == GuidelineStatus.Severed && i == severSplitIndex) continue;
            float seg = Vector3.Distance(nodes[i].Position, nodes[i + 1].Position);
            total += seg;
            if (nodes[i].InMist || nodes[i + 1].InMist)
                mist += seg;
        }
        totalLengthMetres = total;
        mistLengthMetres = mist;
    }

    private int LastPitonIndexBefore(int endExclusive)
    {
        for (int i = endExclusive - 1; i >= 0; i--)
        {
            if (nodes[i].IsPiton) return i;
        }
        return -1;
    }

    private bool IsSameDryBankCached(
        Vector3 playerFeet,
        Vector3 anchorFeet,
        Func<Vector3, bool> inMist,
        Func<Vector3, Vector3, bool>? lineBlocked)
    {
        if (cachedSameBankQuery is Vector3 prev && HorizontalDistanceSquared(prev, playerFeet) < 0.04f)
            return cachedSameBankResult;

        bool result = IsSameDryBank(playerFeet, anchorFeet, entryDryPoint, inMist, lineBlocked);
        cachedSameBankQuery = playerFeet;
        cachedSameBankResult = result;
        return result;
    }

    /// <summary>
    /// Determines whether <paramref name="playerFeet"/> is connected to <paramref name="anchorFeet"/> on dry,
    /// unblocked ground (handling open banks as well as dry paths around solid ribs, pillars, or lamp posts
    /// via a bounded 8-connected A* search, while rejecting paths across mist or through solid walls).
    /// </summary>
    private static bool IsSameDryBank(
        Vector3 playerFeet,
        Vector3 anchorFeet,
        Vector3? entryDryPoint,
        Func<Vector3, bool> inMist,
        Func<Vector3, Vector3, bool>? lineBlocked)
    {
        float directDist = HorizontalDistance(playerFeet, anchorFeet);
        if (directDist > GuidelineConstants.SameBankMaxPathMetres)
            return false;

        // Fast path: direct dry unblocked chord to the starting anchor (or to the dry entry lip, when that lip connects to anchor).
        if (IsDryBridgeClear(playerFeet, anchorFeet, inMist, lineBlocked))
            return true;

        if (entryDryPoint is Vector3 entryDry
            && IsDryBridgeClear(playerFeet, entryDry, inMist, lineBlocked)
            && IsDryBridgeClear(entryDry, anchorFeet, inMist, lineBlocked))
        {
            return true;
        }

        // Bounded 8-connected A* on a 1.25 m horizontal grid centered at playerFeet to find dry routes behind ribs/obstacles.
        float step = GuidelineConstants.SameBankSearchGridMetres;
        float diagStep = step * 1.41421356f;
        float maxPath = GuidelineConstants.SameBankMaxPathMetres;
        float goalSnap = step * 1.25f;

        PriorityQueue<(int X, int Z), float> open = new();
        Dictionary<(int X, int Z), float> bestG = new() { [(0, 0)] = 0f };
        HashSet<(int X, int Z)> closed = [];
        open.Enqueue((0, 0), directDist);

        ReadOnlySpan<(int Dx, int Dz, bool Diag)> dirs =
        [
            (1, 0, false), (-1, 0, false), (0, 1, false), (0, -1, false),
            (1, 1, true), (1, -1, true), (-1, 1, true), (-1, -1, true),
        ];

        int expansions = 0;
        while (open.Count > 0 && expansions < GuidelineConstants.SameBankMaxExpansions)
        {
            (int cx, int cz) = open.Dequeue();
            if (!closed.Add((cx, cz)))
                continue;
            expansions++;

            float g = bestG[(cx, cz)];
            Vector3 current = CellWorld(playerFeet, anchorFeet, cx, cz, step, directDist);
            float distToGoal = HorizontalDistance(current, anchorFeet);
            if (distToGoal <= goalSnap && g + distToGoal <= maxPath
                && IsDryBridgeClear(current, anchorFeet, inMist, lineBlocked))
            {
                return true;
            }

            // Also check straight dry shot from this cell to anchor once past an obstacle rib (cuts expansions sharply!).
            if (distToGoal <= 12f && g + distToGoal <= maxPath && expansions % 4 == 0
                && IsDryBridgeClear(current, anchorFeet, inMist, lineBlocked))
            {
                return true;
            }

            for (int d = 0; d < dirs.Length; d++)
            {
                (int dx, int dz, bool diag) = dirs[d];
                (int nx, int nz) = (cx + dx, cz + dz);
                if (closed.Contains((nx, nz)))
                    continue;

                float ng = g + (diag ? diagStep : step);
                Vector3 next = CellWorld(playerFeet, anchorFeet, nx, nz, step, directDist);
                float nh = HorizontalDistance(next, anchorFeet);
                if (ng + nh > maxPath)
                    continue;

                if (bestG.TryGetValue((nx, nz), out float existingG) && ng >= existingG)
                    continue;

                if (!IsDryBridgeClear(current, next, inMist, lineBlocked))
                    continue;

                bestG[(nx, nz)] = ng;
                open.Enqueue((nx, nz), ng + nh);
            }
        }

        return false;
    }

    private static Vector3 CellWorld(Vector3 startFeet, Vector3 goalFeet, int gx, int gz, float step, float totalDist)
    {
        float wx = startFeet.X + (gx * step);
        float wz = startFeet.Z + (gz * step);
        float t = totalDist > 1e-3f
            ? Math.Clamp(HorizontalDistance(startFeet, new Vector3(wx, startFeet.Y, wz)) / totalDist, 0f, 1f)
            : 0f;
        float wy = startFeet.Y + ((goalFeet.Y - startFeet.Y) * t);
        return new Vector3(wx, wy, wz);
    }

    private static bool IsDryBridgeClear(
        Vector3 aFeet,
        Vector3 bFeet,
        Func<Vector3, bool> inMist,
        Func<Vector3, Vector3, bool>? lineBlocked)
    {
        Vector3 a = aFeet + Vector3.UnitY;
        Vector3 b = bFeet + Vector3.UnitY;
        float dist = Vector3.Distance(a, b);
        int samples = Math.Max(2, (int)MathF.Ceiling(dist / GuidelineConstants.SameBankSampleStepMetres));
        for (int i = 0; i <= samples; i++)
        {
            float t = (float)i / samples;
            if (inMist(Vector3.Lerp(a, b, t)))
                return false;
        }

        if (lineBlocked is not null && dist > 0.35f && (lineBlocked(a, b) || lineBlocked(b, a)))
            return false;

        return true;
    }

    private static float HorizontalDistance(Vector3 a, Vector3 b) =>
        MathF.Sqrt(HorizontalDistanceSquared(a, b));

    private static float HorizontalDistanceSquared(Vector3 a, Vector3 b)
    {
        float dx = a.X - b.X;
        float dz = a.Z - b.Z;
        return (dx * dx) + (dz * dz);
    }
}
