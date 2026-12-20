using System.Text.Json.Nodes;
using Tessera.EntityComponentSystem;

namespace Tessera.Scripting;

/// <summary>
/// Marks a public static method in a project C# script as a block. It appears in the "Extension Blocks" palette category and can be
/// used in block scripts like any built-in block.
/// <list type="bullet">
/// <item>The label names the parameters in braces: <c>[Block("heal by {amount}")]</c> on <c>static void Heal(GameObject self, float amount)</c>.</item>
/// <item>Parameter types: float/double/int (number), string (text), bool (boolean), GameObject (object).</item>
/// <item>A first parameter of type <see cref="GameObject"/> named <c>self</c> receives the object running the script and is not an input.</item>
/// <item>Return type: void makes a stack block, bool a boolean block, a number or string a reporter block.</item>
/// </list>
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class BlockAttribute(string label) : Attribute
{
    public string Label { get; } = label;
    /// <summary>Tooltip shown in the palette.</summary>
    public string Description { get; init; } = "";
    /// <summary>Stable id suffix; defaults to the method name. The full id is "code.&lt;Class&gt;.&lt;Id&gt;".</summary>
    public string? Id { get; init; }
}

/// <summary>
/// Placeholder for a component whose type is not available (for example a C# script component when scripts are not
/// compiled or not trusted). It keeps the component's JSON so saving the scene never loses data, and it does nothing at
/// play time.
/// </summary>
public sealed class MissingComponent : Component
{
    public MissingComponent(string typeName, JsonObject data)
    {
        OriginalType = typeName;
        Data = data;
    }

    /// <summary>The "type" written in the file.</summary>
    public string OriginalType { get; }
    /// <summary>The component's JSON as read (written back unchanged, apart from the id).</summary>
    public JsonObject Data { get; }
}

/// <summary>Issue codes for C# scripts (TS19xx).</summary>
public static class ScriptIssueCodes
{
    /// <summary>The C# compiler reported an error.</summary>
    public const string CompileError = "TS1901";
    /// <summary>The C# compiler reported a warning.</summary>
    public const string CompileWarning = "TS1902";
    /// <summary>The project has C# scripts but they are not trusted, so they were not run.</summary>
    public const string NotTrusted = "TS1903";
    /// <summary>The compiled scripts could not be loaded.</summary>
    public const string LoadFailed = "TS1904";
    /// <summary>A [Block] method has an unsupported signature.</summary>
    public const string InvalidBlockMethod = "TS1905";
    /// <summary>A script component class could not be registered (missing [ComponentInfo], name clash...).</summary>
    public const string InvalidComponent = "TS1906";
    /// <summary>A scene uses a component that is declared in a script that is not loaded.</summary>
    public const string ComponentNotLoaded = "TS1907";
    /// <summary>Too many or too large script files.</summary>
    public const string TooLarge = "TS1908";
}
