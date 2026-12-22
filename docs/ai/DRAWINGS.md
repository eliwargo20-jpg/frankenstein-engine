# Drawings and costumes

The **Draw** page makes the pictures of a game, with shapes (vector) or pixels (bitmap). A drawing has one or more **costumes**: pictures of
the same size that an object can switch between.

## Files
| File | What it is |
|---|---|
| `Drawings/<Name>.drawing.json` | The drawing: every layer, shape and pixel. Only the editor reads it. Schema: [../schemas/drawing.schema.json](../schemas/drawing.schema.json) |
| `Assets/Drawings/<Name>.png` with `.meta` | Made from it when you save. All costumes in one sprite sheet, one frame for each. This is what the game shows |

- Objects refer to the **picture** by its id (`texture` in the drawing), never to the drawing. Sprites, animations, particle effects and screen
  elements can all use it.
- Don't change the picture in another program: the next save of the drawing writes it again.
- The `.meta` lists the names of the costumes in `costumes`. Moving or deleting costumes changes the frame numbers in the open scene and in
  animations; the Console names other files to check.
- A file with something unknown in it is not opened and not overwritten. `tessera validate` says what is wrong (codes TS2401 to TS2403).
- To make drawings without the editor, write a plain PNG instead: it needs no drawing file, and **Edit in Draw** in Assets turns it into one later.

## The page
Tools on the left, canvas in the middle, live preview in the upper right, properties, colors and layers below it, costumes at the bottom.
Drag the bars between the parts to resize them; hide parts or reset them in **View**. The editor remembers the arrangement.

| | Shapes | Pixels |
|---|---|---|
| Tools | Select, Edit Points, Pencil, Pen, Eraser, Line, Rectangle, Circle, Polygon, Star, Fill, Text | Select Area, Magic Wand, Brush, Pixel Pencil, Eraser, Line, Rectangle, Circle, Polygon, Star, Fill, Text |
| Both | Eyedropper, Hand, Zoom | Eyedropper, Hand, Zoom |
| Change | Fill, two-color gradients, outline, dashes, order, align, groups, join, cut out, overlap, pieces | Selected pixels: move, copy, flip, turn |

- **Preview:** always the costume that is open, also in the middle of a stroke. It can play all costumes, and show other backgrounds, sizes and
  turns, the origin and the outline of the picture.
- **Moved shapes snap** to the edges and the middle of the canvas and of other shapes, with a line that shows it. Hold Alt to move freely.
- **Shapes to pixels and back** never happens by itself. The Drawing menu asks for it, makes a new costume and keeps the old one. Pixels to shapes
  follows the edges of the colors, so photos and soft edges need cleaning up afterwards.
- **Pixel art:** choose it for a new drawing. Everything stays on whole pixels, and the game shows them sharp.
- **Import:** PNG, JPEG, WebP, GIF (each picture becomes a costume), SVG and sprite sheets. The page says what of an SVG it had to leave out.
- **Export:** PNG, JPEG, WebP and SVG; this costume, the selection, each costume or one sheet.
- **Undo, saving and recovery** work as everywhere: Ctrl+Z, Ctrl+S, and a copy of unsaved drawings every 60 seconds.

Limits: 2048 × 2048 pixels, 256 costumes, 64 layers in a costume; all costumes together must fit into a picture of 8192 × 8192.

## Blocks
Category 2D Graphics. They work on the object's `SpriteRenderer`, with every sprite sheet, not only drawings.

| Block | What it does |
|---|---|
| `costume.switch` | `costume`: a name, or a number from 1. Numbers past the end go round, as in Scratch |
| `costume.next`, `costume.previous` | The next or previous one, round again at the end |
| `costume.current` | `what`: `name` or `number` |

The first three stop the animation of the object, which would otherwise change the costume again at once. **Animate** on the Draw page makes an animation
of all costumes ([ANIMATION.md](ANIMATION.md)).

## Where it is in the code
- `src/Engine/Tessera.Engine/Drawings/`: the document, its file, pixel tools, tracing, SVG. No screen and no image library.
- `src/Editor/Tessera.Editor/Drawings/`: `DrawingStore` (files, undo, drafts, writing the picture), `DrawingEditor` (what the tools and panels change),
  `Tools/`, `DrawingCanvas`, `DrawingPreview`, the panels, and `DrawingRenderer`, which draws a costume for the canvas, the preview, the list and the
  saved picture alike.
