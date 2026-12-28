namespace Tessera.VisualScripting;

/// <summary>Scratch-style block shapes.</summary>
public enum BlockShape
{
    /// <summary>Event entry point at the top of a script (rounded top, no notch above).</summary>
    Hat,
    /// <summary>A statement that snaps above and below.</summary>
    Stack,
    /// <summary>A statement that wraps one or more nested stacks (if, repeat, forever).</summary>
    CBlock,
    /// <summary>A statement that ends a stack (nothing snaps below), e.g. "stop this script".</summary>
    Cap,
    /// <summary>A rounded value block (number, text, object).</summary>
    Reporter,
    /// <summary>A pointed true/false block.</summary>
    Boolean,
}

/// <summary>How an input slot is edited.</summary>
public enum InputKind
{
    /// <summary>A value slot: literal or a nested reporter/boolean block.</summary>
    Value,
    /// <summary>A variable name chosen from the script's variables (not an expression).</summary>
    Variable,
    /// <summary>One of a fixed list of options (key names, directions...); may also take a nested block.</summary>
    Dropdown,
    /// <summary>A list name chosen from the script's lists (not an expression).</summary>
    List,
    /// <summary>A dictionary name chosen from the script's dictionaries (not an expression).</summary>
    Dictionary,
}

/// <summary>One input slot of a block.</summary>
/// <param name="Name">JSON key in "inputs" and placeholder name in the label, e.g. {steps}.</param>
/// <param name="Type">Expected value type; nested blocks are type-checked against it.</param>
/// <param name="Default">Value used when the input is missing.</param>
/// <param name="Kind">How the slot is edited.</param>
/// <param name="Options">Allowed values for dropdowns (case-insensitive), or null.</param>
/// <param name="Suggest">Things of the project the editor offers for this slot. Other values stay allowed.</param>
public sealed record BlockInput(string Name, BlockType Type, BlockValue Default, InputKind Kind = InputKind.Value, IReadOnlyList<string>? Options = null, BlockSuggestion Suggest = BlockSuggestion.None);

/// <summary>What the editor offers to choose from for a text slot.</summary>
public enum BlockSuggestion
{
    None,
    /// <summary>Ids of the project's animation clips.</summary>
    AnimationClip,
    /// <summary>Names of the events in the project's animation clips.</summary>
    AnimationEvent,
    /// <summary>Names of the scene's screen elements.</summary>
    ScreenElement,
    /// <summary>Names of the project's pictures.</summary>
    Picture,
    /// <summary>Names of the costumes in the project's drawings.</summary>
    Costume,
    /// <summary>Names of the project's scenes.</summary>
    Scene,
    /// <summary>Names of the project's particle effects.</summary>
    Effect,
    /// <summary>Names of the controls of the project's particle effects.</summary>
    EffectControl,
    /// <summary>Names of the project's sounds.</summary>
    Sound,
    /// <summary>Names of the body parts of the animated 3D models.</summary>
    BodyPart,
    /// <summary>Names of the parts of 3D models that can be hidden.</summary>
    ModelPart,
}

/// <summary>Special evaluation handled by the compiler instead of a plain delegate.</summary>
public enum BlockControl
{
    None,
    If, IfElse, Repeat, RepeatUntil, Forever, Wait, WaitUntil, Stop, ForEach,
    GetVariable, SetVariable, ChangeVariable,
    CallFunction, Return, GetParameter,
    ShowVariable, HideVariable,
}

/// <summary>Events that start scripts (hat blocks).</summary>
public enum HatEvent
{
    None, GameStarts, KeyPressed, ActionPressed, Collision, TriggerEnter, MessageReceived, CreatedAsCopy, AnimationEvent, AnimationFinished, Clicked, ElementChanged, ElementEntered, WalkArrived, WalkNoWay,
}

/// <summary>
/// Definition of one block: identity, shape, label, typed inputs, nested branches, the C# it generates and how it runs.
/// Definitions are data, so built-in, custom (user function) and code-backed blocks share one model.
/// </summary>
public sealed class BlockDefinition
{
    public BlockDefinition(string id, string category, BlockShape shape, string label)
    {
        Id = id;
        Category = category;
        Shape = shape;
        Label = label;
    }

