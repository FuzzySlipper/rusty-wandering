using System.Text.Json;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Inventory;

namespace CraftSurvive.Game.Modules.Actions;

/// <summary>What the player asked for from the UI. Every kind acts where the player is aiming.</summary>
internal enum PlayerActionKind
{
    Blast,
    BlastLight,
    BlastThrow,
    BlastPlace,
    Plate,
    Wall,
    Door,
    Light,
    Container,
    Undo,
    Craft,
    Use,
    Rest,
    Difficulty,
    Enter,
    Leave,
    Move,
    Select,
    Landscape,
    Option,

    /// <summary>The development magic compiler (#10529): compose a hexagram, cast it, cast a carried formula, or show a quantity.</summary>
    Compose,
    Cast,
    Formula,
    Overlay,

    /// <summary>Bind or clear a typed mixed hotbar slot (formula, action, technique, or empty, #11785).</summary>
    Bind,

    /// <summary>Drop items from a pack/hotbar slot, or equip/unequip wearable gear (#11784, #11804).</summary>
    Drop,
    Equip,
    Unequip,

    /// <summary>Invoke the focused town-keeper conversation via the same product owner as Use (<c>E</c> / controller <c>X</c>, #11308).</summary>
    Talk,

    /// <summary>Draw or put away the equipped weapon from the Command Radial (controller path for <c>KeyV</c>, #12728).</summary>
    ReadyWeapon,

    /// <summary>Keyboard/controller navigation and container-side switches for shared <c>WanderingPackScreen</c> (#13110).</summary>
    PackNav,
}

/// <summary>Which actions build (#9811 review): they are taken only while the player is building.</summary>
internal static class PlayerActions
{
    /// <summary>A floor, a wall, a door or a chest: construction, as a piece is. A charge, a torch's light and undoing are not.</summary>
    internal static bool Builds(PlayerActionKind kind) => kind is PlayerActionKind.Plate or PlayerActionKind.Wall
        or PlayerActionKind.Door or PlayerActionKind.Container;
}

