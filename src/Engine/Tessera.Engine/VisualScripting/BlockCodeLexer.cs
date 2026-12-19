using System.Globalization;
using System.Text;
using Tessera.Validation;

namespace Tessera.VisualScripting;

/// <summary>A problem in block code, with its place in the text (lines and columns count from 1).</summary>
public sealed record BlockCodeIssue(IssueSeverity Severity, string Code, int Line, int Column, int Length, string Message, string? Hint = null)
{
    public override string ToString() =>
        $"{Severity.ToString().ToLowerInvariant()} {Code}: line {Line}, column {Column}: {Message}{(Hint is null ? "" : $" ({Hint})")}";
}

public enum BlockCodeTokenKind { Name, Keyword, Block, Text, Number, Symbol, Comment, End }

/// <summary>One piece of block code. <see cref="Text"/> is the meaning (unescaped), <see cref="Start"/>/<see cref="Length"/> the place.</summary>
public sealed class BlockCodeToken
{
    public required BlockCodeTokenKind Kind { get; init; }
    public required string Text { get; init; }
    public required int Start { get; init; }
    public required int Length { get; init; }
    public required int Line { get; init; }
    public required int Column { get; init; }
    /// <summary>Line of the last character (a block comment can span lines).</summary>
    public int EndLine { get; init; }
    public double Number { get; init; }

    /// <summary>The token is the first on its line.</summary>
    internal bool NewLine { get; init; }
    /// <summary>Comments between the previous token and this one that no block has taken yet.</summary>
    internal List<BlockCodeToken> Comments { get; } = new();

    /// <summary>The token is this symbol or keyword.</summary>
    public bool Is(string symbol) => Kind is BlockCodeTokenKind.Symbol or BlockCodeTokenKind.Keyword && Text == symbol;
}

public static partial class BlockCode
{
    private static readonly string[] Symbols = ["==", "!=", "<=", ">=", "+=", "-=", "*=", "/=", "++", "--", "&&", "||"];

    /// <summary>Splits block code into tokens, comments included. Used for highlighting, completion and tooltips.</summary>
    public static IReadOnlyList<BlockCodeToken> Tokenize(string text) => Lex(text, null);

