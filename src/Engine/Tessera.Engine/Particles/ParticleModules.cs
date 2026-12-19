using System.Numerics;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Rendering2D;

namespace Tessera.Particles;

public enum ParticleSpace { World, Local }
public enum ParticleScaling { WithObject, ShapeOnly, Ignore }
public enum StartColorMode { OneColor, TwoColors, Gradient }

public sealed class MainModule() : EffectModule("main", "Main", "How long the effect runs and what every new particle starts with.", always: true)
{
    [EffectSetting("Duration", "Seconds one round of the effect takes.", Min = 0.05, Max = 600)] public float Duration { get; set; } = 5;
    [EffectSetting("Loop", "Start again when the round is over.")] public bool Loop { get; set; } = true;
    [EffectSetting("Already running", "Start as if the effect had been running for one round, so rain or fog is there at once.", ShowWhen = "Loop=True")] public bool Prewarm { get; set; }
    [EffectSetting("Start delay", "Seconds to wait before the first particle.", Min = 0, Max = 600)] public ParticleValue StartDelay { get; set; } = 0;
    [EffectSetting("Lifetime", "Seconds a particle lives.", Min = 0.01, Max = 600)] public ParticleValue Lifetime { get; set; } = 2;
    [EffectSetting("Speed", "How fast a particle starts, in units per second.", Min = -1000, Max = 1000)] public ParticleValue Speed { get; set; } = 2;
    [EffectSetting("Size", "How big a particle starts, in units.", Min = 0, Max = 1000)] public ParticleValue Size { get; set; } = 0.3f;
    [EffectSetting("Rotation", "Starting angle in degrees.", Min = -3600, Max = 3600)] public ParticleValue Rotation { get; set; } = 0;
    [EffectSetting("Start color", "One color, a random mix of two, or a random color from a gradient.")] public StartColorMode ColorMode { get; set; }
    [EffectSetting("Color", "The color a particle starts with.", ShowWhen = "!ColorMode=Gradient")] public Color Color { get; set; } = Color.White;
    [EffectSetting("Second color", "Every particle gets a random mix of both colors.", ShowWhen = "ColorMode=TwoColors")] public Color Color2 { get; set; } = Color.White;
    [EffectSetting("Colors", "Every particle gets a random color from here.", ShowWhen = "ColorMode=Gradient")] public ParticleGradient Colors { get; set; } = ParticleGradient.Of("#FFFFFF", "#FFFFFF");
    [EffectSetting("Gravity", "0 floats, 1 falls like a stone, below 0 rises. It doesn't depend on the gravity of the game.", Min = -100, Max = 100)] public ParticleValue Gravity { get; set; } = 0;
    [EffectSetting("Space", "World: particles stay behind when the object moves. Local: they move and turn with it.")] public ParticleSpace Space { get; set; }
    [EffectSetting("Scaling", "What happens when the object is resized: everything grows, only the area where particles appear, or nothing.")] public ParticleScaling Scaling { get; set; }
    [EffectSetting("Most particles", "No more than this many at the same time. New ones wait for room.", Min = 1, Max = ParticleEffect.MaxParticles)] public int MaxParticles { get; set; } = 500;
    [EffectSetting("Random seed", "0 looks different every time. Any other number always looks the same.", Min = 0, Max = 9999999)] public int Seed { get; set; }
}

public sealed class ParticleBurst : EffectPart
{
    [EffectSetting("At second", "When in the round it happens.", Min = 0, Max = 600)] public float Time { get; set; }
    [EffectSetting("Particles", "How many appear at once.", Min = 0, Max = 10000)] public ParticleValue Count { get; set; } = 20;
    [EffectSetting("Repeat", "How many times it happens in one round.", Min = 1, Max = 1000)] public int Repeat { get; set; } = 1;
    [EffectSetting("Every", "Seconds between the repeats.", Min = 0.01, Max = 600, ShowWhen = "!Repeat=1")] public float Interval { get; set; } = 0.1f;
    [EffectSetting("Chance", "1 = always happens, 0.5 = half of the time.", Min = 0, Max = 1)] public float Chance { get; set; } = 1;
}

public sealed class EmissionModule() : EffectModule("emission", "Emission", "How many particles appear, and when.")
{
    [EffectSetting("Per second", "Particles per second. A curve changes it over the round.", Min = 0, Max = 10000)] public ParticleValue Rate { get; set; } = 20;
    [EffectSetting("Per unit moved", "Particles for every unit the object moves, for trails and footstep dust.", Min = 0, Max = 1000)] public ParticleValue RateOverDistance { get; set; } = 0;
    [EffectSetting("Bursts", "Many particles at one moment.")] public List<ParticleBurst> Bursts { get; } = new();
}

