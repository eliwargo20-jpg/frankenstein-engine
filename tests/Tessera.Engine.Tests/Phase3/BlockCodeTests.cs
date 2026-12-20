using System.Numerics;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Engine.Tests;

/// <summary>Code mode: the text form of block scripts and the way back.</summary>
public class BlockCodeTests
{
    private static BlockScriptDocument Read(string code, BlockScriptDocument? previous = null)
    {
        var r = BlockCode.Parse(code, previous);
        Assert.True(r.Document is not null, string.Join("\n", r.Issues) + "\n" + code);
        return r.Document!;
    }

    /// <summary>Document, code, document, code: nothing may change on the way.</summary>
    private static void RoundTrip(BlockScriptDocument doc)
    {
        var code = BlockCode.Print(doc);
        var back = Read(code, doc);
        if (!BlockCode.CanShow(doc)) Assert.Equal(BlockCode.Comparable(doc), BlockCode.Comparable(back)); // shows the difference
        Assert.True(BlockCode.CanShow(doc), code);
        Assert.Equal(code, BlockCode.Print(back));
    }

    private static BlockScriptDocument Doc(params BlockNode[] steps)
    {
        var d = new BlockScriptDocument { Name = "Test" };
        var s = new BlockStack();
        s.Body.AddRange(steps);
        d.Scripts.Add(s);
        return d;
    }

    private static BlockNode Step(string body) => Read($"loose {{\n{body}\n}}").Scripts[0].Body[0];
    private static string StepCode(string body) => BlockCode.Print(Read($"loose {{\n{body}\n}}")).Split('\n')[3].Trim();

    // ---- round trips

    [Fact]
    public void EveryBlock_SurvivesCodeAndBack_AndItsExampleIsValid()
    {
        foreach (var d in BlockLibrary.Default.All)
        {
            var full = new BlockNode(d.Id);
            foreach (var i in d.Inputs) full.Inputs[i.Name] = new BlockArg(i.Default);
            foreach (var b in d.Branches) full.Branches[b] = [new BlockNode("logic.stop")];
            foreach (var node in new[] { new BlockNode(d.Id), full })
            {
                var doc = Doc();
                if (d.Shape == BlockShape.Hat) doc.Scripts[0].Event = node;
                else if (d.IsStatement) doc.Scripts[0].Body.Add(node);
                else
                {
                    var set = new BlockNode("variables.set");
                    set.Inputs["variable"] = new BlockArg(BlockValue.Text("x"));
                    set.Inputs["value"] = new BlockArg(node);
                    doc.Scripts[0].Body.Add(set);
                }
                RoundTrip(doc);
            }

            if (d.Category == BlockCategories.Functions) continue;
            var example = BlockCode.Example(d);
            var code = "var score = 0\nvar items = []\nvar table = {\"coins\": 1}\n" + (d.Shape == BlockShape.Hat ? example
                : $"when gameStarts {{\n{(d.IsStatement ? example : $"score = {example}")}\n}}");
            var r = BlockCode.Parse(code);
            Assert.True(r.Document is not null && !r.HasErrors, $"{d.Id}: {code}\n{string.Join("\n", r.Issues)}");
            Assert.Contains(r.Document!.AllNodes(), n => n.Block == d.Id);
        }
    }

    [Fact]
    public void ExampleScripts_SurviveCodeAndBack()
    {
        var files = Directory.GetFiles(Path.Combine(Assertions.RepoRoot(), "examples"), "*" + BlockScriptDocument.FileExtension, SearchOption.AllDirectories)
            .Where(f => !f.Contains(".tessera")).ToList();
        Assert.NotEmpty(files);
        foreach (var f in files)
        {
            var doc = BlockScriptDocument.Deserialize(File.ReadAllText(f), new IssueList())!;
            RoundTrip(doc);
            Assert.DoesNotContain(BlockCode.Parse(BlockCode.Print(doc), doc).Issues, i => i.Severity == IssueSeverity.Error);
        }
    }

