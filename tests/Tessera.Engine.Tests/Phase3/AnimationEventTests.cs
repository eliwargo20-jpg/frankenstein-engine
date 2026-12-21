using Tessera.Animation;
using Tessera.EntityComponentSystem;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Engine.Tests;

/// <summary>Events on animation frames, finding clips by name, and the blocks that use them.</summary>
public class AnimationEventTests
{
    private static AnimationClip Walk(bool loop = true) =>
        new() { Id = "hero-walk", Name = "Hero Walk", Texture = "tex", Frames = [3, 4, 5, 6], Fps = 10, Loop = loop, Events = [new(1, "left"), new(3, "right")] };

    private static (SpriteAnimator Animator, List<string> Heard) Play(AnimationClip clip)
    {
        var o = new GameObject("Hero");
        o.AddComponent(new SpriteRenderer());
        var animator = o.AddComponent(new SpriteAnimator { Library = new AnimationLibrary([clip]) });
        var heard = new List<string>();
        animator.EventReached += (_, name) => heard.Add(name);
        animator.Finished += _ => heard.Add("over");
        animator.Play(clip.Id);
        return (animator, heard);
    }

    [Fact]
    public void Events_AreRaisedOncePerRound_AlsoWhenFramesAreSkipped()
    {
        var (animator, heard) = Play(Walk());
        for (int i = 0; i < 8; i++) animator.Advance(0.1f);
        Assert.Equal(["left", "right", "left", "right"], heard);
        Assert.Equal(2, animator.Rounds);
        heard.Clear();
        animator.Advance(0.35f); // shows step 3, having passed step 1
        Assert.Equal(["left", "right"], heard);
        heard.Clear();
        animator.Advance(100);
        Assert.Equal(2, heard.Count); // not 250 rounds of them
    }

    [Fact]
    public void AnEventOnTheFirstFrame_IsRaised_AndTheLastOneComesBeforeTheEnd()
    {
        var clip = Walk(loop: false);
        clip.Events = [new(0, "first"), new(3, "last")];
        var (animator, heard) = Play(clip);
        Assert.Empty(heard);
        animator.Advance(0.01f);
        Assert.Equal(["first"], heard);
        animator.Advance(5);
        animator.Advance(5);
        Assert.Equal(["first", "last", "over"], heard);
        animator.Play(clip.Id, restart: true);
        animator.Advance(0.01f);
        Assert.Equal("first", heard[^1]);
    }

    [Fact]
    public void AHandlerThatStartsTheClipAgain_StopsTheOldEvents()
    {
        var (animator, heard) = Play(Walk(loop: false));
        int restarts = 0;
        animator.EventReached += (a, name) => { if (name == "left" && restarts++ == 0) a.Play("hero-walk", restart: true); };
        animator.Advance(1);
        Assert.Equal(["left"], heard);
        Assert.Equal(0, animator.CurrentStep);
        Assert.True(animator.IsPlaying);
    }

    [Fact]
    public void AClipIsFoundByName_AndGoesOnWhenPlayedAgain()
    {
        var (animator, _) = Play(Walk());
        animator.Play(null);
        animator.Play("HERO walk");
        Assert.Equal("hero-walk", animator.CurrentClipId);
        animator.Advance(0.25f);
        animator.Play("hero walk");
        Assert.Equal(2, animator.CurrentStep);
    }

    [Fact]
    public void Events_AndNotes_SurviveSaving()
    {
        var issues = new IssueList();
        var clip = AnimationClip.Deserialize("""
            { "formatVersion": 1, "id": "a", "texture": "t", "frames": [0, 1], "_author": { "who": "me" }, "events": [{ "frame": 1, "name": " hit " }, { "frame": 0, "name": "go" }] }
            """, issues)!;
        Assertions.NoErrors(issues.Items);
        Assert.Contains(new AnimationEvent(1, "hit"), clip.Events);
        var again = AnimationClip.Deserialize(clip.Serialize(), issues)!;
        Assert.Equal([new(0, "go"), new(1, "hit")], again.Events);
        Assert.Contains("\"who\": \"me\"", again.Clone("b").Serialize());
        Assert.DoesNotContain("events", new AnimationClip { Texture = "t", Frames = [0] }.Serialize());
    }