public enum EmitterShape { Point, Circle, CircleEdge, Rectangle, RectangleEdge, Ellipse, EllipseEdge, Line, Cone, Donut }

public sealed class ShapeModule() : EffectModule("shape", "Shape", "Where particles appear and which way they fly.")
{
    [EffectSetting("Shape", "Point and round shapes send particles outwards; the others send them up. Turn the shape to change that.")] public EmitterShape Kind { get; set; } = EmitterShape.Cone;
    [EffectSetting("Radius", "Size of the round area in units.", Min = 0, Max = 1000, ShowWhen = "Kind=Circle,CircleEdge,Cone,Donut")] public float Radius { get; set; } = 0.5f;
    [EffectSetting("Ring width", "How thick the ring is.", Min = 0, Max = 1000, ShowWhen = "Kind=Donut")] public float RingWidth { get; set; } = 0.2f;
    [EffectSetting("Size", "Width and height of the area.", ShowWhen = "Kind=Rectangle,RectangleEdge,Ellipse,EllipseEdge")] public Vector2 Size { get; set; } = new(2, 1);
    [EffectSetting("Length", "Length of the line.", Min = 0, Max = 1000, ShowWhen = "Kind=Line")] public float Length { get; set; } = 2;
    [EffectSetting("Angle", "How far the cone opens, in degrees. 0 is a straight beam.", Min = 0, Max = 360, ShowWhen = "Kind=Cone")] public float Angle { get; set; } = 40;
    [EffectSetting("Arc", "Which part of the circle is used, in degrees. 360 is all of it.", Min = 0, Max = 360, ShowWhen = "Kind=Point,Circle,CircleEdge,Ellipse,EllipseEdge,Donut")] public float Arc { get; set; } = 360;
    [EffectSetting("Offset", "Moves the area away from the object.")] public Vector2 Position { get; set; }
    [EffectSetting("Turn", "Turns the area and the flight direction, in degrees.", Min = -3600, Max = 3600)] public float Rotation { get; set; }
    [EffectSetting("Mixed directions", "0 keeps the direction, 1 sends every particle a random way.", Min = 0, Max = 1)] public float RandomDirection { get; set; }
    [EffectSetting("Scatter", "Moves every particle a random bit, up to this many units.", Min = 0, Max = 1000)] public float RandomPosition { get; set; }
}

public sealed class VelocityModule() : EffectModule("velocity", "Velocity over lifetime", "Extra movement on top of the start speed.")
{
    [EffectSetting("Sideways", "Units per second to the right.", Min = -1000, Max = 1000)] public ParticleValue X { get; set; } = 0;
    [EffectSetting("Upwards", "Units per second up.", Min = -1000, Max = 1000)] public ParticleValue Y { get; set; } = 0;
    [EffectSetting("Outwards", "Units per second away from the middle. Below 0 pulls in.", Min = -1000, Max = 1000)] public ParticleValue Radial { get; set; } = 0;
    [EffectSetting("Orbit", "Degrees per second around the middle.", Min = -7200, Max = 7200)] public ParticleValue Orbital { get; set; } = 0;
    [EffectSetting("Speed factor", "1 keeps the speed, 0 stops, 2 doubles it. Use a curve to slow down or speed up.", Min = -100, Max = 100)] public ParticleValue SpeedFactor { get; set; } = 1;
}

public sealed class ForceModule() : EffectModule("force", "Forces", "Pushes particles the whole time: wind, magnets, turbulence and air resistance.")
{
    [EffectSetting("Wind sideways", "Pushes right, or left when below 0.", Min = -1000, Max = 1000)] public ParticleValue X { get; set; } = 0;
    [EffectSetting("Wind upwards", "Pushes up, or down when below 0.", Min = -1000, Max = 1000)] public ParticleValue Y { get; set; } = 0;
    [EffectSetting("Magnet strength", "Pulls to the magnet. Below 0 pushes away from it.", Min = -1000, Max = 1000)] public float Magnet { get; set; }
    [EffectSetting("Magnet position", "Where the magnet is, seen from the object.", ShowWhen = "!Magnet=0")] public Vector2 MagnetPosition { get; set; }
    [EffectSetting("Magnet reach", "How far the magnet works, in units. 0 is everywhere.", Min = 0, Max = 10000, ShowWhen = "!Magnet=0")] public float MagnetRadius { get; set; }
    [EffectSetting("Turbulence", "Swirls particles around like smoke in the air.", Min = 0, Max = 1000)] public ParticleValue Noise { get; set; } = 0;
    [EffectSetting("Swirl size", "Size of the swirls in units.", Min = 0.01, Max = 1000)] public float NoiseSize { get; set; } = 1.5f;
    [EffectSetting("Swirl speed", "How fast the swirls change.", Min = 0, Max = 100)] public float NoiseSpeed { get; set; } = 0.5f;
    [EffectSetting("Air resistance", "Slows particles down. 0 is none.", Min = 0, Max = 100)] public ParticleValue Drag { get; set; } = 0;
}