    [Fact]
    public void TemplateScripts_SurviveCodeAndBack()
    {
        using var dir = new TempDir();
        int scripts = 0;
        foreach (var t in Tessera.Projects.ProjectTemplates.All)
        {
            var project = Tessera.Projects.ProjectCreator.Create(dir.Path, "T-" + t.Id, t.Id);
            foreach (var doc in VisualScriptLibrary.Load(project.RootPath, new IssueList()).All)
            {
                RoundTrip(doc);
                scripts++;
            }
        }
        Assert.True(scripts > 0);
    }

    /// <summary>Random programs, including odd names, missing inputs, comments everywhere and blocks that don't exist.</summary>
    [Fact]
    public void RandomPrograms_SurviveCodeAndBack()
    {
        for (int seed = 0; seed < 1500; seed++) RoundTrip(new RandomProgram(seed).Make());
    }

    private sealed class RandomProgram(int seed)
    {
        private readonly Random _r = new(seed);
        private static readonly string[] Names = ["x", "score", "my score", "if", "not", "a`b", "q\\", "1st", "é", "_", "a.b", "none", "while", "end", "then", "A\"B", "//", "x-y", "note"];
        private static readonly string[] Texts = ["", "Hello!", "a \"quote\"", "back\\slash", "two\nlines", "tab\t", "`", "// no", "/* no */", "{", "é😀", "\u0001", "\u2028", "true", "5", "[1,2]"];
        private static readonly string[] Comments = ["why", "two\nlines", "\nleading", "ends with *", "*/ inside", "\\", "\"", "/", "a \\*/ b", "note \"x\"", " spaced ", "//"];
        private static readonly double[] Numbers = [0, 1, -1, 0.5, -2.25, 1e21, 1e-9, 1234567.125, 0.1 + 0.2, double.MaxValue];
        private static readonly BlockDefinition[] Values = BlockLibrary.Default.All.Where(d => d.IsExpression).ToArray();
        private static readonly BlockDefinition[] Steps = BlockLibrary.Default.All.Where(d => d.IsStatement).ToArray();

        private T Pick<T>(IReadOnlyList<T> from) => from[_r.Next(from.Count)];
        private bool Chance(double p) => _r.NextDouble() < p;

        public BlockScriptDocument Make()
        {
            var doc = new BlockScriptDocument { Id = "doc", Name = Pick(Texts) + "n", Description = Pick(Texts) };
            foreach (var n in Names.Where(_ => Chance(0.3))) doc.Variables.Add(Variable(n));
            foreach (var n in Names.Where(_ => Chance(0.15)))
            {
                var f = new BlockFunction { Name = n, Instant = Chance(0.3), Collapsed = Chance(0.3), Position = At(), Returns = Pick([BlockType.None, BlockType.Number, BlockType.Text, BlockType.Boolean, BlockType.Any]) };
                foreach (var p in Names.Where(_ => Chance(0.15))) f.Parameters.Add(new BlockParameter(p, Pick([BlockType.Any, BlockType.Number, BlockType.Text, BlockType.Boolean])));
                foreach (var l in Names.Where(_ => Chance(0.1))) f.Locals.Add(Variable(l));
                Fill(f.Body, 0);
                doc.Functions.Add(f);
            }
            for (int i = _r.Next(5); i > 0; i--)
            {
                var s = new BlockStack { Id = "s" + i, Position = At(), Collapsed = Chance(0.2), Event = Chance(0.2) ? null : Node(Pick(BlockLibrary.Default.All.Where(d => d.Shape == BlockShape.Hat).ToArray()), 9) };
                if (Chance(0.05)) s.Event = new BlockNode(Pick(["events.whenLost", "my.event", "odd id", "events.when"]));
                Fill(s.Body, 0);
                doc.Scripts.Add(s);
                if (Chance(0.3)) doc.Comments.Add(new BlockComment { Id = "c" + i, Text = Pick(Texts), Position = At(), AttachedTo = Chance(0.5) ? s.Id : Chance(0.3) ? "gone" : null });
            }
            return doc;
        }

        private Vector2 At() => new(_r.Next(1000), _r.Next(1000));
        private BlockValue Literal() => _r.Next(3) switch { 0 => BlockValue.Number(Pick(Numbers)), 1 => BlockValue.Text(Pick(Texts)), _ => BlockValue.Boolean(Chance(0.5)) };
        private BlockVariable Variable(string name) => new()
        {
            Name = name, Scope = (VariableScope)_r.Next(3),
            Default = Chance(0.3) ? BlockValue.List(new BlockList(Enumerable.Range(0, _r.Next(4)).Select(_ => Literal()))) : Literal(),
        };

