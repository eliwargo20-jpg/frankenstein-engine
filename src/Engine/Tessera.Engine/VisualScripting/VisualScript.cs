using System.Numerics;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Debugging;
using Tessera.EntityComponentSystem;
using Tessera.SceneManagement;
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
public sealed class VisualScript : Component, Rendering2D.ISpriteSource2D
{
    private string _bubble = "";
    private bool _thinking;
    private double _bubbleSeconds;
    private readonly List<ScriptThread> _threads = new();
    private readonly Dictionary<GameObject, int> _touching = new();
    private BlockContext? _context;
    private CompiledBlockScript? _program;
    private Animation.IAnimationPlayer? _animator; // set while this script listens to it
    private UI.UiInput? _ui; // the same
    private Navigation.PathWalker? _walker; // the same

    [Property("Id of the block script to run (the \"id\" inside its .blocks.json file).", AssetType = AssetType.VisualScript)]
    public AssetRef Script { get; set; }

    /// <summary>Start values of the script's own variables on this object, by name.</summary>
    [Property("Start values of this object's variables, by name. Variables that are not here start with the value of the script.")]
    public ScriptValues StartValues { get; set; } = ScriptValues.None;

    /// <summary>The glides and other smooth changes this script started.</summary>
    internal Tweens Tweens { get; } = new();

    private IEnumerable<VisualScript> ScriptsHere => GameObject?.GetComponents<VisualScript>() ?? [];
    internal bool HasTweens => ScriptsHere.Any(s => s.Tweens.Any);
    internal void StopTweens() { foreach (var s in ScriptsHere) s.Tweens.StopAll(); }

    internal void StartTween(TweenKind kind, double seconds, string easing, ScriptThread? owner, Action<float> set)
    {
        foreach (var other in ScriptsHere) other.Tweens.Stop(kind); // two scripts can't pull an object to two places
        Tweens.Start(kind, seconds, easing, owner, set);
    }

    private BlockMessageBus? _bus; // set while this script listens to messages
    private bool _broken;

    /// <summary>The running script stacks, for the debugger.</summary>
    internal IEnumerable<ScriptThread> DebugThreads => _threads.Where(t => !t.Done);

    /// <summary>Id and name of the block script, or null when it isn't running.</summary>
    internal BlockScriptDocument? DebugDocument => _program?.Document;

    /// <summary>This object's variables of this script, for the debugger.</summary>
    internal IEnumerable<(string Name, BlockValue Value)> DebugVariables()
    {
        if (_program is null || _context is null) yield break;
        for (int i = 0; i < _program.ObjectVariables.Count; i++) yield return (_program.ObjectVariables[i].Name, _context.ObjectVars[i]);
    }

    /// <summary>True for objects created by "spawn a copy of": they run "when I start as a copy" instead of "when game starts".</summary>
    public bool IsCopy { get; internal set; }

    /// <summary>Number of script stacks currently running (for tests and the debugger).</summary>
    public int RunningCount => _threads.Count(t => !t.Done);

    /// <summary>Reads an object variable of this script instance (tests, debugging, C# interop). Zero when unknown.</summary>
    public BlockValue GetVariable(string name)
    {
        if (!Prepare()) return BlockValue.Zero;
        return _program!.ObjectSlots.TryGetValue(name, out int i) ? _context!.ObjectVars[i] : SharedVariables.For(Game).Live(name) ?? BlockValue.Zero;
    }

    /// <summary>This script's own variable with that name, or null.</summary>
    internal BlockValue? FindObjectVariable(string name)
    {
        if (_program is null || _context is null) return null;
        return _program.ObjectSlots.TryGetValue(name, out int i) ? _context.ObjectVars[i] : null;
    }

    /// <summary>The text in this object's speech bubble, or empty.</summary>
    public string SpeechBubble => _bubble;

    /// <summary>Shows a speech bubble above the object until it says something else, or for some seconds. Empty text removes it.</summary>
    public void Say(string text, double seconds = double.PositiveInfinity) => Bubble(text, seconds, thinking: false);

    /// <summary>Like <see cref="Say"/>, with a thought bubble.</summary>
    public void Think(string text, double seconds = double.PositiveInfinity) => Bubble(text, seconds, thinking: true);

