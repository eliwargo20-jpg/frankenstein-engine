using System.Numerics;
using Tessera.Debugging;
using Tessera.Input;
using Tessera.Runtime;
using Tessera.Validation;
using SilkButton = Silk.NET.Input.ButtonName;
using SilkKey = Silk.NET.Input.Key;
using SilkMouse = Silk.NET.Input.MouseButton;

namespace Tessera.Engine.Tests;

public class InputStateTests
{
    [Fact]
    public void KeyPress_HoldRelease_EdgesLastOneFrame()
    {
        var s = new InputState();
        s.SetKey(Key.Space, true);
        Assert.True(s.IsKeyDown(Key.Space));
        Assert.True(s.WasKeyPressed(Key.Space));
        Assert.False(s.WasKeyReleased(Key.Space));
        s.NextFrame();

        Assert.True(s.IsKeyDown(Key.Space));
        Assert.False(s.WasKeyPressed(Key.Space));
        Assert.True(s.WasKeyDownLastFrame(Key.Space));
        s.SetKey(Key.Space, true); // OS key repeat
        Assert.False(s.WasKeyPressed(Key.Space));
        s.NextFrame();

        s.SetKey(Key.Space, false);
        Assert.False(s.IsKeyDown(Key.Space));
        Assert.True(s.WasKeyReleased(Key.Space));
        s.NextFrame();
        Assert.False(s.WasKeyReleased(Key.Space));
        Assert.False(s.WasKeyDownLastFrame(Key.Space));
    }

    [Fact]
    public void PressAndReleaseInSameFrame_IsNotLost()
    {
        var s = new InputState();
        s.SetKey(Key.Z, true);
        s.SetKey(Key.Z, false);
        Assert.True(s.WasKeyPressed(Key.Z));
        Assert.True(s.WasKeyReleased(Key.Z));
        Assert.False(s.IsKeyDown(Key.Z));
        s.NextFrame();
        Assert.False(s.WasKeyPressed(Key.Z));
        Assert.False(s.WasKeyReleased(Key.Z));
    }

    [Fact]
    public void Mouse_ButtonsPositionAndScroll()
    {
        var s = new InputState();
        s.SetMouseButton(MouseButton.Left, true);
        s.SetMousePosition(new Vector2(10, 20));
        s.AddScroll(1);
        s.AddScroll(0.5f);
        s.AddScroll(float.NaN);
        s.SetMousePosition(new Vector2(float.NaN, 1));
        Assert.True(s.IsMouseDown(MouseButton.Left));
        Assert.True(s.WasMousePressed(MouseButton.Left));
        Assert.Equal(new Vector2(10, 20), s.MousePosition);
        Assert.Equal(1.5f, s.MouseScroll);
        s.NextFrame();
        Assert.Equal(0f, s.MouseScroll);
        Assert.Equal(new Vector2(10, 20), s.MousePosition);
        s.SetMouseButton(MouseButton.Left, false);
        Assert.True(s.WasMouseReleased(MouseButton.Left));
    }

    [Fact]
    public void Gamepad_ButtonsAxesClampAndOutOfRangeIgnored()
    {
        var s = new InputState();
        s.SetGamepadButton(1, GamepadButton.A, true);
        s.SetGamepadAxis(1, GamepadAxis.LeftX, 2f);
        s.SetGamepadAxis(1, GamepadAxis.LeftTrigger, -0.5f);
        s.SetGamepadAxis(1, GamepadAxis.LeftY, float.PositiveInfinity);
        s.SetGamepadButton(9, GamepadButton.A, true); // ignored
        s.SetGamepadButton(-1, GamepadButton.A, true); // ignored

        Assert.True(s.IsGamepadConnected(1));
        Assert.False(s.IsGamepadConnected(0));
        Assert.True(s.IsGamepadButtonDown(GamepadButton.A, 1));
        Assert.True(s.WasGamepadButtonPressed(GamepadButton.A, 1));
        Assert.False(s.IsGamepadButtonDown(GamepadButton.A, 0));
        Assert.False(s.IsGamepadButtonDown(GamepadButton.A, 9));
        Assert.Equal(1f, s.GetGamepadAxis(GamepadAxis.LeftX, 1));
        Assert.Equal(0f, s.GetGamepadAxis(GamepadAxis.LeftTrigger, 1));
        Assert.Equal(0f, s.GetGamepadAxis(GamepadAxis.LeftY, 1));
        Assert.Equal(0f, s.GetGamepadAxis(GamepadAxis.LeftX, 7));

        s.NextFrame();
        s.DisconnectGamepad(1);
        Assert.False(s.IsGamepadConnected(1));
        Assert.False(s.IsGamepadButtonDown(GamepadButton.A, 1));
        Assert.True(s.WasGamepadButtonReleased(GamepadButton.A, 1));
        Assert.Equal(0f, s.GetGamepadAxis(GamepadAxis.LeftX, 1));
    }

    [Fact]
    public void ReleaseAll_ReleasesEverything()
    {
        var s = new InputState();
        s.SetKey(Key.A, true);
        s.SetMouseButton(MouseButton.Right, true);
        s.SetGamepadButton(0, GamepadButton.B, true);
        s.SetGamepadAxis(0, GamepadAxis.RightX, 0.7f);
        s.NextFrame();
        s.ReleaseAll();
        Assert.False(s.IsKeyDown(Key.A));
        Assert.True(s.WasKeyReleased(Key.A));
        Assert.True(s.WasMouseReleased(MouseButton.Right));
        Assert.True(s.WasGamepadButtonReleased(GamepadButton.B));
        Assert.Equal(0f, s.GetGamepadAxis(GamepadAxis.RightX));
    }

