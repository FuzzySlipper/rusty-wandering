using Rusty.Engine.Debugging;

namespace CraftSurvive.Game.Modules.Audio;

public sealed class MusicDebugModule : IDebugCommandModule
{
    private readonly Func<MusicSystem> music;

    internal MusicDebugModule(Func<MusicSystem> music) =>
        this.music = music ?? throw new ArgumentNullException(nameof(music));

    [DebugCommand("craft.music.status", Description = "Show music container, resolved bucket, active track, gain, gap and dwell state.")]
    public string Status() => music().Readout();

    [DebugCommand("craft.music.force", Description = "Force a music bucket or track ID, or pass 'clear' to resume contextual music.")]
    public string Force(string target) => music().Force(target);

    [DebugCommand("craft.music.skip", Description = "Skip to the next track in the current bucket.")]
    public string Skip() => music().Skip();

    [DebugCommand("craft.music.cue", Description = "Play a temporary music cue by track ID, or pass 'resume' to restore.")]
    public string Cue(string target) => music().Cue(target);
}