    /// <summary>True when the bubble is a thought.</summary>
    public bool IsThinking => _thinking && _bubble.Length > 0;

    private void Bubble(string text, double seconds, bool thinking)
    {
        foreach (var other in GameObject?.GetComponents<VisualScript>() ?? []) other._bubble = ""; // one bubble per object
        _bubble = seconds > 0 ? text : "";
        _bubbleSeconds = seconds;
        _thinking = thinking;
    }

    /// <inheritdoc />
    public void CollectSprites(Scene scene, GameObject owner, Rendering2D.RenderQueue2D queue)
    {
        CollectOverlays(owner, queue);
        if (_bubble.Length == 0) return;
        var world = scene.GetWorldMatrix(owner);
        var top = world.Translation + new Vector3(0, queue.Projection3D is null ? 0.6f : 1.2f, 0);
        if (owner.GetComponent<SpriteRenderer>() is { } sprite)
        {
            Span<Vector2> corners = stackalloc Vector2[4];
            CameraMath.SpriteCorners(world, sprite.Size, sprite.Pivot, corners);
            top.Y = MathF.Max(MathF.Max(corners[0].Y, corners[1].Y), MathF.Max(corners[2].Y, corners[3].Y)) + 0.05f;
        }
        queue.AddBubble(_bubble, top, scene, _thinking);
    }

    /// <summary>The boxes of variables shown on the screen, and the open question.</summary>
    private void CollectOverlays(GameObject owner, Rendering2D.RenderQueue2D queue)
    {
        if (_program is null || _context is null || Game is not { } game) return;
        if (queue.BeginOverlays())
        {
            foreach (var (name, value) in SharedVariables.For(game).Shown()) VariableMonitors.Add(queue, name, value);
            game.Get<AskPrompt>()?.Draw(queue, game.Time.FrameCount);
        }
        for (int i = 0; i < _context.ObjectShown.Length; i++)
            if (_context.ObjectShown[i]) VariableMonitors.Add(queue, $"{owner.Name}: {_program.ObjectVariables[i].Name}", _context.ObjectVars[i]);
    }

