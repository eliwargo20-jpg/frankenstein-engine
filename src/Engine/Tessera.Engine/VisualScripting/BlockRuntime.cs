using System.Numerics;
using Tessera.Core;
using Tessera.Animation;
using Tessera.Debugging;
using Tessera.EntityComponentSystem;
using Tessera.Input;
using Tessera.Physics2D;
using Tessera.Physics3D;
using Tessera.SceneManagement;

namespace Tessera.VisualScripting;

// =====================================================================================================================
// Execution context
// =====================================================================================================================

/// <summary>
/// What a running block sees: the object it belongs to, engine services, and helpers shared by all block
/// implementations. One context per <see cref="VisualScript"/> component instance.
/// </summary>
public sealed class BlockContext
{
    private readonly HashSet<string> _warned = new(StringComparer.Ordinal);
    private Random? _random;

    internal BlockContext(VisualScript component, CompiledBlockScript program)
    {
        Component = component;
        Program = program;
        ObjectVars = new BlockValue[program.ObjectVariables.Count];
        ObjectShown = new bool[ObjectVars.Length];
        for (int i = 0; i < ObjectVars.Length; i++)
        {
            var variable = program.ObjectVariables[i];
            ObjectVars[i] = (component.StartValues.Get(variable.Name) is { } own && ScriptValues.Fits(variable, own) ? own : variable.Default).Fresh();
            ObjectShown[i] = program.ObjectVariables[i].Show && !component.IsCopy; // like Scratch: copies would fill the screen with boxes
        }
    }

    public VisualScript Component { get; }
    internal CompiledBlockScript Program { get; }
    internal BlockValue[] ObjectVars { get; }
    /// <summary>Which of <see cref="ObjectVars"/> are shown on the screen.</summary>
    internal bool[] ObjectShown { get; }
    internal ScriptThread? Thread { get; set; }
    /// <summary>Statements executed by the current thread this frame (runaway-loop guard).</summary>
    internal int Steps;
    /// <summary>Set each time a script goes on, because that decides on which program thread it runs.</summary>
    internal BlockMemory Memory = BlockMemory.Here;
    /// <summary>How long the script waits after a <see cref="WaitSecondsSignal"/>.</summary>
    internal double WaitSeconds;

    private BlockDebugger? _debugger;
    private bool _debuggerLooked;

    /// <summary>The game's block debugger, or null when none is attached (the usual case: then blocks run with no checks).</summary>
    internal BlockDebugger? Debugger
    {
        get
        {
            if (!_debuggerLooked && Game is { } g) { _debugger = g.Get<BlockDebugger>(); _debuggerLooked = true; }
            return _debugger;
        }
    }

    public GameObject Self => Component.GameObject!;
    public Scene Scene => Self.Scene!;
    public GameServices? Game => Component.Game;
    public IInput Input => Game?.Input ?? NullInput.Instance;
    /// <summary>The object that started the current script by a collision or touch, if any.</summary>
    public GameObject? EventOther => Thread?.EventOther;
    /// <summary>The collision or touch that started the current script, if any (where and which way it was hit).</summary>
    public BlockContact? EventContact => Thread?.EventContact;
    /// <summary>The value that came with the message that started the current script.</summary>
    public BlockValue MessageValue => Thread?.MessageValue ?? BlockValue.EmptyText;
    /// <summary>The object that sent the message that started the current script, if any.</summary>
    public GameObject? MessageSender => Thread?.MessageSender;
    /// <summary>The copy this script made last, if any.</summary>
    public GameObject? LastCopy { get; internal set; }

    public EntityComponentSystem.Transform? Transform => Self.Transform;
    public Rigidbody2D? Body => Self.GetComponent<Rigidbody2D>();
    public SpriteRenderer? Sprite => Self.GetComponent<SpriteRenderer>();
    public Rendering3D.MeshRenderer? Mesh => Self.GetComponent<Rendering3D.MeshRenderer>();
    public Rendering2D.TextRenderer? Text => Self.GetComponent<Rendering2D.TextRenderer>();
    public IAnimationPlayer? Animator
    {
        get
        {
            var components = Self.Components; // no foreach: over an interface it makes garbage each time
            for (int i = 0; i < components.Count; i++) if (components[i] is IAnimationPlayer p) return p;
            WarnOnce("animator", $"'{Self.Name}' has no SpriteAnimator or ModelAnimator, so animation blocks do nothing.");
            return null;
        }
    }

    /// <summary>+1 when the sprite faces right, -1 when it is flipped (faces left).</summary>
    public float Facing => Sprite?.FlipX == true ? -1f : 1f;

    /// <summary>World position of this object (x, y).</summary>
    public Vector2 Position => WorldPositionOf(Self);

    public Vector2 WorldPositionOf(GameObject o)
    {
        if (o.Scene is not { } s) return Vector2.Zero;
        var m = s.GetWorldMatrix(o);
        return new Vector2(m.M41, m.M42);
    }

    /// <summary>Moves this object by a world-space offset (converted to local space when it has a parent).</summary>
    public void MoveBy(float dx, float dy)
    {
        if (Transform is not { } t || !float.IsFinite(dx) || !float.IsFinite(dy)) return;
        var delta = new Vector3(dx, dy, 0);
        if (Self.ParentId is not null && Matrix4x4.Invert(Scene.GetParentMatrix(Self), out var inv))
            delta = Vector3.TransformNormal(delta, inv);
        t.Position += delta;
    }