    /// <summary>Stable id used in .blocks.json files, e.g. "movement.moveBy".</summary>
    public string Id { get; }
    /// <summary>Palette category, e.g. "Movement" (see <see cref="BlockCategories"/>).</summary>
    public string Category { get; }
    public BlockShape Shape { get; }
    /// <summary>Display text with input placeholders, e.g. "move by x {dx} y {dy}".</summary>
    public string Label { get; }
    public IReadOnlyList<BlockInput> Inputs { get; init; } = [];
    /// <summary>Names of nested stacks for C-blocks, e.g. ["then"] or ["then", "else"].</summary>
    public IReadOnlyList<string> Branches { get; init; } = [];
    /// <summary>Type produced by reporter/boolean blocks.</summary>
    public BlockType ReturnType { get; init; } = BlockType.None;
    /// <summary>Tooltip / documentation.</summary>
    public string Description { get; init; } = "";
    /// <summary>C# emitted by the code view, with {input} placeholders (statements end with ';').</summary>
    public string Code { get; init; } = "";
    public BlockControl Control { get; init; }
    public HatEvent Event { get; init; }
    /// <summary>Implementation of reporter/boolean blocks.</summary>
    public Func<BlockContext, BlockValue[], BlockValue>? Evaluate { get; init; }
    /// <summary>Implementation of simple statements.</summary>
    public Action<BlockContext, BlockValue[]>? Execute { get; init; }

    /// <summary>Input holding the seconds the script waits after <see cref="Execute"/> ("say … for 2 seconds"), or null.</summary>
    public string? WaitInput { get; init; }

    /// <summary>The script waits after <see cref="Execute"/> for as long as this is true ("wait until effect is over"), or null.</summary>
    public Func<BlockContext, BlockValue[], bool>? WaitWhile { get; init; }

    /// <summary>True for built-in blocks that only work with values, so a loop made of them can do its turns at once (see <see cref="LoopSpeed"/>).</summary>
    internal bool Calculates { get; set; }

    /// <summary>True for built-in blocks: none of them keeps its array of inputs after it has run, so the array can be used again.</summary>
    internal bool LetsGoOfInputs { get; set; }

    public bool IsStatement => Shape is BlockShape.Stack or BlockShape.CBlock or BlockShape.Cap;
    public bool IsExpression => Shape is BlockShape.Reporter or BlockShape.Boolean;

    public BlockInput? FindInput(string name) => Inputs.FirstOrDefault(i => string.Equals(i.Name, name, StringComparison.Ordinal));

    public override string ToString() => Id;
}

/// <summary>Palette categories with their colors (one hue per category, readable white text on all of them).</summary>
public static class BlockCategories
{
    public const string Events = "Events";
    public const string Logic = "Logic";
    public const string Movement = "Movement";
    public const string Transform = "Transform";
    public const string Variables = "Variables";
    public const string Lists = "Lists";
    public const string Dictionaries = "Dictionaries";
    public const string Vectors = "Vectors";
    public const string Mathematics = "Mathematics";
    public const string Physics = "Physics";
    public const string Input = "Input";
    public const string Graphics2D = "2D Graphics";
    public const string Text = "Text";
    public const string Animation = "Animation";
    public const string Scene = "Scene Management";
    public const string Functions = "Functions";
    public const string Debug = "Debug";
    /// <summary>Blocks defined by [Block] methods in the project's C# scripts.</summary>
    public const string Code = "Extension Blocks";
    public const string Sound = "Sound";
    public const string Motion3D = "3D Motion";
    public const string Vfx = "VFX";
    public const string Ui = "User Interface";
    public const string Objects = "Objects";
    public const string Camera = "Camera";
    public const string Tiles = "Tiles";
    public const string Saving = "Saving";

    /// <summary>Category order in the palette.</summary>
    public static readonly IReadOnlyList<string> Order =
        [Events, Logic, Movement, Transform, Physics, Motion3D, Input, Graphics2D, Camera, Text, Ui, Animation, Vfx, Sound, Variables, Lists, Dictionaries, Vectors, Mathematics, Objects, Tiles, Saving, Scene, Functions, Code, Debug];

    private static readonly Dictionary<string, string> Colors = new()
    {
        [Events] = "#D69A2D",
        [Logic] = "#E0A93A",
        [Movement] = "#4A86E0",
        [Transform] = "#3D6FC2",
        [Physics] = "#25A396",
        [Input] = "#3BA8CF",
        [Graphics2D] = "#8E63D9",
        [Text] = "#6F6BD8",
        [Animation] = "#B05FCE",
        [Variables] = "#E0773A",
        [Lists] = "#C85A28",
        [Dictionaries] = "#B8483A",
        [Vectors] = "#3E9E8A",
        [Mathematics] = "#4AAE5F",
        [Scene] = "#CF5468",
        [Functions] = "#D9547C",
        [Debug] = "#7D8696",
        [Code] = "#5C6BC0",
        [Sound] = "#C94FB0",
        [Motion3D] = "#2E8FA8",
        [Vfx] = "#E0533A",
        [Ui] = "#3F9BD9",
        [Objects] = "#D0674E",
        [Camera] = "#5B7FD1",
        [Tiles] = "#7A9A3C",
        [Saving] = "#B08A3E",
    };

    /// <summary>"#RRGGBB" color of a category (grey for unknown/plugin categories).</summary>
    public static string ColorOf(string category) => Colors.GetValueOrDefault(category, "#7D8696");
}