        private void Fill(List<BlockNode> list, int depth)
        {
            for (int i = _r.Next(4); i > 0; i--)
                list.Add(Chance(0.1) ? Call(depth) : Chance(0.03) ? Node(Pick(Values), depth) : Chance(0.03) ? Odd(depth) : Node(Pick(Steps), depth));
        }

        private BlockNode Odd(int depth, bool steps = true)
        {
            var n = new BlockNode(Pick(["code.Mine.Go", "not a block!", "nodots", "é.b"]));
            if (Chance(0.5)) n.Inputs[Pick(Names)] = Arg(depth + 1);
            if (steps && Chance(0.5)) Fill(n.Branches[Pick(Names)] = [new BlockNode("logic.stop")], depth + 2);
            return n;
        }

        private BlockNode Call(int depth)
        {
            var n = new BlockNode("functions.call") { Function = Pick(Names) };
            foreach (var p in Names.Where(_ => Chance(0.1))) n.Inputs[p] = Arg(depth + 1);
            return Commented(n);
        }

        private BlockNode Commented(BlockNode n)
        {
            if (Chance(0.12)) n.Comment = Pick(Comments);
            return n;
        }

        private BlockNode Node(BlockDefinition d, int depth)
        {
            if (d.Id == "functions.call") return Call(depth);
            var n = new BlockNode(d.Id);
            if (d.Id == "functions.parameter") { n.Parameter = Pick(Names); return Commented(n); }
            foreach (var i in Chance(0.1) ? d.Inputs.Reverse() : d.Inputs)
                if (!Chance(0.1)) n.Inputs[i.Name] = i.Kind is InputKind.Variable or InputKind.List && !Chance(0.1) ? new BlockArg(BlockValue.Text(Pick(Names))) : Arg(depth + 1);
            if (Chance(0.03)) n.Inputs["extra"] = Arg(depth + 1);
            foreach (var b in d.Branches)
                if (!Chance(0.1)) { var l = new List<BlockNode>(); if (depth < 6) Fill(l, depth + 1); n.Branches[b] = l; }
            return Commented(n);
        }

        private BlockArg Arg(int depth) => depth > 6 || Chance(0.35) ? new BlockArg(Literal()) : new BlockArg(Chance(0.05) ? Odd(depth, steps: false) : Chance(0.1) ? Call(depth) : Node(Pick(Values), depth));
    }

    // ---- the language

    [Fact]
    public void Code_LooksAsDocumented()
    {
        const string code = """
            script "Player"
            description "Moves the player."

            note "Remember the jump"

            var speed = 0.1
            global var score = 0
            var bag = ["key", 3, true]

            define walk(direction: number, why) instant {
                var steps = 0
                // faster than it looks
                movement.changeX(speed * direction)
                steps += 1
            }

            when gameStarts {
                forever {
                    if input.keyHeld("Right") and not (score > 10 or score == 0) {
                        walk(direction: 1, why: "go")
                    } else if score >= 5 {
                        score -= 1
                    } else {
                        wait 0.5
                    }
                    repeat until physics.isGrounded() {
                        lists.add(item: "coin", list: bag)
                    }
                }
            }

            when keyPressed("Space") {
                movement.moveBy(dx: -(speed + 1) * 2, dy: _)
                stop
            }

            """;
        var r = BlockCode.Parse(code.ReplaceLineEndings("\n"));
        Assert.True(r.Document is not null && !r.HasErrors, string.Join("\n", r.Issues));
        var expected = code.ReplaceLineEndings("\n").Replace("-(speed + 1)", "(0 - (speed + 1))").Replace(", dy: _", "");
        Assert.Equal(expected, BlockCode.Print(r.Document!));
    }