    /// <summary>Places this object at a world position.</summary>
    public void SetPosition(float x, float y)
    {
        var p = Position;
        MoveBy(x - p.X, y - p.Y);
    }

    public Rigidbody2D? RequireBody()
    {
        var rb = Body;
        if (rb is null)
            WarnOnce("body", Body3D is not null ? "This physics block only works with a 2D body (Rigidbody2D). This object has a 3D body."
                : Is3D ? $"'{Self.Name}' has no Rigidbody3D, so physics blocks do nothing. Add a Rigidbody3D and a 3D collider."
                : $"'{Self.Name}' has no Rigidbody2D, so physics blocks do nothing. Add a Rigidbody2D and a collider.");
        return rb;
    }

    public Rigidbody3D? Body3D => Self.GetComponent<Rigidbody3D>();
    public bool Is3D => Self.Scene?.Dimension == SceneDimension.ThreeD;

    /// <summary>
    /// How much of a physics step this frame is. Scripts run once per frame, but physics in fixed steps, and a step adds up all forces
    /// it was given. Times this, a force in "forever" pushes equally hard at 30, 60 and 144 frames per second.
    /// </summary>
    public float ForceShare => Game?.Time is { FixedDeltaTime: > 0 } t ? t.DeltaTime / t.FixedDeltaTime : 1;

    /// <summary>The last ray this script cast, if it hit something, and how far it went.</summary>
    public (RaycastHit3D? Hit, float Distance) Ray { get; private set; }

    public void CastRay(Vector3 from, Vector3 direction, float most, GameObject? ignore)
    {
        most = float.IsFinite(most) ? MathF.Max(0, most) : 0;
        if (Game?.Physics3D is not { } world) { WarnOnce("ray", "Rays need a 3D scene. In a 2D scene use \"distance to wall\"."); Ray = (null, most); return; }
        var hit = world.Raycast(from, direction, most, ignore: ignore);
        Ray = (hit, hit?.Distance ?? most);
    }

    public Vector2 MouseWorld => Game is { } g ? g.ScreenToWorld(Scene, Input.MousePosition) : Vector2.Zero;

    /// <summary>The object a value refers to: an object value, or an object found by id, then by name. "me" is this object, unless one has that name.</summary>
    public GameObject? Resolve(BlockValue v)
    {
        if (v.AsObject() is { } o) return o.Scene == Scene ? o : null; // a game variable may still hold an object of the scene before
        var key = v.AsText();
        if (key.Length == 0) return null;
        var found = Scene.Find(key) ?? Scene.FindByName(key);
        if (found is null && key.Equals("me", StringComparison.OrdinalIgnoreCase)) return Self;
        if (found is null) WarnOnce("find:" + key, $"No object named or with id '{key}' in the scene.");
        return found;
    }

    /// <summary>Uniform random number; whole numbers when both ends are whole. Seeded per object so scripted runs repeat.</summary>
    public double RandomBetween(double a, double b)
    {
        var shared = SharedVariables.For(Game);
        var random = shared.Random ?? (_random ??= new Random(StableSeed(Self.Id + "/" + Component.Id + (shared.ScenesBefore > 0 ? "/" + shared.ScenesBefore : ""))));
        if (a > b) (a, b) = (b, a);
        if (a == Math.Floor(a) && b == Math.Floor(b) && b - a < int.MaxValue)
            return a + random.Next(0, (int)(b - a) + 1);
        return a + random.NextDouble() * (b - a);
    }

    internal static int StableSeed(string s)
    {
        unchecked
        {
            int h = 17;
            foreach (var ch in s) h = h * 31 + ch;
            return h;
        }
    }

    public void Broadcast(string message) => Broadcast(message, BlockValue.Nothing);

    /// <summary>Sends a message with a value to every script.</summary>
    public void Broadcast(string message, BlockValue value) => BlockMessageBus.For(Game).Broadcast(message, value, Self);

    public bool IsTouching(string tag) => Component.IsTouching(tag);

    /// <summary>
    /// Adds a joint from this object to <paramref name="target"/> (null = pinned to the world where this object is now).
    /// Needs a Dynamic or Kinematic Rigidbody2D; warns and returns null otherwise.
    /// </summary>
    public T? AddJoint<T>(GameObject? target) where T : Joint2D, new()
    {
        if (RequireBody() is not { } rb) return null;
        if (rb.BodyType == BodyType2D.Static)
        {
            WarnOnce("joint-static", $"'{Self.Name}' has a Static Rigidbody2D, so a joint can't move it. Make it Dynamic.");
            return null;
        }
        if (ReferenceEquals(target, Self))
        {
            WarnOnce("joint-self", $"'{Self.Name}' can't be joined to itself.");
            return null;
        }
        var joint = new T { ConnectedBody = target is null ? EntityRef.None : new EntityRef(target.Id) };
        Self.AddComponent(joint);
        return joint;
    }

    /// <summary>Removes every joint on this object. Returns how many were removed.</summary>
    public int RemoveJoints()
    {
        var joints = Self.GetComponents<Joint2D>().ToList();
        foreach (var j in joints) Self.RemoveComponent(j);
        return joints.Count;
    }

    public void SpawnCopy(GameObject template, Vector2 position) => Component.SpawnCopy(template, position);

