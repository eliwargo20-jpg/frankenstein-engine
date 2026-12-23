using System.Diagnostics;
using System.Numerics;
using System.Text.Json.Nodes;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Particles;
using Tessera.Projects;
using Tessera.Rendering2D;
using Tessera.Runtime.SceneRuntime;
using Tessera.SceneManagement;
using Tessera.Serialization;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Engine.Tests.Phase6;

/// <summary>Controls of effects: named values that drive settings, layers and calculations, and that objects and blocks change.</summary>
[Collection(MeasuresTime.Name)]
public class EffectControlTests
{
    private static readonly EmitterPose Home = new(Matrix3x2.Identity);

    /// <summary>White squares of one unit that stand still for ten seconds.</summary>
    private static ParticleEffect Plain(Action<ParticleEffect>? set = null, int burst = 1)
    {
        var e = new ParticleEffect { Name = "Test" };
        e.Color.Enabled = false;
        (e.Shape.Kind, e.Look.Shape) = (EmitterShape.Point, ParticleShape.Square);
        (e.Main.Lifetime, e.Main.Speed, e.Main.Size, e.Main.Duration, e.Main.Loop, e.Emission.Rate) = (10, 0, 1, 10, false, 0);
        if (burst > 0) e.Emission.Bursts.Add(new ParticleBurst { Count = burst });
        set?.Invoke(e);
        return e;
    }

    private static EffectControl Control(string id, EffectValue value, float min = 0, float max = 10) => new() { Id = id, Name = char.ToUpperInvariant(id[0]) + id[1..], Value = value, Min = min, Max = max };
    private static EffectValues Values(string id, EffectValue v) => EffectValues.None.With(id, v);
    private static Color Red => new(1, 0, 0);

    private static ParticleEffect Reopen(ParticleEffect e)
    {
        var issues = new IssueList();
        var back = ParticleEffect.Deserialize(e.Serialize(), issues);
        Assert.Empty(issues.Items);
        return back!;
    }

    private static ParticleSimulation Play(ParticleProgram p, float seconds = 0.1f)
    {
        var s = new ParticleSimulation(p, 5);
        s.Play();
        for (int i = 0; i < (int)MathF.Round(seconds * 60); i++) s.Step(Home);
        return s;
    }

    private static List<SpriteDraw> Drawn(ParticleSimulation s)
    {
        var q = new RenderQueue2D();
        s.Draw(q);
        return q.Sprites.ToList();
    }

    // ------------------------------------------------------------------------------------------------ connections

    [Fact]
    public void Control_DrivesNumbersColorsAndSwitches()
    {
        var e = Plain(x =>
        {
            x.Controls.AddRange([Control("big", EffectValue.Of(2f)), Control("paint", EffectValue.Of(Red)), Control("turning", EffectValue.Of(true))]);
            x.Main.Links["size"] = new("big");
            x.Main.Links["color"] = new("paint");
            x.Rotation.Links[EffectModule.EnabledKey] = new("turning");
            x.Emission.Bursts[0].Links["count"] = new("big");
        });
        var p = ParticleProgram.Compile(Reopen(e));
        Assert.Equal(2, p.Effect.Main.Size.Min);
        Assert.Equal(Red, p.Effect.Main.Color);
        Assert.True(p.Effect.Rotation.Enabled);
        var s = Play(p);
        Assert.Equal(2, s.AliveCount);
        Assert.Equal((2f, Red), (s.Particles.Size[0], s.Particles.StartColor[0]));

        var other = ParticleProgram.Compile(e, null, Values("big", EffectValue.Of(3f)).With("paint", EffectValue.Of(Color.Black)).With("turning", EffectValue.Of(false)));
        Assert.Equal((3f, Color.Black, false), (other.Effect.Main.Size.Min, other.Effect.Main.Color, other.Effect.Rotation.Enabled));
        Assert.Equal(1, e.Main.Size.Min); // the design itself is not touched
    }