public sealed class ColorModule() : EffectModule("color", "Color over lifetime", "Changes color and opacity while a particle lives. It is mixed with the start color.")
{
    [EffectSetting("Colors", "From birth (left) to the end (right).")] public ParticleGradient Colors { get; set; } = ParticleGradient.FadeOut;
    [EffectSetting("Color by speed", "Also color particles by how fast they move.")] public bool BySpeed { get; set; }
    [EffectSetting("Speed colors", "Slow (left) to fast (right).", ShowWhen = "BySpeed=True")] public ParticleGradient SpeedColors { get; set; } = ParticleGradient.Of("#4488FF", "#FFFFFF");
    [EffectSetting("Slow is", "Speed of the left end.", Min = 0, Max = 1000, ShowWhen = "BySpeed=True")] public float SpeedMin { get; set; }
    [EffectSetting("Fast is", "Speed of the right end.", Min = 0, Max = 1000, ShowWhen = "BySpeed=True")] public float SpeedMax { get; set; } = 5;
}

public sealed class SizeModule() : EffectModule("size", "Size over lifetime", "Lets particles grow or shrink. 1 is the start size.")
{
    [EffectSetting("Size", "Multiplies the start size.", Min = 0, Max = 100)] public ParticleValue Size { get; set; } = ParticleCurve.Line(1, 0);
    [EffectSetting("Separate height", "Use another value for the height.")] public bool Separate { get; set; }
    [EffectSetting("Height", "Multiplies the start height.", Min = 0, Max = 100, ShowWhen = "Separate=True")] public ParticleValue SizeY { get; set; } = 1;
}

public sealed class RotationModule() : EffectModule("rotation", "Rotation over lifetime", "Lets particles spin.")
{
    [EffectSetting("Spin", "Degrees per second. Below 0 turns clockwise.", Min = -7200, Max = 7200)] public ParticleValue Spin { get; set; } = (-90, 90);
}

public enum CollideWith { SceneObjects, Ground }

public sealed class CollisionModule() : EffectModule("collision", "Collision", "Lets particles hit things.")
{
    [EffectSetting("Hits", "Scene objects: everything with a collision shape. Ground: a flat floor, also without any objects.")] public CollideWith With { get; set; }
    [EffectSetting("Ground height", "How high the floor is, seen from the object.", Min = -10000, Max = 10000, ShowWhen = "With=Ground")] public float GroundHeight { get; set; } = -1;
    [EffectSetting("Collision layers", "Which physics layers count. -1 is all; otherwise add up 1 for layer 0, 2 for layer 1, 4 for layer 2 and so on.", ShowWhen = "With=SceneObjects")] public int Layers { get; set; } = -1;
    [EffectSetting("Bounce", "0 stops, 1 bounces back with full speed.", Min = 0, Max = 2)] public float Bounce { get; set; } = 0.4f;
    [EffectSetting("Friction", "How much a surface slows sliding particles.", Min = 0, Max = 1)] public float Friction { get; set; } = 0.2f;
    [EffectSetting("Particle radius", "How big particles are for hitting, as a part of their size.", Min = 0, Max = 1)] public float Radius { get; set; } = 0.25f;
    [EffectSetting("Life lost", "Part of the lifetime a hit costs.", Min = 0, Max = 1)] public float LifeLost { get; set; }
    [EffectSetting("Disappear on hit", "The particle ends when it hits something.")] public bool Kill { get; set; }
    [EffectSetting("Send message", "Broadcast this message when particles hit something (at most once per frame). Blocks can use \"when I receive\". Empty sends nothing.")] public string Message { get; set; } = "";
}

public enum SubEffectWhen { Together, Birth, Death, Hit }