    /// <summary>Copies an object to a place. A z that is not a number keeps the depth of the original.</summary>
    public void SpawnCopy(GameObject template, Vector3 position) => Component.SpawnCopy(template, position);

    public void SpawnPrefab(string prefab, Vector3 position)
    {
        if (Prefabs.Prefab.Spawn(Scene, prefab, position) is { } made) LastCopy = made;
        else WarnOnce("prefab:" + prefab, $"There is no prefab named '{prefab}', or the scene is full. Check the name under Assets > Prefabs.");
    }

    public void DestroySelf()
    {
        Thread?.Stop();
        Scene.Remove(Self.Id);
    }

    /// <summary>Logs a warning once per key per object, so a block running every frame doesn't flood the console.</summary>
    public void WarnOnce(string key, string message)
    {
        if (_warned.Add(key)) Log.Warn("script", $"{Self.Name}: {message}");
    }

    /// <inheritdoc cref="WarnOnce(string, string)"/>
    public void WarnOnce(string key, [System.Runtime.CompilerServices.InterpolatedStringHandlerArgument("", "key")] ref WarningText message)
    {
        if (!HasWarned(key)) WarnOnce(key, message.Finish());
    }

    internal bool HasWarned(string key) => _warned.Contains(key);

    // ---- variables -------------------------------------------------------------------------------------------

    internal Dictionary<string, BlockValue> Shared(VariableScope scope) => SharedVariables.For(Game).Get(scope);
}

/// <summary>The hit or touch that started a script, in 2D (z is 0) or 3D.</summary>
/// <param name="Normal">Which way the hit pushed this object.</param>
/// <param name="RelativeVelocity">How fast this object came at the other one.</param>
public readonly record struct BlockContact(Vector3 Normal, Vector3 Point, Vector3 RelativeVelocity);

/// <summary>Scene- and game-wide variable storage, shared by all block scripts of the playing scene. The next scene gets the game-wide part.</summary>
public sealed class SharedVariables : ISceneService
{
    private readonly Dictionary<string, BlockValue> _scene = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, BlockValue> _global = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SharedVariables Fallback = new();

    internal Dictionary<string, BlockValue> Get(VariableScope scope) => scope == VariableScope.Global ? _global : _scene;

    /// <summary>How many scenes were played before this one, so a scene that is played again gets other random numbers.</summary>
    internal int ScenesBefore { get; private set; }

    /// <inheritdoc />
    public object ForNextScene()
    {
        var next = new SharedVariables { Random = Random, ScenesBefore = ScenesBefore + 1 };
        foreach (var (name, value) in _global) next._global[name] = value;
        // A game variable nobody changed yet keeps its start value too, whatever the scripts of the next scene say.
        foreach (var (name, scope) in _scopes)
            if (scope == VariableScope.Global && !_global.ContainsKey(name) && _defaults.TryGetValue(name, out var start)) next._global[name] = start.Fresh();
        next._shown.AddRange(_shown.Where(s => s.Scope == VariableScope.Global));
        next._shownOnce.UnionWith(_shownOnce.Where(s => s.Item1 == VariableScope.Global));
        return next;
    }

    /// <summary>Set by "start random numbers at": from then on all objects share these random numbers.</summary>
    internal Random? Random { get; set; }

    private readonly Dictionary<string, BlockValue> _defaults = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Remembers start values, so texts can show a variable before any script has changed it.</summary>
    internal void Declare(CompiledBlockScript program)
    {
        foreach (var (name, value) in program.SharedDefaults) _defaults.TryAdd(name, value);
        foreach (var v in program.Document.Variables) if (v.Scope != VariableScope.Object) _scopes.TryAdd(v.Name, v.Scope);
        // Only the first time: an object that appears later must not bring back a box the game has hidden.
        foreach (var v in program.Document.Variables)
            if (v.Scope != VariableScope.Object && v.Show && _shownOnce.Add((v.Scope, v.Name.ToLowerInvariant()))) Show(v.Scope, v.Name, true);
    }

    private readonly Dictionary<string, VariableScope> _scopes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Changes a scene variable, else a game variable. False when no running script declares the name, or when it is a list or dictionary.</summary>
    internal bool Set(string name, BlockValue value)
    {
        if (Find(name) is not { IsContainer: false }) return false;
        Store(name)[name] = value;
        return true;
    }

    /// <summary>Where a variable's current value is kept: with the scene, or with the whole game.</summary>
    internal Dictionary<string, BlockValue> Store(string name) =>
        _scene.ContainsKey(name) ? _scene : _global.ContainsKey(name) ? _global : Get(_scopes.GetValueOrDefault(name, VariableScope.Scene));

    /// <summary>Like <see cref="Find"/>, but a list or dictionary that is still at its start value becomes the game's own, so changes to it stay.</summary>
    internal BlockValue? Live(string name)
    {
        if (Find(name) is not { IsContainer: true } v) return Find(name);
        var store = Store(name);
        return store.TryGetValue(name, out var own) ? own : store[name] = v.Fresh();
    }

    private readonly HashSet<(VariableScope, string)> _shownOnce = new();
    private readonly List<(VariableScope Scope, string Name)> _shown = new();

