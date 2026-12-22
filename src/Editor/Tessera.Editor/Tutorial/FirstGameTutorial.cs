using System.Numerics;
using Tessera.EntityComponentSystem;
using Tessera.Physics2D;
using Tessera.Rendering2D;
using Tessera.SceneManagement;
using Tessera.VisualScripting;

namespace Tessera.Editor.Tutorial;

/// <summary>Which part of the editor is in front.</summary>
public enum TutorialPlace { Home, Scene, Logic, Other }

/// <summary>What a highlight points at. The window turns it into a place on the screen.</summary>
public enum SpotKind
{
    NewProject, SceneTool, LogicTool, ExportTool, AddObject, ObjectInList, ObjectInScene,
    NewScript, AttachScript, ScriptBox, MakeVariable, Play, Stop,
    /// <summary>A block in the palette, by definition id (or the button of its group while it is scrolled away).</summary>
    PaletteBlock,
    /// <summary>A block, one of its slots, the place inside it or the place below it, on the canvas.</summary>
    Block, BlockSlot, InsideBlock, BelowBlock,
}

/// <param name="Id">Object id or block definition id.</param>
/// <param name="Name">Slot or branch name.</param>
public sealed record TutorialSpot(SpotKind Kind, string? Id = null, BlockNode? Node = null, string? Name = null);

/// <summary>What to do next in a step, and the things to highlight for it.</summary>
public sealed record TutorialHint(string Text, params TutorialSpot[] Spots);

/// <summary>What the tutorial looks at: the real project as it is right now.</summary>
public sealed record TutorialState
{
    /// <summary>The tutorial's own project is the open one.</summary>
    public bool GameOpen { get; init; }
    /// <summary>The tutorial's project was made before and still exists.</summary>
    public bool GameExists { get; init; }
    public Scene? Scene { get; init; }
    public GameObject? Selected { get; init; }
    public IReadOnlyList<BlockScriptDocument> Scripts { get; init; } = [];
    /// <summary>The script shown in the Logic workspace.</summary>
    public BlockScriptDocument? OpenScript { get; init; }
    public TutorialPlace Place { get; init; }
    public bool Playing { get; init; }
    public bool Building { get; init; }
    /// <summary>Things that happened and can't be read from the project: <see cref="FirstGameTutorial.Moved"/> and so on.</summary>
    public IReadOnlyCollection<string> Done { get; init; } = [];
}

/// <summary>Where the tutorial is. <see cref="Hint"/> is null once every step is done.</summary>
public sealed record TutorialProgress(int Step, string Part, string Title, TutorialHint? Hint, string? Finished);

/// <summary>
/// "Make your first game": from a new project to an exported game where the arrow keys collect coins. The current step is the
/// first one that isn't true of the project yet, so a step can't be passed without doing it, undoing something goes back to it,
/// and the tutorial can go on after a restart.
/// </summary>
public static class FirstGameTutorial
{
    /// <summary>The game was played after the player could move, and closed again.</summary>
    public const string Moved = "moved";
    /// <summary>The score went up in the running game.</summary>
    public const string Collected = "collected";
    /// <summary>The finished game was built.</summary>
    public const string Exported = "exported";

    /// <summary>Fastest speed a step accepts, in units per frame. The screen is about 18 units wide.</summary>
    private const double MaxSpeed = 0.5;
    /// <summary>How far above or below the player a coin can be and still be reached by moving sideways.</summary>
    private const float Reach = 0.6f;
    private const float MaxDistance = 8;
    public const int CoinCount = 3;

    private sealed record Step(string Id, string Part, string Title, Func<TutorialState, TutorialHint?> Check);

    private const string Begin = "Part 1 of 4: Get ready", Move = "Part 2 of 4: Make it move", Coins = "Part 3 of 4: Coins and a score", Finish = "Part 4 of 4: Finish your game";

