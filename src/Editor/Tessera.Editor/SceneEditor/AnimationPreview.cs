using System.Diagnostics;
using Avalonia.Threading;
using Tessera.Animation;

namespace Tessera.Editor.SceneEditor;

/// <summary>Plays an animation of a 3D model in the scene view, without starting the game and without changing the scene.</summary>
public sealed class AnimationPreview
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private double _drawing; // how long the last picture took, in milliseconds
    private readonly Stopwatch _clock = new();

    public AnimationPreview() => _timer.Tick += (_, _) =>
    {
        var seconds = (float)Math.Min(_clock.Elapsed.TotalSeconds, 0.25); // after a hiccup it goes on where it was
        _clock.Restart();
        Step(seconds);
        // A big scene takes long to draw. At least half of the time stays free, so that the editor still answers.
        if (_timer.IsEnabled) _timer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(_drawing * 2, 33, 1000));
    };

    /// <summary>The scene view tells how long it took to draw.</summary>
    public void Drawn(double milliseconds) => _drawing = milliseconds;

    /// <summary>What plays now, or null.</summary>
    public ModelAnimator? Animator { get; private set; }
    /// <summary>Says whether the animator can still be seen. When not, the preview ends.</summary>
    public Func<ModelAnimator, bool>? Shown { get; set; }
    /// <summary>The model stands differently and must be drawn again.</summary>
    public event Action? Moved;
    /// <summary>A preview started or ended.</summary>
    public event Action? Changed;

    /// <summary>Plays the animation again and again until <see cref="Stop"/>. With a body part it plays only there, and the rest does what it starts the game with.</summary>
    public void Play(ModelAnimator animator, string animation, string bodyPart = "")
    {
        if (Animator is not null && Animator != animator) Stop();
        Animator = animator;
        animator.StopOn("");
        if (bodyPart.Length == 0) animator.Play(animation, restart: true);
        else
        {
            if (animator.Mesh?.Rig is { } rig) animator.Play(rig.Find(animator.Animation)?.Name ?? rig.Animations[0].Name);
            animator.PlayOn(bodyPart, animation, once: false);
        }
        _clock.Restart();
        _timer.Start();
        Moved?.Invoke();
        Changed?.Invoke();
    }

    public void Stop()
    {
        if (Animator is not { } animator) return;
        _timer.Stop();
        Animator = null;
        animator.Reset();
        Moved?.Invoke();
        Changed?.Invoke();
    }

    /// <summary>Goes on by this time.</summary>
    internal void Step(float seconds)
    {
        if (Animator is not { } animator) { _timer.Stop(); return; }
        if (Shown?.Invoke(animator) == false) { Stop(); return; }
        animator.Advance(seconds);
        Moved?.Invoke();
    }
}