    [Fact]
    public void UnknownAndInvalidValues_AreIgnored()
    {
        var s = new InputState();
        s.SetKey(Key.Unknown, true);
        s.SetKey((Key)9999, true);
        s.SetMouseButton((MouseButton)42, true);
        Assert.False(s.IsKeyDown(Key.Unknown));
        Assert.False(s.IsKeyDown((Key)9999));
        Assert.False(s.IsMouseDown((MouseButton)42));
        Assert.False(s.IsActionDown("Jump"));
        Assert.Equal(0f, s.GetAxis("MoveX"));
    }
}

public class InputMapTests
{
    private static IssueList Issues(string file = InputMap.FileRelativePath) => new() { CurrentFile = file };

    [Fact]
    public void Default_HasDocumentedBindings()
    {
        var m = InputMap.CreateDefault();
        Assert.Equal(5, m.Actions.Count);
        Assert.Equal(2, m.Axes.Count);

        Assert.True(m.TryGetAxis("MoveX", out var mx));
        Assert.Equal(new[] { Key.A, Key.Left }, mx.NegativeKeys);
        Assert.Equal(new[] { Key.D, Key.Right }, mx.PositiveKeys);
        Assert.Equal(GamepadAxis.LeftX, mx.GamepadAxis);
        Assert.Equal(0.2f, mx.DeadZone);
        Assert.False(mx.Invert);

        Assert.True(m.TryGetAxis("movey", out var my)); // case-insensitive
        Assert.Equal(new[] { Key.S, Key.Down }, my.NegativeKeys);
        Assert.Equal(new[] { Key.W, Key.Up }, my.PositiveKeys);
        Assert.Equal(GamepadAxis.LeftY, my.GamepadAxis);

        void Check(string name, Key[] keys, MouseButton[] mouse, GamepadButton[] pad)
        {
            Assert.True(m.TryGetAction(name, out var a), name);
            Assert.Equal(keys, a.Keys);
            Assert.Equal(mouse, a.MouseButtons);
            Assert.Equal(pad, a.GamepadButtons);
        }
        Check("Jump", [Key.Space, Key.Z], [], [GamepadButton.A]);
        Check("Fire", [Key.J, Key.X], [MouseButton.Left], [GamepadButton.X]);
        Check("Dash", [Key.LeftShift, Key.K], [], [GamepadButton.B]);
        Check("Interact", [Key.E], [], [GamepadButton.Y]);
        Check("Pause", [Key.Escape, Key.P], [], [GamepadButton.Start]);
    }

    [Fact]
    public void Serialize_IsDeterministicAndRoundTrips()
    {
        var m = InputMap.CreateDefault();
        var text = m.Serialize();
        Assert.Equal(text, InputMap.CreateDefault().Serialize());
        Assert.DoesNotContain("\r", text);
        Assert.EndsWith("\n", text);
        Assert.Contains("\"formatVersion\": 1", text);
        Assert.Contains("\"keys\": [\"Space\", \"Z\"]", text);
        Assert.Contains("\"mouseButtons\": []", text);
        Assert.Contains("\"gamepadAxis\": \"LeftX\"", text);
        Assert.Contains("\"deadZone\": 0.2", text);
        Assert.True(text.IndexOf("\"Dash\"", StringComparison.Ordinal) < text.IndexOf("\"Jump\"", StringComparison.Ordinal), "actions sorted by name");

        var issues = Issues();
        var loaded = InputMap.Deserialize(text, issues);
        Assert.Empty(issues.Items);
        Assert.NotNull(loaded);
        Assert.Equal(text, loaded!.Serialize());
    }

    [Fact]
    public void RoundTrip_CustomValues()
    {
        var m = new InputMap();
        var ax = new InputAxis("Aim") { GamepadAxis = GamepadAxis.RightY, DeadZone = 0.35f, Invert = true };
        ax.PositiveKeys.Add(Key.Keypad8);
        m.SetAxis(ax);
        var empty = new InputAxis("NoPad");
        empty.NegativeKeys.Add(Key.Q);
        m.SetAxis(empty);
        var a = new InputAction("Shoot");
        a.MouseButtons.AddRange([MouseButton.Left, MouseButton.Middle]);
        a.GamepadButtons.Add(GamepadButton.RightBumper);
        m.SetAction(a);

        var issues = Issues();
        var loaded = InputMap.Deserialize(m.Serialize(), issues)!;
        Assertions.NoErrors(issues.Items);
        Assert.True(loaded.TryGetAxis("Aim", out var la));
        Assert.Equal(GamepadAxis.RightY, la.GamepadAxis);
        Assert.Equal(0.35f, la.DeadZone, 5);
        Assert.True(la.Invert);
        Assert.Equal(new[] { Key.Keypad8 }, la.PositiveKeys);
        Assert.True(loaded.TryGetAxis("NoPad", out var np));
        Assert.Null(np.GamepadAxis);
        Assert.Contains("\"gamepadAxis\": null", m.Serialize());
        Assert.True(loaded.TryGetAction("shoot", out var la2));
        Assert.Equal(new[] { MouseButton.Left, MouseButton.Middle }, la2.MouseButtons);
        Assert.Equal(new[] { GamepadButton.RightBumper }, la2.GamepadButtons);
    }

