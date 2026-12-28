using System.Numerics;
using System.Runtime.CompilerServices;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Engine.Tests.Phase7;

/// <summary>Running scripts give the memory they use back, and that never mixes up their values.</summary>
public class ScriptGarbageTests
{
    private readonly BlockHarness _h = new();
    private int _next;

    private (GameObject Obj, VisualScript Script) Add(string name, string code)
    {
        var read = BlockCode.Parse($"script \"{name}\"\n{code}");
        Assert.True(read.Document is not null && !read.Issues.Any(i => i.Severity == IssueSeverity.Error), string.Join("\n", read.Issues));
        read.Document!.Id = $"s{++_next}";
        _h.Library.Add(read.Document);
        var compiled = _h.Library.GetCompiled(read.Document.Id)!;
        Assert.False(compiled.HasErrors, string.Join("\n", compiled.Issues));
        var o = _h.Scene.CreateObject(name);
        return (o, o.AddComponent(new VisualScript { Script = new AssetRef(read.Document.Id) }));
    }

    [Theory]
    [InlineData("movement.moveBy(0.1, 0)\n transform.rotateBy(2)\n n += 1")]
    [InlineData("if movement.x() > 3 { movement.setX(0) } else { movement.changeX(math.random(1, 2)) }")]
    [InlineData("v = vectors.add(vectors.myPosition(), vectors.make(1, 2, 3))\n vectors.goTo(vectors.scale(v, 0.5))\n n = vectors.length(v)")]
    [InlineData("n += 1\n wait 0.01\n n += 1")]
    [InlineData("n = twice(n)\n n = math.min(n, 5)")]
    [InlineData("objects.setVariable(\"health\", \"Other\", 5)\n objects.changeVariable(\"health\", \"Other\", 1)\n n = objects.getVariable(\"health\", \"Other\")")]
    public void BlocksThatRunInEveryFrame_ThrowNothingAway(string body) => Assert.Equal(0, BytesInAHundredFrames(body));

    /// <summary>A loop or branch that waits needs a place to remember where it was. That is made each time it starts.</summary>
    [Theory]
    [InlineData("repeat 3 { n += 1 }")]
    [InlineData("if n < 1000000 { wait 0.01\n n += 1 }")]
    public void LoopsAndBranchesThatWait_ThrowAwayVeryLittle(string body) => Assert.InRange(BytesInAHundredFrames(body), 0, 3_000);

    private long BytesInAHundredFrames(string body)
    {
        Add("Other", "var health = 10\nwhen gameStarts { health = 1 }");
        var (_, script) = Add("Me", $"var n = 1\nvar v = 0\ndefine twice(value: number) returns number {{\n return value * 2\n}}\nwhen gameStarts {{ forever {{ {body} }} }}");
        _h.Frames(120);
        Assert.Equal(1, script.RunningCount);
        long bytes = Garbage.Least(() => { for (int i = 0; i < 100; i++) script.OnUpdate(BlockHarness.Dt); });
        Assert.Equal(1, script.RunningCount);
        return bytes;
    }

    [Fact]
    public void BlocksInsideBlocks_AndCustomBlocksThatCallThemselves_KeepTheirOwnValues()
    {
        var (_, s) = Add("Me", """
            var a = 0
            var b = 0
            define fib(n: number) returns number {
                if n < 2 { return n }
                return fib(n - 1) + fib(n - 2)
            }
            when gameStarts {
                a = fib(15)
                b = math.max(math.min(math.max(1, 2), math.max(3, 4)), math.min(math.max(5, fib(6)), math.max(7, 1)))
            }
            """);
        _h.Frames(2);
        Assert.Equal((610, 7), (s.GetVariable("a").AsNumber(), s.GetVariable("b").AsNumber()));
    }

    [Fact]
    public void CustomBlocksThatWait_KeepTheirOwnValues_WhileOthersRun()
    {
        var code = """
            var total = 0
            define add(amount: number, seconds: number) {
                repeat 4 {
                    wait seconds
                    total += amount
                }
            }
            when gameStarts { add(START, 0.05) }
            when gameStarts { add(100, 0.03)
             add(1000, 0.02) }
            """;
        var scripts = Enumerable.Range(1, 5).Select(i => Add("O" + i, code.Replace("START", i.ToString())).Script).ToList();
        _h.Frames(60);
        Assert.Equal([4404, 4408, 4412, 4416, 4420], scripts.Select(s => s.GetVariable("total").AsNumber()));
    }

    [Fact]
    public void AScriptThatIsStoppedInACustomBlock_DoesNotDisturbTheNextOne()
    {
        var (_, bad) = Add("Bad", "define deeper(n: number) instant { deeper(n + 1) }\nwhen gameStarts { deeper(1) }");
        var (_, good) = Add("Good", "var r = 0\ndefine sum(a: number, b: number) returns number { return a + b }\nwhen gameStarts { wait 0.02\n repeat 10 { r = sum(r, 2) } }");
        _h.Frames(30);
        Assert.Equal((0, 20), (bad.RunningCount, good.GetVariable("r").AsNumber()));
    }

    [Fact]
    public void ABlockOfSomeoneElse_MayKeepItsInputs()
    {
        var library = BlockLibrary.CreateWithBuiltIns();
        library.Register(new BlockDefinition("test.keep", BlockCategories.Logic, BlockShape.Stack, "keep {value}")
        { Inputs = [new BlockInput("value", BlockType.Number, BlockValue.Number(0))], Code = "", Execute = (_, _) => { } });
        Assert.False(library.Get("test.keep")!.LetsGoOfInputs);
        Assert.All(BlockLibrary.Default.All, d => Assert.True(d.LetsGoOfInputs));
    }

    [Fact]
    public void AVector_FitsInAValue_AndStaysTheSame()
    {
        Assert.Equal(24, Unsafe.SizeOf<BlockValue>());
        foreach (var v in new Vector3[] { new(1.5f, -2.25f, 1e-30f), new(-0f, 0, float.MaxValue), new(float.MinValue, float.Epsilon, -7), Vector3.Zero })
        {
            var value = BlockValue.Vector(v);
            Assert.True(value.AsVector() is Vector3 back && back.X == v.X && back.Y == v.Y && back.Z == v.Z && float.IsNegative(back.X) == float.IsNegative(v.X));
            Assert.Equal(v != Vector3.Zero, value.AsBool());
        }
        var (a, b) = (BlockValue.Vector(new(0, 2, 3)), BlockValue.Vector(new(-0f, 2, 3)));
        Assert.True(a.Equals(b) && a.GetHashCode() == b.GetHashCode());
        Assert.False(a.Equals(BlockValue.Vector(new(0, 2, 4))) || a.Equals(BlockValue.Vector(new(0, 3, 3))) || a.Equals(BlockValue.Vector(new(1, 2, 3))));
        Assert.False(BlockValue.Vector(Vector3.Zero).Equals(BlockValue.Zero));
    }

    [Theory]
    [InlineData("(1, 2)", 1, 2, 0)]
    [InlineData(" 1.5,-2 , 3 ", 1.5, -2, 3)]
    [InlineData("1", 0, 0, 0)]
    [InlineData("1,2,3,4", 0, 0, 0)]
    [InlineData("1,,3", 0, 0, 0)]
    [InlineData("1,2,", 0, 0, 0)]
    [InlineData("1,NaN", 0, 0, 0)]
    public void TextIsReadAsAVector_AsBefore(string text, float x, float y, float z) => Assert.Equal(new Vector3(x, y, z), BlockValue.Text(text).AsVector());
}
