using System.Numerics;
using Tessera.EntityComponentSystem;
using Tessera.SceneManagement;

namespace Tessera.Engine.Tests;

/// <summary>The search for near objects gives exactly what looking at every object gives, whatever happens in the scene.</summary>
public class NearbySearchTests
{
    private static GameObject? PlainNearest(Scene s, string tag, Vector3 at, float reach, GameObject? except)
    {
        GameObject? best = null;
        foreach (var o in s.FindByTag(tag))
        {
            if (o == except) continue;
            float d = Vector3.Distance(s.GetWorldMatrix(o).Translation, at);
            if (d <= reach && s.IsActiveInHierarchy(o)) (best, reach) = (o, d);
        }
        return best;
    }

    private static List<GameObject> PlainWithin(Scene s, string tag, Vector3 at, float reach, GameObject? except) =>
        s.FindByTag(tag).Where(o => o != except && Vector3.Distance(s.GetWorldMatrix(o).Translation, at) <= reach && s.IsActiveInHierarchy(o)).ToList();

    private static void Same(Scene s, string tag, Vector3 at, float reach, GameObject? except = null)
    {
        Assert.Same(PlainNearest(s, tag, at, reach, except), s.Nearby.Nearest(tag, at, reach, except));
        var found = new List<GameObject>();
        s.Nearby.Within(tag, at, reach, except, found);
        Assert.Equal(PlainWithin(s, tag, at, reach, except), found);
    }

    private static GameObject Put(Scene s, string tag, Vector3 at, string? parent = null)
    {
        var o = new GameObject("Thing") { Tag = tag };
        o.AddComponent(new Transform { Position = at });
        s.Add(o, parent);
        return o;
    }

