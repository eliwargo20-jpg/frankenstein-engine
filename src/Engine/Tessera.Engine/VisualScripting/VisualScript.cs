using System.Numerics;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Debugging;
using Tessera.EntityComponentSystem;
using Tessera.Physics2D;
using Tessera.Serialization;

namespace Tessera.VisualScripting;

/// <summary>
/// Runs a block script (<c>VisualScripts/*.blocks.json</c>) on this object. An object can have several; the same script can
/// be attached to many objects (each gets its own object variables). Scripts start from event hats: game start, key and
/// action presses, collisions, touches (triggers) and broadcast messages.
/// </summary>
[ComponentInfo("VisualScript", Category = "Scripting", AllowMultiple = true,
    Description = "Runs a block script from VisualScripts/*.blocks.json on this object. Add several to run several scripts.")]
public sealed class VisualScript : Component
{
    private readonly List<ScriptThread> _threads = new();
    private readonly Dictionary<GameObject, int> _touching = new();
    private BlockContext? _context;
    private CompiledBlockScript? _program;
    private bool _subscribed;

    [Property("Id of the block script to run (the \"id\" inside its .blocks.json file).", AssetType = AssetType.VisualScript)]
    public AssetRef Script { get; set; }

    /// <summary>True for objects created by "spawn a copy of": they run "when I start as a copy" instead of "when game starts".</summary>
    public bool IsCopy { get; internal set; }

    /// <summary>Number of script stacks currently running (for tests and the debugger).</summary>
    public int RunningCount => _threads.Count(t => !t.Done);

    /// <summary>Reads an object variable of this script instance (tests, debugging, C# interop). Zero when unknown.</summary>
    public BlockValue GetVariable(string name)
    {
        if (_program is null || _context is null) return BlockValue.Zero;
        for (int i = 0; i < _program.ObjectVariables.Count; i++)
            if (string.Equals(_program.ObjectVariables[i].Name, name, StringComparison.OrdinalIgnoreCase)) return _context.ObjectVars[i];
        return SharedVariables.For(Game).Read(name);
    }

    /// <summary>Sets an object variable of this script instance (or a scene/game variable of that name). Returns false when unknown.</summary>
    public bool SetVariable(string name, BlockValue value)
    {
        if (_program is null || _context is null) return false;
        for (int i = 0; i < _program.ObjectVariables.Count; i++)
            if (string.Equals(_program.ObjectVariables[i].Name, name, StringComparison.OrdinalIgnoreCase)) { _context.ObjectVars[i] = value; return true; }
        var shared = SharedVariables.For(Game);
        foreach (var scope in new[] { VariableScope.Scene, VariableScope.Global })
        {
            var vars = shared.Get(scope);
            if (vars.ContainsKey(name)) { vars[name] = value; return true; }
        }
        return false;
    }

    /// <summary>Sends a message to every block script in the scene ("when I receive").</summary>
    public void Broadcast(string message) => BlockMessageBus.For(Game).Broadcast(message);

    /// <summary>
    /// Runs a custom block of this script from C#. Arguments are converted like block inputs (numbers, strings, bools,
    /// GameObjects). A custom block that reports a value runs to completion immediately and its result is returned. Any
    /// other custom block starts like a script stack (it may wait across frames) and <see cref="BlockValue.Zero"/> is returned.
    /// Returns null when the script is not running or has no custom block with that name.
    /// </summary>
    public BlockValue? Call(string customBlock, params object?[] args)
    {
        if (_program is null || _context is null || GameObject is null) return null;
        if (!_program.Functions.TryGetValue(customBlock, out var fn))
        {
            Log.Warn("script", $"'{GameObject.Name}': block script '{_program.Document.Name}' has no custom block '{customBlock}'.");
            return null;
        }
        var exprs = new CExpr[fn.Source.Parameters.Count];
        for (int i = 0; i < exprs.Length; i++) exprs[i] = new CLiteral(i < args.Length ? ToValue(args[i]) : BlockValue.Zero);
        var invoke = new CInvoke(fn, exprs);
        var stack = new CompiledStack($"call:{fn.Source.Name}", HatEvent.None, "", fn.Source.Path, new CSeq([new CCallStmt(invoke)]));
        if (fn.Source.Returns != BlockType.None)
        {
            var saved = _context.Thread;
            var thread = new ScriptThread(stack, Enumerable.Empty<object?>().GetEnumerator(), null);
            _context.Thread = thread;
            var savedSteps = _context.Steps;
            _context.Steps = 0;
            try { return new CCallExpr(invoke).Eval(_context); }
            catch (Exception ex)
            {
                Log.Error("script", $"{GameObject.Name} ({_program.Document.Name}): custom block '{fn.Source.Name}' called from C# failed: {ex.Message}");
                return BlockValue.Zero;
            }
            finally { _context.Thread = saved; _context.Steps = savedSteps; }
        }
        _threads.Add(new ScriptThread(stack, stack.Body.Run(_context), null));
        return BlockValue.Zero;
    }

    private static BlockValue ToValue(object? o) => o switch
    {
        null => BlockValue.Zero,
        BlockValue v => v,
        bool b => BlockValue.Boolean(b),
        string s => BlockValue.Text(s),
        GameObject g => BlockValue.Object(g),
        IConvertible c when o is not char => BlockValue.Number(Convert.ToDouble(c, System.Globalization.CultureInfo.InvariantCulture)),
        _ => BlockValue.Text(o.ToString()),
    };