    /// <summary>Shows or hides a scene or game variable on the screen.</summary>
    internal void Show(VariableScope scope, string name, bool show)
    {
        int i = _shown.FindIndex(s => s.Scope == scope && string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
        if (show && i < 0) _shown.Add((scope, name));
        else if (!show && i >= 0) _shown.RemoveAt(i);
    }

    /// <summary>The scene and game variables shown on the screen, with their current values.</summary>
    internal IEnumerable<(string Name, BlockValue Value)> Shown() =>
        _shown.Select(s => (s.Name, Get(s.Scope).TryGetValue(s.Name, out var v) || _defaults.TryGetValue(s.Name, out v) ? v : BlockValue.Zero));

    /// <summary>Current value of a scene variable, else a game variable, or null when no running script declares the name.</summary>
    internal BlockValue? Find(string name) =>
        _scene.TryGetValue(name, out var v) || _global.TryGetValue(name, out v) || _defaults.TryGetValue(name, out v) ? v : null;

    /// <summary>Every scene or game variable a running script declared, with its current value (for the debugger).</summary>
    internal IEnumerable<(string Name, BlockValue Value)> All(VariableScope scope)
    {
        var live = Get(scope);
        foreach (var (name, value) in live) yield return (name, value);
        if (scope == VariableScope.Scene)
            foreach (var (name, value) in _defaults)
                if (!_scene.ContainsKey(name) && !_global.ContainsKey(name)) yield return (name, value);
    }

    /// <summary>Reads a scene or global variable (for tests, debugging and C# interop).</summary>
    public BlockValue Read(string name, VariableScope scope = VariableScope.Scene) => Get(scope).GetValueOrDefault(name, BlockValue.Zero);

    internal static SharedVariables For(GameServices? game)
    {
        if (game is null) return Fallback;
        var s = game.Get<SharedVariables>();
        if (s is null) { s = new SharedVariables(); game.Register(s); }
        return s;
    }
}

/// <summary>Delivers broadcast messages to every running block script.</summary>
public sealed class BlockMessageBus : ISceneService
{
    private readonly List<VisualScript> _listeners = new();
    private static readonly BlockMessageBus Fallback = new();

    internal void Subscribe(VisualScript s) { if (!_listeners.Contains(s)) _listeners.Add(s); }
    internal void Unsubscribe(VisualScript s) => _listeners.Remove(s);

    /// <summary>Starts every "when I receive" script for <paramref name="message"/> (case-insensitive).</summary>
    public void Broadcast(string message) => Broadcast(message, BlockValue.Nothing, null);

    internal void Broadcast(string message, BlockValue value, GameObject? sender)
    {
        // A copy, because a script can add and remove listeners.
        int count = _listeners.Count;
        var all = System.Buffers.ArrayPool<VisualScript>.Shared.Rent(count);
        _listeners.CopyTo(all);
        try { for (int i = 0; i < count; i++) all[i].OnMessage(message, value, sender); }
        finally { System.Buffers.ArrayPool<VisualScript>.Shared.Return(all, clearArray: true); }
    }

    internal static BlockMessageBus For(GameServices? game)
    {
        if (game is null) return Fallback;
        var b = game.Get<BlockMessageBus>();
        if (b is null) { b = new BlockMessageBus(); game.Register(b); }
        return b;
    }
}

// =====================================================================================================================
// Coroutine threads
// =====================================================================================================================

internal sealed class NextFrameSignal { public static readonly NextFrameSignal Instance = new(); }
/// <summary>Wait for <see cref="BlockContext.WaitSeconds"/>.</summary>
internal sealed class WaitSecondsSignal
{
    private static readonly WaitSecondsSignal Instance = new();
    /// <summary>The signal for this many seconds, or for the next frame when there is nothing to wait for.</summary>
    public static object For(BlockContext c, double seconds)
    {
        c.WaitSeconds = seconds;
        return seconds > 0 ? Instance : NextFrameSignal.Instance;
    }
}
internal sealed class WaitUntilSignal(CExpr condition) { public readonly CExpr Condition = condition; }

/// <summary>Thrown when a script runs too many blocks in one frame without waiting (runaway loop or recursion).</summary>
internal sealed class BlockBudgetException(string message) : Exception(message);

/// <summary>A block raised an exception; carries the block's JSON path for the error message.</summary>
internal sealed class BlockRuntimeException(string path, Exception inner) : Exception(inner.Message, inner)
{
    public string Path { get; } = path;
}

/// <summary>The game was stopped while a script was paused at a breakpoint: that script ends quietly.</summary>
internal sealed class DebugStopException() : Exception("The game was stopped in the debugger.");

/// <summary>A call frame of a custom block: parameter + local variable slots and the return state.</summary>
internal sealed class Frame(int slots)
{
    public readonly BlockValue[] Slots = new BlockValue[slots];
    public BlockValue ReturnValue = BlockValue.Zero;
    public bool Returning;
}

/// <summary>One running script stack (Scratch "thread"): a stack of nested iterators plus its wait state.</summary>
internal sealed class ScriptThread
{
    private readonly Stack<IEnumerator<object?>> _stack = new();
    private double _waitRemaining;
    private CExpr? _waitUntil;

    public ScriptThread(CompiledStack script, IEnumerator<object?> body, GameObject? other)
    {
        Script = script;
        EventOther = other;
        _stack.Push(body);
    }

