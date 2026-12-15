using System.Globalization;
using CraftSurvive.Game.Modules.Terrain;
using Rusty.Engine.Debugging;

namespace CraftSurvive.Game.Modules.Debugging;

/// <summary>Live-debug commands for entering, resetting, inspecting, and leaving artificial debug rooms, plus tool dig strength (#11275, #11289).</summary>
public sealed class DebugRoomDebugModule : IDebugCommandModule
{
    private readonly Func<string> listRooms;
    private readonly Func<string, string> enterRoom;
    private readonly Func<string> leaveRoom;
    private readonly Func<string> resetRoom;
    private readonly Func<string> readout;
    private readonly Func<string, string> digStrength;

    internal DebugRoomDebugModule(
        Func<string> listRooms,
        Func<string, string> enterRoom,
        Func<string> leaveRoom,
        Func<string> resetRoom,
        Func<string> readout,
        Func<string, string> digStrength)
    {
        this.listRooms = listRooms ?? throw new ArgumentNullException(nameof(listRooms));
        this.enterRoom = enterRoom ?? throw new ArgumentNullException(nameof(enterRoom));
        this.leaveRoom = leaveRoom ?? throw new ArgumentNullException(nameof(leaveRoom));
        this.resetRoom = resetRoom ?? throw new ArgumentNullException(nameof(resetRoom));
        this.readout = readout ?? throw new ArgumentNullException(nameof(readout));
        this.digStrength = digStrength ?? throw new ArgumentNullException(nameof(digStrength));
    }

    [DebugCommand("craft.debugroom.list", Description = "Lists all registered artificial debug rooms.")]
    public string ListRooms() => listRooms();

    [DebugCommand("craft.debugroom.enter", Description = "Warps the player into a named artificial debug room (e.g. footing-lab, hardness-lab).")]
    public string EnterRoom(string id) => enterRoom(id);

    [DebugCommand("craft.debugroom.leave", Description = "Leaves the active debug room and returns the player to the overworld.")]
    public string LeaveRoom() => leaveRoom();

    [DebugCommand("craft.debugroom.reset", Description = "Rebuilds the active debug room (restoring dug cells) and returns the player to its spawn.")]
    public string ResetRoom() => resetRoom();

    [DebugCommand("craft.debugroom.readout", Description = "Reads the active debug room, player position, horizontal speed, footing, dig strength, and last edit outcome.")]
    public string Readout() => readout();

    [DebugCommand("craft.dig.strength", Description = "Reads or sets the player's dig strength for #11289 testing: read, reset, soft (1.5), timber (2.5), pick (3.5), or a positive number.")]
    public string DigStrength(string value = "read") => digStrength(value);

    internal static bool TryParseDigStrength(string raw, out float strength, out string label)
    {
        string token = (raw ?? "").Trim().ToLowerInvariant();
        switch (token)
        {
            case "reset" or "default" or "pick":
                strength = TerrainEditStrength.DefaultDig;
                label = "pick";
                return true;
            case "soft" or "shovel":
                strength = TerrainEditStrength.SoftTool;
                label = "soft";
                return true;
            case "timber" or "axe":
                strength = TerrainEditStrength.TimberTool;
                label = "timber";
                return true;
            default:
                if (float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed)
                    && float.IsFinite(parsed) && parsed >= 0f)
                {
                    strength = parsed;
                    label = "custom";
                    return true;
                }
                strength = TerrainEditStrength.DefaultDig;
                label = "";
                return false;
        }
    }
}