    [Fact]
    public void Deserialize_AcceptsCaseInsensitiveNamesAndWritesCanonical()
    {
        var issues = Issues();
        var m = InputMap.Deserialize("""{ "formatVersion": 1, "actions": { "Jump": { "keys": ["space", "LEFTSHIFT"], "gamepadButtons": ["start"] } } }""", issues)!;
        Assert.Empty(issues.Items);
        Assert.True(m.TryGetAction("Jump", out var j));
        Assert.Equal(new[] { Key.Space, Key.LeftShift }, j.Keys);
        Assert.Contains("[\"Space\", \"LeftShift\"]", m.Serialize());
    }

    [Fact]
    public void UnknownKey_ReportsPathAndDidYouMean()
    {
        var issues = Issues();
        var m = InputMap.Deserialize("""{ "formatVersion": 1, "actions": { "Jump": { "keys": ["Space", "Spcae"] } } }""", issues)!;
        var i = Assertions.HasIssue(issues.Items, InputIssueCodes.UnknownKey);
        Assert.Equal(IssueSeverity.Error, i.Severity);
        Assert.Equal("actions.Jump.keys[1]", i.JsonPath);
        Assert.Equal(InputMap.FileRelativePath, i.File);
        Assert.Contains("Spcae", i.Message);
        Assert.Contains("Did you mean \"Space\"", i.Hint);
        // The valid binding is kept.
        Assert.True(m.TryGetAction("Jump", out var j));
        Assert.Equal(new[] { Key.Space }, j.Keys);
    }

    [Theory]
    [InlineData("Shift", "LeftShift")]
    [InlineData("Ctrl", "LeftControl")]
    [InlineData("Esc", "Escape")]
    [InlineData("1", "D1")]
    [InlineData("Return", "Enter")]
    [InlineData("Spcae", "Space")]
    [InlineData("LeftShfit", "LeftShift")]
    [InlineData("Qwertyuiop", null)]
    public void KeySuggestions(string typed, string? expected) => Assert.Equal(expected, InputNames.SuggestKey(typed));

    [Fact]
    public void UnknownMouseAndGamepadNames_AreReported()
    {
        var issues = Issues();
        InputMap.Deserialize("""
            { "formatVersion": 1,
              "actions": { "Fire": { "keys": [], "mouseButtons": ["Lft"], "gamepadButtons": ["LB", "Q"] } },
              "axes": { "MoveX": { "gamepadAxis": "LeftStickX" } } }
            """, issues);
        var mouse = Assertions.HasIssue(issues.Items, InputIssueCodes.UnknownMouseButton);
        Assert.Equal("actions.Fire.mouseButtons[0]", mouse.JsonPath);
        Assert.Contains("Did you mean \"Left\"", mouse.Hint);
        var pads = issues.Items.Where(x => x.Code == InputIssueCodes.UnknownGamepadButton).ToList();
        Assert.Equal(2, pads.Count);
        Assert.Contains("Did you mean \"LeftBumper\"", pads[0].Hint);
        Assert.Equal("actions.Fire.gamepadButtons[1]", pads[1].JsonPath);
        var axis = Assertions.HasIssue(issues.Items, InputIssueCodes.UnknownGamepadAxis);
        Assert.Equal("axes.MoveX.gamepadAxis", axis.JsonPath);
        Assert.Contains("Did you mean \"LeftX\"", axis.Hint);
    }

    [Fact]
    public void UnknownFields_AndWrongTypes_AreReported()
    {
        var issues = Issues();
        var m = InputMap.Deserialize("""
            { "formatVersion": 1, "action": {},
              "actions": { "Jump": { "key": ["Space"] }, "Fire": "J", "Dash": { "keys": "K" }, "Pause": { "keys": [5] } },
              "axes": { "MoveX": { "negativeKeys": ["A"], "deadZone": "big", "invert": 1, "_note": "ok" } } }
            """, issues)!;
        var unknownRoot = issues.Items.First(i => i.Code == IssueCodes.UnknownField && i.JsonPath == "action");
        Assert.Contains("Did you mean \"actions\"", unknownRoot.Hint);
        var unknownKey = issues.Items.First(i => i.Code == IssueCodes.UnknownField && i.JsonPath == "actions.Jump.key");
        Assert.Contains("Did you mean \"keys\"", unknownKey.Hint);
        Assert.Contains(issues.Items, i => i.Code == IssueCodes.WrongType && i.JsonPath == "actions.Fire");
        Assert.Contains(issues.Items, i => i.Code == IssueCodes.WrongType && i.JsonPath == "actions.Dash.keys");
        Assert.Contains(issues.Items, i => i.Code == IssueCodes.WrongType && i.JsonPath == "actions.Pause.keys[0]");
        Assert.Contains(issues.Items, i => i.Code == IssueCodes.WrongType && i.JsonPath == "axes.MoveX.deadZone");
        Assert.Contains(issues.Items, i => i.Code == IssueCodes.WrongType && i.JsonPath == "axes.MoveX.invert");
        Assert.DoesNotContain(issues.Items, i => i.JsonPath?.Contains("_note") == true);
        Assert.False(m.TryGetAction("Fire", out _));
        Assert.True(m.TryGetAxis("MoveX", out var mx));
        Assert.Equal(InputMap.DefaultDeadZone, mx.DeadZone);
        Assert.All(issues.Items, i => Assert.False(string.IsNullOrEmpty(i.Hint), $"{i} has no hint"));
    }