    [Theory]
    [InlineData("x = 1 + 2 * 3", "x = 1 + 2 * 3")]
    [InlineData("x = (1 + 2) * 3", "x = (1 + 2) * 3")]
    [InlineData("x = 1 - (2 - 3)", "x = 1 - (2 - 3)")]
    [InlineData("x = (1 - 2) - 3", "x = 1 - 2 - 3")]
    [InlineData("x = 2 ^ 3 ^ 2", "x = 2 ^ 3 ^ 2")]
    [InlineData("x = (2 ^ 3) ^ 2", "x = (2 ^ 3) ^ 2")]
    [InlineData("x = (-2) ^ 2", "x = (-2) ^ 2")]
    [InlineData("x = -2 ^ 2", "x = 0 - 2 ^ 2")]
    [InlineData("x = 5 -1", "x = 5 - 1")]
    [InlineData("x = 5 - -1", "x = 5 - -1")]
    [InlineData("x = -y", "x = 0 - y")]
    [InlineData("x -= 3", "x -= 3")]
    [InlineData("x += -3", "x -= 3")]
    [InlineData("x -= y", "x += 0 - y")]
    [InlineData("x = not a == b", "x = a != b")]
    [InlineData("x = (not a) == b", "x = (not a) == b")]
    [InlineData("x = a or b and c", "x = a or b and c")]
    [InlineData("x = (a or b) and c", "x = (a or b) and c")]
    [InlineData("x = \"a\" & 1 + 2", "x = \"a\" & 1 + 2")]
    [InlineData("x = (\"a\" & 1) + 2", "x = (\"a\" & 1) + 2")]
    [InlineData("movement.moveBy(3, 4)", "movement.moveBy(dx: 3, dy: 4)")]
    [InlineData("movement.moveBy(3, dy: 4)", "movement.moveBy(dx: 3, dy: 4)")]
    [InlineData("logic.wait(2)", "wait 2")]
    [InlineData("x = movement.x", "x = movement.x()")]
    [InlineData("x = .5", "x = 0.5")]
    [InlineData("`my score` = `my score` + 1", "`my score` = `my score` + 1")]
    public void Expressions_AreReadAndWrittenWithTheRightMeaning(string code, string expected) => Assert.Equal(expected, StepCode(code));

    [Fact]
    public void ACodeProgram_RunsLikeItsBlocks()
    {
        var doc = Read("""
            var n = 0
            var total = 0
            define double(value: number) returns number {
                return value * 2
            }
            when gameStarts {
                repeat 4 {
                    n += 1
                    if n % 2 == 0 { total = total + double(n) }
                }
            }
            """);
        var h = new BlockHarness();
        var (_, s) = h.Spawn("A", doc.Serialize());
        h.Frames(10);
        Assert.Equal("12", s.GetVariable("total").AsText()); // (2 + 4) * 2
    }

    // ---- nothing is lost

    [Fact]
    public void Comments_AreKept_WhereverTheyAre()
    {
        var doc = Read("""
            // c1
            var x = 0 // c2
            // c3
            when gameStarts { // c4
                stop // c5
                // c6
            } // c7
            // c8
            when keyPressed("A") { /* c9 */ }
            define go(/* c10 */ speed) {
                // c11
            }
            when keyPressed("B") {
                if /* c12 */ x /* c13 */ == 1 { // c14
                }
                movement.moveBy(dx: 1, /* c15 */ dy: 2 /* c16 */)
            }
            // c17
            """);
        var kept = string.Join("\n", doc.AllNodes().Select(n => n.Comment).Concat(doc.Comments.Select(c => c.Text)));
        for (int i = 1; i <= 17; i++) Assert.Matches($@"c{i}\b", kept);
        RoundTrip(doc);
    }