public sealed class SubEffect : EffectPart
{
    [EffectSetting("When", "Together: runs next to this effect. Birth, Death and Hit: starts where a particle appears, ends or hits something.")] public SubEffectWhen When { get; set; } = SubEffectWhen.Death;
    [EffectSetting("Effect", "Which effect to add.", AssetType = AssetType.ParticleEffect)] public AssetRef Effect { get; set; }
    [EffectSetting("Behind", "Draws the added effect behind this one instead of in front.")] public bool Behind { get; set; }
    [EffectSetting("Particles", "How many particles every time.", Min = 0, Max = 1000, ShowWhen = "!When=Together")] public ParticleValue Count { get; set; } = 5;
    [EffectSetting("Chance", "1 = every time, 0.1 = one out of ten.", Min = 0, Max = 1, ShowWhen = "!When=Together")] public float Chance { get; set; } = 1;
    [EffectSetting("Keep speed", "How much of the particle's movement the new ones get.", Min = -1, Max = 1, ShowWhen = "!When=Together")] public float InheritVelocity { get; set; }
    [EffectSetting("Keep color", "New particles are tinted with the color of the old one.", ShowWhen = "!When=Together")] public bool InheritColor { get; set; }
}

public sealed class SubEffectsModule() : EffectModule("subEffects", "More effects", "Adds other effects: next to this one, or where particles appear, end or hit something.")
{
    [EffectSetting("Effects", "Effects that belong to this one.")] public List<SubEffect> Effects { get; } = new();
}

public enum FrameMode { One, Random, OverLifetime, Speed }
public enum ParticleSort { NewestInFront, OldestInFront }

public sealed class LookModule() : EffectModule("look", "Look", "The picture of a particle and how it is drawn.", always: true)
{
    [EffectSetting("Picture", "A built-in picture. Not used when you pick your own image.")] public ParticleShape Shape { get; set; } = ParticleShape.SoftCircle;
    [EffectSetting("Own image", "An image from your assets.", AssetType = AssetType.Texture)] public AssetRef Texture { get; set; }
    [EffectSetting("Animation", "For sprite sheets: one frame, a random frame, or play the frames over the lifetime or at a fixed speed.")] public FrameMode Frames { get; set; }
    [EffectSetting("First frame", "Number of the first frame in the sprite sheet, from 0.", Min = 0, Max = 65535)] public int FirstFrame { get; set; }
    [EffectSetting("Frame count", "How many frames are used.", Min = 1, Max = 65535, ShowWhen = "!Frames=One")] public int FrameCount { get; set; } = 1;
    [EffectSetting("Frames per second", "Speed of the animation.", Min = 0, Max = 240, ShowWhen = "Frames=Speed")] public float FramesPerSecond { get; set; } = 12;
    [EffectSetting("Mixing", "Alpha: normal. Additive: adds light, for fire and magic. Multiply: darkens what is behind.")] public SpriteBlend Blend { get; set; }
    [EffectSetting("Tint", "Colors the whole effect.")] public Color Tint { get; set; } = Color.White;
    [EffectSetting("Opacity", "0 is invisible, 1 is solid.", Min = 0, Max = 1)] public float Opacity { get; set; } = 1;
    [EffectSetting("Width", "Makes every particle wider (above 1) or narrower.", Min = 0.01, Max = 100)] public float Aspect { get; set; } = 1;
    [EffectSetting("Point forward", "Turns the picture's right side to where the particle flies.")] public bool Align { get; set; }
    [EffectSetting("Stretch", "Makes fast particles longer.", Min = 0, Max = 100, ShowWhen = "Align=True")] public float Stretch { get; set; }
    [EffectSetting("Order", "Which particles are drawn on top.")] public ParticleSort Sort { get; set; }
}

public sealed class TrailModule() : EffectModule("trail", "Trails", "Every particle draws a ribbon behind it.")
{
    [EffectSetting("Trail time", "Seconds the ribbon reaches back.", Min = 0.02, Max = 10)] public float Time { get; set; } = 0.4f;
    [EffectSetting("Width", "Width in units, from the particle (left) to the end (right).", Min = 0, Max = 100)] public ParticleValue Width { get; set; } = ParticleCurve.Line(0.15f, 0);
    [EffectSetting("Colors", "From the particle (left) to the end (right).")] public ParticleGradient Colors { get; set; } = ParticleGradient.Of("#FFFFFF", "#FFFFFF00");
    [EffectSetting("Use particle color", "Tints the ribbon with the color of its particle.")] public bool ParticleColor { get; set; } = true;
    [EffectSetting("Own image", "An image stretched along every part of the ribbon.", AssetType = AssetType.Texture)] public AssetRef Texture { get; set; }
    [EffectSetting("Hide particles", "Draw only the ribbons.")] public bool HideParticles { get; set; }
}