    [Fact]
    public void DuplicateBindings_AreWarnings()
    {
        var issues = Issues();
        var m = InputMap.Deserialize("""
            { "formatVersion": 1,
              "actions": { "Jump": { "keys": ["Space", "space"] } },
              "axes": { "MoveX": { "negativeKeys": ["A"], "positiveKeys": ["A", "D"] } } }
            """, issues)!;
        Assertions.NoErrors(issues.Items);
        var dup = Assertions.HasIssue(issues.Items, InputIssueCodes.DuplicateBinding);
        Assert.Equal(IssueSeverity.Warning, dup.Severity);
        Assert.Equal("actions.Jump.keys[1]", dup.JsonPath);
        var conflict = Assertions.HasIssue(issues.Items, InputIssueCodes.ConflictingAxisKeys);
        Assert.Equal(IssueSeverity.Warning, conflict.Severity);
        Assert.Equal("axes.MoveX", conflict.JsonPath);
        Assert.True(m.TryGetAction("Jump", out var j));
        Assert.Single(j.Keys);
    }

    [Fact]
    public void DuplicateNamesDifferingInCase_AndInvalidNames_AreErrors()
    {
        var issues = Issues();
        var m = InputMap.Deserialize("""
            { "formatVersion": 1, "actions": { "Jump": { "keys": ["Space"] }, "jump": { "keys": ["Z"] }, "bad name!": { "keys": ["X"] } } }
            """, issues)!;
        var dup = Assertions.HasIssue(issues.Items, InputIssueCodes.DuplicateName);
        Assert.Equal("actions.jump", dup.JsonPath);
        var bad = Assertions.HasIssue(issues.Items, InputIssueCodes.InvalidName);
        Assert.Equal("actions[\"bad name!\"]", bad.JsonPath); // non-identifier keys are bracketed so the path is unambiguous
        Assert.True(m.TryGetAction("JUMP", out var j));
        Assert.Equal(new[] { Key.Space }, j.Keys);
        Assert.Single(m.Actions);
    }

    [Fact]
    public void DeadZoneOutOfRange_AndNoBindings()
    {
        var issues = Issues();
        InputMap.Deserialize("""
            { "formatVersion": 1, "actions": { "Nothing": {} }, "axes": { "Empty": {}, "Big": { "positiveKeys": ["D"], "deadZone": 1.5 } } }
            """, issues);
        var dz = Assertions.HasIssue(issues.Items, InputIssueCodes.DeadZoneOutOfRange);
        Assert.Equal("axes.Big.deadZone", dz.JsonPath);
        var nb = issues.Items.Where(i => i.Code == InputIssueCodes.NoBindings).ToList();
        Assert.Equal(2, nb.Count);
        Assert.All(nb, i => Assert.Equal(IssueSeverity.Warning, i.Severity));
    }

    [Fact]
    public void FormatVersion_MissingNewerAndInvalidJson()
    {
        var missing = Issues();
        Assert.NotNull(InputMap.Deserialize("""{ "actions": {} }""", missing));
        Assert.Equal(IssueSeverity.Warning, Assertions.HasIssue(missing.Items, IssueCodes.MissingFormatVersion).Severity);

        var newer = Issues();
        Assert.Null(InputMap.Deserialize("""{ "formatVersion": 2 }""", newer));
        Assertions.HasIssue(newer.Items, IssueCodes.NewerFormat);

        var broken = Issues();
        Assert.Null(InputMap.Deserialize("{ \"formatVersion\": 1, ", broken));
        Assertions.HasIssue(broken.Items, IssueCodes.InvalidJson);

        var array = Issues();
        Assert.Null(InputMap.Deserialize("[]", array));
        Assertions.HasIssue(array.Items, IssueCodes.WrongType);

        var sections = Issues();
        Assert.NotNull(InputMap.Deserialize("""{ "formatVersion": 1, "actions": [], "axes": 3 }""", sections));
        Assert.Contains(sections.Items, i => i.Code == IssueCodes.WrongType && i.JsonPath == "actions");
        Assert.Contains(sections.Items, i => i.Code == IssueCodes.WrongType && i.JsonPath == "axes");
    }

    [Fact]
    public void TooManyBindings_AreTruncated()
    {
        var keys = string.Join(", ", Enumerable.Range(0, 40).Select(i => $"\"{InputNames.KeyNames[i]}\""));
        var issues = Issues();
        var m = InputMap.Deserialize($$"""{ "formatVersion": 1, "actions": { "Many": { "keys": [{{keys}}] } } }""", issues)!;
        Assertions.HasIssue(issues.Items, InputIssueCodes.TooManyEntries);
        Assert.True(m.TryGetAction("Many", out var a));
        Assert.Equal(InputMap.MaxBindingsPerList, a.Keys.Count);
    }

    [Fact]
    public void SetAction_RejectsInvalidNames()
    {
        var m = new InputMap();
        Assert.Throws<ArgumentException>(() => m.SetAction(new InputAction("has space")));
        Assert.Throws<ArgumentException>(() => m.SetAxis(new InputAxis("ok") { DeadZone = 2 }));
        m.SetAction(new InputAction("Ok"));
        Assert.True(m.RemoveAction("ok"));
        Assert.False(m.RemoveAction("ok"));
    }

