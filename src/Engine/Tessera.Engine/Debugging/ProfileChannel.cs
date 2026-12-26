using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tessera.EntityComponentSystem;
using Tessera.Particles;
using Tessera.Physics2D;
using Tessera.Physics3D;
using Tessera.SceneManagement;
using Tessera.VisualScripting;

namespace Tessera.Debugging;

/// <summary>What is in the scene at the moment of a report. Bodies that touch the most come first.</summary>
public sealed record ProfileCounts(int Objects, int Scripts, int Particles, int Bodies, int Contacts, int Sprites, int DrawCalls, double MemoryMb,
    IReadOnlyList<(string Id, string Name, int Touches)> Touching);

/// <summary>
/// The text protocol for <see cref="FrameProfiler"/> between the editor and a game it started. The editor sends
/// <c>profile on</c> and <c>profile off</c>; the game sends <c>[profile] {json}</c> twice a second while it is on.
/// </summary>
public sealed class ProfileChannel(FrameProfiler profiler, Func<Scene?> scene, Func<(int Sprites, int DrawCalls)> drawn, Action<string> send)
{
    /// <summary>Start of every line the game sends.</summary>
    public const string Prefix = "[profile] ";
    public const double ReportInterval = 0.5;
    private long _last;

    public static string Command(bool on) => on ? "profile on" : "profile off";

    /// <summary>Handles one command line. Returns false when it is not one for the profiler.</summary>
    public bool Handle(string line)
    {
        if (line == Command(true)) { profiler.Enabled = true; _last = Stopwatch.GetTimestamp(); }
        else if (line == Command(false)) profiler.Enabled = false;
        else return false;
        return true;
    }

    /// <summary>Call at the start of every frame. The time a report takes is not part of a frame.</summary>
    public void NextFrame()
    {
        if (!profiler.Enabled) return;
        profiler.NextFrame();
        if (Stopwatch.GetElapsedTime(_last).TotalSeconds < ReportInterval || scene() is not { } now || profiler.Take() is not { } report) return;
        _last = Stopwatch.GetTimestamp();
        var (sprites, drawCalls) = drawn();
        send(Prefix + Write(report, Count(now, sprites, drawCalls)));
        profiler.NextFrame(); // nothing ran since the last call, so this only starts the frame again
    }

    public static ProfileCounts Count(Scene scene, int sprites = 0, int drawCalls = 0)
    {
        int scripts = 0, particles = 0, bodies = 0;
        foreach (var o in scene.Objects)
            foreach (var c in o.Components)
                switch (c)
                {
                    case VisualScript: scripts++; break;
                    case ParticleSystem2D p: particles += p.AliveCount; break;
                    case ParticleEmitter2D p: particles += p.AliveCount; break;
                    case Rigidbody2D or Rigidbody3D: bodies++; break;
                }
        var touching = new List<(string, string, int)>();
        int contacts = 0;
        if (scene.Services?.Physics2D is PhysicsWorld2D world)
        {
            contacts = world.ContactCount;
            List(world.Touches());
        }
        else if (scene.Services?.Physics3D is { } world3D)
        {
            contacts = world3D.ContactCount;
            if (world3D is RigidWorld3D rigid) List(rigid.Touches());
        }
        return new ProfileCounts(scene.Objects.Count, scripts, particles, bodies, contacts, sprites, drawCalls, GC.GetTotalMemory(false) / (1024.0 * 1024.0), touching);

        void List(IEnumerable<KeyValuePair<GameObject, int>> touches) => touching.AddRange(touches.OrderByDescending(t => t.Value).ThenBy(t => t.Key.Id, StringComparer.Ordinal)
            .Take(10).Select(t => (t.Key.Id, t.Key.Name, t.Value)));
    }

    private static string Write(ProfileReport r, ProfileCounts c)
    {
        static JsonNode N(double v) => Math.Round(v, 4);
        return new JsonObject
        {
            ["frames"] = r.Frames, ["frame"] = N(r.FrameMs), ["scripts"] = N(r.Scripts), ["physics"] = N(r.Physics), ["effects"] = N(r.Effects),
            ["drawing"] = N(r.Drawing), ["other"] = N(r.Other), ["steps"] = N(r.PhysicsSteps), ["max"] = N(r.MaxWorkMs), ["maxItem"] = r.MaxItem, ["maxItemMs"] = N(r.MaxItemMs),
            ["items"] = new JsonArray(r.Items.Select(i => (JsonNode)new JsonArray(i.Kind.ToString(), i.Id, i.Name, N(i.Ms), N(i.MaxMs), i.Objects, i.TopObject)).ToArray()),
            ["counts"] = new JsonArray(c.Objects, c.Scripts, c.Particles, c.Bodies, c.Contacts, c.Sprites, c.DrawCalls, N(c.MemoryMb)),
            ["touching"] = new JsonArray(c.Touching.Select(t => (JsonNode)new JsonArray(t.Id, t.Name, t.Touches)).ToArray()),
        }.ToJsonString();
    }

    /// <summary>Reads what the game sent after <see cref="Prefix"/>, or null when it is not a report.</summary>
    public static (ProfileReport Report, ProfileCounts Counts)? Read(string json)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject o) return null;
            double D(string name) => o[name]!.GetValue<double>();
            var items = o["items"]!.AsArray().Select(i => new ProfileItem(Enum.Parse<ProfileKind>((string)i![0]!), (string)i[1]!, (string)i[2]!, (double)i[3]!, (double)i[4]!, (int)i[5]!, (string)i[6]!)).ToList();
            var c = o["counts"]!.AsArray();
            var touching = o["touching"]!.AsArray().Select(t => ((string)t![0]!, (string)t[1]!, (int)t[2]!)).ToList();
            return (new ProfileReport((int)o["frames"]!, D("frame"), D("scripts"), D("physics"), D("effects"), D("drawing"), D("other"), D("steps"), D("max"), (string?)o["maxItem"], D("maxItemMs"), items),
                new ProfileCounts((int)c[0]!, (int)c[1]!, (int)c[2]!, (int)c[3]!, (int)c[4]!, (int)c[5]!, (int)c[6]!, (double)c[7]!, touching));
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or ArgumentException or NullReferenceException) { return null; }
    }
}