    [Fact]
    public void Multiply_KeepsRangesCurvesAndGradients()
    {
        var e = Plain(x =>
        {
            x.Controls.Add(Control("k", EffectValue.Of(1f), -10));
            x.Main.Speed = (1, 3);
            x.Main.Links["speed"] = new("k", EffectLinkHow.Multiply);
            (x.Size.Enabled, x.Size.Size) = (true, ParticleCurve.Line(1, 0));
            x.Size.Links["size"] = new("k", EffectLinkHow.Multiply);
        });
        var p = ParticleProgram.Compile(e, null, Values("k", EffectValue.Of(2f)));
        Assert.Equal((ValueMode.Random, 2f, 6f), (p.Effect.Main.Speed.Mode, p.Effect.Main.Speed.Min, p.Effect.Main.Speed.Max));
        Assert.Equal(1, p.Effect.Size.Size.Evaluate(0.5f, 0), 3);
        // Sizes can't go below 0, but speeds can.
        p = ParticleProgram.Compile(e, null, Values("k", EffectValue.Of(-1f)));
        Assert.Equal((-3f, -1f), (p.Effect.Main.Speed.Min, p.Effect.Main.Speed.Max));
        Assert.Equal(0, p.Effect.Size.Size.Range().Low);
        Assert.Equal(0, p.Effect.Size.Size.Range().High);
    }

    [Fact]
    public void Recolor_ReplacesTheColor_AndKeepsWhiteAndLight()
    {
        var e = Plain(x =>
        {
            x.Controls.Add(Control("c", EffectValue.Of(Color.White)));
            (x.Color.Enabled, x.Color.Colors) = (true, ParticleGradient.Of("#FFFFFF", "#0000FF", "#00008000"));
            x.Color.Links["colors"] = new("c", EffectLinkHow.Recolor);
        });
        var same = ParticleProgram.Compile(e).Effect.Color.Colors;
        Assert.Equal(e.Color.Colors.Colors, same.Colors);
        var red = ParticleProgram.Compile(e, null, Values("c", EffectValue.Of(Red))).Effect.Color.Colors;
        Assert.Equal(["#FFFFFF", "#FF0000", "#800000"], red.Colors.Select(k => k.Color.ToHex()));
        Assert.Equal(e.Color.Colors.Alphas, red.Alphas);
    }

    [Fact]
    public void Values_StayInsideTheRangeOfTheControl_AndOfTheSetting()
    {
        var e = Plain(x => { x.Controls.Add(Control("n", EffectValue.Of(1f), 0.5f, 4)); x.Main.Links["size"] = new("n"); x.Look.Links["opacity"] = new("n"); });
        ParticleEffect With(EffectValue v) => ParticleProgram.Compile(e, null, Values("n", v)).Effect;
        Assert.Equal((4f, 1f), (With(EffectValue.Of(100f)).Main.Size.Min, With(EffectValue.Of(100f)).Look.Opacity));
        Assert.Equal(0.5f, With(EffectValue.Of(-3f)).Main.Size.Min);
        Assert.Equal(1, With(EffectValue.Of(Red)).Main.Size.Min); // the wrong type changes nothing
        Assert.Equal(0, EffectValue.Of(float.NaN).Number);
    }

    [Theory]
    [InlineData(EffectMath.Add, 8), InlineData(EffectMath.Subtract, 4), InlineData(EffectMath.Multiply, 12), InlineData(EffectMath.Divide, 3)]
    [InlineData(EffectMath.Smaller, 2), InlineData(EffectMath.Bigger, 6), InlineData(EffectMath.Between, 5), InlineData(EffectMath.Choose, 2)]
    public void Calculation_WorksOutNumbers(EffectMath kind, float expected)
    {
        var e = Plain(x =>
        {
            x.Controls.AddRange([Control("a", EffectValue.Of(6f)), Control("yes", EffectValue.Of(false))]);
            var c = new EffectCalculation { Id = "calc", Kind = kind, B = 2, Mix = 0.25f };
            (c.Links["a"], c.Links["on"]) = (new("a"), new("yes"));
            x.Calculations.Add(c);
            x.Main.Links["size"] = new("calc");
        });
        Assert.Equal(expected, ParticleProgram.Compile(Reopen(e)).Effect.Main.Size.Min, 4);
    }

    [Fact]
    public void Calculation_MixesColors_AndDividingByZeroIsZero()
    {
        var e = Plain(x =>
        {
            x.Controls.Add(Control("heat", EffectValue.Of(0.5f), 0, 1));
            var mix = new EffectCalculation { Id = "mix", Kind = EffectMath.MixColors, ColorA = Color.Black, ColorB = Red };
            mix.Links["mix"] = new("heat");
            x.Calculations.AddRange([mix, new EffectCalculation { Id = "zero", Kind = EffectMath.Divide, A = 3, B = 0 }]);
            x.Main.Links["color"] = new("mix");
            x.Main.Links["speed"] = new("zero");
        });
        var made = ParticleProgram.Compile(e).Effect;
        Assert.Equal(new Color(0.5f, 0, 0), made.Main.Color);
        Assert.Equal(0, made.Main.Speed.Min);
    }