    [Fact]
    public void LoadForProject_MissingFile_UsesDefaultsWithoutIssues()
    {
        using var dir = new TempDir();
        var issues = new IssueList();
        var m = InputMap.LoadForProject(dir.Path, issues);
        Assert.Empty(issues.Items);
        Assert.Equal(InputMap.CreateDefault().Serialize(), m.Serialize());
        InputMap.ValidateProject(dir.Path, issues);
        Assert.Empty(issues.Items);
        Assert.False(File.Exists(Path.Combine(dir.Path, "Settings", "input.json")), "validation must not write");
    }

    [Fact]
    public void LoadForProject_InvalidFile_FallsBackToDefaultsAndReportsFile()
    {
        using var dir = new TempDir();
        dir.File("Settings/input.json", "{ not json");
        var issues = new IssueList { CurrentFile = "Other.json" };
        var m = InputMap.LoadForProject(dir.Path, issues);
        var i = Assertions.HasIssue(issues.Items, IssueCodes.InvalidJson);
        Assert.Equal(InputMap.FileRelativePath, i.File);
        Assert.Equal("Other.json", issues.CurrentFile); // restored
        Assert.True(m.TryGetAction("Jump", out _));
    }

    [Fact]
    public void LoadForProject_ValidFile_IsUsed_AndValidateReportsProblems()
    {
        using var dir = new TempDir();
        dir.File("Settings/input.json", """{ "formatVersion": 1, "actions": { "Shoot": { "keys": ["F"], "gamepadButtons": ["RightBumpr"] } } }""");
        var issues = new IssueList();
        var m = InputMap.LoadForProject(dir.Path, issues);
        Assert.True(m.TryGetAction("Shoot", out var s));
        Assert.Equal(new[] { Key.F }, s.Keys);
        Assert.False(m.TryGetAction("Jump", out _));
        var validation = new IssueList();
        InputMap.ValidateProject(dir.Path, validation);
        var i = Assertions.HasIssue(validation.Items, InputIssueCodes.UnknownGamepadButton);
        Assert.Equal("Settings/input.json", i.File);
        Assert.Equal("actions.Shoot.gamepadButtons[0]", i.JsonPath);
        Assert.Contains("RightBumper", i.Hint);
        Assert.Contains("Settings/input.json actions.Shoot.gamepadButtons[0]", i.ToString());
    }

    [Fact]
    public void LoadForProject_TooLargeFile_IsRejected()
    {
        using var dir = new TempDir();
        dir.File("Settings/input.json", "{ \"formatVersion\": 1, \"_pad\": \"" + new string('x', (int)InputMap.MaxFileBytes) + "\" }");
        var issues = new IssueList();
        var m = InputMap.LoadForProject(dir.Path, issues);
        Assertions.HasIssue(issues.Items, InputIssueCodes.InputFileUnreadable);
        Assert.True(m.TryGetAction("Jump", out _));
    }

    [Fact]
    public void SaveForProject_WritesLoadableFile()
    {
        using var dir = new TempDir();
        Assert.True(InputMap.CreateDefault().SaveForProject(dir.Path));
        Assert.False(InputMap.CreateDefault().SaveForProject(dir.Path)); // unchanged
        var issues = new IssueList();
        InputMap.ValidateProject(dir.Path, issues);
        Assert.Empty(issues.Items);
    }

    [Fact]
    public void SchemaFile_ExistsAndListsAllKeyNames()
    {
        var schema = File.ReadAllText(Path.Combine(Assertions.RepoRoot(), "docs", "schemas", "input.schema.json"));
        using var _ = System.Text.Json.JsonDocument.Parse(schema);
        foreach (var n in InputNames.KeyNames) Assert.Contains($"\"{n}\"", schema);
        foreach (var n in InputNames.GamepadButtonNames) Assert.Contains($"\"{n}\"", schema);
        foreach (var n in InputNames.GamepadAxisNames) Assert.Contains($"\"{n}\"", schema);
    }
}

public class InputActionTests
{
    private static (InputState, ActionInput) Create(InputMap? map = null)
    {
        var s = new InputState();
        return (s, new ActionInput(s, map ?? InputMap.CreateDefault()));
    }

    [Fact]
    public void Action_KeysMouseAndGamepad()
    {
        var (s, input) = Create();
        Assert.False(input.IsActionDown("Jump"));
        s.SetKey(Key.Z, true);
        Assert.True(input.IsActionDown("Jump"));
        Assert.True(input.WasActionPressed("jump"));
        s.NextFrame();
        s.SetKey(Key.Z, false);
        Assert.True(input.WasActionReleased("Jump"));
        s.NextFrame();

        s.SetMouseButton(MouseButton.Left, true);
        Assert.True(input.WasActionPressed("Fire"));
        s.SetMouseButton(MouseButton.Left, false);
        s.NextFrame();

        s.SetGamepadButton(2, GamepadButton.Start, true);
        Assert.True(input.IsActionDown("Pause"));
        Assert.True(input.WasActionPressed("Pause"));
        input.Gamepad = 0;
        Assert.False(input.IsActionDown("Pause"));
        input.Gamepad = 2;
        Assert.True(input.IsActionDown("Pause"));
    }

