using System.Numerics;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.EntityComponentSystem;
using Tessera.Rendering2D;
using Tessera.VisualScripting;

namespace Tessera.UI;

/// <summary>Rows of cells that show the items of a list: an inventory, a level choice, a shop.</summary>
[ComponentInfo("UiGrid", Category = "UI", Description = "Rows of cells that show the items of a list variable, such as an inventory. An item with the name of a picture in the project is drawn as that picture.")]
public sealed class UiGrid : UiBox, IHasFont
{
    private readonly Dictionary<string, string?> _pictures = new(StringComparer.OrdinalIgnoreCase);
    private (AssetDatabase? Assets, int Count) _picturesOf;

    public UiGrid() => Size = new Vector2(5, 3);

    [Property("Cells in a row.", Min = 1, Max = 50)]
    public int Columns { get; set; } = 5;

    [Property("Rows of cells.", Min = 1, Max = 50)]
    public int Rows { get; set; } = 3;

    [Property("Space between the cells and around them.", Min = 0)]
    public float Gap { get; set; } = 0.12f;

    [Property("Name of the list it shows. Use a list that is for all objects, or one of a script on this object.")]
    public string List { get; set; } = "";

    [Property("Color of the cells.")]
    public Color CellColor { get; set; } = Color.FromBytes(0x3A, 0x42, 0x4E);

    [Property("Color of the edge of the cell that was clicked last (transparent = don't show it).")]
    public Color ChosenColor { get; set; } = Color.White;

    [Property("Letter height of items that are text. They get smaller when they don't fit.", Min = 0.05)]
    public float TextSize { get; set; } = 0.35f;

    [Property("Font file to use. Import a .ttf or .otf file in Assets. Empty = the built-in font.", AssetType = AssetType.Font)]
    public AssetRef Font { get; set; }

    [Property("Text color.")]
    public Color TextColor { get; set; } = Color.White;

    public override bool IsInteractive => true;
    public override bool CatchesPointer => true;

    /// <summary>The cell the player clicked last: 1 = the first one, 0 = none.</summary>
    public int ChosenCell { get; set; }
    /// <summary>What is in <see cref="ChosenCell"/>, or empty text.</summary>
    public BlockValue ChosenItem => Item(ChosenCell - 1);

    private int CellCount => Math.Clamp(Columns, 1, 50) * Math.Clamp(Rows, 1, 50);

    private BlockValue Item(int index) =>
        VariableText.Find(GameObject, Game, List)?.AsList() is { } list && index >= 0 && index < list.Count ? list.Items[index] : BlockValue.EmptyText;

    /// <summary>The rectangle of a cell, counted from 0 along the rows from the top-left.</summary>
    public UiRect Cell(UiRect r, int index)
    {
        int columns = Math.Clamp(Columns, 1, 50), rows = Math.Clamp(Rows, 1, 50);
        float gap = MathF.Max(Gap, 0);
        var size = Vector2.Max((r.Size - new Vector2(columns + 1, rows + 1) * gap) / new Vector2(columns, rows), Vector2.Zero);
        var topLeft = new Vector2(r.Min.X + gap + index % columns * (size.X + gap), r.Max.Y - gap - index / columns * (size.Y + gap));
        return new UiRect(topLeft - new Vector2(0, size.Y), topLeft + new Vector2(size.X, 0));
    }

    private int CellAt(UiRect r, Vector2 at)
    {
        for (int i = 0; i < CellCount; i++) if (Cell(r, i).Contains(at)) return i;
        return -1;
    }

    private int _keyCell;
    private int KeyCell => Math.Clamp(_keyCell, 0, CellCount - 1);

    internal override UiRect KeyRect(UiPlaced placed) => Cell(placed.Rect, KeyCell);

    internal override bool KeyMoved(UiPlaced placed, UiDirection to)
    {
        int columns = Math.Clamp(Columns, 1, 50), x = KeyCell % columns, y = KeyCell / columns;
        (x, y) = to switch { UiDirection.Left => (x - 1, y), UiDirection.Right => (x + 1, y), UiDirection.Up => (x, y - 1), _ => (x, y + 1) };
        if (x < 0 || x >= columns || y < 0 || y >= Math.Clamp(Rows, 1, 50)) return false;
        _keyCell = y * columns + x;
        return true;
    }

    internal override void PointerClicked(UiPlaced placed, Vector2 at) => ChosenCell = CellAt(placed.Rect, at) + 1;

    internal override void Draw(UiPainter paint, UiPlaced placed)
    {
        DrawBox(paint, placed.Rect, Color);
        var ui = Game?.Get<UiInput>();
        int over = placed.Enabled && ui?.Highlighted == this ? ui.Chosen == this ? KeyCell : CellAt(placed.Rect, ui.Pointer) : -1;
        for (int i = 0; i < CellCount; i++)
        {
            var cell = Cell(placed.Rect, i);
            float radius = MathF.Min(CornerRadius, cell.Size.Y / 4);
            paint.Box(cell, radius, Shade(CellColor, i == over, i == over && ui!.IsPressed(this)), i == ChosenCell - 1 ? 0.05f : 0, ChosenColor);
            var item = Item(i).AsText();
            if (item.Length == 0) continue;
            var inside = cell.Inset(0.08f);
            if (Picture(paint.Assets, item) is { } picture)
            {
                float side = MathF.Min(inside.Size.X, inside.Size.Y);
                var middle = inside.At(new Vector2(0.5f));
                paint.Picture(new UiRect(middle - new Vector2(side / 2), middle + new Vector2(side / 2)), picture, 0, Color.White);
            }
            else paint.Text(i, item, inside, TextSize, TextColor, new Vector2(0.5f));
        }
    }

    /// <summary>Id of the picture with this id or file name, or null.</summary>
    private string? Picture(AssetDatabase? assets, string item)
    {
        if (assets is null) return null;
        if (_picturesOf != (assets, assets.Assets.Count)) { _pictures.Clear(); _picturesOf = (assets, assets.Assets.Count); }
        if (_pictures.TryGetValue(item, out var id)) return id;
        if (_pictures.Count > 500) _pictures.Clear();
        return _pictures[item] = UiPictures.Find(assets, item);
    }
}

/// <summary>Finds pictures of the project by what a block calls them.</summary>
public static class UiPictures
{
    /// <summary>Id of the texture with this id, or with this file name (with or without the ending), or null.</summary>
    public static string? Find(AssetDatabase? assets, string name)
    {
        if (assets is null || name.Length == 0) return null;
        if (assets.Get(name) is { Type: AssetType.Texture } byId) return byId.Id;
        return assets.Assets.Where(a => a.Type == AssetType.Texture
                && (string.Equals(a.FileName, name, StringComparison.OrdinalIgnoreCase) || string.Equals(Path.GetFileNameWithoutExtension(a.FileName), name, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(a => a.RelativePath, StringComparer.OrdinalIgnoreCase).FirstOrDefault()?.Id;
    }
}