    [Fact]
    public void EditingCode_KeepsIdsPositionsAndNotes()
    {
        var old = Read("var a = 0\nnote \"free\"\nwhen gameStarts {\nnote \"mine\"\na = 1\n}\nwhen keyPressed(\"A\") {\na = 2\n}\ndefine go() {\nstop\n}\n");
        old.Id = "keep-me";
        old.RelativePath = "VisualScripts/A.blocks.json";
        for (int i = 0; i < 2; i++) { old.Scripts[i].Id = "s" + i; old.Scripts[i].Position = new(100 * i, 7); }
        old.Scripts[1].Collapsed = true;
        old.Functions[0].Position = new(500, 500);
        foreach (var c in old.Comments) { if (c.AttachedTo is not null) c.AttachedTo = "s0"; c.Position = new(3, 4); }
        var before = old.Serialize();

        // Swapped, one step changed, one event changed, the custom block renamed, and one event added.
        var now = Read("var a = 0\nnote \"free\"\nwhen keyPressed(\"B\") {\na = 2\n}\nwhen gameStarts {\nnote \"mine\"\na = 5\n}\nwhen keyPressed(\"C\") {\n}\ndefine run() {\nstop\n}\n", old);
        Assert.Equal(before, old.Serialize()); // the old version is not touched
        Assert.Equal(("keep-me", old.RelativePath), (now.Id, now.RelativePath));
        Assert.Equal(["s1", "s0"], now.Scripts.Take(2).Select(s => s.Id));
        Assert.True(now.Scripts[0].Collapsed);
        Assert.Equal(new Vector2(0, 7), now.Scripts[1].Position);
        Assert.Equal(new Vector2(500, 500), now.Functions[0].Position);
        Assert.All(now.Comments, c => Assert.Equal(new Vector2(3, 4), c.Position));
        Assert.Equal("s0", now.Comments.Single(c => c.Text == "mine").AttachedTo);
        Assert.True(now.Scripts[2].Position.Y > 500); // below everything else
        Assert.DoesNotContain(now.Scripts[2].Id, new[] { "s0", "s1" });
    }

    [Fact]
    public void BlocksNestedToTheLimit_CanBeSavedAndReadAgain()
    {
        var code = "loose {\n" + string.Concat(Enumerable.Repeat("forever {\n", BlockScriptDocument.MaxDepth)) + string.Concat(Enumerable.Repeat("}\n", BlockScriptDocument.MaxDepth + 1));
        var issues = new IssueList();
        var back = BlockScriptDocument.Deserialize(Read(code).Serialize(), issues);
        Assert.False(issues.HasErrors, string.Join("\n", issues.Items));
        Assert.Equal(BlockScriptDocument.MaxDepth, back!.AllNodes().Count());
    }

    [Fact]
    public void ADocumentThatCodeCannotHold_IsReported()
    {
        var doc = Doc(new BlockNode("logic.stop") { Parameter = "stray" });
        Assert.False(BlockCode.CanShow(doc));
        doc.Scripts[0].Body[0].Parameter = null;
        Assert.True(BlockCode.CanShow(doc));
    }

    // ---- mistakes

    [Theory]
    [InlineData("when gameStarts {\n  x = 1", 1, "has no }")]
    [InlineData("when gameStarts {\n}\n}", 3, "has no {")]
    [InlineData("stop", 1, "inside an event")]
    [InlineData("when gameStarts {\n  if x = 5 {\n  }\n}", 2, "==")]
    [InlineData("when gameStarts {\n  if x && y {\n  }\n}", 2, "\"and\"")]
    [InlineData("when gameStarts {\n  stop;\n}", 2, "Remove it")]
    [InlineData("when gameStarts {\n  x++\n}", 2, "+= 1")]
    [InlineData("when gameStarts {\n  while (x < 5) {\n  }\n}", 2, "repeat until")]
    [InlineData("when gameStarts {\n  for (int i = 0; i < 5; i++) {\n  }\n}", 2, "repeat 10")]
    [InlineData("when gameStarts {\n  int x = 5\n}", 2, "no type")]
    [InlineData("function go() {\n}", 1, "define")]
    [InlineData("when gameStarts {\n  wait\n}", 3, "value is needed")]
    [InlineData("when gameStarts {\n  debug.log(\"hi)\n}", 2, "closing")]
    [InlineData("when gameStarts {\n  debug.log('hi')\n}", 2, "double quotes")]
    [InlineData("when gameStarts {\n  movement.moveBy(1, 2, 3)\n}", 2, "dx: number, dy: number")]
    [InlineData("when gameStarts {\n  movement.moveBy(dx: 1, dx: 2)\n}", 2, "twice")]
    [InlineData("when gameStarts {\n  print(\"hi\")\n}", 2, "debug.log")]
    [InlineData("when gameStarts {\n  if 0 < x < 5 {\n  }\n}", 2, "\"and\"")]
    [InlineData("when gameStarts {\n  else {\n  }\n}", 2, "no \"if\"")]
    [InlineData("when gameStarts {\n  stop stop\n}", 2, "own line")]
    [InlineData("when gameStarts {\n  var x = 1\n}", 2, "top of the script")]
    [InlineData("var x = 1 + 1", 1, "own line")]
    [InlineData("var x = y", 1, "plain number")]
    [InlineData("define go(a: thing) {\n}", 1, "no type")]
    [InlineData("when keyPresed(\"A\") {\n}", 1, "when keyPressed(key: text)")]
    [InlineData("when gameStarts {\n  x = 3apples\n}", 2, "not a number")]
    public void Mistakes_AreExplainedOnTheirLine(string code, int line, string part)
    {
        var r = BlockCode.Parse(code);
        Assert.Null(r.Document);
        var i = Assert.Single(r.Issues);
        Assert.Equal(line, i.Line);
        Assert.Contains(part, i.Message + " " + i.Hint);
    }