    public override void OnStart()
    {
        if (Game is not { } game || GameObject is null) return;
        if (Script.IsEmpty) { Log.Warn("script", $"VisualScript on '{GameObject.Name}' has no script selected."); return; }
        var lib = VisualScriptLibrary.For(game);
        _program = lib.GetCompiled(Script.Id);
        if (_program is null) { Log.Error("script", $"VisualScript on '{GameObject.Name}': no block script with id '{Script.Id}'."); return; }
        if (_program.HasErrors)
        {
            foreach (var i in _program.Issues.Where(i => i.Severity == Validation.IssueSeverity.Error)) Log.Error("script", i.ToString());
            Log.Error("script", $"Block script '{_program.Document.Name}' on '{GameObject.Name}' has errors and was not started.");
            _program = null;
            return;
        }
        foreach (var i in _program.Issues.Where(i => i.Code == VisualScriptIssueCodes.UnknownBlock && i.Severity == Validation.IssueSeverity.Warning))
            Log.Warn("script", i.ToString());
        _context = new BlockContext(this, _program);
        BlockMessageBus.For(game).Subscribe(this);
        _subscribed = true;
        StartAll(IsCopy ? HatEvent.CreatedAsCopy : HatEvent.GameStarts, null, null);
    }

    public override void OnUpdate(float deltaTime)
    {
        if (_program is null || _context is null || Game is null) return;
        var input = _context.Input;
        foreach (var s in _program.Stacks)
        {
            switch (s.Event)
            {
                case HatEvent.KeyPressed when Input.InputNames.TryParseKey(s.Argument, out var key) && input.WasKeyPressed(key):
                case HatEvent.ActionPressed when input.WasActionPressed(s.Argument):
                    Start(s, null, restart: false);
                    break;
            }
        }
        for (int i = 0; i < _threads.Count; i++)
        {
            if (GameObject?.Scene is null) return; // destroyed by its own script
            _threads[i].Step(_context, deltaTime);
        }
        _threads.RemoveAll(t => t.Done);
    }

    public override void OnDestroy()
    {
        foreach (var t in _threads) t.Stop();
        _threads.Clear();
        if (_subscribed) BlockMessageBus.For(Game).Unsubscribe(this);
        _subscribed = false;
    }

    public override void OnCollisionEnter2D(Collision2D c) { Touch(c.Other, +1); StartAll(HatEvent.Collision, c.Other, c.Other.Tag); }
    public override void OnCollisionExit2D(Collision2D c) => Touch(c.Other, -1);
    public override void OnTriggerEnter2D(Collision2D c) { Touch(c.Other, +1); StartAll(HatEvent.TriggerEnter, c.Other, c.Other.Tag); }
    public override void OnTriggerExit2D(Collision2D c) => Touch(c.Other, -1);

    internal void OnMessage(string message)
    {
        if (_program is null) return;
        foreach (var s in _program.Stacks)
            if (s.Event == HatEvent.MessageReceived && string.Equals(s.Argument, message, StringComparison.OrdinalIgnoreCase))
                Start(s, null, restart: true);
    }

    internal bool IsTouching(string tag)
    {
        foreach (var (o, count) in _touching)
            if (count > 0 && o.Scene is not null && (tag.Length == 0 || string.Equals(o.Tag, tag, StringComparison.OrdinalIgnoreCase))) return true;
        return false;
    }

    private void Touch(GameObject other, int delta)
    {
        var n = _touching.GetValueOrDefault(other) + delta;
        if (n <= 0) _touching.Remove(other); else _touching[other] = n;
    }

    private void StartAll(HatEvent hat, GameObject? other, string? tag)
    {
        if (_program is null) return;
        foreach (var s in _program.Stacks)
        {
            if (s.Event != hat) continue;
            if (tag is not null && s.Argument.Length > 0 && !string.Equals(s.Argument, tag, StringComparison.OrdinalIgnoreCase)) continue;
            Start(s, other, restart: false);
        }
    }

    private void Start(CompiledStack stack, GameObject? other, bool restart)
    {
        if (_context is null) return;
        foreach (var t in _threads)
        {
            if (t.Script != stack || t.Done) continue;
            if (!restart) return; // already running: like Scratch, don't start a second copy
            t.Stop();
        }
        _threads.Add(new ScriptThread(stack, stack.Body.Run(_context), other));
    }

    /// <summary>Copies an object (and its children) into the scene at a world position; copies run "when I start as a copy".</summary>
    internal void SpawnCopy(GameObject template, Vector2 position)
    {
        if (GameObject?.Scene is not { } scene || template.Scene != scene) return;
        if (scene.Objects.Count >= 20_000) { _context?.WarnOnce("spawn-limit", "The scene already has 20000 objects; no more copies are made."); return; }
        var clones = new SceneSerializer().CloneWithNewIds([template], scene);
        if (clones.Count == 0) return;
        var root = clones[0];
        foreach (var c in clones)
        {
            scene.Add(c, c.ParentId);
            foreach (var vs in c.GetComponents<VisualScript>()) vs.IsCopy = true;
        }
        // Place the copy's root at the world position.
        if (root.Transform is { } t)
        {
            var world = scene.GetWorldMatrix(root);
            var delta = new Vector3(position.X - world.M41, position.Y - world.M42, 0);
            if (scene.Find(root.ParentId) is { } parent && Matrix4x4.Invert(scene.GetWorldMatrix(parent), out var inv))
                delta = Vector3.TransformNormal(delta, inv);
            t.Position += delta;
        }
        root.Name = scene.UniqueName(template.Name, root.ParentId);
    }
}

/// <summary>Registers the block-scripting system with the engine.</summary>
public static class VisualScriptingModule
{
    public static void Initialize(ComponentRegistry registry)
    {
        registry.Register<VisualScript>();
        AssetDatabase.RegisterDocumentIndexer(VisualScriptLibrary.Indexer);
    }
}