    [Fact]
    public void Action_SecondBindingWhileHeld_DoesNotRetrigger()
    {
        var (s, input) = Create();
        s.SetKey(Key.Space, true);
        s.NextFrame();
        s.SetGamepadButton(0, GamepadButton.A, true);
        Assert.True(input.IsActionDown("Jump"));
        Assert.False(input.WasActionPressed("Jump"));
        s.NextFrame();
        s.SetKey(Key.Space, false);
        Assert.False(input.WasActionReleased("Jump")); // pad A still held
        s.NextFrame();
        s.SetGamepadButton(0, GamepadButton.A, false);
        Assert.True(input.WasActionReleased("Jump"));
    }

    [Fact]
    public void Action_TapWithinOneFrame_ReportsPressedAndReleased()
    {
        var (s, input) = Create();
        s.SetKey(Key.E, true);
        s.SetKey(Key.E, false);
        Assert.True(input.WasActionPressed("Interact"));
        Assert.True(input.WasActionReleased("Interact"));
        Assert.False(input.IsActionDown("Interact"));
    }

    [Fact]
    public void Axis_KeyboardOnly()
    {
        var (s, input) = Create();
        Assert.Equal(0f, input.GetAxis("MoveX"));
        s.SetKey(Key.D, true);
        Assert.Equal(1f, input.GetAxis("MoveX"));
        s.SetKey(Key.Right, true);
        Assert.Equal(1f, input.GetAxis("MoveX")); // two positive keys still 1
        s.SetKey(Key.Left, true);
        Assert.Equal(0f, input.GetAxis("MoveX")); // opposite keys cancel
        s.SetKey(Key.D, false);
        s.SetKey(Key.Right, false);
        Assert.Equal(-1f, input.GetAxis("MoveX"));
        s.SetKey(Key.W, true);
        Assert.Equal(1f, input.GetAxis("MoveY"));
    }

    [Fact]
    public void Axis_GamepadDeadZoneRescaleAndLargerMagnitudeWins()
    {
        var (s, input) = Create();
        s.SetGamepadAxis(0, GamepadAxis.LeftX, 0.1f);
        Assert.Equal(0f, input.GetAxis("MoveX")); // inside dead zone 0.2
        s.SetGamepadAxis(0, GamepadAxis.LeftX, 0.6f);
        Assert.Equal(0.5f, input.GetAxis("MoveX"), 4); // (0.6-0.2)/0.8
        s.SetGamepadAxis(0, GamepadAxis.LeftX, -1f);
        Assert.Equal(-1f, input.GetAxis("MoveX"), 4);
        s.SetGamepadAxis(0, GamepadAxis.LeftX, -0.6f);
        s.SetKey(Key.D, true);
        Assert.Equal(1f, input.GetAxis("MoveX")); // keyboard magnitude 1 > 0.5
        s.SetKey(Key.D, false);
        Assert.Equal(-0.5f, input.GetAxis("MoveX"), 4);

        // Any pad: the larger magnitude across pads.
        s.SetGamepadAxis(1, GamepadAxis.LeftX, 0.9f);
        Assert.Equal(0.875f, input.GetAxis("MoveX"), 4);
        input.Gamepad = 0;
        Assert.Equal(-0.5f, input.GetAxis("MoveX"), 4);
    }

    [Fact]
    public void Axis_Invert()
    {
        var map = new InputMap();
        var a = new InputAxis("Look") { GamepadAxis = GamepadAxis.RightY, DeadZone = 0f, Invert = true };
        a.PositiveKeys.Add(Key.I);
        map.SetAxis(a);
        var (s, input) = Create(map);
        s.SetKey(Key.I, true);
        Assert.Equal(-1f, input.GetAxis("Look"));
        s.SetKey(Key.I, false);
        s.SetGamepadAxis(0, GamepadAxis.RightY, 0.25f);
        Assert.Equal(-0.25f, input.GetAxis("Look"), 4);
    }

    [Theory]
    [InlineData(0.2f, 0.2f, 0f)]
    [InlineData(1f, 0.2f, 1f)]
    [InlineData(-0.6f, 0.2f, -0.5f)]
    [InlineData(0.5f, 0f, 0.5f)]
    [InlineData(float.NaN, 0.2f, 0f)]
    [InlineData(0.99f, 5f, 0.8f)] // dead zone clamped to 0.95
    public void ApplyDeadZone(float value, float deadZone, float expected) =>
        Assert.Equal(expected, ActionInput.ApplyDeadZone(value, deadZone), 3);

    [Fact]
    public void UnknownNames_ReturnDefaults_AndWarnOncePerName()
    {
        var (_, input) = Create();
        var warnings = new List<string>();
        void Sink(LogEntry e) { if (e.Category == "input" && e.Level == LogLevel.Warning) lock (warnings) warnings.Add(e.Message); }
        Log.Logged += Sink;
        try
        {
            for (int i = 0; i < 3; i++)
            {
                Assert.False(input.IsActionDown("Jmup"));
                Assert.False(input.WasActionPressed("Jmup"));
                Assert.Equal(0f, input.GetAxis("Horizontal"));
            }
            Assert.False(input.IsActionDown(null!));
        }
        finally { Log.Logged -= Sink; }
        List<string> mine;
        lock (warnings) mine = warnings.Where(w => w.Contains("'Jmup'") || w.Contains("'Horizontal'") || w.Contains("'(null)'")).ToList();
        Assert.Equal(3, mine.Count);
        Assert.Contains(mine, w => w.Contains("action 'Jmup'") && w.Contains("Jump"));
        Assert.Contains(mine, w => w.Contains("axis 'Horizontal'") && w.Contains("MoveX"));
    }