    [Fact]
    public void SeveralMistakes_AreFoundInOneGo()
    {
        var r = BlockCode.Parse("when gameStarts {\n  x = \n  stop\n  if {\n    y = = 2\n  }\n  wait )\n}\nvar = 5\n");
        Assert.Null(r.Document);
        Assert.Equal([3, 4, 7, 9], r.Issues.Select(i => i.Line).ToArray());
    }

    [Fact]
    public void ErrorsOfMeaning_KeepTheProgram_AndPointAtTheBlock()
    {
        var r = BlockCode.Parse("when gameStarts {\n  forever {\n    scor += 1\n  }\n}\nwhen keyPressed(\"Spacebar\") {\n  walk(speed: 3)\n}\n");
        Assert.NotNull(r.Document);
        Assert.Equal([(3, "TS1805"), (6, "TS1813"), (7, "TS1806")], r.Issues.Select(i => (i.Line, i.Code)).ToArray());
    }

    [Theory]
    [InlineData("var score = 0\nwhen gameStarts {\n  scor = 1\n}", "Did you mean score?")]
    [InlineData("when gameStarts {\n  lives = 1\n}", "var lives = 0")]
    [InlineData("when gameStarts {\n  lists.clear(bag)\n}", "var bag = []")]
    [InlineData("loose {\n  stop\n}", "when gameStarts")]
    [InlineData("when gameStart {\n}", "gameStarts")]
    [InlineData("when gameStarts {\n  physics.moveBy(dx: 1)\n}", "movement.moveBy(dx: number, dy: number)")]
    [InlineData("when gameStarts {\n  hop()\n}", "define hop()")]
    [InlineData("define f() returns number {\n  wait 1\n}", "\"returns\"")]
    public void HintsOfMeaning_AreWrittenInCode_NotInTheFileFormat(string code, string part)
    {
        var r = BlockCode.Parse(code);
        Assert.NotNull(r.Document);
        Assert.Contains(part, Assert.Single(r.Issues).Hint);
        Assert.DoesNotContain("{ \"", r.Issues[0].Hint);
    }

    [Fact]
    public void TooDeepOrTooLarge_IsAnError_NotACrash()
    {
        Assert.Null(BlockCode.Parse("loose {\nx = " + new string('(', 100_000)).Document);
        Assert.Null(BlockCode.Parse("loose {\nx = " + string.Join("", Enumerable.Repeat("not ", 100_000)) + "a\n}").Document);
        Assert.Null(BlockCode.Parse("loose {\nx = " + string.Join(" + ", Enumerable.Repeat("1", 100_000)) + "\n}").Document);
        Assert.Null(BlockCode.Parse("loose {\n" + string.Concat(Enumerable.Repeat("forever {\n", 5_000))).Document);
        Assert.Null(BlockCode.Parse("loose {\n" + string.Concat(Enumerable.Repeat("forever {\n", 70)) + string.Concat(Enumerable.Repeat("}\n", 71))).Document);
        Assert.Null(BlockCode.Parse("loose {\nif a {\n}" + string.Concat(Enumerable.Repeat(" else if a {\n}", 5_000)) + "\n}").Document);
        Assert.Null(BlockCode.Parse("loose {\n" + string.Concat(Enumerable.Repeat("stop\n", BlockScriptDocument.MaxBlocks + 1)) + "}").Document);
        Assert.Null(BlockCode.Parse($"loose {{\nx = \"{new string('a', 10_001)}\"\n}}").Document);
    }