    public CompiledStack Script { get; }
    public GameObject? EventOther { get; }
    /// <summary>The collision or touch that started this thread, if any.</summary>
    public BlockContact? EventContact { get; init; }
    public BlockValue MessageValue { get; init; } = BlockValue.EmptyText;
    public GameObject? MessageSender { get; init; }
    /// <summary>False until the first block runs.</summary>
    public bool Begun { get; private set; }
    public readonly Stack<Frame> Frames = new();
    public bool Stopped { get; private set; }
    public bool Done => Stopped || _stack.Count == 0;
    /// <summary>The sound this thread waits for ("play sound until done"), or 0.</summary>
    public int Sound;
    /// <summary>The statement this thread ran last (kept only while a debugger is attached).</summary>
    public CStmt? At;
    /// <summary>True while the thread waits (seconds or "wait until").</summary>
    public bool IsWaiting => _waitRemaining > 0 || _waitUntil is not null;

    public void Stop() => Stopped = true;

    /// <summary>Runs the thread until it waits, yields a frame, or ends. Returns false when it has finished.</summary>
    public bool Step(BlockContext ctx, double dt)
    {
        if (Done) return false;
        if (_waitRemaining > 0)
        {
            _waitRemaining -= dt;
            if (_waitRemaining > 0) return true;
        }
        Begun = true;
        ctx.Thread = this;
        ctx.Steps = 0;
        ctx.Memory = BlockMemory.Here;
        try
        {
            if (_waitUntil is { } cond)
            {
                if (!cond.Eval(ctx).AsBool()) return true;
                _waitUntil = null;
            }
            while (_stack.Count > 0 && !Stopped)
            {
                var top = _stack.Peek();
                if (!top.MoveNext())
                {
                    _stack.Pop();
                    continue;
                }
                switch (top.Current)
                {
                    case IEnumerator<object?> nested: _stack.Push(nested); continue;
                    case WaitSecondsSignal: _waitRemaining = ctx.WaitSeconds; return true;
                    case WaitUntilSignal u:
                        if (u.Condition.Eval(ctx).AsBool()) continue;
                        _waitUntil = u.Condition;
                        return true;
                    case NextFrameSignal: return true;
                }
            }
        }
        catch (DebugStopException)
        {
            Stopped = true;
        }
        catch (BlockBudgetException ex)
        {
            Log.Error("script", $"{ctx.Self.Name} ({ctx.Program.Document.Name}, {Script.Path}): {ex.Message} The script was stopped.");
            ctx.Debugger?.ReportError(ctx, At?.Path ?? Script.Path, ex.Message + " The script was stopped.");
            Stopped = true;
        }
        catch (BlockRuntimeException ex)
        {
            Log.Error("script", $"{ctx.Self.Name} ({ctx.Program.Document.Name}, {ex.Path}): {ex.Message}. The script was stopped.");
            ctx.Debugger?.ReportError(ctx, ex.Path, ex.Message + ". The script was stopped.");
            Stopped = true;
        }
        catch (Exception ex)
        {
            Log.Error("script", $"{ctx.Self.Name} ({ctx.Program.Document.Name}, {Script.Path}): {ex.Message}. The script was stopped.");
            ctx.Debugger?.ReportError(ctx, At?.Path ?? Script.Path, ex.Message + ". The script was stopped.");
            Stopped = true;
        }
        finally { ctx.Thread = null; }
        return !Done;
    }
}

// =====================================================================================================================
// Compiled nodes
// =====================================================================================================================

/// <summary>A compiled value block.</summary>
internal abstract class CExpr
{
    public abstract BlockValue Eval(BlockContext c);
}

/// <summary>A compiled statement. Statements that can't wait run directly (<see cref="Exec"/>) without iterator overhead.</summary>
internal abstract class CStmt
{
    /// <summary>True when the statement can pause the script (wait, loops outside instant functions, calls that can wait).</summary>
    public bool CanYield;
    public string Path = "";

    public abstract void Exec(BlockContext c);

    /// <summary>
    /// Runs the statement as far as it goes at once. Null when it is finished; otherwise what the script does next: wait for a
    /// signal, or go through the rest that this returns.
    /// </summary>
    public virtual object? Start(BlockContext c)
    {
        Exec(c);
        return null;
    }

    /// <summary>True when the current thread was stopped or the current custom block is returning.</summary>
    protected static bool Unwinding(BlockContext c) =>
        c.Thread is { } t && (t.Stopped || (t.Frames.Count > 0 && t.Frames.Peek().Returning));

    /// <summary>Whether a loop lets the game draw a frame after this turn.</summary>
    protected static bool WaitsAfterTurn(BlockContext c, LoopTurns turns) =>
        turns == LoopTurns.OnePerFrame || (turns == LoopTurns.Fast && c.Steps >= BlockLimits.FastStepsPerFrame);

    protected void Count(BlockContext c)
    {
        if (++c.Steps > BlockLimits.MaxStepsPerFrame)
            throw new BlockBudgetException($"More than {BlockLimits.MaxStepsPerFrame} blocks ran in one frame without waiting (endless loop or recursion?).");
    }
}

/// <summary>Runtime limits.</summary>
public static class BlockLimits
{
    /// <summary>Blocks one script may run in a single frame before it is stopped as a runaway loop.</summary>
    public const int MaxStepsPerFrame = 200_000;
    /// <summary>Blocks after which a fast loop goes on in the next frame. It is a number of blocks and not a time, so a game does the same on every computer.</summary>
    public const int FastStepsPerFrame = 20_000;
    /// <summary>Maximum custom-block call depth (recursion).</summary>
    public const int MaxCallDepth = 256;
}

internal sealed class CLiteral(BlockValue value) : CExpr
{
    public readonly BlockValue Value = value;
    public override BlockValue Eval(BlockContext c) => Value;
}

/// <summary>The inputs of a block for one run.</summary>
internal static class Inputs
{
    public static BlockValue[] Of(BlockContext c, BlockDefinition def, CExpr[] args)
    {
        // Another array for each run: a custom block can come back to the same place by calling itself.
        var values = def.LetsGoOfInputs ? c.Memory.Rent(args.Length) : args.Length == 0 ? [] : new BlockValue[args.Length];
        for (int i = 0; i < args.Length; i++) values[i] = args[i].Eval(c);
        return values;
    }