    private static List<BlockCodeToken> Lex(string text, List<BlockCodeIssue>? issues)
    {
        var tokens = new List<BlockCodeToken>();
        int at = 0, line = 1, lineStart = 0, startLine = 1, startColumn = 1;
        bool newLine = true;

        void Problem(int start, int length, string message, string? hint) =>
            issues?.Add(new(IssueSeverity.Error, VisualScriptIssueCodes.CodeSyntax, startLine, start - lineStart + 1, Math.Max(length, 1), message, hint));
        void Add(BlockCodeTokenKind kind, string value, int start, double number = 0)
        {
            tokens.Add(new BlockCodeToken
            {
                Kind = kind, Text = value, Start = start, Length = at - start, Line = startLine, Column = startColumn, EndLine = line, Number = number, NewLine = newLine,
            });
            if (kind != BlockCodeTokenKind.Comment) newLine = false;
        }
        static bool NameStart(char c) => char.IsLetter(c) || c == '_';
        static bool NamePart(char c) => char.IsLetter(c) || char.IsNumber(c) || c == '_';

        // Reads "text" or `name` after its opening quote.
        string Quoted(char quote, int start)
        {
            var sb = new StringBuilder();
            while (true)
            {
                if (at >= text.Length || text[at] is '\n' or '\r')
                {
                    Problem(start, at - start, quote == '"' ? "This text has no closing \" on its line." : "This name has no closing ` on its line.",
                        quote == '"' ? "Add \" at the end of the text. Write \\n for a new line inside it." : "Add ` at the end of the name.");
                    return sb.ToString();
                }
                var c = text[at++];
                if (c == quote) return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                var e = at < text.Length ? text[at] : '\n';
                if (e is '\n' or '\r') continue;
                at++;
                switch (e)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case '\\' or '"' or '`' or '\'': sb.Append(e); break;
                    case 'u' when at + 4 <= text.Length && ushort.TryParse(text.AsSpan(at, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code):
                        sb.Append((char)code);
                        at += 4;
                        break;
                    default:
                        Problem(at - 2, 2, $"\\{e} has no meaning inside text.", "Write \\\\ for a backslash, \\n for a new line or \\\" for a quote.");
                        break;
                }
            }
        }

        while (at < text.Length)
        {
            char c = text[at];
            if (c is '\n' or '\r')
            {
                if (c == '\r' && at + 1 < text.Length && text[at + 1] == '\n') at++;
                at++; line++; lineStart = at; newLine = true;
                continue;
            }
            if (char.IsWhiteSpace(c) || c == '\uFEFF') { at++; continue; }
            int start = at;
            startLine = line;
            startColumn = at - lineStart + 1;
            char next = at + 1 < text.Length ? text[at + 1] : '\0';

            if (c == '/' && next == '/')
            {
                while (at < text.Length && text[at] is not ('\n' or '\r')) at++;
                var note = text[(start + 2)..at];
                Add(BlockCodeTokenKind.Comment, note.StartsWith(' ') ? note[1..] : note, start);
            }
            else if (c == '/' && next == '*')
            {
                int end = text.IndexOf("*/", at + 2, StringComparison.Ordinal);
                if (end < 0) Problem(start, 2, "This comment has no closing */.", "Add */ where the comment ends.");
                var note = text[(start + 2)..(end < 0 ? text.Length : end)];
                at = end < 0 ? text.Length : end + 2;
                for (int i = start; i < at; i++)
                    if (text[i] == '\n' || text[i] == '\r' && (i + 1 >= text.Length || text[i + 1] != '\n')) { line++; lineStart = i + 1; }
                if (note.StartsWith(' ')) note = note[1..];
                if (note.EndsWith(' ')) note = note[..^1];
                var sb = new StringBuilder();
                for (int i = 0; i < note.Length; i++)
                {
                    if (note[i] == '\\' && i + 1 < note.Length && note[i + 1] is '\\' or '/') i++;
                    sb.Append(note[i]);
                }
                Add(BlockCodeTokenKind.Comment, string.Join('\n', Lines(sb.ToString())), start);
            }
            else if (NameStart(c))
            {
                bool dotted = false;
                while (at < text.Length && NamePart(text[at]))
                {
                    at++;
                    if (at + 1 < text.Length && text[at] == '.' && NameStart(text[at + 1])) { dotted = true; at++; }
                }
                var word = text[start..at];
                Add(dotted ? BlockCodeTokenKind.Block : Keywords.Contains(word) ? BlockCodeTokenKind.Keyword : BlockCodeTokenKind.Name, word, start);
            }
            else if (c is '"' or '`')
            {
                at++;
                Add(c == '"' ? BlockCodeTokenKind.Text : BlockCodeTokenKind.Name, Quoted(c, start), start);
            }
            else if (c == '@' && next == '"')
            {
                at += 2;
                Add(BlockCodeTokenKind.Block, Quoted('"', start), start);
            }
            else if (char.IsAsciiDigit(c) || c == '.' && char.IsAsciiDigit(next))
            {
                while (at < text.Length && char.IsAsciiDigit(text[at])) at++;
                if (at + 1 < text.Length && text[at] == '.' && char.IsAsciiDigit(text[at + 1]))
                    for (at++; at < text.Length && char.IsAsciiDigit(text[at]);) at++;
                int exp = at;
                if (exp < text.Length && text[exp] is 'e' or 'E')
                {
                    exp++;
                    if (exp < text.Length && text[exp] is '+' or '-') exp++;
                    if (exp < text.Length && char.IsAsciiDigit(text[exp]))
                        for (at = exp; at < text.Length && char.IsAsciiDigit(text[at]);) at++;
                }
                var digits = text[start..at];
                if (at < text.Length && NamePart(text[at]))
                {
                    while (at < text.Length && NamePart(text[at])) at++;
                    Problem(start, at - start, $"'{text[start..at]}' is not a number, and a name can't start with a digit.", "Start the name with a letter, or put a space or * after the number.");
                }
                if (!double.TryParse(digits, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number))
                {
                    Problem(start, at - start, "This number is too large.", null);
                    number = 0;
                }
                Add(BlockCodeTokenKind.Number, digits, start, number);
            }
            else if (Symbols.FirstOrDefault(s => string.CompareOrdinal(text, start, s, 0, s.Length) == 0) is { } two)
            {
                at += two.Length;
                Add(BlockCodeTokenKind.Symbol, two, start);
            }
            else if ("(){}[],:=<>+-*/%^&!;.".Contains(c))
            {
                at++;
                Add(BlockCodeTokenKind.Symbol, c.ToString(), start);
            }
            else
            {
                at += char.IsHighSurrogate(c) && char.IsLowSurrogate(next) ? 2 : 1;
                Problem(start, at - start, $"'{text[start..at]}' has no meaning here.",
                    c is '\'' or '\u201C' or '\u201D' or '\u2018' or '\u2019' ? "Text goes between straight double quotes: \"hello\"." : "Remove it, or put it inside \"text\" or a `name`.");
            }
        }
        startLine = line;
        startColumn = at - lineStart + 1;
        Add(BlockCodeTokenKind.End, "", at);
        return tokens;
    }
}
