using Tessera.AssetManagement;
using Tessera.SceneManagement;
using Tessera.Tilemaps;
using Tessera.Validation;

namespace Tessera.Particles;

/// <summary>
/// Validation of <see cref="ParticleEmitter2D"/> components: inverted min/max ranges, emitters that can never emit,
/// pool sizing, and texture frame checks. Single-property ranges (maxParticles 1..10000, spread 0..360, …) are already
/// reported on load as TS1210 from the property metadata and are not repeated here.
/// </summary>
public static class ParticleEmitter2DValidation
{
    /// <summary>
    /// Validates every ParticleEmitter2D in <paramref name="scene"/>. JSON paths use "objects[i].components[j].&lt;prop&gt;".
    /// Set <see cref="IssueList.CurrentFile"/> before calling.
    /// </summary>
    /// <param name="scene">Scene to check.</param>
    /// <param name="issues">Receives the issues.</param>
    /// <param name="assets">Optional asset database for texture checks.</param>
    /// <param name="imageSize">Optional image size reader; when given, "frame" is checked against the sheet's frame count.</param>
    public static void Validate(Scene scene, IssueList issues, AssetDatabase? assets = null, ImageSizeProvider? imageSize = null)
    {
        for (int i = 0; i < scene.Objects.Count; i++)
        {
            var o = scene.Objects[i];
            for (int j = 0; j < o.Components.Count; j++)
                if (o.Components[j] is ParticleEmitter2D e)
                    ValidateEmitter(e, Serialization.JsonPaths.Component(scene, i, j), issues, assets, imageSize);
        }
    }

    /// <summary>Validates one emitter. <paramref name="path"/> is the component's JSON path.</summary>
    public static void ValidateEmitter(ParticleEmitter2D e, string path, IssueList issues, AssetDatabase? assets = null, ImageSizeProvider? imageSize = null)
    {
        var name = e.GameObject?.Name ?? "?";

        if (e.LifetimeMin > e.LifetimeMax)
            issues.Warning(TilemapIssueCodes.ParticleRangeInverted,
                $"ParticleEmitter2D on '{name}' has lifetimeMin ({e.LifetimeMin}) greater than lifetimeMax ({e.LifetimeMax}).", $"{path}.lifetimeMin",
                "Swap the two values so lifetimeMin <= lifetimeMax.");
        if (e.SpeedMin > e.SpeedMax)
            issues.Warning(TilemapIssueCodes.ParticleRangeInverted,
                $"ParticleEmitter2D on '{name}' has speedMin ({e.SpeedMin}) greater than speedMax ({e.SpeedMax}).", $"{path}.speedMin",
                "Swap the two values so speedMin <= speedMax.");

        if (e.EmissionRate <= 0 && e.Burst <= 0)
            issues.Warning(TilemapIssueCodes.ParticleEmitsNothing,
                $"ParticleEmitter2D on '{name}' has emissionRate 0 and burst 0, so it never emits on its own.", $"{path}.emissionRate",
                "Set \"emissionRate\" (particles per second) or \"burst\" above 0, or emit from code with Emit(count).");

        if (e.Burst > e.MaxParticles && e.MaxParticles >= 1)
            issues.Warning(TilemapIssueCodes.ParticleBurstExceedsPool,
                $"ParticleEmitter2D on '{name}' bursts {e.Burst} particles but maxParticles is {e.MaxParticles}; {e.Burst - e.MaxParticles} are dropped.",
                $"{path}.burst", $"Raise \"maxParticles\" to at least {e.Burst} or lower \"burst\".");
        else if (e.MaxParticles >= 1 && e.EmissionRate > 0)
        {
            double steady = (double)e.EmissionRate * Math.Max(e.LifetimeMin, e.LifetimeMax) + e.Burst;
            if (steady > e.MaxParticles * 1.05 && steady - e.MaxParticles >= 2)
                issues.Warning(TilemapIssueCodes.ParticlePoolTooSmall,
                    $"ParticleEmitter2D on '{name}' needs about {Math.Ceiling(steady)} live particles (emissionRate × lifetimeMax + burst) but maxParticles is {e.MaxParticles}; emission will pause while the pool is full.",
                    $"{path}.maxParticles", $"Raise \"maxParticles\" to about {Math.Min(ParticleEmitter2D.MaxPoolSize, Math.Ceiling(steady))}, or lower emissionRate/lifetimeMax.");
        }

        if (assets is null || e.Texture.IsEmpty || e.Frame < 0) return;
        var entry = assets.Get(e.Texture.Id);
        if (entry is null || entry.Type != AssetType.Texture) return; // TS1301/TS1302 from the project validator
        if (!entry.Meta.IsSpriteSheet)
        {
            issues.Warning(TilemapIssueCodes.ParticleTextureNotSpriteSheet,
                $"ParticleEmitter2D on '{name}' sets frame {e.Frame} but texture '{entry.RelativePath}' is not sliced, so the whole texture is drawn.",
                $"{path}.frame", $"Set \"frame\": -1, or add \"slice\" to '{entry.RelativePath}.meta'.");
            return;
        }
        if (Tilemap2DValidation.TryFrameCount(entry, imageSize, issues, $"{path}.texture", out var frames) && e.Frame >= frames)
            issues.Error(TilemapIssueCodes.ParticleFrameOutOfRange,
                $"ParticleEmitter2D on '{name}' uses frame {e.Frame} but '{entry.RelativePath}' has only {frames} frame(s) (0..{frames - 1}).",
                $"{path}.frame", "Use a frame index smaller than the frame count, or -1 for the whole texture.");
    }
}