    public static void Done(BlockContext c, BlockDefinition def, BlockValue[] values)
    {
        if (def.LetsGoOfInputs) c.Memory.Return(values);
    }
}

internal sealed class CCall(BlockDefinition def, CExpr[] args, string path) : CExpr
{
    public override BlockValue Eval(BlockContext c)
    {
        var values = Inputs.Of(c, def, args);
        try
        {
            var result = def.Evaluate!(c, values);
            Inputs.Done(c, def, values);
            return result;
        }
        catch (Exception ex) when (ex is not BlockBudgetException and not BlockRuntimeException and not DebugStopException) { throw new BlockRuntimeException(path, ex); }
    }
}

/// <summary>A simple statement that then waits for the number of seconds in one of its inputs.</summary>
internal sealed class CTimed(BlockDefinition def, CExpr[] args, int secondsIndex) : CStmt
{
    public override void Exec(BlockContext c) { } // never reached: CanYield is true
    public override object? Start(BlockContext c)
    {
        Count(c);
        var values = Inputs.Of(c, def, args);
        try { def.Execute!(c, values); }
        catch (Exception ex) when (ex is not BlockBudgetException and not BlockRuntimeException and not DebugStopException) { throw new BlockRuntimeException(Path, ex); }
        var s = values[secondsIndex].AsNumber();
        Inputs.Done(c, def, values);
        return WaitSecondsSignal.For(c, s);
    }
}

/// <summary>A simple statement that then waits while <see cref="BlockDefinition.WaitWhile"/> is true.</summary>
internal sealed class CWaitWhile(BlockDefinition def, CExpr[] args) : CStmt
{
    private sealed class Done(BlockDefinition def, BlockValue[] values) : CExpr
    {
        public override BlockValue Eval(BlockContext c) => BlockValue.Boolean(!def.WaitWhile!(c, values));
    }

    public override void Exec(BlockContext c) { } // never reached: CanYield is true
    public override object? Start(BlockContext c)
    {
        Count(c);
        var values = new BlockValue[args.Length]; // its own: they are looked at again in every frame until the end
        for (int i = 0; i < args.Length; i++) values[i] = args[i].Eval(c);
        try { def.Execute!(c, values); }
        catch (Exception ex) when (ex is not BlockBudgetException and not BlockRuntimeException and not DebugStopException) { throw new BlockRuntimeException(Path, ex); }
        return new WaitUntilSignal(new Done(def, values));
    }
}

internal sealed class CSimple(BlockDefinition def, CExpr[] args) : CStmt
{
    public override void Exec(BlockContext c)
    {
        Count(c);
        var values = Inputs.Of(c, def, args);
        try { def.Execute!(c, values); }
        catch (Exception ex) when (ex is not BlockBudgetException and not BlockRuntimeException and not DebugStopException) { throw new BlockRuntimeException(Path, ex); }
        Inputs.Done(c, def, values);
    }
}

internal sealed class CSeq : CStmt
{
    public readonly CStmt[] Items;
    public CSeq(CStmt[] items) { Items = items; CanYield = items.Any(i => i.CanYield); }

    public override void Exec(BlockContext c)
    {
        var debugger = c.Debugger;
        foreach (var s in Items)
        {
            debugger?.Before(c, s);
            s.Exec(c);
            if (Unwinding(c)) return;
        }
    }

    public override object? Start(BlockContext c)
    {
        if (CanYield) return Run(c);
        Exec(c);
        return null;
    }

    public Turn Run(BlockContext c) => new(this, c);

    /// <summary>One way through the statements, with waiting. A loop uses the same one again for each turn.</summary>
    internal sealed class Turn(CSeq seq, BlockContext c) : IEnumerator<object?>
    {
        private int _next;
        private bool _waited;

        public object? Current { get; private set; }

        public bool MoveNext()
        {
            var debugger = c.Debugger;
            while (true)
            {
                if (_waited && Unwinding(c)) return false;
                if (_next == seq.Items.Length) return false;
                var s = seq.Items[_next++];
                debugger?.Before(c, s);
                Current = s.Start(c);
                _waited = true;
                if (Current is not null) return true;
            }
        }

        public void Reset()
        {
            _next = 0;
            _waited = false;
            Current = null;
        }

        public void Dispose() { }
    }
}

internal sealed class CIf : CStmt
{
    private readonly CExpr _cond;
    private readonly CSeq _then;
    private readonly CSeq? _else;

    public CIf(CExpr cond, CSeq then, CSeq? @else)
    {
        _cond = cond; _then = then; _else = @else;
        CanYield = then.CanYield || (@else?.CanYield ?? false);
    }

    public override void Exec(BlockContext c)
    {
        Count(c);
        if (_cond.Eval(c).AsBool()) _then.Exec(c);
        else _else?.Exec(c);
    }