    [Theory]
    [InlineData("""{ "frame": 2, "name": "x" }""", AnimationIssueCodes.InvalidEvent)]
    [InlineData("""{ "frame": 0.5, "name": "x" }""", AnimationIssueCodes.InvalidEvent)]
    [InlineData("""{ "name": "x" }""", AnimationIssueCodes.InvalidEvent)]
    [InlineData("""{ "frame": 0, "name": " " }""", AnimationIssueCodes.InvalidEvent)]
    [InlineData("""{ "frame": 0 }""", IssueCodes.MissingField)]
    [InlineData("""{ "frame": 0, "name": "x", "sound": "y" }""", IssueCodes.UnknownField)]
    [InlineData("3", IssueCodes.WrongType)]
    public void BadEvents_AreReported(string item, string code)
    {
        var issues = new IssueList();
        Assert.Null(AnimationClip.Deserialize($$"""{ "formatVersion": 1, "id": "a", "texture": "t", "frames": [0, 1], "events": [{{item}}] }""", issues));
        Assert.Contains(issues.Items, i => i.Code == code);
    }

    // ------------------------------------------------------------------------------------------------ blocks

    private static (BlockHarness H, VisualScript Script, SpriteAnimator Animator) Run(string scripts, bool loop = true)
    {
        var h = new BlockHarness();
        h.Services.Register(new AnimationLibrary([Walk(loop), new AnimationClip { Id = "idle", Name = "Idle", Texture = "tex", Frames = [0], Fps = 10 }]));
        var (o, vs) = h.Spawn("Hero", $$"""
            { "formatVersion": 1, "id": "s", "name": "S", "variables": [{ "name": "n", "default": 0 }, { "name": "done", "default": 0 }], "scripts": [{{scripts}}] }
            """);
        o.AddComponent(new SpriteRenderer());
        return (h, vs, o.AddComponent(new SpriteAnimator()));
    }

    private const string PlayWalk = """{ "id": "a", "event": { "block": "events.whenGameStarts" }, "body": [{ "block": "animation.play", "inputs": { "clip": "Hero Walk" } }] }""";
    private const string Count = """[{ "block": "variables.change", "inputs": { "variable": "n", "amount": 1 } }]""";

    [Fact]
    public void WhenAnimationReaches_RunsForThatEventOnly()
    {
        var (h, vs, _) = Run($$"""{{PlayWalk}}, { "id": "b", "event": { "block": "animation.whenEvent", "inputs": { "event": "LEFT" } }, "body": {{Count}} }""");
        h.Frames(6 * 8 + 2); // two rounds of 0.4 s
        Assert.Equal(2, vs.GetVariable("n").AsNumber());
    }

    [Theory]
    [InlineData("", 1)]
    [InlineData("hero walk", 1)]
    [InlineData("hero-walk", 1)]
    [InlineData("idle", 0)]
    public void WhenAnimationIsOver_CanNameTheAnimation(string clip, int expected)
    {
        var (h, vs, _) = Run($$"""{{PlayWalk}}, { "id": "b", "event": { "block": "animation.whenFinished", "inputs": { "clip": "{{clip}}" } }, "body": {{Count}} }""", loop: false);
        h.Frames(60);
        Assert.Equal(expected, vs.GetVariable("n").AsNumber());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PlayUntilDone_WaitsForOneRound(bool loop)
    {
        var (h, vs, animator) = Run("""
            { "id": "a", "event": { "block": "events.whenGameStarts" }, "body": [
              { "block": "animation.playUntilDone", "inputs": { "clip": "hero-walk" } },
              { "block": "variables.set", "inputs": { "variable": "n", "value": { "block": "animation.frame" } } },
              { "block": "variables.set", "inputs": { "variable": "done", "value": 1 } } ] }
            """, loop);
        h.Frames(20);
        Assert.Equal(0, vs.GetVariable("done").AsNumber());
        h.Frames(8);
        Assert.Equal(1, vs.GetVariable("done").AsNumber());
        Assert.Equal(loop ? 1 : 4, vs.GetVariable("n").AsNumber());
        Assert.Equal(loop, animator.IsPlaying);
    }

    [Fact]
    public void PlayUntilDone_OfAMissingAnimation_DoesNotWaitForever()
    {
        var (h, vs, _) = Run("""
            { "id": "a", "event": { "block": "events.whenGameStarts" }, "body": [
              { "block": "animation.playUntilDone", "inputs": { "clip": "nothing" } }, { "block": "variables.set", "inputs": { "variable": "done", "value": 1 } } ] }
            """);
        h.Frames(3);
        Assert.Equal(1, vs.GetVariable("done").AsNumber());
    }
}