    [Fact]
    public void CircleOfCalculations_IsReported_AndKeepsTheDesign()
    {
        var e = Plain(x =>
        {
            var (a, b) = (new EffectCalculation { Id = "a" }, new EffectCalculation { Id = "b" });
            (a.Links["a"], b.Links["a"]) = (new("b"), new("a"));
            x.Calculations.AddRange([a, b]);
        });
        Assert.NotNull(ParticleProgram.Compile(e));
        Assert.True(ParticleEffectLibrary.MakesCircle(e, "a", "b"));
        e.Calculations[0].Links.Clear();
        Assert.True(ParticleEffectLibrary.MakesCircle(e, "b", "a")); // b takes a
        Assert.False(ParticleEffectLibrary.MakesCircle(e, "a", "b"));
        e.Calculations[0].Links["a"] = new("b");
        Assert.Contains(Check(e), i => i.Code == ParticleIssueCodes.BrokenLink);
    }

    private static IReadOnlyList<ValidationIssue> Check(params ParticleEffect[] effects)
    {
        var (lib, issues) = (new ParticleEffectLibrary(), new IssueList());
        foreach (var e in effects) lib.Put(e);
        foreach (var e in effects) lib.Validate(e, null, issues);
        return issues.Items.ToList();
    }

    [Fact]
    public void BrokenConnections_AreReported_AndRemovedWithTheirControl()
    {
        var e = Plain(x => { x.Controls.Add(Control("n", EffectValue.Of(1f))); x.Main.Links["size"] = new("n"); });
        Assert.Empty(Check(e));
        e.Main.Links["color"] = new("n");
        e.Main.Links["speed"] = new("gone");
        Assert.Equal(["modules.main.links.color", "modules.main.links.speed"], Check(e).Where(i => i.Code == ParticleIssueCodes.BrokenLink).Select(i => i.JsonPath).Order());
        Assert.Equal(1, ParticleProgram.Compile(e).Effect.Main.Size.Min);
        e.RemoveSource("n");
        Assert.Empty(e.Main.Links);
        Assert.Empty(e.Controls);
    }

    /// <summary>Whatever becomes a control: nothing changes until the control is used, and then something does.</summary>
    [Fact]
    public void AnySetting_BecomesAControl_WithoutChangingTheEffect()
    {
        int tried = 0;
        foreach (var preset in new[] { "fire", "explosion", "magic-slash" }.Select(id => ParticlePresets.All.FirstOrDefault(p => p.Id == id)).OfType<ParticlePreset>())
        {
            var design = preset.Build()[0];
            design.Controls.Clear();
            design.DropBrokenLinks();
            foreach (var (part, path) in design.Parts().ToList())
                foreach (var key in EffectSetting.Of(part.GetType()).Select(s => s.Key).Append(EffectModule.EnabledKey).Where(part.CanLink))
                {
                    var before = ParticleProgram.Compile(design).Effect.Serialize();
                    var control = EffectConnections.Expose(design, part, key)!;
                    Assert.Equal(control.Value, control.Accept(control.Value)); // inside its own range
                    Assert.True(control.Min < control.Max, $"{path}.{key}");
                    Assert.Empty(Check(Reopen(design)).Where(i => i.Code == ParticleIssueCodes.BrokenLink));
                    var after = JsonNode.Parse(ParticleProgram.Compile(design).Effect.Serialize())!.AsObject();
                    after.Remove("controls");
                    foreach (var p in ParticleProgram.Compile(design).Effect.Parts()) Assert.True(p.Part.Links.Count <= 1);
                    design.RemoveSource(control.Id);
                    Assert.Equal(before, ParticleProgram.Compile(design).Effect.Serialize());
                    tried++;
                }
        }
        Assert.True(tried > 150, $"only {tried}");
    }