    public override object? Start(BlockContext c)
    {
        Count(c);
        return (_cond.Eval(c).AsBool() ? _then : _else)?.Start(c);
    }
}

/// <summary>When a loop lets the game draw the next frame.</summary>
internal enum LoopTurns
{
    /// <summary>After every turn.</summary>
    OnePerFrame,
    /// <summary>Only after so many blocks that the game would stutter (<see cref="BlockLimits.FastStepsPerFrame"/>).</summary>
    Fast,
    /// <summary>Never: inside an instant custom block.</summary>
    AtOnce,
}

/// <summary>repeat / repeat until / forever. <see cref="LoopTurns"/> says when a repeat waits for the next frame.</summary>
internal sealed class CLoop : CStmt
{
    public enum Kind { Times, Until, Forever }
    private readonly Kind _kind;
    private readonly CExpr? _arg;
    private readonly CSeq _body;
    private readonly LoopTurns _turns;

    public CLoop(Kind kind, CExpr? arg, CSeq body, LoopTurns turns)
    {
        _kind = kind; _arg = arg; _body = body;
        _turns = turns;
        CanYield = turns != LoopTurns.AtOnce || body.CanYield;
    }

    public override void Exec(BlockContext c)
    {
        Count(c);
        if (_kind == Kind.Times)
        {
            var n = Math.Round(_arg!.Eval(c).AsNumber());
            for (double i = 0; i < n; i++)
            {
                Count(c);
                _body.Exec(c);
                if (Unwinding(c)) return;
            }
        }
        else
        {
            while (_kind == Kind.Forever || !_arg!.Eval(c).AsBool())
            {
                Count(c);
                _body.Exec(c);
                if (Unwinding(c)) return;
            }
        }
    }

    public override object? Start(BlockContext c)
    {
        if (CanYield) return Run(c);
        Exec(c);
        return null;
    }

    private IEnumerator<object?> Run(BlockContext c)
    {
        Count(c);
        CSeq.Turn? turn = null;
        double n = _kind == Kind.Times ? Math.Round(_arg!.Eval(c).AsNumber()) : double.PositiveInfinity;
        for (double i = 0; i < n; i++)
        {
            if (_kind == Kind.Until && _arg!.Eval(c).AsBool()) yield break;
            Count(c);
            if (_body.CanYield)
            {
                if (turn is null) turn = _body.Run(c);
                else turn.Reset();
                yield return turn;
            }
            else _body.Exec(c);
            if (Unwinding(c)) yield break;
            if (WaitsAfterTurn(c, _turns)) yield return NextFrameSignal.Instance;
        }
    }
}

/// <summary>
/// "for each item in list": sets the item variable to every item in turn and runs the body. It walks a copy of the list
/// taken when the loop starts, so adding or deleting items inside the loop can't make it skip items or never end.
/// It waits for the next frame like "repeat".
/// </summary>
internal sealed class CForEach : CStmt
{
    private readonly VarRef _item;
    private readonly VarRef _list;
    private readonly CSeq _body;
    private readonly LoopTurns _turns;

    public CForEach(VarRef item, VarRef list, CSeq body, LoopTurns turns)
    {
        _item = item; _list = list; _body = body;
        _turns = turns;
        CanYield = turns != LoopTurns.AtOnce || body.CanYield;
    }

    private BlockValue[] Items(BlockContext c) => _list.Get(c).AsList()?.Items.ToArray() ?? [];

    public override void Exec(BlockContext c)
    {
        Count(c);
        foreach (var item in Items(c))
        {
            Count(c);
            _item.Set(c, item);
            _body.Exec(c);
            if (Unwinding(c)) return;
        }
    }

    public override object? Start(BlockContext c)
    {
        if (CanYield) return Run(c);
        Exec(c);
        return null;
    }