/// <summary>
/// One request from the player-facing UI, decoded from the product payload it arrives in. A blast
/// breaks the aimed block; everything else is placed on the aimed block's open face. A floor or wall
/// carries the <see cref="BuildPalette"/> block it is built from. A move or drop names the slots
/// it acts on, how many (zero for all), and optionally the expected item ID in <c>Name</c>
/// (#12779); a use may name the slot it takes from.
/// </summary>
internal readonly record struct PlayerAction(PlayerActionKind Kind, int Size1 = 0, int Size2 = 0, BlockId Material = BlockId.Air, string Name = "", int Count = 0,
    string Other = "")
{
    /// <summary>The intent the UI claims, as declared in the product project.</summary>
    internal const string Intent = "craftsurvive.ui";

    /// <summary>The payload contract of the claim.</summary>
    internal const string Contract = "craftsurvive.ui.action.v1";

    internal const int MinimumBlastRadius = 1;
    internal const int MaximumBlastRadius = 3;
    internal const int MaximumStampSide = 8;
    internal const int MaximumWallHeight = 4;

    /// <summary>The largest count a move names: a whole stack.</summary>
    internal const int MaximumMoveCount = 99;

    /// <summary>The largest value an option change carries either way; the option's own range decides.</summary>
    internal const int MaximumOptionValue = 10_000;

    /// <summary>An option change's new value.</summary>
    internal int OptionValue => Count;

    /// <summary>A charge's radius.</summary>
    internal int Radius => Size1;

    /// <summary>A move's slots, a selection's slot, and a use's slot (-1 when it names none).</summary>
    internal int FromSlot => Size1;
    internal int ToSlot => Size2;
    internal int Slot => Size1 - 1;


    /// <summary>
    /// Decodes a payload such as <c>{"action":"blast","radius":2}</c> or
    /// <c>{"action":"plate","width":3,"depth":3}</c>. The payload is untrusted browser input, so an
    /// unknown action or a size out of range is refused with <see cref="FormatException"/>.
    /// </summary>
    internal static PlayerAction Parse(ReadOnlySpan<byte> payload)
    {
        using JsonDocument document = JsonDocument.Parse(payload.ToArray());
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("action", out JsonElement action)
            || action.ValueKind != JsonValueKind.String)
        {
            throw new FormatException("A UI action names what it asks for in \"action\".");
        }

        return action.GetString() switch
        {
            "blast" => new(PlayerActionKind.Blast, Size(root, "radius", MinimumBlastRadius, MaximumBlastRadius)),
            "light-charge" => new(PlayerActionKind.BlastLight),
            "throw-charge" => new(PlayerActionKind.BlastThrow),
            "place-keg" => new(PlayerActionKind.BlastPlace,
                root.TryGetProperty("radius", out _) ? Size(root, "radius", MinimumBlastRadius, MaximumBlastRadius) : 0),
            "plate" => new(PlayerActionKind.Plate, Size(root, "width", 1, MaximumStampSide), Size(root, "depth", 1, MaximumStampSide), NamedMaterial(root)),
            "wall" => new(PlayerActionKind.Wall, Size(root, "length", 1, MaximumStampSide), Size(root, "height", 1, MaximumWallHeight), NamedMaterial(root)),
            "door" => new(PlayerActionKind.Door),
            "light" => new(PlayerActionKind.Light),
            "container" => new(PlayerActionKind.Container),
            "undo" => new(PlayerActionKind.Undo),
            "craft" => new(PlayerActionKind.Craft, Name: Named(root, "recipe")),
            "use" => new(PlayerActionKind.Use, root.TryGetProperty("slot", out _) ? Size(root, "slot", 0, InventorySlots.Count - 1) + 1 : 0,
                Name: root.TryGetProperty("item", out _) ? Named(root, "item") : string.Empty),
            "select" => new(PlayerActionKind.Select, Size(root, "slot", 0, InventorySlots.HotbarSlots - 1)),
            "bind" => new(PlayerActionKind.Bind, Size(root, "slot", 0, InventorySlots.HotbarSlots - 1),
                Name: Named(root, "kind"),
                Other: root.TryGetProperty("id", out _) ? BindIdOptional(root, "id") : string.Empty),
            "drop" => new(PlayerActionKind.Drop, Size(root, "slot", 0, InventorySlots.Count - 1),
                Name: NamedOptional(root, "item"),
                Count: root.TryGetProperty("count", out _) ? Size(root, "count", 0, MaximumMoveCount) : 0),
            "equip" => new(PlayerActionKind.Equip, Size(root, "slot", 0, InventorySlots.Count - 1),
                Name: root.TryGetProperty("target", out _) ? NamedOptional(root, "target") : string.Empty),
            "unequip" => new(PlayerActionKind.Unequip,
                root.TryGetProperty("slot", out _) ? Size(root, "slot", 0, InventorySlots.Count - 1) + 1 : 0,
                Name: NamedToken(root, "equipSlot")),
            "talk" => new(PlayerActionKind.Talk),
            "ready-weapon" => new(PlayerActionKind.ReadyWeapon),
            "pack-nav" => new(PlayerActionKind.PackNav,
                Size1: root.TryGetProperty("dx", out _) ? Size(root, "dx", -1, 1) : 0,
                Size2: root.TryGetProperty("dy", out _) ? Size(root, "dy", -1, 1) : 0,
                Name: NamedToken(root, "op"),
                Count: root.TryGetProperty("count", out _) ? Size(root, "count", -MaximumMoveCount, MaximumMoveCount) : 0,
                Other: root.TryGetProperty("arg", out _) ? BindIdOptional(root, "arg") : string.Empty),
            "move" => new(PlayerActionKind.Move, Size(root, "from", 0, InventorySlots.Count - 1), Size(root, "to", 0, InventorySlots.Count - 1),
                Name: NamedOptional(root, "item"),
                Count: root.TryGetProperty("count", out _) ? Size(root, "count", 0, MaximumMoveCount) : 0),
            "rest" => new(PlayerActionKind.Rest),
            "enter" => new(PlayerActionKind.Enter),
            "leave" => new(PlayerActionKind.Leave),
            "difficulty" => new(PlayerActionKind.Difficulty, Name: Named(root, "level")),
            "landscape" => new(PlayerActionKind.Landscape, Name: Named(root, "name")),
            "compose" => new(PlayerActionKind.Compose, Name: Named(root, "upper"), Other: Named(root, "lower")),
            "cast" => new(PlayerActionKind.Cast),
            "formula" => new(PlayerActionKind.Formula, Name: Named(root, "formula")),
            "overlay" => new(PlayerActionKind.Overlay, Name: Named(root, "quantity")),
            "option" => new(PlayerActionKind.Option, Name: Named(root, "name"), Count: Size(root, "value", -MaximumOptionValue, MaximumOptionValue)),
            string other => throw new FormatException($"\"{other}\" is not an action the UI can ask for."),
            null => throw new FormatException("A UI action names what it asks for in \"action\"."),
        };
    }

    /// <summary>The palette block a build names in "material", or the palette's default when it names none.</summary>
    private static BlockId NamedMaterial(JsonElement root)
    {
        if (!root.TryGetProperty("material", out JsonElement value))
        {
            return BuildPalette.Default;
        }

        return value.ValueKind == JsonValueKind.String && BuildPalette.TryFind(value.GetString()!, out BlockId block)
            ? block
            : throw new FormatException($"\"material\" must be one of {BuildPalette.Names}.");
    }

    /// <summary>A short identifier the request names; the owner it reaches decides whether it exists.</summary>
    private static string Named(JsonElement root, string name)
    {
        const int MaximumNameLength = 32;
        return root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            && value.GetString() is { Length: > 0 and <= MaximumNameLength } text && text.All(char.IsAsciiLetterLower)
            ? text
            : throw new FormatException($"A UI action of this kind needs a short lower-case \"{name}\".");
    }

    /// <summary>A required short lower-case identifier allowing hyphens (e.g. equipment slot IDs like "main-hand", #11804).</summary>
    private static string NamedToken(JsonElement root, string name)
    {
        const int MaximumNameLength = 32;
        return root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            && value.GetString() is { Length: > 0 and <= MaximumNameLength } text
            && text.All(c => char.IsAsciiLetterLower(c) || c == '-' || c == '_')
            ? text
            : throw new FormatException($"A UI action of this kind needs a short lower-case \"{name}\".");
    }

    /// <summary>An optional hotbar bind target allowing lower-case identifiers, digits, hyphens, underscores, and spaces (e.g. pack slot "9", action "place-torch", or words request, #12729).</summary>
    private static string BindIdOptional(JsonElement root, string name)
    {
        const int MaximumBindIdLength = 64;
        if (!root.TryGetProperty(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
            return string.Empty;
        if (value.ValueKind != JsonValueKind.String)
            throw new FormatException($"\"{name}\" must be a string.");
        string text = value.GetString() ?? string.Empty;
        if (text.Length == 0) return string.Empty;
        if (text.Length > MaximumBindIdLength
            || !text.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-' || c == '_' || c == ' ' || c == ':'))
        {
            throw new FormatException($"\"{name}\" must be a short lower-case binding identifier.");
        }
        return text;
    }

    /// <summary>A short lower-case identifier that may be omitted or empty (e.g. when unbinding a hotbar slot).</summary>
    private static string NamedOptional(JsonElement root, string name)
    {
        const int MaximumNameLength = 32;
        if (!root.TryGetProperty(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
            return string.Empty;
        if (value.ValueKind != JsonValueKind.String)
            throw new FormatException($"\"{name}\" must be a string.");
        string text = value.GetString() ?? string.Empty;
        if (text.Length == 0) return string.Empty;
        if (text.Length > MaximumNameLength || !text.All(c => char.IsAsciiLetterLower(c) || c == '-' || c == '_'))
            throw new FormatException($"\"{name}\" must be a short lower-case identifier.");
        return text;
    }

    private static int Size(JsonElement root, string name, int minimum, int maximum)
    {
        if (!root.TryGetProperty(name, out JsonElement value) || !value.TryGetInt32(out int size))
        {
            throw new FormatException($"A UI action of this kind needs a whole-number \"{name}\".");
        }

        return size >= minimum && size <= maximum
            ? size
            : throw new FormatException($"\"{name}\" must be {minimum} to {maximum}, not {size}.");
    }
}