    /// <summary>Half-typed code: any damage gives either a program that can be saved or an explained mistake, never a crash.</summary>
    [Fact]
    public void DamagedCode_NeverCrashes()
    {
        var r = new Random(5);
        const string extra = "{}()[]\"`/*=<>!&|.,:;@_-+ \n1xé'\\";
        for (int seed = 0; seed < 400; seed++)
        {
            var code = BlockCode.Print(new RandomProgram(seed).Make());
            for (int k = 0; k < 6; k++)
            {
                int at = r.Next(code.Length), len = Math.Min(r.Next(1, 8), code.Length - at);
                var broken = r.Next(3) switch
                {
                    0 => code.Remove(at, len),
                    1 => code.Insert(at, extra[r.Next(extra.Length)].ToString()),
                    _ => code[..at],
                };
                var result = BlockCode.Parse(broken);
                if (result.Document is null) Assert.NotEmpty(result.Issues);
                else RoundTrip(result.Document);
                Assert.All(result.Issues, i => Assert.InRange(i.Line, 1, broken.Split('\n').Length));
            }
        }
    }

    [Fact]
    public void Documentation_ExamplesAreValid_AndFormatted()
    {
        var text = File.ReadAllText(Path.Combine(Assertions.RepoRoot(), "docs", "ai", "CODE_MODE.md")).ReplaceLineEndings("\n");
        var examples = System.Text.RegularExpressions.Regex.Matches(text, "```blocks\n(.*?)```", System.Text.RegularExpressions.RegexOptions.Singleline);
        Assert.NotEmpty(examples);
        foreach (System.Text.RegularExpressions.Match m in examples)
        {
            var r = BlockCode.Parse(m.Groups[1].Value);
            Assert.Empty(r.Issues);
            Assert.Equal(m.Groups[1].Value, BlockCode.Print(r.Document!));
        }
    }

    [Fact]
    public void CommandLine_ShowsBlockCode_AndReadsItBack_OnlyWithoutErrors()
    {
        using var dir = new TempDir();
        var project = Tessera.Projects.ProjectCreator.Create(dir.Path, "Game");
        var file = project.FullPath("VisualScripts/A.blocks.json");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var doc = Read("script \"A\"\nvar score = 0\nwhen gameStarts {\n    score = 1\n}\n");
        doc.Id = "a";
        File.WriteAllText(file, doc.Serialize());
        (int Exit, string Text) Run(params string[] more)
        {
            var o = new StringWriter();
            return (Tessera.Cli.CommandLine.Execute(["code", project.RootPath, "--script", "a", .. more], o, o), o.ToString());
        }

        Assert.Contains("class", Run().Text); // C# stays the default
        var (exit, code) = Run("--language", "blocks");
        Assert.Equal((0, BlockCode.Print(doc)), (exit, code));
        Assert.Equal(2, Run("--language", "python").Exit);

        var edited = Path.Combine(dir.Path, "a.txt");
        File.WriteAllText(edited, code.Replace("score = 1", "scor = 1"));
        var bad = Run("--from", edited);
        Assert.Equal(1, bad.Exit);
        Assert.Contains("line 6", bad.Text);
        Assert.Equal(doc.Serialize(), File.ReadAllText(file));

        File.WriteAllText(edited, code.Replace("score = 1", "score = 2"));
        Assert.Equal(0, Run("--from", edited).Exit);
        Assert.Equal(doc.Serialize().Replace("\"value\": 1", "\"value\": 2"), File.ReadAllText(file));
    }

    [Fact]
    public void LineEndings_DontMatter()
    {
        const string code = "// a\nvar x = 0\nwhen gameStarts {\n  /* b\n  c */\n  x = 1\n  y = 2\n}\n";
        var unix = BlockCode.Parse(code);
        var windows = BlockCode.Parse(code.Replace("\n", "\r\n"));
        Assert.Equal(BlockCode.Print(unix.Document!), BlockCode.Print(windows.Document!));
        Assert.Equal(unix.Issues.Select(i => i.Line), windows.Issues.Select(i => i.Line));
    }
}
