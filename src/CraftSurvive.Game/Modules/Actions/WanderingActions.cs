using System.Globalization;
using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Input;
using RustyWorlds.Between;
using RustyWorlds.Playing;
using RustyWorlds.Pressing;
using RustyWorlds.Walking;
using WorldActions = RustyWorlds.Playing.Actions;
using WorldPlayerAction = RustyWorlds.Playing.PlayerAction;

namespace CraftSurvive.Game.Modules.Actions;

/// <summary>
/// Callbacks supplied by Wandering's owning modules so every button press, word command, and buffered
/// early press flows through one <see cref="WorldActions"/> list and one <see cref="Presses"/> router (#12727).
/// </summary>
internal sealed class WanderingActionBindings
{
    internal Func<string?>? IsHeld { get; init; }
    internal Func<bool>? HasPickaxeInHand { get; init; }
    internal Func<bool>? HasBuildToolInHand { get; init; }
    internal Func<bool>? IsSwingBusy { get; init; }
    internal Func<bool>? CanStrikeNow { get; init; }
    internal Func<Vector3?, bool>? HasDigTarget { get; init; }
    internal Func<bool>? HasTorchInPack { get; init; }
    internal Func<Vector3?, bool>? HasTorchSurface { get; init; }
    internal Func<bool>? CanUndo { get; init; }

    internal Action? BeginStrike { get; init; }
    internal Action<Vector3?>? BeginPickaxeDig { get; init; }
    internal Action<bool>? SetHoldDig { get; init; }
    internal Func<Vector3?, string?>? PlaceTorch { get; init; }
    internal Func<string?>? Undo { get; init; }
    internal Func<string?>? UseFaced { get; init; }
    internal Action? Climb { get; init; }
    internal Action? ReadyWeapon { get; init; }
    internal Action<bool>? SetAiming { get; init; }
    internal Action? Cast { get; init; }
    internal Action? OpenRadial { get; init; }
    internal Action? UseHotbar { get; init; }
    internal Func<int, bool>? SelectCombatWeapon { get; init; }
    internal Func<string?>? Rest { get; init; }
    internal Func<string?>? Talk { get; init; }
    internal Func<string?>? EnterCave { get; init; }
    internal Func<string?>? LeaveCave { get; init; }
    internal Func<string, Vector3?>? ResolveDirection { get; init; }
}

/// <summary>
/// Wandering's unified <see cref="WorldActions"/> + <see cref="Presses"/> layer (#12727).
/// <list type="bullet">
/// <item>Registers every gameplay action once in <see cref="Catalog"/>.</item>
/// <item>Routes physical <see cref="ActionEvent"/> edges through <see cref="Presses"/> with Patch's
/// <see cref="EarlyStrikeBufferSeconds"/> early-strike buffer.</item>
/// <item>Uses <see cref="PlayerKey.While"/> for pickaxe digging so holding continues digging swing-by-swing,
/// and <see cref="PlayerKey.Once"/> for melee/firearm strikes so holding never auto-repeats (c2b64618).</item>
/// <item>Parses and runs words commands (<c>dig</c>, <c>dig down</c>, <c>place wall</c>, <c>place floor</c>,
/// <c>place torch</c>, <c>undo</c>, etc.) through the exact same refusal and execution checks.</item>
/// </list>
/// </summary>
internal sealed class WanderingActions
{
    /// <summary>Early-strike buffer duration in seconds of play (matches Crossroads' 0.30 s buffer).</summary>
    internal const double EarlyStrikeBufferSeconds = 0.30d;

    internal const string NeedPickaxeRefusal = "You need a pickaxe in your hand.";
    internal const string NeedBuildToolRefusal = "You need a build tool in your hand.";
    internal const string NothingToDigRefusal = "Nothing within reach to dig.";
    internal const string NoTorchRefusal = "Carrying no torch.";
    internal const string NothingForTorchRefusal = "Nothing within reach to place the torch on.";
    internal const string NothingToUndoRefusal = "Nothing to undo.";
    internal const string StillSwingingRefusal = "Still swinging.";

    private static readonly string[] Directions = ["ahead", "down", "up", "left", "right", "here"];

    private readonly WanderingActionBindings bindings;
    private readonly WorldActions catalog;
    private readonly Presses presses;

    private readonly PlayerKey strikeKey = PlayerKey.Once(new Asked("strike"));
    private readonly PlayerKey digHoldKey = PlayerKey.While(new Asked("dig-begin"), new Asked("dig-end"));
    private readonly PlayerKey aimKey = PlayerKey.While(new Asked("aim-start"), new Asked("aim-end"));
    private readonly PlayerKey climbKey = PlayerKey.Once(new Asked("climb"));
    private readonly PlayerKey readyWeaponKey = PlayerKey.Once(new Asked("ready-weapon"));
    private readonly PlayerKey castKey = PlayerKey.Once(new Asked("cast"));
    private readonly PlayerKey hotbarUseKey = PlayerKey.Once(new Asked("hotbar-use"));
    private readonly PlayerKey radialKey = PlayerKey.Once(new Asked("radial"));
    private readonly PlayerKey[] combatWeaponKeys;