    private static readonly Step[] Steps =
    [
        new("project", Begin, "Make a project", Project),
        new("player", Begin, "Add a character", AddPlayer),
        new("script", Begin, "Give it a script", s => GiveScript(s, Player(s)!, "Move")),
        new("forever", Move, "Repeat forever", Forever),
        new("if", Move, "Ask a question", If),
        new("key", Move, "Check a key", KeyBlock),
        new("right", Move, "Choose the right arrow", RightKey),
        new("change", Move, "Move to the right", ChangeX),
        new("speed", Move, "Set the speed", Speed),
        new("left", Move, "Now to the left", Left),
        new("play", Move, "Try it out", TryMoving),
        new("coin", Coins, "Add a coin", AddCoin),
        new("place", Coins, "Put the coin in reach", PlaceCoin),
        new("coin-script", Coins, "Give the coin a script", s => GiveScript(s, Coin(s)!, "Coin")),
        new("touch", Coins, "Notice a touch", Touch),
        new("score", Coins, "Make a score", MakeScore),
        new("point", Coins, "Get a point", AddPoint),
        new("vanish", Coins, "Make the coin vanish", Vanish),
        new("text", Coins, "Show the score", ShowScore),
        new("more", Coins, "Add more coins", MoreCoins),
        new("collect", Finish, "Play your game", Collect),
        new("export", Finish, "Export the finished game", Export),
    ];

    public static int StepCount => Steps.Length;
    public static IReadOnlyList<string> StepIds { get; } = Steps.Select(s => s.Id).ToArray();

    public static TutorialProgress At(TutorialState state)
    {
        for (int i = 0; i < Steps.Length; i++)
            if (Steps[i].Check(state) is { } hint)
                return new(i, Steps[i].Part, Steps[i].Title, hint, i > 0 ? Steps[i - 1].Title : null);
        return new(Steps.Length, "Finished", "You made a game!", null, Steps[^1].Title);
    }

    /// <summary>The id of the current step, or "finished".</summary>
    public static string IdAt(TutorialState state) => At(state).Step is var i && i < Steps.Length ? Steps[i].Id : "finished";

    // ================================================================================================ part 1

    private static TutorialHint? Project(TutorialState s)
    {
        if (s.GameOpen && s.Scene is not null) return null;
        return s.GameExists
            ? new("Open the game you started, to go on where you stopped.")
            : new("Press New Project, give your game a name and press Create. Leave \"Start from\" on Blank 2D.", new TutorialSpot(SpotKind.NewProject));
    }

    private static TutorialHint? AddPlayer(TutorialState s) => Player(s) is not null ? null
        : InScene(s, new("Every thing in a game is an object. Press + in the Hierarchy list and choose Character. This is who you will play as.", new TutorialSpot(SpotKind.AddObject)));

    private static TutorialHint? GiveScript(TutorialState s, GameObject obj, string name)
    {
        if (ScriptOf(s, obj) is not null) return null;
        if (s.Place != TutorialPlace.Logic) return new($"Blocks tell an object what to do. Click Logic to open the blocks for \"{obj.Name}\".", new TutorialSpot(SpotKind.LogicTool));
        if (s.Selected?.Id != obj.Id) return new($"Click \"{obj.Name}\" in the Hierarchy list, so the blocks go to the right object.", new TutorialSpot(SpotKind.ObjectInList, obj.Id));
        // A script that nothing uses is the one that was just made.
        if (s.OpenScript is { } open && !s.Scene!.Objects.Any(o => o.GetComponents<VisualScript>().Any(v => v.Script.Id == open.Id)))
            return new($"Press Attach to Selection, so \"{obj.Name}\" runs this script.", new TutorialSpot(SpotKind.AttachScript));
        return new($"Press New Script, type the name {name} and press OK.", new TutorialSpot(SpotKind.NewScript));
    }

    // ================================================================================================ part 2

    private static TutorialHint? Forever(TutorialState s) => Start(s) is not { } start
        ? InPlayerScript(s, new("Drag \"when game starts\" onto the empty area. It starts the blocks below it.", Palette("events.whenGameStarts")))
        : Loop(s) is not null ? null
        : InPlayerScript(s, new("Drag the \"forever\" block and drop it right below \"when game starts\", so they snap together. Forever runs what is inside it again and again.",
            Palette("logic.forever"), Below(start.Event!)));

    private static TutorialHint? If(TutorialState s) => Ifs(s).Count > 0 ? null
        : InPlayerScript(s, new("Drag \"if ... then\" inside \"forever\". It only runs what is inside it when the answer is yes.", Palette("logic.if"), Inside(Loop(s)!, "body")));

    private static TutorialHint? KeyBlock(TutorialState s) => Ifs(s).Any(i => KeyOf(i) is not null) ? null
        : InPlayerScript(s, new("Drag \"key held?\" into the empty slot of the \"if\" block.", Palette("input.keyHeld"), Slot(Ifs(s)[0], "condition")));