    /// <summary>Sets an object variable of this script instance (or a scene/game variable of that name). Returns false when unknown, or when the value is a list or dictionary and the variable is not the same kind (or the other way round).</summary>
    public bool SetVariable(string name, BlockValue value)
    {
        static BlockType Container(BlockValue v) => v.IsContainer ? v.Type : BlockType.None;
        if (!Prepare()) return false;
        if (_program!.ObjectSlots.TryGetValue(name, out int i))
        {
            if (Container(_context!.ObjectVars[i]) != Container(value)) return false;
            _context.ObjectVars[i] = value.Fresh();
            return true;
        }
        var shared = SharedVariables.For(Game);
        if (shared.Live(name) is not { } old || Container(old) != Container(value)) return false;
        shared.Store(name)[name] = value.Fresh();
        return true;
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
            _context.Memory = BlockMemory.Here;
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

    /// <summary>
    /// Makes the script's variables, so other objects can read and change them before this one has started: a copy made a moment
    /// ago, or a switched-off object that only holds settings. False when there is no working script.
    /// </summary>
    internal bool Prepare()
    {
        if (_context is not null) return true;
        if (_broken || Game is not { } game || GameObject is null) return false;
        _broken = true; // report problems only once
        if (Script.IsEmpty) { Log.Warn("script", $"VisualScript on '{GameObject.Name}' has no script selected."); return false; }
        var lib = VisualScriptLibrary.For(game);
        _program = lib.GetCompiled(Script.Id);
        if (_program is null) { Log.Error("script", $"VisualScript on '{GameObject.Name}': no block script with id '{Script.Id}'."); return false; }
        if (_program.HasErrors)
        {
            foreach (var i in _program.Issues.Where(i => i.Severity == Validation.IssueSeverity.Error)) Log.Error("script", i.ToString());
            Log.Error("script", $"Block script '{_program.Document.Name}' on '{GameObject.Name}' has errors and was not started.");
            _program = null;
            return false;
        }
        foreach (var i in _program.Issues.Where(i => i.Code == VisualScriptIssueCodes.UnknownBlock && i.Severity == Validation.IssueSeverity.Warning))
            Log.Warn("script", i.ToString());
        _context = new BlockContext(this, _program);
        SharedVariables.For(game).Declare(_program);
        _broken = false;
        return true;
    }

    public override void OnStart()
    {
        if (!Prepare() || _program is null || Game is not { } game || GameObject is null) return;
        _bus = BlockMessageBus.For(game);
        _bus.Subscribe(this);
        if (_program.Stacks.Any(s => s.Event is HatEvent.AnimationEvent or HatEvent.AnimationFinished))
        {
            _animator = GameObject.Components.OfType<Animation.IAnimationPlayer>().FirstOrDefault();
            if (_animator is null) Log.Warn("script", $"'{GameObject.Name}' has no SpriteAnimator or ModelAnimator, so its \"when animation\" blocks never run.");
            else
            {
                if (_animator is Animation.SpriteAnimator sprite) sprite.EventReached += OnAnimationEvent;
                _animator.Ended += OnAnimationFinished;
                if (_animator is Animation.ModelAnimator model) model.PartEnded += OnPartAnimationFinished;
            }
        }
        if (_program.Stacks.Any(s => s.Event is HatEvent.Clicked or HatEvent.ElementChanged or HatEvent.ElementEntered))
        {
            _ui = UI.UiInput.For(game);
            _ui.Clicked += OnElementClicked;
            _ui.Changed += OnElementChanged;
            _ui.Submitted += OnElementEntered;
        }
        ListenToWalker();
        StartAll(IsCopy ? HatEvent.CreatedAsCopy : HatEvent.GameStarts, null, null);
    }

    public override void OnUpdate(float deltaTime)
    {
        if (_program is null || _context is null || Game is null) return;
        if (_bubble.Length > 0 && (_bubbleSeconds -= deltaTime) <= 0) _bubble = "";
        Game.Get<AskPrompt>()?.Update(Game);
        if (Tweens.Any && GameObject is { } self) Tweens.Update(self, deltaTime); // before the scripts, so that one waiting for the end goes on in this frame
        var input = _context.Input;
        foreach (var s in _program.StackList)
        {
            switch (s.Event)
            {
                case HatEvent.KeyPressed when Input.InputNames.TryParseKey(s.Argument, out var key) && input.WasKeyPressed(key):
                case HatEvent.ActionPressed when input.WasActionPressed(s.Argument):
                    Start(s, null, restart: false);
                    break;
            }
        }
        if (_ui is not null && input.WasMousePressed(Input.MouseButton.Left)) ClickSprites();
        int most = _threads.Count + 1000; // scripts that keep starting each other go on in the next frame, instead of never ending this one
        for (int i = 0; i < _threads.Count && i < most; i++)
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
        Tweens.StopAll();
        _bus?.Unsubscribe(this); // not through Game: a removed object isn't in the scene any more
        _bus = null;
        StopListeningToWalker();
        if (_ui is not null)
        {
            _ui.Clicked -= OnElementClicked;
            _ui.Changed -= OnElementChanged;
            _ui.Submitted -= OnElementEntered;
            _ui = null;
        }
        if (_animator is null) return;
        if (_animator is Animation.SpriteAnimator sprite) sprite.EventReached -= OnAnimationEvent;
        _animator.Ended -= OnAnimationFinished;
        if (_animator is Animation.ModelAnimator model) model.PartEnded -= OnPartAnimationFinished;
        _animator = null;
    }

    /// <summary>For every script of the object: the first "walk to" gives it a walker when it has none.</summary>
    internal void WalkerAdded() { foreach (var s in ScriptsHere) s.ListenToWalker(); }

    private void ListenToWalker()
    {
        if (_program?.Stacks.Any(s => s.Event is HatEvent.WalkArrived or HatEvent.WalkNoWay) != true) return;
        StopListeningToWalker();
        if (GameObject?.GetComponent<Navigation.PathWalker>() is not { } walker) return;
        _walker = walker;
        walker.Arrived += OnWalkArrived;
        walker.FoundNoWay += OnWalkNoWay;
    }

    private void StopListeningToWalker()
    {
        if (_walker is null) return;
        _walker.Arrived -= OnWalkArrived;
        _walker.FoundNoWay -= OnWalkNoWay;
        _walker = null;
    }

    private void OnWalkArrived() => StartAll(HatEvent.WalkArrived, null, null);
    private void OnWalkNoWay() => StartAll(HatEvent.WalkNoWay, null, null);

    private void OnElementClicked(UI.UiElement e) => StartFor(HatEvent.Clicked, e.GameObject);
    private void OnElementChanged(UI.UiElement e) => StartFor(HatEvent.ElementChanged, e.GameObject);
    private void OnElementEntered(UI.UiElement e) => StartFor(HatEvent.ElementEntered, e.GameObject);

    /// <summary>Starts the scripts whose event names this object, by name or id; an empty name means the script's own object.</summary>
    private void StartFor(HatEvent hat, GameObject? target)
    {
        if (_program is null || target is null || GameObject is null) return;
        foreach (var s in _program.StackList)
            if (s.Event == hat && (s.Argument.Length == 0 ? target == GameObject : s.Argument == target.Name || s.Argument == target.Id)) Start(s, target, restart: true);
    }

    /// <summary>"when … is clicked" also works for objects in the game world: the mouse was pressed, so look whether it is on their picture.</summary>
    private void ClickSprites()
    {
        if (Game is not { } game || _context is not { } context || GameObject?.Scene is not { } scene) return;
        _ui!.Update(game, scene);
        if (_ui.PointedAt is not null) return; // the click is for the screen element in front
        if (scene.Dimension == SceneDimension.ThreeD)
        {
            // In 3D only the nearest solid object under the mouse is clicked: the ones behind it can't be seen.
            if (game.ScreenRay(scene, context.Input.MousePosition) is { } ray && game.Physics3D?.Raycast(ray.From, ray.Direction, 10_000) is { } hit) StartFor(HatEvent.Clicked, hit.Object);
            return;
        }
        var at = context.MouseWorld;
        foreach (var s in _program!.StackList)
        {
            if (s.Event != HatEvent.Clicked) continue;
            foreach (var o in s.Argument.Length == 0 ? [GameObject] : scene.Objects.Where(o => o.Name == s.Argument || o.Id == s.Argument).ToList())
                if (IsOnSprite(scene, o, at)) { Start(s, o, restart: true); break; }
        }
    }

    private static bool IsOnSprite(Scene scene, GameObject o, Vector2 at)
    {
        if (o.GetComponent<SpriteRenderer>() is not { Visible: true } sprite || !scene.IsActiveInHierarchy(o) || !Matrix4x4.Invert(scene.GetWorldMatrix(o), out var toLocal)) return false;
        var p = Vector2.Transform(at, toLocal) + sprite.Pivot * sprite.Size;
        return p.X >= 0 && p.Y >= 0 && p.X <= sprite.Size.X && p.Y <= sprite.Size.Y;
    }

    private void OnAnimationEvent(Animation.SpriteAnimator animator, string name) =>
        StartAnimationStacks(HatEvent.AnimationEvent, s => string.Equals(s.Argument, name, StringComparison.OrdinalIgnoreCase));

    private void OnAnimationFinished(Animation.IAnimationPlayer animator) =>
        StartAnimationStacks(HatEvent.AnimationFinished, s => s.Argument.Length == 0 || animator.IsCurrent(s.Argument));

    private void OnPartAnimationFinished(Rendering3D.ModelAnimation animation) =>
        StartAnimationStacks(HatEvent.AnimationFinished, s => s.Argument.Length == 0 || animation.Matches(s.Argument));

    private void StartAnimationStacks(HatEvent hat, Func<CompiledStack, bool> wanted)
    {
        if (_program is null) return;
        foreach (var s in _program.StackList) if (s.Event == hat && wanted(s)) Start(s, null, restart: true);
    }

    private static BlockContact Contact(Collision2D c) => new(new(c.Normal, 0), new(c.Point, 0), new(c.RelativeVelocity, 0));
    private static BlockContact Contact(Physics3D.Collision3D c) => new(c.Normal, c.Point, c.RelativeVelocity);

    public override void OnCollisionEnter2D(Collision2D c) { Touch(c.Other, +1); StartAll(HatEvent.Collision, c.Other, c.Other.Tag, Contact(c)); }
    public override void OnCollisionExit2D(Collision2D c) => Touch(c.Other, -1);
    public override void OnTriggerEnter2D(Collision2D c) { Touch(c.Other, +1); StartAll(HatEvent.TriggerEnter, c.Other, c.Other.Tag, Contact(c)); }
    public override void OnTriggerExit2D(Collision2D c) => Touch(c.Other, -1);
    public override void OnCollisionEnter3D(Physics3D.Collision3D c) { Touch(c.Other, +1); StartAll(HatEvent.Collision, c.Other, c.Other.Tag, Contact(c)); }
    public override void OnCollisionExit3D(Physics3D.Collision3D c) => Touch(c.Other, -1);
    public override void OnTriggerEnter3D(Physics3D.Collision3D c) { Touch(c.Other, +1); StartAll(HatEvent.TriggerEnter, c.Other, c.Other.Tag, Contact(c)); }
    public override void OnTriggerExit3D(Physics3D.Collision3D c) => Touch(c.Other, -1);

    internal void OnMessage(string message) => OnMessage(message, BlockValue.Nothing, null);

    /// <summary>
    /// Starts the scripts for this message. A running one starts again. Messages with a value are all heard, also when several
    /// come before the script had its turn: three hits with a damage value are three hits.
    /// </summary>
    internal void OnMessage(string message, BlockValue value, GameObject? sender)
    {
        if (!Prepare() || _program is null) return;
        bool each = value.Type != BlockType.None && GameObject is { Scene: { } scene } && scene.IsActiveInHierarchy(GameObject);
        foreach (var s in _program.StackList)
            if (s.Event == HatEvent.MessageReceived && string.Equals(s.Argument, message, StringComparison.OrdinalIgnoreCase))
                Start(s, null, restart: true, each: each, value: value, sender: sender);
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

    private void StartAll(HatEvent hat, GameObject? other, string? tag, BlockContact? contact = null)
    {
        if (_program is null) return;
        foreach (var s in _program.StackList)
        {
            if (s.Event != hat) continue;
            if (tag is not null && s.Argument.Length > 0 && !string.Equals(s.Argument, tag, StringComparison.OrdinalIgnoreCase)) continue;
            Start(s, other, restart: false, contact, each: other is not null);
        }
    }

    /// <param name="each">Don't replace or skip starts that are still waiting for their turn in this frame.</param>
    private void Start(CompiledStack stack, GameObject? other, bool restart, BlockContact? contact = null, bool each = false, BlockValue value = default, GameObject? sender = null)
    {
        if (_context is null) return;
        foreach (var t in _threads)
        {
            if (t.Script != stack || t.Done) continue;
            if (each && !t.Begun && (restart || t.EventOther != other)) continue;
            if (!restart) return; // already running: like Scratch, don't start a second copy
            t.Stop();
        }
        _threads.Add(new ScriptThread(stack, stack.Body.Run(_context), other)
        {
            EventContact = contact, MessageSender = sender, MessageValue = value.Type is BlockType.None or BlockType.Any ? BlockValue.EmptyText : value,
        });
    }

    internal void SpawnCopy(GameObject template, Vector2 position) => SpawnCopy(template, new Vector3(position, float.NaN));

    /// <summary>Copies an object (and its children) into the scene at a world position; copies run "when I start as a copy".</summary>
    /// <param name="position">A z that is not a number keeps the depth of the original.</param>
    internal void SpawnCopy(GameObject template, Vector3 position)
    {
        if (GameObject?.Scene is not { } scene || template.Scene != scene) return;
        if (scene.Objects.Count >= 20_000) { _context?.WarnOnce("spawn-limit", "The scene already has 20000 objects; no more copies are made."); return; }
        var clones = ObjectCopier.Copy(template, scene);
        var root = clones[0];
        root.Name = scene.CopyName(template.Name);
        if (template.GetComponent<SpriteRenderer>() is { } original && root.GetComponent<SpriteRenderer>() is { } copy) copy.Effects = original.Effects; // not part of the saved object
        foreach (var c in clones)
        {
            scene.Add(c, c.ParentId);
            foreach (var vs in c.GetComponents<VisualScript>()) vs.IsCopy = true;
        }
        // Place the copy's root at the world position.
        if (float.IsNaN(position.Z)) position.Z = scene.GetWorldMatrix(root).M43;
        Space3D.MoveTo(scene, root, position);
        root.Active = true; // a switched-off object is a handy template
        if (_context is not null) _context.LastCopy = root;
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
