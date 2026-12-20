using System.Reflection;
using System.Text.RegularExpressions;
using Tessera.EntityComponentSystem;
using Tessera.Scripting;
using Tessera.Validation;

namespace Tessera.VisualScripting;

/// <summary>
/// Turns public static methods marked <see cref="BlockAttribute"/> into block definitions ("Extension Blocks" category). Ids are
/// <c>code.&lt;Class&gt;.&lt;Method&gt;</c>. Invalid methods are reported (TS1905) and skipped; nothing is invoked here.
/// </summary>
public static partial class CodeBlocks
{
    public const string IdPrefix = "code.";

    [GeneratedRegex(@"\{([A-Za-z_][A-Za-z0-9_]*)\}")]
    private static partial Regex Placeholder();

    /// <summary>Block definitions for every [Block] method of the given types.</summary>
    public static List<BlockDefinition> FromTypes(IEnumerable<Type> types, IssueList issues)
    {
        var result = new List<BlockDefinition>();
        foreach (var type in types)
        {
            MethodInfo[] methods;
            try { methods = type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly); }
            catch (Exception ex) when (ex is TypeLoadException or FileNotFoundException) { continue; }
            foreach (var m in methods)
            {
                BlockAttribute? attr;
                try { attr = m.GetCustomAttribute<BlockAttribute>(); }
                catch (Exception ex) when (ex is TypeLoadException or FileNotFoundException) { continue; }
                if (attr is null) continue;
                if (Create(type, m, attr, issues) is { } def) result.Add(def);
            }
        }
        return result;
    }

    private static BlockDefinition? Create(Type type, MethodInfo m, BlockAttribute attr, IssueList issues)
    {
        var where = $"{type.Name}.{m.Name}";
        void Fail(string message, string hint) =>
            issues.Error(ScriptIssueCodes.InvalidBlockMethod, $"[Block] method {where}: {message}", null, hint);

        if (!m.IsStatic || !m.IsPublic || !(type.IsPublic || type.IsNestedPublic))
        {
            Fail("must be public and static, in a public class.", "Declare it as 'public static' inside a 'public' (static) class.");
            return null;
        }
        if (m.IsGenericMethodDefinition) { Fail("cannot be generic.", "Remove the type parameters."); return null; }

        var ps = m.GetParameters();
        bool hasSelf = ps.Length > 0 && ps[0].ParameterType == typeof(GameObject) && string.Equals(ps[0].Name, "self", StringComparison.Ordinal);
        var inputs = new List<BlockInput>();
        var converters = new List<Func<BlockContext, BlockValue, object?>>();
        for (int i = hasSelf ? 1 : 0; i < ps.Length; i++)
        {
            var p = ps[i];
            if (p.ParameterType.IsByRef || p.IsOut) { Fail($"parameter '{p.Name}' cannot be ref/out.", "Use plain parameters and a return value."); return null; }
            var t = p.ParameterType;
            BlockType bt;
            BlockValue def;
            Func<BlockContext, BlockValue, object?> conv;
            if (t == typeof(float)) { bt = BlockType.Number; def = BlockValue.Number(p.HasDefaultValue && p.DefaultValue is float f ? f : 0); conv = (_, v) => (float)v.AsNumber(); }
            else if (t == typeof(double)) { bt = BlockType.Number; def = BlockValue.Number(p.HasDefaultValue && p.DefaultValue is double d ? d : 0); conv = (_, v) => v.AsNumber(); }
            else if (t == typeof(int)) { bt = BlockType.Number; def = BlockValue.Number(p.HasDefaultValue && p.DefaultValue is int n ? n : 0); conv = (_, v) => (int)Math.Round(v.AsNumber()); }
            else if (t == typeof(string)) { bt = BlockType.Text; def = BlockValue.Text(p.HasDefaultValue ? p.DefaultValue as string ?? "" : ""); conv = (_, v) => v.AsText(); }
            else if (t == typeof(bool)) { bt = BlockType.Boolean; def = BlockValue.Boolean(p.HasDefaultValue && p.DefaultValue is true); conv = (_, v) => v.AsBool(); }
            else if (t == typeof(GameObject)) { bt = BlockType.Object; def = BlockValue.Text(""); conv = (c, v) => c.Resolve(v); }
            else
            {
                Fail($"parameter '{p.Name}' has unsupported type {t.Name}.", "Use float, double, int, string, bool or GameObject.");
                return null;
            }
            inputs.Add(new BlockInput(p.Name!, bt, def));
            converters.Add(conv);
        }

        var labelNames = Placeholder().Matches(attr.Label).Select(x => x.Groups[1].Value).ToList();
        foreach (var n in labelNames)
            if (!inputs.Any(i => i.Name == n)) { Fail($"label mentions {{{n}}} but there is no such parameter.", $"Parameters: {string.Join(", ", inputs.Select(i => i.Name))}."); return null; }
        foreach (var i in inputs)
            if (!labelNames.Contains(i.Name)) { Fail($"parameter '{i.Name}' is not in the label.", $"Add {{{i.Name}}} to the [Block(\"...\")] label."); return null; }

        var rt = m.ReturnType;
        BlockShape shape;
        BlockType returnType = BlockType.None;
        Func<object?, BlockValue>? wrap = null;
        if (rt == typeof(void)) shape = BlockShape.Stack;
        else if (rt == typeof(bool)) { shape = BlockShape.Boolean; returnType = BlockType.Boolean; wrap = o => BlockValue.Boolean(o is true); }
        else if (rt == typeof(float) || rt == typeof(double) || rt == typeof(int)) { shape = BlockShape.Reporter; returnType = BlockType.Number; wrap = o => BlockValue.Number(Convert.ToDouble(o)); }
        else if (rt == typeof(string)) { shape = BlockShape.Reporter; returnType = BlockType.Text; wrap = o => BlockValue.Text(o as string); }
        else if (rt == typeof(GameObject)) { shape = BlockShape.Reporter; returnType = BlockType.Object; wrap = o => BlockValue.Object(o as GameObject); }
        else { Fail($"return type {rt.Name} is not supported.", "Return void, bool, float, double, int, string or GameObject."); return null; }

        var suffix = attr.Id ?? m.Name;
        var id = $"{IdPrefix}{type.Name}.{suffix}";
        if (!Core.Ids.IsValid(id)) { Fail($"block id '{id}' is not valid.", "Use letters, digits, '_', '-' and '.' in the class/method name or Id."); return null; }

        object?[] Args(BlockContext c, BlockValue[] a)
        {
            var args = new object?[ps.Length];
            int k = 0;
            if (hasSelf) args[k++] = c.Self;
            for (int i = 0; i < converters.Count; i++) args[k++] = converters[i](c, a[i]);
            return args;
        }
        object? Call(BlockContext c, BlockValue[] a)
        {
            try { return m.Invoke(null, Args(c, a)); }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                throw new InvalidOperationException($"C# block {where} threw {ex.InnerException.GetType().Name}: {ex.InnerException.Message}", ex.InnerException);
            }
        }

        var argCode = string.Join(", ", (hasSelf ? new[] { "GameObject" } : []).Concat(inputs.Select(i => "{" + i.Name + "}")));
        var call = $"{type.FullName}.{m.Name}({argCode})";
        return new BlockDefinition(id, BlockCategories.Code, shape, attr.Label)
        {
            Inputs = inputs,
            ReturnType = returnType,
            Description = attr.Description.Length > 0 ? attr.Description : $"Calls the C# method {type.Name}.{m.Name}.",
            Code = shape == BlockShape.Stack ? call + ";" : call,
            Execute = shape == BlockShape.Stack ? (c, a) => Call(c, a) : null,
            Evaluate = wrap is null ? null : (c, a) => wrap(Call(c, a)),
        };
    }
}