    private static TutorialHint? RightKey(TutorialState s) => IfWithKey(s, "Right") is not null ? null
        : InPlayerScript(s, new("Click the key in \"key held?\" and choose Right. That is the right arrow key.", Slot(Ifs(s).First(i => KeyOf(i) is not null).Inputs["condition"].Node!, "key")));

    private static TutorialHint? ChangeX(TutorialState s)
    {
        var right = IfWithKey(s, "Right")!;
        return ChangeIn(right) is not null ? null
            : InPlayerScript(s, new("Drag \"change x by\" inside the \"if\" block. X is how far left or right something is.", Palette("movement.changeX"), Inside(right, "then")));
    }

    private static TutorialHint? Speed(TutorialState s)
    {
        var change = ChangeIn(IfWithKey(s, "Right")!)!;
        return Number(change, "dx") is > 0 and <= MaxSpeed ? null
            : InPlayerScript(s, new("This happens 60 times a second, so moving by 1 is much too fast. Click the number, type 0.1 and press Enter.", Slot(change, "dx")));
    }

    private static TutorialHint? Left(TutorialState s)
    {
        var right = IfWithKey(s, "Right")!;
        if (IfWithKey(s, "Left") is { } left)
        {
            if (ChangeIn(left) is not { } change)
                return InPlayerScript(s, new("Drag another \"change x by\" inside the second \"if\" block.", Palette("movement.changeX"), Inside(left, "then")));
            return Number(change, "dx") is < 0 and >= -MaxSpeed ? null
                : InPlayerScript(s, new("Going left makes x smaller. Click the number in the second \"if\" block, type -0.1 and press Enter.", Slot(change, "dx")));
        }
        if (Ifs(s).FirstOrDefault(i => !ReferenceEquals(i, right)) is { } second)
            return InPlayerScript(s, KeyOf(second) is null
                ? new("Drag \"key held?\" into the slot of the second \"if\" block.", Palette("input.keyHeld"), Slot(second, "condition"))
                : new("Click the key in the second \"if\" block and choose Left.", Slot(second.Inputs["condition"].Node!, "key")));
        if (ScriptOf(s, Player(s)!)!.Scripts.FirstOrDefault(x => x.Event is null && x.Body.Count > 0 && x.Body[0].Block == "logic.if") is { } loose)
            return InPlayerScript(s, new("Drag the copy by the word \"if\" and drop it right below the first \"if\" block, still inside \"forever\".", Block(loose.Body[0]), Below(right)));
        return InPlayerScript(s, new("Make a copy of the \"if\" block: click the word \"if\", then press Ctrl+D.", Block(right)));
    }

    private static TutorialHint? TryMoving(TutorialState s) => s.Done.Contains(Moved) ? null
        : s.Playing ? new("Press the left and right arrow keys to move. When you are done, close the game window or press Stop.", new TutorialSpot(SpotKind.Stop))
        : new("Press Play to try your game.", new TutorialSpot(SpotKind.Play));

    // ================================================================================================ part 3

    private static TutorialHint? AddCoin(TutorialState s) => Coin(s) is not null ? null
        : InScene(s, new("Press + in the Hierarchy list and choose Coin.", new TutorialSpot(SpotKind.AddObject)));

    private static TutorialHint? PlaceCoin(TutorialState s) => CoinsOf(s).Any(c => InReach(s, c)) ? null
        : InScene(s, new("Drag the coin to the left or right of the character, at the same height, so you can walk into it.", new TutorialSpot(SpotKind.ObjectInScene, Coin(s)!.Id)));

    private static TutorialHint? Touch(TutorialState s)
    {
        if (TouchStack(s) is not { } stack)
            return InCoinScript(s, new("Drag \"when I touch\" onto the empty area. Its blocks run when something touches the coin.", Palette("events.whenTriggerEnter")));
        var tag = Text(stack.Event!, "tag");
        return tag.Length == 0 || tag == "Player" ? null
            : InCoinScript(s, new("Click the box in \"when I touch\", type Player and press Enter. Only the character should collect coins.", Slot(stack.Event!, "tag")));
    }

    private static TutorialHint? MakeScore(TutorialState s)
    {
        var score = ScriptOf(s, Coin(s)!)!.Variables.FirstOrDefault(v => IsScore(v.Name) && v.Container == BlockType.None);
        if (score is not null && score.Scope != VariableScope.Object) return null;
        return InCoinScript(s, score is null
            ? new("A variable remembers a number. Press Make a Variable, name it score, and choose Scene so that every coin shares it.", new TutorialSpot(SpotKind.MakeVariable))
            : new("Every coin has its own \"score\" now, but they should share one. Right-click \"score\" in the block list and delete it, then make it again and choose Scene.",
                Palette("variables.get")));
    }

