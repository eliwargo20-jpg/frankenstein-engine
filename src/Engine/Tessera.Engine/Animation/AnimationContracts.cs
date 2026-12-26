namespace Tessera.Animation;

/// <summary>
/// Implemented by components that play animation clips on their object (SpriteAnimator, ModelAnimator). Gameplay components (e.g.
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

    // What follows has an answer of its own, so that players made before it still work.

    /// <summary>Like <see cref="Play(string?, bool)"/>. With <paramref name="once"/> an animation that repeats stops at its end too.</summary>
    void Play(string? clipId, bool restart, bool once) => Play(clipId, restart);

    /// <summary>Whether this is the name or id of the current animation.</summary>
    bool IsCurrent(string name) => CurrentClipId == name;

    /// <summary>1 = normal speed, 0 = paused.</summary>
    float Speed { get => 1; set { } }

    /// <summary>How often the current animation was shown to its end since it started.</summary>
    int Rounds => 0;

    /// <summary>How much of the current animation was shown, from 0 to 1.</summary>
    float Progress => 0;

    /// <summary>Raised when an animation that doesn't repeat reaches its end.</summary>
    event Action<IAnimationPlayer>? Ended { add { } remove { } }
}