    [Fact]
    public void RawQueries_AreDelegated()
    {
        var (s, input) = Create();
        s.SetKey(Key.F1, true);
        s.SetMousePosition(new Vector2(3, 4));
        s.AddScroll(-2);
        s.SetGamepadAxis(0, GamepadAxis.RightTrigger, 0.5f);
        Assert.True(input.IsKeyDown(Key.F1));
        Assert.True(input.WasKeyPressed(Key.F1));
        Assert.Equal(new Vector2(3, 4), input.MousePosition);
        Assert.Equal(-2f, input.MouseScroll);
        Assert.Equal(0.5f, input.GetGamepadAxis(GamepadAxis.RightTrigger));
    }
}

public class InputScriptTests
{
    [Fact]
    public void Parse_ExampleScript()
    {
        Assert.True(SimulatedInputScript.TryParse("Right@0-90; Space@20-24; MouseLeft@30", out var script, out var error), error);
        Assert.Equal(3, script!.Entries.Count);
        Assert.Equal(SimulatedInputKind.Key, script.Entries[0].Kind);
        Assert.Equal((int)Key.Right, script.Entries[0].Code);
        Assert.Equal(new FrameRange(0, 90), script.Entries[0].Ranges[0]);
        Assert.Equal(SimulatedInputKind.MouseButton, script.Entries[2].Kind);
        Assert.Equal(90, script.LastFrame);
        Assert.Equal("Right@0-90; Space@20-24; MouseLeft@30", script.ToString());
    }

    [Fact]
    public void Parse_MultipleRangesCaseInsensitiveGamepadAndAxes()
    {
        var script = SimulatedInputScript.Parse("space@1, 5-6\n gamepada@3 ; GamepadLeftY=1@4-5; Space@10; mouseright@0");
        Assert.Equal(4, script.Entries.Count); // Space merged
        Assert.Equal("Space@1, 5-6, 10; GamepadA@3; GamepadLeftY=1@4-5; MouseRight@0", script.ToString());
        Assert.Equal(SimulatedInputKind.GamepadAxis, script.Entries[2].Kind);
        Assert.Equal(1f, script.Entries[2].Value);
        var again = SimulatedInputScript.Parse(script.ToString());
        Assert.Equal(script.ToString(), again.ToString());
    }

    [Fact]
    public void MouseAt_MovesThePointer()
    {
        var script = SimulatedInputScript.Parse("mouseat=640x360.5@1-2; MouseAt=10x20@3; MouseLeft@2");
        Assert.Equal("MouseAt=640x360.5@1-2; MouseAt=10x20@3; MouseLeft@2", script.ToString());
        var state = new InputState();
        script.Apply(state, 0); Assert.Equal(System.Numerics.Vector2.Zero, state.MousePosition);
        script.Apply(state, 1); Assert.Equal(new System.Numerics.Vector2(640, 360.5f), state.MousePosition);
        state.SetMousePosition(new System.Numerics.Vector2(5, 5)); // the real mouse does not get in the way
        script.Apply(state, 2); Assert.Equal(new System.Numerics.Vector2(640, 360.5f), state.MousePosition);
        Assert.True(state.IsMouseDown(MouseButton.Left));
        script.Apply(state, 3); Assert.Equal(new System.Numerics.Vector2(10, 20), state.MousePosition);
        Assert.False(SimulatedInputScript.TryParse("MouseAt=5@1", out _, out var error));
        Assert.Contains("MouseAt=640x360", error);
    }

    [Fact]
    public void Parse_EmptyScriptIsValid()
    {
        Assert.True(SimulatedInputScript.TryParse("  ;; ", out var s, out _));
        Assert.Empty(s!.Entries);
        Assert.Equal(-1, s.LastFrame);
        Assert.True(SimulatedInputScript.TryParse(null, out _, out _));
    }

    [Theory]
    [InlineData("Right", "missing '@'")]
    [InlineData("@5", "no input name")]
    [InlineData("Spcae@5", "Did you mean 'Space'")]
    [InlineData("Space@", "no frames")]
    [InlineData("Space@abc", "'abc' is not a frame number")]
    [InlineData("Space@-5", "'-5' is not a frame number")]
    [InlineData("Space@10-5", "ends before it starts")]
    [InlineData("Space@1,,2", "empty frame entry")]
    [InlineData("MouseLeftt@1", "Did you mean 'MouseLeft'")]
    [InlineData("GamepadStrat@1", "Did you mean 'GamepadStart'")]
    [InlineData("GamepadLeftX@1", "needs a value")]
    [InlineData("GamepadLeftX=2@1", "outside -1..1")]
    [InlineData("GamepadLeftTrigger=-0.5@1", "outside 0..1")]
    [InlineData("GamepadLeftX=abc@1", "is not a number")]
    [InlineData("Space=1@1", "not a gamepad axis")]
    [InlineData("Space@99999999999", "is not a frame number")]
    public void Parse_Errors_AreClear(string text, string expected)
    {
        Assert.False(SimulatedInputScript.TryParse("Left@0; " + text, out var script, out var error));
        Assert.Null(script);
        Assert.Contains(expected, error);
        Assert.Contains("entry 2", error);
        var ex = Assert.Throws<FormatException>(() => SimulatedInputScript.Parse(text));
        Assert.Contains(expected, ex.Message);
    }

