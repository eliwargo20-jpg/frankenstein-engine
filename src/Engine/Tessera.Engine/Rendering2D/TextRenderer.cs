using System.Numerics;
using System.Text;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.SceneManagement;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Rendering2D;

/// <summary>Side the lines of a text line up on.</summary>
public enum TextAlign
{
    /// <summary>Centered in the world; on the screen, towards the chosen corner or edge.</summary>
    Auto, Left, Center, Right,
}

/// <summary>Where a text is placed.</summary>
public enum TextAnchor
{
    /// <summary>At the object's position in the game world.</summary>
    World,
    /// <summary>Fixed to the screen; the object's position is the offset from this corner, edge or the middle.</summary>
    TopLeft, Top, TopRight, Left, Center, Right, BottomLeft, Bottom, BottomRight,
}

/// <summary>Draws text in the world or fixed to the screen (scores, messages, labels).</summary>
[ComponentInfo("TextRenderer", Category = "2D",
    Description = "Draws text in the world or fixed to the screen. {name} in the text shows the variable 'name' while the game runs, e.g. \"Score: {score}\".")]
public sealed class TextRenderer : Component, ISpriteSource2D
{
    private (string Text, float Size, float MaxWidth, float Align) _key;
    private TextLayout? _layout;

    [Property("Text to show. {name} shows a block variable: first one of this object, then a scene or game variable.", Multiline = true)]
    public string Text { get; set; } = "Text";

    [Property("Letter size. In the world: world units. On the screen: the screen is 10 units high, so 0.5 is 1/20 of its height.", Min = 0.01)]
    public float Size { get; set; } = 0.5f;

    [Property("Text color.")]
    public Color Color { get; set; } = Color.White;

    [Property("World = at the object. Anything else fixes the text to the screen, with the object's position as the offset from there.")]
    public TextAnchor Anchor { get; set; }

    [Property("Side the lines line up on. Auto = centered in the world, towards the corner on the screen.")]
    public TextAlign Align { get; set; }

    [Property("Lines longer than this wrap (0 = never).", Min = 0)]
    public float MaxWidth { get; set; }

    [Property("Color of a rounded box behind the text (transparent = no box).")]
    public Color BackgroundColor { get; set; } = new(0, 0, 0, 0);

    [Property("Sorting layer. Higher layers draw on top. Text fixed to the screen is always above the world.")]
    public int Layer { get; set; }

    [Property("Order within the layer. Higher draws on top.")]
    public int Order { get; set; }

    [Property("Whether the text is drawn.")]
    public bool Visible { get; set; } = true;

    /// <summary>The text as shown: with variables filled in while the game runs, otherwise as written.</summary>
    public string DisplayText => Game is null || !Text.Contains('{') ? Text : Fill(Text);

    private string Fill(string text)
    {
        var sb = new StringBuilder();
        int pos = 0;
        while (pos < text.Length)
        {
            int close = text.IndexOf('}', pos);
            int open = close < 0 ? -1 : text.LastIndexOf('{', close, close - pos + 1); // names can't contain braces: use the inner pair
            if (close < 0) break;
            if (open < 0) { sb.Append(text, pos, close + 1 - pos); pos = close + 1; continue; }
            sb.Append(text, pos, open - pos);
            if (Find(text[(open + 1)..close].Trim()) is { } value) sb.Append(value.AsText());
            else sb.Append(text, open, close + 1 - open); // unknown names stay visible, so a typo is easy to spot
            pos = close + 1;
        }
        return sb.Append(text, pos, text.Length - pos).ToString();
    }

    private BlockValue? Find(string name)
    {
        if (name.Length == 0 || GameObject is null) return null;
        foreach (var script in GameObject.GetComponents<VisualScript>())
            if (script.FindObjectVariable(name) is { } own) return own;
        return SharedVariables.For(Game).Find(name);
    }

    /// <inheritdoc />
    public void CollectSprites(Scene scene, GameObject owner, RenderQueue2D queue)
    {
        if (!Visible) return;
        var text = DisplayText;
        if (text.Length == 0) return;
        bool onScreen = Anchor != TextAnchor.World;
        var pivot = AnchorPoint(Anchor);
        float align = Align switch { TextAlign.Left => 0, TextAlign.Center => 0.5f, TextAlign.Right => 1, _ => pivot.X };
        if (!onScreen) pivot.X = align;
        var key = (text, Size, MaxWidth, align);
        if (_layout is null || _key != key)
        {
            _layout = TextLayout.Create(text, Size, MaxWidth, align);
            _key = key;
        }

        Matrix4x4 at;
        if (onScreen) at = scene.GetWorldMatrix(owner) * queue.ScreenPlacement(pivot);
        else if (queue.WorldPlacement(scene.GetWorldMatrix(owner)) is { } world) at = world;
        else return; // behind a 3D camera
        if (BackgroundColor.A > 0)
        {
            var pad = new Vector2(Size * 0.45f, Size * 0.2f);
            // Keep the box, not only the letters, inside the chosen corner.
            if (onScreen) at = Matrix4x4.CreateTranslation((1 - 2 * pivot.X) * pad.X, (1 - 2 * pivot.Y) * pad.Y, 0) * at;
            queue.AddPanel(at, -pivot * _layout.Size - pad, _layout.Size + pad * 2, Size * 0.35f, BackgroundColor, Layer, Order, owner, onScreen);
        }
        queue.AddText(_layout, at, pivot, Color, Layer, Order, owner, onScreen);
    }

    /// <summary>(0,0) = bottom-left … (1,1) = top-right of the screen; the text's own corner of the same name goes there.</summary>
    public static Vector2 AnchorPoint(TextAnchor anchor)
    {
        if (anchor == TextAnchor.World) return new Vector2(0.5f, 0.5f);
        int i = (int)anchor - 1;
        return new Vector2(i % 3 * 0.5f, 1 - i / 3 * 0.5f);
    }
}

/// <summary>Validation of <see cref="TextRenderer"/> components.</summary>
public static class TextValidation
{
    /// <summary>warning: the text has characters the built-in font can't draw.</summary>
    public const string UnsupportedCharacter = "TS2101";

    public static void Validate(Scene scene, IssueList issues)
    {
        for (int i = 0; i < scene.Objects.Count; i++)
            for (int j = 0; j < scene.Objects[i].Components.Count; j++)
            {
                if (scene.Objects[i].Components[j] is not TextRenderer t) continue;
                var missing = t.Text.EnumerateRunes().Where(r => !Rune.IsControl(r) && !BuiltInFont.Default.Has(r)).Distinct().Take(10).ToList();
                if (missing.Count > 0)
                    issues.Warning(UnsupportedCharacter,
                        $"The text of '{scene.Objects[i].Name}' uses characters the built-in font doesn't have: {string.Join(" ", missing)}. They show as empty boxes.",
                        $"{Serialization.JsonPaths.Component(scene, i, j)}.text",
                        "Use Latin, Greek or Cyrillic letters, digits and common symbols, or draw the text as a sprite.");
            }
    }
}
