using System.Text.Json;
using System.Text.Json.Nodes;
using Tessera.Core;
using Tessera.Debugging;
using Tessera.Serialization;
using Tessera.VisualScripting;

namespace Tessera.Saving;

/// <summary>
/// What a game remembers after it is closed: values by name, in one file in the player's own folder, never in the project.
/// Changes are written at most once a second, and when the game ends. The file is replaced in one step, so a crash never leaves
/// half a file. A file that can't be read is kept under another name instead of being overwritten.
/// </summary>
public sealed class SaveStore
{
    /// <summary>When this environment variable is set, all games save in that folder. Tests use it to leave real saved games alone.</summary>
    public const string FolderVariable = "FRANKENSTEIN_SAVES";
    public const int MaxValues = 10_000;
    private const int FormatVersion = 1;

    private readonly string? _path;
    private readonly Dictionary<string, BlockValue> _values = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Saved values this version can't read. They stay in the file until the game saves or removes something with that name.</summary>
    private readonly Dictionary<string, JsonNode?> _unread = new(StringComparer.OrdinalIgnoreCase);
    private bool _loaded, _changed, _locked;
    private double _wait;

    /// <param name="folder">Folder of this game's saved data, or null to remember only until the game ends.</param>
    public SaveStore(string? folder) => _path = folder is null ? null : Path.Combine(folder, "save.json");

    /// <summary>The store for a project: <c>…/Frankenstein Engine Games/Name (id)/save.json</c>.</summary>
    public static SaveStore ForGame(string name, string id)
    {
        var root = Environment.GetEnvironmentVariable(FolderVariable);
        if (string.IsNullOrWhiteSpace(root))
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (local.Length == 0) return new SaveStore(null);
            root = Path.Combine(local, "Frankenstein Engine Games");
        }
        return new SaveStore(Path.Combine(root, $"{Projects.GameProject.SafeFileName(name)} ({id[..Math.Min(8, id.Length)]})"));
    }

    /// <summary>The file, or null when nothing is written.</summary>
    public string? FilePath => _path;

    public BlockValue? Get(string name)
    {
        Load();
        return _values.TryGetValue(name, out var v) ? v.Fresh() : null;
    }

    public bool Has(string name)
    {
        Load();
        return _values.ContainsKey(name);
    }

    /// <summary>False when the game already remembers too many values.</summary>
    public bool Set(string name, BlockValue value)
    {
        Load();
        if (_values.TryGetValue(name, out var old))
        {
            if (!old.IsContainer && !value.IsContainer && old.Equals(value)) return true; // saving the same value again costs nothing
        }
        else if (_values.Count >= MaxValues) return false;
        _values[name] = value.Fresh();
        _unread.Remove(name);
        _changed = true;
        return true;
    }

    public void Remove(string name)
    {
        Load();
        _changed |= _values.Remove(name) | _unread.Remove(name);
    }

    /// <summary>Called every frame: writes changes, but not more often than once a second.</summary>
    public void Update(double seconds)
    {
        _wait -= seconds;
        if (!_changed || _wait > 0) return;
        _wait = 1;
        Flush();
    }

    /// <summary>Writes changes now.</summary>
    public void Flush()
    {
        if (!_changed) return;
        _changed = false;
        if (_path is null || _locked) return;
        try
        {
            var values = new JsonObject(_values.OrderBy(v => v.Key, StringComparer.OrdinalIgnoreCase).Select(v => KeyValuePair.Create(v.Key, ValueJson.Write(v.Value))));
            foreach (var (name, node) in _unread) values[name] = node?.DeepClone();
            SafeFile.WriteAllText(_path, new JsonObject { ["formatVersion"] = FormatVersion, ["values"] = values }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Log.Error("save", $"The game's data could not be saved: {ex.Message}");
        }
    }

    private void Load()
    {
        if (_loaded) return;
        _loaded = true;
        if (_path is null || !File.Exists(_path)) return;
        try
        {
            if (JsonNode.Parse(SafeFile.ReadAllTextLimited(_path)) is JsonObject root && Json.TryNumber(root["formatVersion"], out var version) && root["values"] is JsonObject values)
            {
                if (version > FormatVersion)
                {
                    _locked = true;
                    Log.Error("save", "The saved data was made by a newer version of the engine. It is left as it is, and nothing new is saved.");
                    return;
                }
                foreach (var (name, node) in values)
                    if (_values.Count < MaxValues && ValueJson.Read(node) is { } v) _values[name] = v;
                    else _unread[name] = node?.DeepClone();
                return;
            }
        }
        catch (JsonException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _locked = true; // it may be fine: never replace what could not be looked at
            Log.Error("save", $"The saved data could not be opened, so nothing new is saved: {ex.Message}");
            return;
        }
        var kept = $"{_path}.broken-{DateTime.Now:yyyyMMdd-HHmmss}";
        try { File.Move(_path, kept, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _locked = true; kept = _path; }
        Log.Error("save", $"The saved data is damaged. The file was kept as {Path.GetFileName(kept)}.");
    }
}