    [Theory]
    [InlineData(0, 10, false)]
    [InlineData(1, 10, false)]
    [InlineData(31, 10, false)]
    [InlineData(200, 5, false)]      // dense
    [InlineData(200, 0, false)]      // all in one spot
    [InlineData(400, 20000, false)]  // hardly anything anywhere
    [InlineData(300, 40, true)]
    public void AnyScene_GivesWhatLookingAtEverythingGives(int count, float size, bool deep)
    {
        var random = new Random(count + (int)size);
        var s = new Scene();
        Vector3 Place() => new((random.NextSingle() - 0.5f) * size, deep ? random.NextSingle() * 3 : (random.NextSingle() - 0.5f) * size,
            deep ? (random.NextSingle() - 0.5f) * size : 0);
        for (int i = 0; i < count; i++) Put(s, "Crowd", Place());
        for (int i = 0; i < 300; i++)
            Same(s, "crowd", Place() * 1.5f, random.Next(5) switch { 0 => 0, 1 => 1e9f, 2 => size, _ => random.NextSingle() * size * 0.2f },
                count > 0 && random.Next(2) == 0 ? s.Objects[random.Next(count)] : null);
        Assert.Equal(count >= NearbySearch.SmallGroup ? 1 : 0, s.Nearby.Grids);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void WhileEverythingChanges_ItStaysRight(int seed)
    {
        var random = new Random(seed);
        var s = new Scene();
        Vector3 Place() => new(random.NextSingle() * 60 - 30, random.NextSingle() * 60 - 30, random.Next(4) == 0 ? random.NextSingle() * 5 : 0);
        string Tag() => random.Next(3) switch { 0 => "A", 1 => "B", _ => "" };
        for (int i = 0; i < 150; i++) Put(s, Tag(), Place());
        for (int i = 0; i < 40; i++) Put(s, Tag(), Place() * 0.1f, s.Objects[random.Next(s.Objects.Count)].Id);
        GameObject Any() => s.Objects[random.Next(s.Objects.Count)];

        for (int i = 0; i < 4000; i++)
        {
            var o = Any();
            // Order, tags and parents change rarely, so that the grids live long enough to be put to the test.
            switch (random.Next(200))
            {
                case 0: o.Tag = Tag(); break;
                case 1: s.MoveInOrder(o.Id, random.Next(s.Objects.Count)); break;
                case 2: var under = Any(); if (!s.IsSelfOrAncestor(o.Id, under.Id)) s.SetParent(o.Id, random.Next(2) == 0 ? null : under.Id); break;
                case 3: var first = new GameObject("First") { Tag = "A" }; s.Add(first, null, 0); Same(s, "A", default, 9); first.AddComponent(new Transform { Position = Place() }); break;
                case 4: o.Transform!.Position = new(float.NaN, 0, 0); break;
                case < 20: if (s.Objects.Count > 120) s.Remove(o.Id); break;
                case < 45: Put(s, Tag(), Place(), random.Next(4) == 0 ? o.Id : null); break;
                case < 55: o.Active = !o.Active; break;
                case < 65: o.Transform!.Rotation = new(0, 0, random.Next(360)); break;
                case < 70: o.Transform!.Scale = new(random.NextSingle() + 0.5f); break;
                default: o.Transform!.Position = random.Next(10) == 0 ? Place() : o.Transform.Position + Place() * 0.03f; break;
            }
            if (random.Next(3) == 0) continue; // sometimes several changes before the next question
            Same(s, random.Next(2) == 0 ? "A" : "B", Place(), random.NextSingle() * 25, random.Next(2) == 0 ? o : null);
        }
    }

    [Fact]
    public void AtTheSameDistance_TheLastOneInTheSceneCounts()
    {
        var s = new Scene();
        for (int i = 0; i < 80; i++) Put(s, "E", new(i % 2 == 0 ? 3 : -3, 0, 0));
        for (int i = 0; i < 10; i++) Assert.Same(s.Objects[79], s.Nearby.Nearest("E", default, 10, null));
        s.Objects[79].Active = false;
        Assert.Same(s.Objects[78], s.Nearby.Nearest("E", default, 10, null));
        Assert.Null(s.Nearby.Nearest("E", default, 2.99f, null));
        Assert.Same(s.Objects[78], s.Nearby.Nearest("E", default, 3, null));
    }

    [Fact]
    public void ACrowdThatStartsInOneSpotAndSpreadsOut_StaysQuickToSearch()
    {
        var random = new Random(7);
        var s = new Scene();
        for (int i = 0; i < 300; i++) Put(s, "E", default);
        var speed = s.Objects.Select(_ => new Vector3(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, 0)).ToArray();
        for (int frame = 0; frame < 120; frame++)
        {
            for (int i = 0; i < 300; i++) s.Objects[i].Transform!.Position += speed[i];
            var o = s.Objects[random.Next(300)];
            Same(s, "E", o.Transform!.Position, 1000, o);
        }
    }

    [Fact]
    public void ThingsThatComeAndGo_LeaveNothingBehind()
    {
        var s = new Scene();
        var folder = Put(s, "", default);
        for (int i = 0; i < 50; i++) Put(s, "Shot", new(i, 0, 0), folder.Id);
        for (int i = 0; i < 10; i++) s.Nearby.Nearest("Shot", default, 100, null);
        Assert.Equal(1, s.Nearby.Grids);
        int held = s.Nearby.Held;
        for (int i = 0; i < 3000; i++)
        {
            var shot = Put(s, "Shot", new(i % 50, 3, 0), i % 2 == 0 ? folder.Id : null);
            shot.Transform!.Position += Vector3.UnitX;
            if (i % 10 == 0) Same(s, "Shot", new(i % 40, 2, 0), 5);
            s.Remove(shot.Id);
        }
        s.Nearby.Nearest("Shot", default, 100, null);
        Assert.Equal(held, s.Nearby.Held);

        // Nobody asks any more, but shots are still fired.
        for (int i = 0; i < 20000; i++)
        {
            var shot = Put(s, "Shot", default);
            shot.Transform!.Position = Vector3.UnitX;
            s.Remove(shot.Id);
        }
        Assert.InRange(s.Nearby.Held, 0, 3000);
        while (s.Objects.Count > 0) s.Remove(s.Objects[0].Id);
        s.Nearby.Nearest("Shot", default, 100, null);
        s.Nearby.Forget();
        Assert.Equal(0, s.Nearby.Held);
    }
}