    private bool primaryBeganAsDig;
    private string lastWordOutcome = string.Empty;

    internal WanderingActions(ISpatialService spatial, SpatialSession session, WanderingActionBindings bindings)
    {
        ArgumentNullException.ThrowIfNull(spatial);
        this.bindings = bindings ?? throw new ArgumentNullException(nameof(bindings));
        Sight sight = new(new WanderingSightRules(), new WalkGround(new Barriers(spatial, session)));
        catalog = new WorldActions(sight, static _ => { })
        {
            Held = () => this.bindings.IsHeld?.Invoke(),
        };

        RegisterActions();

        combatWeaponKeys =
        [
            .. Enumerable.Range(1, WanderingControls.CombatLabWeaponSlots)
                .Select(slot => PlayerKey.Once(new Asked("combat-weapon", Much: slot))),
        ];

        presses = new Presses(catalog.Ask, catalog.WouldRefuse)
        {
            // Keep early strike/dig presses for 0.30 s when mid-swing; never buffer weapon switches or other actions.
            KeepsFor = static (asked, why) =>
                why.Kind == RefusalKind.NotReady && asked.Do is "strike" or "dig" or "dig-begin"
                    ? EarlyStrikeBufferSeconds
                    : 0d,
        };
    }

    /// <summary>The unified <see cref="WorldActions"/> catalog of every action Wandering exposes.</summary>
    internal WorldActions Catalog => catalog;

    /// <summary>The <see cref="Presses"/> router handling edges and early-strike buffering.</summary>
    internal Presses Presses => presses;

    /// <summary>Last refusal or outcome produced by a words command.</summary>
    internal string LastWordOutcome => lastWordOutcome;