    [Fact]
    public void Connecting_IsRefusedWithAReason()
    {
        var e = Plain(x => x.Controls.AddRange([Control("n", EffectValue.Of(1f)), Control("c", EffectValue.Of(Red))]));
        Assert.Null(EffectConnections.Connect(e, e.Main, "size", "n"));
        Assert.Equal("This takes a number, not a color.", EffectConnections.Connect(e, e.Main, "size", "c"));
        Assert.Equal("n", e.Main.Links["size"].From);
        Assert.NotNull(EffectConnections.Connect(e, e.Main, "size", "gone"));
        Assert.NotNull(EffectConnections.Connect(e, e.Look, "texture", "n"));
        Assert.NotNull(EffectConnections.Connect(e, e.Main, EffectModule.EnabledKey, "n"));
        while (e.Controls.Count < ParticleEffect.MaxControls) Assert.NotNull(EffectConnections.Expose(e, e.Main, "size"));
        Assert.Equal(e.Controls.Count, e.Controls.Select(c => c.Id).Distinct().Count());
        Assert.Null(EffectConnections.Expose(e, e.Main, "size"));
    }

    // ------------------------------------------------------------------------------------------------ layers

    private static (ParticleEffectLibrary Library, ParticleEffect Main) Layered()
    {
        var spark = Plain(x => { x.Controls.Add(Control("paint", EffectValue.Of(Color.White))); x.Main.Links["color"] = new("paint"); });
        var main = Plain(x =>
        {
            x.Controls.Add(Control("tone", EffectValue.Of(Color.Black)));
            x.SubEffects.Enabled = true;
            var (follows, own) = (new SubEffect { When = SubEffectWhen.Together, Effect = new AssetRef(spark.Id) }, new SubEffect { When = SubEffectWhen.Together, Effect = new AssetRef(spark.Id) });
            follows.ControlLinks["paint"] = "tone";
            own.ControlValues = Values("paint", EffectValue.Of(new Color(0, 1, 0)));
            x.SubEffects.Effects.AddRange([follows, own]);
        });
        var lib = new ParticleEffectLibrary();
        foreach (var e in new[] { spark, Reopen(main) }) lib.Put(e);
        return (lib, lib.Get(main.Id)!);
    }

    [Fact]
    public void Layers_FollowAControlOfTheWholeEffect_OrHaveTheirOwnValue()
    {
        var (lib, main) = Layered();
        Color[] Layers(EffectValues v) => ParticleProgram.Compile(main, lib, v).Added.Select(a => a.Program.Effect.Main.Color).ToArray();
        Assert.Equal([Color.Black, new Color(0, 1, 0)], Layers(EffectValues.None));
        Assert.Equal([Red, new Color(0, 1, 0)], Layers(Values("tone", EffectValue.Of(Red))));
        Assert.Empty(Check(lib.All.ToArray()));
        main.SubEffects.Effects[1].ControlValues = Values("nothing", EffectValue.Of(1f));
        Assert.Contains(Check(lib.All.ToArray()), i => i.Code == ParticleIssueCodes.UnknownControl);
    }

    [Fact]
    public void LayerSwitchedByAControl_AppearsAndDisappearsWhilePlaying()
    {
        var (lib, main) = Layered();
        main.Controls.Add(Control("second", EffectValue.Of(false)));
        main.SubEffects.Effects[0].Links["shown"] = new("second");
        main.Main.Loop = true;
        lib.Put(main);
        var s = Play(lib.ProgramOf(main.Id)!);
        Assert.Equal(2, s.AliveCount);
        s.Change(lib.ProgramOf(main.Id, Values("second", EffectValue.Of(true)))!);
        for (int i = 0; i < 3; i++) s.Step(Home);
        Assert.Equal(3, s.AliveCount);
        s.Change(lib.ProgramOf(main.Id)!);
        Assert.Equal(2, s.AliveCount);
    }

    // ------------------------------------------------------------------------------------------------ file

    [Fact]
    public void File_KeepsControls_AndEffectsWithoutThemStayAsTheyWere()
    {
        var plain = Plain();
        Assert.DoesNotContain("links", plain.Serialize());
        Assert.DoesNotContain("controls", plain.Serialize());
        var e = Plain(x =>
        {
            x.Controls.Add(new EffectControl { Id = "p", Name = "Power", Help = "More is more", Value = EffectValue.Of(2.5f), Min = 1, Max = 7 });
            x.Main.Links["size"] = new("p");
            x.Main.Links["color"] = new("c", EffectLinkHow.Recolor);
            x.Places["main"] = new Vector2(12, -40);
        });
        var back = Reopen(e);
        Assert.Equal(e.Serialize(), back.Serialize());
        Assert.Equal((new Vector2(12, -40), 2.5f, 7f, "More is more"), (back.Places["main"], back.Controls[0].Value.Number, back.Controls[0].Max, back.Controls[0].Help));
        Assert.Equal(new EffectLink("c", EffectLinkHow.Recolor), back.Main.Links["color"]);
        Assert.Equal(e.Serialize(), e.Clone().Serialize());
    }

