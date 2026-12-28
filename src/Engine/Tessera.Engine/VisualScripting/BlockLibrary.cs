namespace Tessera.VisualScripting;

/// <summary>
/// Registry of block definitions. <see cref="Default"/> holds the built-in catalog; plugins (and, in Phase 4, C# methods
/// marked as blocks) add more with <see cref="Register"/>. The editor palette, validator, compiler, code generator and
/// `tessera blocks` all read this registry.
/// </summary>
public sealed class BlockLibrary
{
    private readonly Dictionary<string, BlockDefinition> _byId = new(StringComparer.Ordinal);
    private readonly List<BlockDefinition> _all = new();
    private readonly object _lock = new();

    /// <summary>The process-wide library with every built-in block.</summary>
    public static BlockLibrary Default { get; } = CreateWithBuiltIns();

    public static BlockLibrary CreateWithBuiltIns()
    {
        var lib = new BlockLibrary();
        foreach (var d in BuiltInBlocks.All()) lib.Register(d);
        foreach (var d in BuiltInBlocksExtra.All()) lib.Register(d);
        foreach (var d in BuiltInSoundBlocks.All()) lib.Register(d);
        foreach (var d in BuiltInTweenBlocks.All()) lib.Register(d);
        foreach (var d in BuiltInWalkBlocks.All()) lib.Register(d);
        foreach (var d in BuiltIn3DBlocks.All()) lib.Register(d);
        foreach (var d in BuiltInModelBlocks.All()) lib.Register(d);
        foreach (var d in BuiltInListBlocks.All()) lib.Register(d);
        foreach (var d in BuiltInDictionaryBlocks.All()) lib.Register(d);
        foreach (var d in BuiltInVectorBlocks.All()) lib.Register(d);
        foreach (var d in BuiltInTextBlocks.All()) lib.Register(d);
        foreach (var d in BuiltInObjectBlocks.All()) lib.Register(d);
        foreach (var d in BuiltInCameraBlocks.All()) lib.Register(d);
        foreach (var d in BuiltInTileBlocks.All()) lib.Register(d);
        foreach (var d in BuiltInSaveBlocks.All()) lib.Register(d);
        foreach (var d in BuiltInEffectBlocks.All()) lib.Register(d);
        foreach (var d in BuiltInScratchBlocks.All()) lib.Register(d);
        foreach (var d in BuiltInCostumeBlocks.All()) lib.Register(d);
        foreach (var d in BuiltInSceneBlocks.All()) lib.Register(d);
        foreach (var d in BuiltInUiBlocks.All()) lib.Register(d);
        foreach (var d in lib._all) (d.Calculates, d.LetsGoOfInputs) = (LoopSpeed.Calculates(d), true);
        return lib;
    }

    /// <summary>All definitions in registration order (palette order within each category).</summary>
    public IReadOnlyList<BlockDefinition> All { get { lock (_lock) return _all.ToArray(); } }

    public BlockDefinition? Get(string? id)
    {
        if (id is null) return null;
        lock (_lock) return _byId.GetValueOrDefault(id);
    }

    /// <summary>Registers a definition. Throws if the id is taken or the definition is inconsistent.</summary>
    public void Register(BlockDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (string.IsNullOrWhiteSpace(definition.Id) || !Core.Ids.IsValid(definition.Id))
            throw new ArgumentException($"Block id '{definition.Id}' must match {Core.Ids.Pattern}.");
        if (definition.IsExpression && definition.ReturnType == BlockType.None)
            throw new ArgumentException($"Block '{definition.Id}' is a {definition.Shape} block but has no ReturnType.");
        if (definition.Control == BlockControl.None && definition.Event == HatEvent.None)
        {
            if (definition.IsExpression && definition.Evaluate is null)
                throw new ArgumentException($"Block '{definition.Id}' needs an Evaluate implementation.");
            if (definition.IsStatement && definition.Execute is null)
                throw new ArgumentException($"Block '{definition.Id}' needs an Execute implementation.");
        }
        lock (_lock)
        {
            if (!_byId.TryAdd(definition.Id, definition))
                throw new InvalidOperationException($"A block with id '{definition.Id}' is already registered.");
            _all.Add(definition);
        }
    }

    /// <summary>Removes the definitions matching <paramref name="predicate"/> (used when C# blocks are reloaded). Returns the count.</summary>
    public int Unregister(Func<BlockDefinition, bool> predicate)
    {
        lock (_lock)
        {
            var remove = _all.Where(predicate).ToList();
            foreach (var d in remove) { _all.Remove(d); _byId.Remove(d.Id); }
            return remove.Count;
        }
    }

    /// <summary>Closest registered id (for "did you mean" hints), or null when nothing is close.</summary>
    public string? Suggest(string id)
    {
        string? best = null;
        int bestD = int.MaxValue;
        foreach (var d in All)
        {
            int dist = Serialization.Json.Distance(d.Id, id);
            if (dist < bestD) { bestD = dist; best = d.Id; }
        }
        return bestD <= Math.Max(3, id.Length / 4) ? best : null;
    }
}