    private static TutorialHint? AddPoint(TutorialState s)
    {
        var stack = TouchStack(s)!;
        if (stack.Body.FirstOrDefault(b => b.Block == "variables.change" && IsScore(Text(b, "variable"))) is not { } change)
            return InCoinScript(s, new("Drag \"change score by 1\" below \"when I touch\".", Palette("variables.change"), Below(stack.Event!)));
        return Number(change, "amount") > 0 ? null : InCoinScript(s, new("Click the number in \"change score by\" and type 1.", Slot(change, "amount")));
    }

    private static TutorialHint? Vanish(TutorialState s)
    {
        var stack = TouchStack(s)!;
        return stack.Body.Any(b => b.Block == "scene.destroySelf") ? null
            : InCoinScript(s, new("Drag \"delete this object\" below it, so the coin is gone once you have it.", Palette("scene.destroySelf"), Below(stack.Body[^1])));
    }

    private static TutorialHint? ShowScore(TutorialState s) =>
        s.Scene!.Objects.Any(o => o.Components.OfType<IHasText>().Any(t => t.Text.Contains("{score}", StringComparison.OrdinalIgnoreCase))) ? null
        : InScene(s, new("Press + in the Hierarchy list and choose Score Text (on screen). The part in { } shows the variable.", new TutorialSpot(SpotKind.AddObject)));

    private static TutorialHint? MoreCoins(TutorialState s)
    {
        var coins = CoinsOf(s).ToList();
        var good = new List<GameObject>();
        GameObject? move = null;
        foreach (var c in coins)
            if (InReach(s, c) && good.All(g => Vector2.Distance(At(s, g), At(s, c)) >= 0.6f)) good.Add(c);
            else move = c;
        if (good.Count >= CoinCount) return null;
        if (move is not null)
            return InScene(s, new($"Drag \"{move.Name}\" to its own place beside the character, at the same height.", new TutorialSpot(SpotKind.ObjectInScene, move.Id)));
        return InScene(s, new($"Copy the coin until you have {CoinCount}: click it and press Ctrl+D. The copy has the same blocks. ({good.Count} of {CoinCount})", new TutorialSpot(SpotKind.ObjectInScene, good[^1].Id)));
    }

    // ================================================================================================ part 4

    private static TutorialHint? Collect(TutorialState s) => s.Done.Contains(Collected) ? null
        : s.Playing ? new("Walk into a coin with the arrow keys and watch your score go up.")
        : new("Press Play and collect a coin.", new TutorialSpot(SpotKind.Play));

    private static TutorialHint? Export(TutorialState s) => s.Done.Contains(Exported) ? null
        : s.Building ? new("Making your game. This takes a few seconds.")
        : s.Playing ? new("It works! Collect the rest if you like, then close the game window.", new TutorialSpot(SpotKind.Stop))
        : new("Click Export and choose Windows Game. When it asks, press Save and Build. You get a game that runs without this editor.", new TutorialSpot(SpotKind.ExportTool));

    // ================================================================================================ reading the project

    private static GameObject? Player(TutorialState s) => s.Scene?.Objects.FirstOrDefault(o => o.Tag == "Player" && o.GetComponent<SpriteRenderer>() is not null);

    private static IEnumerable<GameObject> CoinsOf(TutorialState s) =>
        s.Scene!.Objects.Where(o => o.Tag == "Coin" && o.Components.OfType<Collider2D>().Any(c => c.IsTrigger));

    /// <summary>The coin the steps are about: the first one with a script, otherwise the first one.</summary>
    private static GameObject? Coin(TutorialState s) => CoinsOf(s).FirstOrDefault(c => ScriptOf(s, c) is not null) ?? CoinsOf(s).FirstOrDefault();

    private static Vector2 At(TutorialState s, GameObject o) => s.Scene!.GetWorldMatrix(o).Translation is var t ? new(t.X, t.Y) : default;

    private static bool InReach(TutorialState s, GameObject coin)
    {
        var d = At(s, coin) - At(s, Player(s)!);
        return MathF.Abs(d.X) is >= 1 and <= MaxDistance && MathF.Abs(d.Y) <= Reach;
    }