    [Fact]
    public void WhatThisVersionDoesNotKnow_IsKept_AndMistakesAreRefused()
    {
        var o = JsonNode.Parse(Plain(x => x.Controls.Add(Control("p", EffectValue.Of(1f)))).Serialize())!.AsObject();
        o["modules"]!["look"]!["links"] = new JsonObject { ["texture"] = "p" };
        o["controls"]![0]!["later"] = 5;
        var issues = new IssueList();
        var e = ParticleEffect.Deserialize(o.ToJsonString(), issues)!;
        Assert.Equal(2, issues.Items.Count(i => i.Code == ParticleIssueCodes.UnknownSetting));
        var saved = JsonNode.Parse(e.Serialize())!;
        Assert.Equal(("p", 5), ((string?)saved["modules"]!["look"]!["links"]!["texture"], (int)saved["controls"]![0]!["later"]!));

        void Refused(Action<JsonObject> spoil)
        {
            var bad = JsonNode.Parse(Plain(x => x.Controls.Add(Control("p", EffectValue.Of(1f)))).Serialize())!.AsObject();
            spoil(bad);
            var list = new IssueList();
            Assert.Null(ParticleEffect.Deserialize(bad.ToJsonString(), list));
            Assert.Contains(list.Items, i => i.Severity == IssueSeverity.Error);
        }
        Refused(b => b["controls"] = 3);
        Refused(b => b["controls"]![0]!["value"] = "nice");
        Refused(b => b["controls"]![0]!.AsObject().Remove("id"));
        Refused(b => b["controls"]!.AsArray().Add(b["controls"]![0]!.DeepClone()));
        Refused(b => b["modules"]!["main"]!["links"] = "p");
        Refused(b => b["modules"]!["main"]!["links"] = new JsonObject { ["size"] = 3 });
        Refused(b => b["modules"]!["main"]!["links"] = new JsonObject { ["size"] = new JsonObject { ["from"] = "p", ["how"] = "Sideways" } });
    }

    [Fact]
    public void NewIds_LookLikeTheName_AndAreFree()
    {
        var e = Plain();
        Assert.Equal("blade-size", EffectIds.New(e, "  Blade size! "));
        e.Controls.Add(Control("blade-size", EffectValue.Of(1f)));
        Assert.Equal("blade-size-2", EffectIds.New(e, "Blade Size"));
        Assert.Equal("control", EffectIds.New(e, "✨"));
        Assert.True(Ids.IsValid(EffectIds.New(e, new string('x', 300))));
        Assert.Same(e.Controls[0], e.FindControl("BLADE-SIZE"));
    }

    // ------------------------------------------------------------------------------------------------ presets

    /// <summary>Every preset gets a color, a size and a speed control that change nothing until they are used.</summary>
    [Fact]
    public void Presets_HaveSimpleControls_ThatFirstChangeNothing_AndThenRecolorEverything()
    {
        foreach (var preset in ParticlePresets.All.Concat(EffectMaker.All().Select(m => new ParticlePreset(m.Name, m.Name, "", "", () => m.Build(m.Name)))))
        {
            var effects = preset.Build();
            var main = effects[0];
            Assert.Equal(["color", "size", "speed"], main.Controls.Select(c => c.Id));
            var (lib, bare) = (new ParticleEffectLibrary(), new ParticleEffectLibrary());
            foreach (var e in effects)
            {
                lib.Put(e.Clone()); // both have been in a file, which rounds numbers
                var b = e.Clone();
                foreach (var id in b.Controls.Select(c => c.Id).ToList()) b.RemoveSource(id);
                foreach (var s in b.SubEffects.Effects) { s.ControlLinks.Clear(); s.ControlValues = EffectValues.None; }
                bare.Put(b);
            }
            Assert.DoesNotContain(Check(effects.ToArray()), i => i.Code is ParticleIssueCodes.BrokenLink or ParticleIssueCodes.UnknownControl);
            var (with, without) = (Drawn(Play(lib.ProgramOf(main.Id)!, 0.4f)), Drawn(Play(bare.ProgramOf(main.Id)!, 0.4f)));
            Assert.Equal(without.Select(d => (d.C0, d.C2, d.Color)), with.Select(d => (d.C0, d.C2, d.Color)));

            // Nothing that is clearly green or blue is left in a red version, and something is really red.
            var red = Drawn(Play(lib.ProgramOf(main.Id, Values("color", EffectValue.Of(Red)))!, 0.4f));
            Assert.All(red, d => Assert.True(d.Color.G <= d.Color.R + 0.01f && d.Color.B <= d.Color.R + 0.01f, $"{preset.Id}: {d.Color}"));
            Assert.True(red.Count == 0 || red.Any(d => d.Color.R > d.Color.G + 0.1f), $"{preset.Id} has nothing red");
        }
    }

