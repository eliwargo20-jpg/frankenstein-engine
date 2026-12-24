namespace Tessera.VisualScripting;

/// <summary>Stable validation codes of block scripts (range TS1801-TS1849). Codes never change meaning.</summary>
public static class VisualScriptIssueCodes
{
    /// <summary>error: the "block" id is not a known block (the hint suggests the closest id).</summary>
    public const string UnknownBlock = "TS1801";
    /// <summary>error: a block is in the wrong kind of slot (a value block used as a statement, a statement inside an input, a hat inside a stack...).</summary>
    public const string WrongShape = "TS1802";
    /// <summary>error/warning: an input gets a value of the wrong type (e.g. a number where true/false is needed).</summary>
    public const string TypeMismatch = "TS1803";
    /// <summary>error: an input name is not one of the block's inputs.</summary>
    public const string UnknownInput = "TS1804";
    /// <summary>error: a variable name is not declared in "variables" (or the custom block's "locals").</summary>
    public const string UnknownVariable = "TS1805";
    /// <summary>error: a custom block (function) name is not declared in "functions".</summary>
    public const string UnknownFunction = "TS1806";
    /// <summary>error: a parameter name is not a parameter of the custom block.</summary>
    public const string UnknownParameter = "TS1807";
    /// <summary>error: two variables, functions or parameters share a name (names are case-insensitive), or two scripts share an id.</summary>
    public const string DuplicateName = "TS1808";
    /// <summary>error: "return" or a parameter is used outside a custom block.</summary>
    public const string OutsideFunction = "TS1809";
    /// <summary>error: an instant custom block (or one that returns a value) contains wait, forever, or calls a block that can wait.</summary>
    public const string WaitInInstant = "TS1810";
    /// <summary>error: a script has no event hat.</summary>
    public const string MissingEvent = "TS1811";
    /// <summary>error: a branch name is not one of the C-block's branches.</summary>
    public const string UnknownBranch = "TS1812";
    /// <summary>error: a dropdown value is not one of the allowed options (e.g. an unknown key name).</summary>
    public const string InvalidOption = "TS1813";
    /// <summary>error: the file exceeds size limits (blocks, nesting depth, scripts, text length).</summary>
    public const string TooLarge = "TS1814";
    /// <summary>warning: a .json file in VisualScripts/ does not end with ".blocks.json" and is ignored.</summary>
    public const string FileNaming = "TS1815";
    /// <summary>warning: blocks after a cap block (stop, return, delete this object) never run.</summary>
    public const string Unreachable = "TS1816";
    /// <summary>error: an event hat's inputs must be plain values (not nested blocks).</summary>
    public const string HatInputNotLiteral = "TS1817";
    /// <summary>error: a variable, function or parameter name is empty, longer than 64 characters or contains { } characters.</summary>
    public const string InvalidName = "TS1818";
    /// <summary>error: two block script files use the same id.</summary>
    public const string DuplicateScriptId = "TS1819";
    /// <summary>error: a block script file is too large or cannot be read.</summary>
    public const string FileUnreadable = "TS1820";
    /// <summary>warning: a function result is used where it is not needed, or a value-less function is used as a value.</summary>
    public const string NoResult = "TS1821";
    /// <summary>error: block code (code mode) can't be read: something is missing, misplaced or misspelled.</summary>
    public const string CodeSyntax = "TS1822";
    /// <summary>error: block code uses something from another programming language that has no block.</summary>
    public const string CodeUnsupported = "TS1823";
    /// <summary>warning: an object has a start value for a variable that its block script doesn't have, or that can't hold it.</summary>
    public const string StartValue = "TS1824";
    /// <summary>warning: a block names a scene the project doesn't have.</summary>
    public const string UnknownScene = "TS1825";
    /// <summary>error: a place in the file holds no readable block. It is kept as it is, but the script can't run.</summary>
    public const string DamagedBlock = "TS1826";
    /// <summary>warning: a block names no sound, one the project doesn't have, or one the game can't play.</summary>
    public const string UnknownSound = "TS1827";
}