    [Fact]
    public void Parse_RejectsHugeScripts()
    {
        Assert.False(SimulatedInputScript.TryParse(new string(' ', SimulatedInputScript.MaxTextLength + 1), out _, out var e));
        Assert.Contains("limit", e);
        var many = string.Join(";", Enumerable.Range(0, SimulatedInputScript.MaxRanges + 1).Select(i => $"A@{i}"));
        Assert.False(SimulatedInputScript.TryParse(many, out _, out e));
        Assert.Contains("more than", e);
    }

    [Fact]
    public void Apply_ProducesHeldStateAndEdgesPerFrame()
    {
        var script = SimulatedInputScript.Parse("Right@0-2; Space@1; MouseLeft@3; GamepadB@2-3; GamepadLeftX=-0.5@1-2");
        var state = new InputState();
        var input = new ActionInput(state, InputMap.CreateDefault());
        var log = new List<string>();
        for (long f = 0; f <= 5; f++)
        {
            script.Apply(state, f);
            log.Add($"{f}: right={state.IsKeyDown(Key.Right)} rp={state.WasKeyPressed(Key.Right)} rr={state.WasKeyReleased(Key.Right)} " +
                    $"jump={input.WasActionPressed("Jump")} jr={input.WasActionReleased("Jump")} fire={input.IsActionDown("Fire")} " +
                    $"dash={input.IsActionDown("Dash")} lx={state.GetGamepadAxis(GamepadAxis.LeftX)} mx={input.GetAxis("MoveX")}");
            state.NextFrame();
        }
        Assert.Equal(new[]
        {
            "0: right=True rp=True rr=False jump=False jr=False fire=False dash=False lx=0 mx=1",
            "1: right=True rp=False rr=False jump=True jr=False fire=False dash=False lx=-0.5 mx=1",
            "2: right=True rp=False rr=False jump=False jr=True fire=False dash=True lx=-0.5 mx=1",
            "3: right=False rp=False rr=True jump=False jr=False fire=True dash=True lx=0 mx=0",
            "4: right=False rp=False rr=False jump=False jr=False fire=False dash=False lx=0 mx=0",
            "5: right=False rp=False rr=False jump=False jr=False fire=False dash=False lx=0 mx=0",
        }, log);
    }

    [Fact]
    public void Apply_DoesNotOverrideRealInputOutsideItsRanges()
    {
        var script = SimulatedInputScript.Parse("Space@5");
        var state = new InputState();
        state.SetKey(Key.Space, true); // real keyboard
        script.Apply(state, 0);
        Assert.True(state.IsKeyDown(Key.Space));
        script.Reset();
        Assert.False(script.Entries[0].IsHeldAt(4));
        Assert.True(script.Entries[0].IsHeldAt(5));
    }
}

public class InputSilkAdapterTests
{
    [Fact]
    public void KeyMapping_CoversEveryTesseraKeyExactlyOnce()
    {
        var mapped = new Dictionary<Key, SilkKey>();
        foreach (var sk in Enum.GetValues<SilkKey>().Distinct())
        {
            var k = SilkInputAdapter.MapKey(sk);
            if (k == Key.Unknown) continue;
            Assert.False(mapped.TryGetValue(k, out var other) && other != sk, $"{k} is mapped from both {other} and {sk}");
            mapped[k] = sk;
        }
        foreach (var k in Enum.GetValues<Key>().Where(k => k != Key.Unknown))
            Assert.True(mapped.ContainsKey(k), $"Tessera key {k} has no Silk.NET mapping");
        Assert.Equal(Key.D0, SilkInputAdapter.MapKey(SilkKey.Number0));
        Assert.Equal(Key.LeftShift, SilkInputAdapter.MapKey(SilkKey.ShiftLeft));
        Assert.Equal(Key.Backslash, SilkInputAdapter.MapKey(SilkKey.BackSlash));
        Assert.Equal(Key.Unknown, SilkInputAdapter.MapKey(SilkKey.F13));
    }

    [Fact]
    public void ButtonMappings_AreComplete()
    {
        foreach (var b in Enum.GetValues<GamepadButton>())
            Assert.Contains(Enum.GetValues<SilkButton>(), sb => SilkInputAdapter.MapGamepadButton(sb) == b);
        Assert.Null(SilkInputAdapter.MapGamepadButton(SilkButton.Home));
        Assert.Equal(MouseButton.Left, SilkInputAdapter.MapMouseButton(SilkMouse.Left));
        Assert.Equal(MouseButton.Right, SilkInputAdapter.MapMouseButton(SilkMouse.Right));
        Assert.Equal(MouseButton.Middle, SilkInputAdapter.MapMouseButton(SilkMouse.Middle));
        Assert.Null(SilkInputAdapter.MapMouseButton(SilkMouse.Button4));
    }

    [Fact]
    public void FrameProtocol_AppliesScriptAndAdvancesFrames_WithoutContext()
    {
        var state = new InputState();
        using var adapter = new SilkInputAdapter(state, SimulatedInputScript.Parse("Space@1"));
        adapter.BeginFrame();
        Assert.False(state.IsKeyDown(Key.Space));
        adapter.EndFrame();
        Assert.Equal(1, adapter.Frame);
        adapter.BeginFrame();
        Assert.True(state.WasKeyPressed(Key.Space));
        adapter.EndFrame();
        adapter.BeginFrame();
        Assert.True(state.WasKeyReleased(Key.Space));
        adapter.EndFrame();
        Assert.Equal(3, state.FrameIndex);
    }
}