    // ------------------------------------------------------------------------------------------------ playing

    private static (SceneRunner Runner, Scene Scene, ParticleSystem2D System) Game(ParticleEffect e, BlockScriptDocument? script = null)
    {
        var scene = new Scene { Name = "S" };
        var o = scene.CreateObject("Torch");
        var system = new ParticleSystem2D { Effect = new AssetRef(e.Id) };
        o.AddComponent(system);
        if (script is not null) o.AddComponent(new VisualScript { Script = new AssetRef(script.Id) });
        var services = new GameServices();
        var lib = new ParticleEffectLibrary();
        lib.Put(e);
        services.Register(lib);
        if (script is not null)
        {
            var scripts = new VisualScriptLibrary();
            scripts.Add(script);
            services.Register(scripts);
        }
        return (new SceneRunner(scene, services), scene, system);
    }

    private static void Frames(SceneRunner r, int n) { for (int i = 0; i < n; i++) r.Update(1 / 60f); }

    private static ParticleEffect Adjustable(string name = "Test") => Plain(x =>
    {
        x.Name = name;
        x.Controls.AddRange([Control("paint", EffectValue.Of(Color.White)), Control("big", EffectValue.Of(1f)), Control("sparkle", EffectValue.Of(false))]);
        x.Look.Links["tint"] = new("paint");
        x.Size.Enabled = true;
        x.Size.Links["size"] = new("big");
        x.Rotation.Links[EffectModule.EnabledKey] = new("sparkle");
    });

    [Fact]
    public void ObjectsChangeControlsForThemselves_WithoutLosingParticles()
    {
        var e = Adjustable();
        var (runner, scene, system) = Game(e);
        var other = scene.CreateObject("Two");
        var second = other.AddComponent(new ParticleSystem2D { Effect = system.Effect, Controls = Values("big", EffectValue.Of(3f)) });
        Frames(runner, 5);
        var place = system.Simulation!.Particles.Seed[0];
        Assert.True(system.SetControl("Paint", Red));
        Assert.True(system.SetControl("big", 2));
        Assert.False(system.SetControl("nothing", 2));
        Assert.False(system.SetControl("paint", 2));
        Frames(runner, 1);
        var (mine, theirs) = (Drawn(system.Simulation), Drawn(second.Simulation!));
        Assert.Equal((Red, 2f), (mine[0].Color, Vector2.Distance(mine[0].C0, mine[0].C1)));
        Assert.Equal((Color.White, 3f), (theirs[0].Color, Vector2.Distance(theirs[0].C0, theirs[0].C1)));
        Assert.Equal(place, system.Simulation.Particles.Seed[0]);
        Assert.Equal((2f, 1f), (system.GetControl("Big")!.Value.Number, e.Controls[1].Value.Number));
    }

    [Fact]
    public void SceneFile_KeepsTheValuesOfAnObject()
    {
        var scene = new Scene { Name = "S" };
        scene.CreateObject("A").AddComponent(new ParticleSystem2D { Effect = new AssetRef("fx"), Controls = Values("big", EffectValue.Of(2.5f)).With("paint", EffectValue.Of(Red)).With("on", EffectValue.Of(true)) });
        var issues = new IssueList();
        var back = new SceneSerializer().Deserialize(new SceneSerializer().Serialize(scene), issues)!;
        Assert.DoesNotContain(issues.Items, i => i.Severity == IssueSeverity.Error);
        Assert.Equal(scene.Objects[0].GetComponent<ParticleSystem2D>()!.Controls, back.Objects[0].GetComponent<ParticleSystem2D>()!.Controls);
        var bad = new IssueList();
        new SceneSerializer().Deserialize(new SceneSerializer().Serialize(scene).Replace("2.5", "[2]"), bad);
        Assert.Contains(bad.Items, i => i.Code == IssueCodes.WrongType);
    }