    private static BlockScriptDocument? ScriptOf(TutorialState s, GameObject obj) =>
        obj.GetComponents<VisualScript>().Select(v => s.Scripts.FirstOrDefault(d => d.Id == v.Script.Id)).FirstOrDefault(d => d is not null);

    private static bool IsScore(string name) => string.Equals(name, "score", StringComparison.OrdinalIgnoreCase); // as the game compares names

    private static BlockStack? Start(TutorialState s)
    {
        var starts = ScriptOf(s, Player(s)!)!.Scripts.Where(x => x.Event?.Block == "events.whenGameStarts").ToList();
        return starts.FirstOrDefault(x => x.Body.Any(b => b.Block == "logic.forever")) ?? starts.FirstOrDefault();
    }

    private static BlockNode? Loop(TutorialState s) => Start(s)?.Body.FirstOrDefault(b => b.Block == "logic.forever");
    private static List<BlockNode> Ifs(TutorialState s) => In(Loop(s)!, "body").Where(b => b.Block == "logic.if").ToList();
    private static IReadOnlyList<BlockNode> In(BlockNode b, string branch) => b.Branches.TryGetValue(branch, out var list) ? list : [];
    private static string? KeyOf(BlockNode b) => b.Inputs.TryGetValue("condition", out var a) && a.Node is { Block: "input.keyHeld" } key ? Text(key, "key") : null;
    private static BlockNode? IfWithKey(TutorialState s, string key) => Ifs(s).FirstOrDefault(i => string.Equals(KeyOf(i), key, StringComparison.OrdinalIgnoreCase));
    private static BlockNode? ChangeIn(BlockNode b) => In(b, "then").FirstOrDefault(x => x.Block == "movement.changeX");

    private static BlockStack? TouchStack(TutorialState s)
    {
        var touches = ScriptOf(s, Coin(s)!)!.Scripts.Where(x => x.Event?.Block == "events.whenTriggerEnter").ToList();
        return touches.FirstOrDefault(x => x.Body.Count > 0) ?? touches.FirstOrDefault();
    }

    /// <summary>A value typed into a block, or the block's own start value. Null when another block is in the slot.</summary>
    private static BlockValue? Value(BlockNode b, string input) => b.Inputs.TryGetValue(input, out var a)
        ? a.Node is null ? a.Literal : null
        : BlockLibrary.Default.Get(b.Block)?.Inputs.FirstOrDefault(i => i.Name == input)?.Default;

    private static string Text(BlockNode b, string input) => Value(b, input)?.AsText() ?? "";
    private static double Number(BlockNode b, string input) => Value(b, input)?.AsNumber() ?? 0;

    // ================================================================================================ the right place first

    private static TutorialHint InScene(TutorialState s, TutorialHint hint) => s.Place == TutorialPlace.Scene ? hint
        : new("Click Scene, where you put the objects of your game.", new TutorialSpot(SpotKind.SceneTool));

    private static TutorialHint InPlayerScript(TutorialState s, TutorialHint hint) => InScript(s, Player(s)!, hint);
    private static TutorialHint InCoinScript(TutorialState s, TutorialHint hint) => InScript(s, Coin(s)!, hint);

    private static TutorialHint InScript(TutorialState s, GameObject obj, TutorialHint hint)
    {
        var script = ScriptOf(s, obj)!;
        if (s.Place != TutorialPlace.Logic) return new("Click Logic to go back to the blocks.", new TutorialSpot(SpotKind.LogicTool));
        if (s.OpenScript?.Id == script.Id) return hint;
        return s.Selected?.Id == obj.Id
            ? new($"Choose \"{script.Name}\" in the Script box.", new TutorialSpot(SpotKind.ScriptBox))
            : new($"Click \"{obj.Name}\" in the Hierarchy list to see its blocks.", new TutorialSpot(SpotKind.ObjectInList, obj.Id));
    }

    private static TutorialSpot Palette(string block) => new(SpotKind.PaletteBlock, block);
    private static TutorialSpot Block(BlockNode node) => new(SpotKind.Block, Node: node);
    private static TutorialSpot Below(BlockNode node) => new(SpotKind.BelowBlock, Node: node);
    private static TutorialSpot Inside(BlockNode node, string branch) => new(SpotKind.InsideBlock, Node: node, Name: branch);
    private static TutorialSpot Slot(BlockNode node, string input) => new(SpotKind.BlockSlot, Node: node, Name: input);
}