    private IEnumerator<object?> Run(BlockContext c)
    {
        Count(c);
        CSeq.Turn? turn = null;
        foreach (var item in Items(c))
        {
            Count(c);
            _item.Set(c, item);
            if (_body.CanYield)
            {
                if (turn is null) turn = _body.Run(c);
                else turn.Reset();
                yield return turn;
            }
            else _body.Exec(c);
            if (Unwinding(c)) yield break;
            if (WaitsAfterTurn(c, _turns)) yield return NextFrameSignal.Instance;
        }
    }
}

internal sealed class CWait(CExpr seconds) : CStmt
{
    public override void Exec(BlockContext c) { } // never reached: CanYield is true
    public override object? Start(BlockContext c) => WaitSecondsSignal.For(c, seconds.Eval(c).AsNumber());
}

internal sealed class CWaitUntil(CExpr condition) : CStmt
{
    private readonly WaitUntilSignal _signal = new(condition);
    public override void Exec(BlockContext c) { }
    public override object? Start(BlockContext c) => _signal;
}

internal sealed class CStop : CStmt
{
    public override void Exec(BlockContext c) => c.Thread?.Stop();
}

// ---- variables ------------------------------------------------------------------------------------------------

/// <summary>Where a compiled variable reference points.</summary>
internal readonly record struct VarRef(VariableScope Scope, int Slot, string Name, bool IsLocal)
{
    public BlockValue Get(BlockContext c)
    {
        if (IsLocal) return c.Thread is { } t && t.Frames.Count > 0 ? t.Frames.Peek().Slots[Slot] : BlockValue.Zero;
        if (Scope == VariableScope.Object) return c.ObjectVars[Slot];
        var shared = c.Shared(Scope);
        if (shared.TryGetValue(Name, out var value)) return value;
        value = c.Program.SharedDefaults.GetValueOrDefault(Name, BlockValue.Zero);
        if (value.IsContainer) shared[Name] = value = value.Fresh(); // every script must change the same one
        return value;
    }

    public void Set(BlockContext c, BlockValue v)
    {
        if (IsLocal) { if (c.Thread is { } t && t.Frames.Count > 0) t.Frames.Peek().Slots[Slot] = v; return; }
        if (Scope == VariableScope.Object) { c.ObjectVars[Slot] = v; return; }
        c.Shared(Scope)[Name] = v;
    }
}

internal sealed class CGetVar(VarRef v) : CExpr
{
    // A list or dictionary used as a value is its text at this moment, so nothing outside its own blocks can change it.
    public override BlockValue Eval(BlockContext c) => v.Get(c) is var x && x.IsContainer ? BlockValue.Text(x.AsText()) : x;
}

/// <summary>
/// The {list} or {dictionary} argument of a list or dictionary block: the container itself, or a warning when another
/// script stores something else under this name.
/// </summary>
internal sealed class CGetContainer(VarRef v, BlockType want) : CExpr
{
    public override BlockValue Eval(BlockContext c)
    {
        var value = v.Get(c);
        if (value.Type != want)
        {
            var kind = want == BlockType.List ? "list" : "dictionary";
            c.WarnOnce(kind + ":" + v.Name, $"'{v.Name}' is a {kind} here, but another script uses it as something else. Rename one of them.");
        }
        return value;
    }
}

internal sealed class CSetVar(VarRef v, CExpr value, bool change) : CStmt
{
    public override void Exec(BlockContext c)
    {
        Count(c);
        var x = value.Eval(c);
        v.Set(c, change ? BlockValue.Number(v.Get(c).AsNumber() + x.AsNumber()) : x);
    }
}

internal sealed class CGetParam(int slot) : CExpr
{
    public override BlockValue Eval(BlockContext c) =>
        c.Thread is { } t && t.Frames.Count > 0 ? t.Frames.Peek().Slots[slot] : BlockValue.Zero;
}

// ---- custom blocks (functions) -----------------------------------------------------------------------------------

/// <summary>A compiled custom block. Bodies are filled in after all functions are declared (so they can call each other).</summary>
internal sealed class CompiledFunction(BlockFunction source, int slots, bool instant)
{
    public readonly BlockFunction Source = source;
    public readonly int Slots = slots;
    public readonly bool Instant = instant;
    public BlockValue[] LocalDefaults = [];
    public CSeq Body = new([]);
}

internal sealed class CInvoke
{
    private readonly CompiledFunction _fn;
    private readonly CExpr[] _args;

    public CInvoke(CompiledFunction fn, CExpr[] args) { _fn = fn; _args = args; }

    public Frame Enter(BlockContext c)
    {
        var t = c.Thread ?? throw new InvalidOperationException("Custom blocks need a running script.");
        if (t.Frames.Count >= BlockLimits.MaxCallDepth)
            throw new BlockBudgetException($"Custom blocks called each other more than {BlockLimits.MaxCallDepth} levels deep (endless recursion?).");
        var f = c.Memory.RentFrame(_fn.Slots);
        for (int i = 0; i < _args.Length; i++) f.Slots[i] = _args[i].Eval(c); // evaluated in the caller's frame
        for (int i = 0; i < _fn.LocalDefaults.Length; i++) f.Slots[_args.Length + i] = _fn.LocalDefaults[i].Fresh();
        t.Frames.Push(f);
        return f;
    }

    public void Exit(BlockContext c) { if (c.Thread is { } t && t.Frames.Count > 0) c.Memory.Return(t.Frames.Pop()); }

    public CompiledFunction Function => _fn;
}

internal sealed class CCallStmt : CStmt
{
    private readonly CInvoke _invoke;
    public CCallStmt(CInvoke invoke) { _invoke = invoke; CanYield = !invoke.Function.Instant; }

    public override void Exec(BlockContext c)
    {
        Count(c);
        _invoke.Enter(c);
        try { _invoke.Function.Body.Exec(c); }
        finally { _invoke.Exit(c); }
    }

    public override object? Start(BlockContext c)
    {
        if (CanYield) return Run(c);
        Exec(c);
        return null;
    }

    private IEnumerator<object?> Run(BlockContext c)
    {
        Count(c);
        _invoke.Enter(c);
        try
        {
            var body = _invoke.Function.Body;
            if (body.CanYield) yield return body.Run(c);
            else body.Exec(c);
        }
        finally { _invoke.Exit(c); }
    }
}

internal sealed class CCallExpr(CInvoke invoke) : CExpr
{
    public override BlockValue Eval(BlockContext c)
    {
        var f = invoke.Enter(c);
        try
        {
            invoke.Function.Body.Exec(c); // value-returning custom blocks are always instant
            return f.ReturnValue;
        }
        finally { invoke.Exit(c); }
    }
}

internal sealed class CReturn(CExpr? value) : CStmt
{
    public override void Exec(BlockContext c)
    {
        if (c.Thread is not { } t || t.Frames.Count == 0) return;
        var f = t.Frames.Peek();
        if (value is not null) f.ReturnValue = value.Eval(c);
        f.Returning = true;
    }
}