    private void RegisterActions()
    {
        catalog.Add(new WorldPlayerAction("strike", "Strike with your readied weapon", _ =>
        {
            bindings.BeginStrike?.Invoke();
        })
        {
            Refuses = _ =>
            {
                if (bindings.IsSwingBusy?.Invoke() == true)
                    return new Refusal(RefusalKind.NotReady, StillSwingingRefusal);
                if (bindings.CanStrikeNow is { } canStrike && !canStrike())
                    return new Refusal(RefusalKind.AgainstTheRules, "Cannot strike right now.");
                return null;
            },
        });

        catalog.Add(new WorldPlayerAction("dig", "Dig where you are looking with a pickaxe", asked =>
        {
            Vector3? dir = ResolveOptionalDirection(asked.To);
            bindings.BeginPickaxeDig?.Invoke(dir);
        })
        {
            On = ActsOn.AChoice,
            Choices = () => Directions,
            Refuses = asked =>
            {
                if (bindings.HasPickaxeInHand?.Invoke() != true)
                    return new Refusal(RefusalKind.AgainstTheRules, NeedPickaxeRefusal);
                if (bindings.IsSwingBusy?.Invoke() == true)
                    return new Refusal(RefusalKind.NotReady, StillSwingingRefusal);
                Vector3? dir = ResolveOptionalDirection(asked.To);
                if (bindings.HasDigTarget is { } hasTarget && !hasTarget(dir))
                    return new Refusal(RefusalKind.TooFar, NothingToDigRefusal);
                return null;
            },
        });

        catalog.Add(new WorldPlayerAction("dig-begin", "Begin digging continuously with a pickaxe", _ =>
        {
            bindings.SetHoldDig?.Invoke(true);
            if (bindings.IsSwingBusy?.Invoke() != true)
                bindings.BeginPickaxeDig?.Invoke(null);
        })
        {
            Refuses = _ =>
            {
                if (bindings.HasPickaxeInHand?.Invoke() != true)
                    return new Refusal(RefusalKind.AgainstTheRules, NeedPickaxeRefusal);
                return null;
            },
        });

        catalog.Add(new WorldPlayerAction("dig-end", "Stop digging continuously", _ =>
        {
            bindings.SetHoldDig?.Invoke(false);
        })
        {
            WhileHeld = true,
        });

        // Building words actions: refuse cleanly without a build tool (Step 5 equips BlacksmithHammer).
        catalog.Add(new WorldPlayerAction("place", "Place a building piece where you look", _ => { })
        {
            On = ActsOn.AChoice,
            Choices = () => ["wall", "floor", "torch", .. Directions],
            Refuses = _ => bindings.HasBuildToolInHand?.Invoke() == true
                ? new Refusal(RefusalKind.AgainstTheRules, "Choose what to place (wall, floor, or torch).")
                : new Refusal(RefusalKind.AgainstTheRules, NeedBuildToolRefusal),
        });

        catalog.Add(new WorldPlayerAction("place-wall", "Place a wall where you look", _ => { })
        {
            On = ActsOn.AChoice,
            Choices = () => ["planks", "timber", "masonry", "stone", "shingles", .. Directions],
            Much = new Amount("metres", 1, 8),
            Refuses = _ => bindings.HasBuildToolInHand?.Invoke() == true
                ? null
                : new Refusal(RefusalKind.AgainstTheRules, NeedBuildToolRefusal),
        });

        catalog.Add(new WorldPlayerAction("place-floor", "Place a floor where you look", _ => { })
        {
            On = ActsOn.AChoice,
            Choices = () => ["planks", "timber", "masonry", "stone", "shingles", .. Directions],
            Much = new Amount("metres", 1, 8),
            Refuses = _ => bindings.HasBuildToolInHand?.Invoke() == true
                ? null
                : new Refusal(RefusalKind.AgainstTheRules, NeedBuildToolRefusal),
        });

        catalog.Add(new WorldPlayerAction("place-torch", "Place a torch where you look", asked =>
        {
            Vector3? dir = ResolveOptionalDirection(asked.To);
            lastWordOutcome = bindings.PlaceTorch?.Invoke(dir) ?? "placed a torch";
        })
        {
            On = ActsOn.AChoice,
            Choices = () => Directions,
            Refuses = asked =>
            {
                if (bindings.HasTorchInPack?.Invoke() != true)
                    return new Refusal(RefusalKind.AgainstTheRules, NoTorchRefusal);
                Vector3? dir = ResolveOptionalDirection(asked.To);
                if (bindings.HasTorchSurface is { } hasSurface && !hasSurface(dir))
                    return new Refusal(RefusalKind.TooFar, NothingForTorchRefusal);
                return null;
            },
        });

        catalog.Add(new WorldPlayerAction("undo", "Undo the last build placement", _ =>
        {
            lastWordOutcome = bindings.Undo?.Invoke() ?? "undone";
        })
        {
            Refuses = _ => bindings.CanUndo?.Invoke() == true
                ? null
                : new Refusal(RefusalKind.AgainstTheRules, NothingToUndoRefusal),
        });

        catalog.Add(new WorldPlayerAction("use", "Use what you face", _ =>
        {
            lastWordOutcome = bindings.UseFaced?.Invoke() ?? string.Empty;
        }));

        catalog.Add(new WorldPlayerAction("climb", "Take hold of or let go of a climbable face", _ =>
        {
            bindings.Climb?.Invoke();
        }));

        catalog.Add(new WorldPlayerAction("ready-weapon", "Ready or put away your weapon", _ =>
        {
            bindings.ReadyWeapon?.Invoke();
        }));

        catalog.Add(new WorldPlayerAction("aim-start", "Aim down sights", _ =>
        {
            bindings.SetAiming?.Invoke(true);
        }));

        catalog.Add(new WorldPlayerAction("aim-end", "Lower sights", _ =>
        {
            bindings.SetAiming?.Invoke(false);
        })
        {
            WhileHeld = true,
        });

        catalog.Add(new WorldPlayerAction("cast", "Cast composed formula", _ =>
        {
            bindings.Cast?.Invoke();
        }));

        catalog.Add(new WorldPlayerAction("radial", "Open the Command Radial", _ =>
        {
            bindings.OpenRadial?.Invoke();
        }));

        catalog.Add(new WorldPlayerAction("hotbar-use", "Use the selected hotbar slot", _ =>
        {
            bindings.UseHotbar?.Invoke();
        }));

        catalog.Add(new WorldPlayerAction("combat-weapon", "Switch Combat Lab weapon", asked =>
        {
            int slot = Math.Clamp((int)Math.Round(asked.Much ?? 1d), 1, WanderingControls.CombatLabWeaponSlots);
            bindings.SelectCombatWeapon?.Invoke(slot - 1);
        })
        {
            Much = new Amount("slot", 1, WanderingControls.CombatLabWeaponSlots),
            NeedsMuch = true,
            Refuses = _ => bindings.IsSwingBusy?.Invoke() == true
                ? new Refusal(RefusalKind.NotReady, StillSwingingRefusal)
                : null,
        });

        catalog.Add(new WorldPlayerAction("rest", "Rest until dawn", _ =>
        {
            lastWordOutcome = bindings.Rest?.Invoke() ?? string.Empty;
        }));

        catalog.Add(new WorldPlayerAction("talk", "Talk to who you face", _ =>
        {
            lastWordOutcome = bindings.Talk?.Invoke() ?? string.Empty;
        }));

        catalog.Add(new WorldPlayerAction("enter", "Enter cave or dungeon", _ =>
        {
            lastWordOutcome = bindings.EnterCave?.Invoke() ?? string.Empty;
        }));

        catalog.Add(new WorldPlayerAction("leave", "Leave cave or dungeon", _ =>
        {
            lastWordOutcome = bindings.LeaveCave?.Invoke() ?? string.Empty;
        }));
    }