    [Fact]
    public void Project_ReportsAnObjectThatSetsAControlTheEffectDoesNotHave()
    {
        using var dir = new TempDir();
        var project = ProjectCreator.Create(dir.Path, "Fx");
        var e = Adjustable();
        File.WriteAllText(Path.Combine(project.RootPath, "Effects", "Test.effect.json"), e.Serialize());
        var assets = ProjectLoader.Open(project.RootPath).Project!.Assets;
        var scene = new Scene { Name = "S" };
        var system = scene.CreateObject("A").AddComponent(new ParticleSystem2D { Effect = new AssetRef(e.Id), Controls = Values("big", EffectValue.Of(2f)) });
        IReadOnlyList<ValidationIssue> Issues() { var i = new IssueList(); ParticleSystem2D.Validate(scene, i, assets); return i.Items.ToList(); }
        Assert.Empty(Issues());
        system.Controls = Values("bigger", EffectValue.Of(2f));
        Assert.Equal(ParticleIssueCodes.UnknownControl, Assert.Single(Issues()).Code);
    }

    [Fact]
    public void Blocks_ReadAndChangeControls_AndShowOneEffectInSeveralColors()
    {
        var script = BlockHarness.Script("""
          [
            { "block": "vfx.setControl", "inputs": { "control": "Paint", "object": "", "value": "#FF0000" } },
            { "block": "vfx.setControl", "inputs": { "control": "sparkle", "object": "Torch", "value": true } },
            { "block": "vfx.changeControl", "inputs": { "control": "Big", "object": "", "amount": 2 } },
            { "block": "variables.set", "inputs": { "variable": "state", "value": { "block": "vfx.control", "inputs": { "control": "Big", "object": "" } } } },
            { "block": "vfx.setControl", "inputs": { "control": "Nothing", "object": "", "value": 1 } },
            { "block": "vfx.spawnWith", "inputs": { "effect": "Test", "x": 1, "y": 2, "control": "Paint", "value": "#0000FF" } },
            { "block": "vfx.spawnWith", "inputs": { "effect": "Test", "x": 1, "y": 2, "control": "Big", "value": { "block": "variables.get", "inputs": { "variable": "state" } } } }
          ]
        """, """[ { "name": "state", "default": 0 } ]""");
        var (runner, scene, system) = Game(Adjustable(), BlockHarness.Parse(script));
        Frames(runner, 3);
        Assert.Equal((Red, 3f, true), (system.GetControl("paint")!.Value.Color, system.GetControl("big")!.Value.Number, system.GetControl("sparkle")!.Value.On));
        Assert.Equal(3, scene.Objects.Count);
        var shown = scene.Objects.Skip(1).Select(o => o.GetComponent<ParticleSystem2D>()!).ToArray();
        Assert.Equal(new Color(0, 0, 1), shown[0].GetControl("paint")!.Value.Color);
        Assert.Equal((Color.White, 3f), (shown[1].GetControl("paint")!.Value.Color, shown[1].GetControl("big")!.Value.Number));
    }

    [Fact]
    public void ChangingAControlEveryFrame_IsFast()
    {
        var effects = new SlashMaker().Build("Slash");
        var lib = new ParticleEffectLibrary();
        foreach (var e in effects) lib.Put(e);
        var s = Play(lib.ProgramOf(effects[0].Id)!);
        for (int i = 0; i < 50; i++) s.Change(lib.ProgramOf(effects[0].Id, Values("size", EffectValue.Of(1 + i * 0.001f)))!);
        // The middle one of 200 and not the average: other tests run at the same time, and a few pauses would decide the result.
        var times = new double[200];
        for (int i = 0; i < times.Length; i++)
        {
            long start = Stopwatch.GetTimestamp();
            s.Change(lib.ProgramOf(effects[0].Id, Values("size", EffectValue.Of(2 + i * 0.001f)))!);
            times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        Array.Sort(times);
        double ms = times[100];
        Console.WriteLine($"Changing a control of a slash with its {effects.Count - 1} layers: {ms:F3} ms");
        Assert.True(ms < 5, $"{ms:F2} ms per change"); // generous: a debug build on a busy computer
    }
}
