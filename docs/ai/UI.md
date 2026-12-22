# Screen elements (UI)

Buttons, texts, bars and menus on the game screen. An element is an ordinary scene object with one `Ui…` component, so it can have a
script, be a prefab and be shown, hidden and found by name like any other object. In the editor: **UI Designer**.

| Component | What it is |
|---|---|
| `UiPanel` | A box, with a color or picture, to put other elements in |
| `UiLabel` | Text that wraps in its box. `{name}` shows a variable |
| `UiImage` | A picture, or one frame of a sprite sheet |
| `UiButton` | A button with text, or a picture |
| `UiBar` | Progress or health bar. Below `lowPercent` it takes the `lowColor` |
| `UiSlider` | A handle the player drags to choose a number |
| `UiTextBox` | A box the player types in |
| `UiGrid` | Cells that show the items of a list, such as an inventory. An item named like a picture of the project is drawn as that picture |
| `UiDialogue` | A box in which characters talk, letter by letter |

Every property with its default: `tessera components`, or [scene.schema.json](../schemas/scene.schema.json).

## Where an element is

The screen is always 10 units high; its width follows from the shape of the window (17.78 at 16:9). `y` goes up.

- `anchor`: the corner, edge or middle of the screen it is attached to. With a parent that is also an element, it is that of the parent.
- The Transform `position` is the distance from there to the same point of the element. `anchor: "TopLeft"`, `position: [0.3, -0.3, 0]`
  puts the top left corner of the element 0.3 units from both edges, on every screen.
- `size`: width and height. `stretch` (`Width`, `Height`, `Both`) takes it from the screen or parent instead, minus `margin` at both sides.
- Rotation and scale are ignored (`TS2302`).
- Drawing order: `layer`, then the order of the objects in the scene. What is inside an element is always above it. All elements are above the world.
- `visible: false` hides an element with everything inside it. `enabled: false` dims it and stops it from reacting.

```json
{ "id": "play", "name": "Play Button", "parent": "menu", "components": [
  { "type": "Transform", "position": [0, -2, 0] },
  { "type": "UiButton", "text": "Play", "size": [4, 1], "anchor": "Top" },
  { "type": "VisualScript", "script": "play-button" } ] }
```

## Variables

`{name}` in a text and `variable` of a bar, slider or text box (`list` of a grid) use a block variable: first one of a script on the same
object, then a scene or global variable. A bar with `variable: "health"` needs no blocks. A slider and a text box also write to it.

## Menus with keys and a gamepad

Switch **Menu** on for the panel (`"menu": true`). While the panel is shown, the player can use everything in it without a mouse:

| Does | Keyboard | Gamepad |
|---|---|---|
| Choose the next element in a direction | Arrow keys | Left stick or cross |
| Press a button, type in a text box, click a cell | Enter, Space | A |
| Move a slider | Left, Right | the same |
| Press the button named in `backButton` | Escape | B |

- The chosen element has a frame in `menuColor`. It disappears when the mouse is used; the first key after that only brings it back.
- The top left element is chosen first. `ui.choose` picks another one, also before the menu is shown. A menu remembers its last one.
- When several menus are shown, the front one gets the keys. A dialogue box that is talking and an "ask" question go first.
- A button is clicked when the key is **let go**, so the same press doesn't also jump or shoot in the game that goes on. Keys held while a
  menu opens don't count until they are let go.
- Menu keys still reach the game. Pause it, or don't show a menu while the player walks with the arrow keys.
- Hidden and switched-off elements are skipped. Past the last one of a row or column it goes on at the other end.

```json
{ "type": "UiPanel", "menu": true, "backButton": "Resume Button", "size": [6, 6] }
```

## Blocks (category User Interface)

The `element` input is an object's name or id. Empty means the object the script is on; the editor shows it as "me".

| Block | Use |
|---|---|
| `ui.whenClicked`, `ui.whenChanged`, `ui.whenEntered` | Events: clicked; slider moved or text typed; Enter pressed in a text box. `ui.whenClicked` also works for sprites in 2D scenes |
| `ui.show`, `ui.hide`, `ui.setEnabled`, `ui.isShown` | Showing, hiding, switching on and off |
| `ui.isPointedAt`, `ui.isOverAny` | Is the mouse on it, or on any element (to not shoot when a button is clicked) |
| `ui.choose`, `ui.isChosen` | Move the frame of a menu to an element; is it chosen with the keys, or is the mouse on it |
| `ui.setText`, `ui.getText` | Labels, buttons and text boxes |
| `ui.setValue`, `ui.changeValue`, `ui.setMax`, `ui.value` | Bars and sliders |
| `ui.setPicture`, `ui.setColor` | Looks |
| `ui.chosenItem`, `ui.chosenCell` | What was clicked in a grid (cells count from 1) |
| `ui.say` | A character talks in a dialogue box; the script goes on when the player has read it |

## UI Designer (editor)

- Click an element on the left, or drag it onto the screen. It is attached to the nearest corner, edge or middle; dropped on a panel, it goes inside.
- Drag to move, drag a square to resize. Edges snap to other elements and the screen; Ctrl does the opposite of the **Snap** switch, Shift
  keeps the shape. Arrow keys move by 0.05, with Shift by 0.5. Each drag is one undo step, Escape takes it back.
- **Attached** and **Full Width / Full Height** change `anchor` and `stretch` and leave the element where it is.
- The list at the top left shows the layout on other screens (phone, tablet, 4:3, 21:9). A dotted outline marks what sticks out.
- **When Clicked…** (or When Changed…, When Entered…) opens the element's blocks, and makes the script if there is none.
- See-through panels, such as the one of **Game HUD**, don't catch the mouse. Select them in the hierarchy.

Code: `src/Editor/Tessera.Editor/UiDesigner/` and `src/Engine/Tessera.Engine/UI/` (`UiLayout` computes the places; the game, the editor and the mouse all use it. `UiMenuControl` handles menus).

## Not there yet

Scrolling and cutting off at a panel's edge, pictures with stretched middles
(nine-slice), click sounds, and splitting long dialogue over pages (the text gets smaller instead).
