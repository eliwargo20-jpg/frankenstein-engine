namespace Tessera.Animation;

/// <summary>
/// Implemented by components that play animation clips on their object (SpriteAnimator). Gameplay components (e.g.
/// PlatformerController2D) use this to switch clips without depending on a concrete animator.
/// </summary>
public interface IAnimationPlayer
{
    /// <summary>Id of the clip currently assigned (playing or finished), or null.</summary>
    string? CurrentClipId { get; }

    /// <summary>True while a clip is advancing (false when stopped or a non-looping clip finished).</summary>
    bool IsPlaying { get; }

    /// <summary>
    /// Plays the clip with the given id (or name, when no clip has that id). If it is already the current clip and <paramref name="restart"/> is false, playback
    /// continues uninterrupted. A null/empty id stops playback. Unknown ids are logged once and ignored.
    /// </summary>
    void Play(string? clipId, bool restart = false);

    /// <summary>Stops playback, keeping the current frame.</summary>
    void Stop();
}