    /// <summary>Routes one physical <see cref="ActionEvent"/> from <see cref="PlayerControls.Happened"/> into <see cref="Presses"/>.</summary>
    internal void HandleEdge(ActionEvent ev)
    {
        if (ev.Action == WanderingControls.Primary)
        {
            if (ev.Edge == ActionEdge.Pressed)
            {
                primaryBeganAsDig = bindings.HasPickaxeInHand?.Invoke() == true;
                presses.Take(primaryBeganAsDig ? digHoldKey : strikeKey, ev.Edge);
            }
            else
            {
                presses.Take(primaryBeganAsDig ? digHoldKey : strikeKey, ev.Edge);
                if (ev.Edge is ActionEdge.Released or ActionEdge.Dropped)
                    primaryBeganAsDig = false;
            }
            return;
        }

        if (ev.Action == WanderingControls.Aim)
        {
            presses.Take(aimKey, ev.Edge);
            return;
        }

        if (ev.Action == WanderingControls.Climb)
        {
            presses.Take(climbKey, ev.Edge);
            return;
        }

        if (ev.Action == WanderingControls.ReadyWeapon)
        {
            presses.Take(readyWeaponKey, ev.Edge);
            return;
        }

        if (ev.Action == WanderingControls.Cast)
        {
            presses.Take(castKey, ev.Edge);
            return;
        }

        if (ev.Action == WanderingControls.HotbarUse)
        {
            presses.Take(hotbarUseKey, ev.Edge);
            return;
        }

        if (ev.Action == WanderingControls.Radial || ev.Action == WanderingControls.RadialSelect)
        {
            presses.Take(radialKey, ev.Edge);
            return;
        }

        for (int i = 0; i < WanderingControls.CombatLabWeapons.Length; i++)
        {
            if (ev.Action == WanderingControls.CombatLabWeapons[i])
            {
                presses.Take(combatWeaponKeys[i], ev.Edge);
                return;
            }
        }
    }

    /// <summary>Advances buffered presses (such as an early strike) by <paramref name="seconds"/> of play.</summary>
    internal void Stepped(double seconds) => presses.Stepped(seconds);

    /// <summary>Drops all held/buffered presses on focus loss, pause, or camera handoff.</summary>
    internal void Reset()
    {
        primaryBeganAsDig = false;
        bindings.SetHoldDig?.Invoke(false);
        bindings.SetAiming?.Invoke(false);
        presses.Forget();
    }

    /// <summary>
    /// Parses and runs a typed spot-action command (e.g. <c>dig</c>, <c>dig down</c>, <c>place wall</c>,
    /// <c>place floor stone 2</c>, <c>place torch</c>, <c>place torch here</c>, <c>undo</c>) through the
    /// unified <see cref="WorldActions"/> list. Returns the refusal if refused, or null on success.
    /// </summary>
    internal Refusal? ExecuteWords(string line, out string summary)
    {
        ArgumentNullException.ThrowIfNull(line);
        lastWordOutcome = string.Empty;
        string trimmed = line.Trim();
        if (trimmed.Length == 0)
        {
            summary = "Say an action (dig, place wall, place floor, place torch, undo).";
            return new Refusal(RefusalKind.NoSuchCommand, summary);
        }

        Asked? asked = catalog.Read(trimmed);
        if (asked is not Asked parsed)
        {
            summary = $"Could not understand '{trimmed}'.";
            return new Refusal(RefusalKind.NoSuchCommand, summary);
        }

        Refusal? refusal = catalog.Ask(parsed);
        if (refusal is Refusal why)
        {
            summary = why.Why;
            return why;
        }

        summary = lastWordOutcome.Length > 0
            ? lastWordOutcome
            : string.Create(CultureInfo.InvariantCulture, $"{parsed.Do}{(parsed.To is { Length: > 0 } to ? $" {to}" : "")}");
        return null;
    }

    private Vector3? ResolveOptionalDirection(string? word)
    {
        if (string.IsNullOrWhiteSpace(word))
            return null;
        return bindings.ResolveDirection?.Invoke(word.Trim().ToLowerInvariant());
    }

    private sealed class WanderingSightRules : ISightRules
    {
        public string Self => "player";
        public void About(List<Thing> things) { }
    }
}
