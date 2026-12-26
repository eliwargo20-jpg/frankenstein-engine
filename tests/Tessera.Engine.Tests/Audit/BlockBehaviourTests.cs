using System.Numerics;
using Tessera.AssetManagement;
using Tessera.Core;
using Tessera.Debugging;
using Tessera.EntityComponentSystem;
using Tessera.Input;
using Tessera.Physics2D;
using Tessera.Physics3D;
using Tessera.Projects;
using Tessera.Runtime.GameLoop;
using Tessera.Runtime.SceneRuntime;
using Tessera.SceneManagement;
using Tessera.Validation;
using Tessera.VisualScripting;

namespace Tessera.Engine.Tests.Audit;

/// <summary>
/// Every entry is a small project on disk, loaded and played like a real game, that checks what one block does. They cover blocks no other test
/// names (audit of 2026-12-22). The ones in <see cref="KnownBroken"/> fail today; PRIORITY_FIXES.md says what each needs.
/// </summary>
[Collection("CSharpScripts")]
public sealed class BlockBehaviourTests : IDisposable
{
    private sealed record Probe(bool Is3D, string Code, Action<Scene, GameObject>? Set, Func<Func<string, BlockValue>, bool> Check, int Frames, Action<int, InputState>? Keys);

    private const string V = "var r = 0\nvar q = 0\nvar w = 0\n";
    private static readonly Dictionary<string, Probe> Probes = [];
    [ThreadStatic] private static List<string>? _heard;
    private static List<string> _warnings => _heard ??= [];
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fe-blocks-" + Guid.NewGuid().ToString("N"));

    public BlockBehaviourTests() { _warnings.Clear(); Log.Logged += Hear; }
    public void Dispose() { Log.Logged -= Hear; Directory.Delete(_dir, true); }
    private static void Hear(LogEntry e) { if (e.Level is LogLevel.Error or LogLevel.Warning) _warnings.Add(e.Message); }

    private static void Add(string name, bool is3D, string code, Action<Scene, GameObject>? set, Func<Func<string, BlockValue>, bool> check, int frames = 60, Action<int, InputState>? keys = null)
        => Probes.Add(name, new(is3D, code, set, check, frames, keys));
    private static bool Near(BlockValue v, double e, double t = 0.05) => Math.Abs(v.AsNumber() - e) <= t;
    private static void Body2(GameObject o) { o.AddComponent(new Rigidbody2D()); o.AddComponent(new BoxCollider2D()); }
    private static void Body3(GameObject o) { o.AddComponent(new Rigidbody3D()); o.AddComponent(new BoxCollider3D()); }
    private static GameObject At(Scene s, string n, float x, float y, float z = 0) { var o = s.CreateObject(n); o.Transform!.Position = new(x, y, z); return o; }
    private static void Floor2(Scene s) { var f = At(s, "Floor", 0, -2); f.Tag = "Ground"; f.AddComponent(new BoxCollider2D { Size = new(40, 1) }); }
    private static void Floor3(Scene s, float y = -2) { var f = At(s, "Floor", 0, y); f.Tag = "Ground"; f.AddComponent(new BoxCollider3D { Size = new(40, 1, 40) }); }

    public static TheoryData<string> Working => Names(false);
    public static TheoryData<string> KnownBroken => Names(true);
    private static TheoryData<string> Names(bool broken) { var d = new TheoryData<string>(); foreach (var n in Probes.Keys.Where(n => Broken.Contains(n) == broken)) d.Add(n); return d; }

    [Theory, MemberData(nameof(Working))]
    public void Block_DoesWhatItSays(string name) => Play(name);

    /// <summary>Projects from before 3D had turning keep their physics, and the blocks have to work there too.</summary>
    [Theory, MemberData(nameof(OlderProjects))]
    public void Block_DoesWhatItSays_InOlderProjects(string name) => Play(name, older: true);
    public static TheoryData<string> OlderProjects { get { var d = new TheoryData<string>(); foreach (var (n, p) in Probes) if (p.Is3D && n != "3d turned box is a ramp") d.Add(n); return d; } }

    [Theory(Skip = "Known broken, see PRIORITY_FIXES.md. Remove a name from Broken when it is fixed."), MemberData(nameof(KnownBroken))]
    public void Block_ShouldDoWhatItSays(string name) => Play(name);

    private void Play(string name, bool older = false)
    {
        var probe = Probes[name];
        var project = ProjectCreator.Create(_dir, "Game", "blank");
        if (older) { project.Settings.Physics.Realistic3D = false; project.SaveSettings(); }
        var read = BlockCode.Parse("script \"S\"\n" + probe.Code);
        Assert.True(read.Document is not null && !read.Issues.Any(i => i.Severity == IssueSeverity.Error), string.Join("\n", read.Issues));
        read.Document!.Id = "s";
        File.WriteAllText(project.FullPath("VisualScripts/s" + BlockScriptDocument.FileExtension), read.Document.Serialize());
        var scene = new Scene("Main", project.Scenes[0].Id) { Dimension = probe.Is3D ? SceneDimension.ThreeD : SceneDimension.TwoD };
        scene.CreateObject("Main Camera").AddComponent(new Camera());
        var me = scene.CreateObject("Me");
        me.AddComponent(new VisualScript { Script = new AssetRef("s") });
        probe.Set?.Invoke(scene, me);
        project.SaveScene(scene);

        var issues = new IssueList();
        var game = GameLauncher.Prepare(new LaunchOptions { ProjectPath = project.RootPath }, issues);
        Assert.True(game is not null, string.Join("\n", issues.Items));
        var keys = new InputState();
        using var run = new GameSession(game!, GameLauncher.CreateServices(game!.Project, game.Scene, keys));
        for (int i = 0; i < probe.Frames; i++) { probe.Keys?.Invoke(i, keys); run.Update(1f / 60); keys.NextFrame(); }
        var script = run.Scene.Objects.First(o => o.Name == "Me").GetComponent<VisualScript>()!;
        Assert.True(probe.Check(script.GetVariable), $"r = {script.GetVariable("r").AsText()}, q = {script.GetVariable("q").AsText()}, w = {script.GetVariable("w").AsText()}. {string.Join(" | ", _warnings)}");
    }

    private static readonly HashSet<string> Broken =
    [
    ];

    static BlockBehaviourTests()
    {
        Add("3d camera.follow", true, V + "when gameStarts { camera.follow(\"T\")\n wait 1.5\n r = vectors.part(\"x\", vectors.positionOf(\"Main Camera\")) }", (s,_) => At(s,"T",8,0,0), v => v("r").AsNumber() > 1, 120);
        Add("3d camera.setZoom", true, V + "when gameStarts { camera.setZoom(200)\n r = camera.zoom() }", null, v => Near(v("r"),200));
        Add("3d moveBy/x/y/z", true, V + "when gameStarts { motion3d.moveBy(1,2,3)\n r = motion3d.x()\n q = motion3d.y()\n w = motion3d.z() }", null, v => Near(v("r"),1)&&Near(v("q"),2)&&Near(v("w"),3));
        Add("3d goTo", true, V + "when gameStarts { motion3d.goTo(4,5,6)\n r = motion3d.z() }", null, v => Near(v("r"),6));
        Add("3d turn+moveForward", true, V + "when gameStarts { motion3d.turn(0,90,0)\n motion3d.moveForward(2)\n r = motion3d.x()\n q = motion3d.z() }", null, v => Near(v("r"),-2)&&Near(v("q"),0));
        Add("3d setRotation+forward", true, V + "when gameStarts { motion3d.setRotation(0,180,0)\n motion3d.moveForward(2)\n r = motion3d.z() }", null, v => Near(v("r"),2));
        Add("3d face+distanceTo", true, V + "when gameStarts { q = motion3d.distanceTo(\"T\")\n motion3d.face(\"T\")\n motion3d.moveForward(3)\n r = motion3d.distanceTo(\"T\") }", (s,_) => At(s,"T",5,0,5), v => Near(v("q"),7.07)&&Near(v("r"),4.07));
        Add("3d setVelocity", true, V + "when gameStarts { motion3d.setVelocity(3,0,0)\n wait 0.5\n r = motion3d.x() }", (_,m) => Body3(m), v => Near(v("r"),1.5,0.15));
        Add("3d land+isGrounded", true, V + "when gameStarts { wait 1.5\n if motion3d.isGrounded() { r = 1 }\n q = motion3d.y() }", (s,m) => { Floor3(s); Body3(m); }, v => v("r").AsNumber()==1&&Near(v("q"),-1,0.1), 120);
        Add("3d jump", true, V + "when gameStarts { wait 1.2\n motion3d.jump(7)\n wait 0.3\n r = motion3d.y() }", (s,m) => { Floor3(s); Body3(m); }, v => v("r").AsNumber()>0, 120);
        Add("3d push", true, V + "when gameStarts { motion3d.push(0,0,5)\n wait 0.5\n r = motion3d.z() }", (_,m) => Body3(m), v => Near(v("r"),2.5,0.2));
        Add("3d distanceAhead", true, V + "when gameStarts { wait 0.1\n r = motion3d.distanceAhead(10) }", (s,_) => { var w = At(s,"W",0,0,-5); w.AddComponent(new BoxCollider3D()); }, v => Near(v("r"),4.5));
        Add("3d objects.nearest", true, V + "when gameStarts { r = objects.about(\"name\", objects.nearest(\"E\", vectors.myPosition(), 100)) }", (s,_) => { At(s,"Far",0,0,-9).Tag="E"; At(s,"Close",2,0,0).Tag="E"; }, v => v("r").AsText()=="Close");
        Add("3d vectors.distance uses z", true, V + "when gameStarts { r = vectors.distance(vectors.positionOf(\"T\"), vectors.myPosition()) }", (s,_) => At(s,"T",0,0,5), v => Near(v("r"),5));
        Add("3d vectors.goTo z", true, V + "when gameStarts { vectors.goTo(vectors.make(1,2,3))\n r = motion3d.z() }", null, v => Near(v("r"),3));
        Add("3d spawnCopy keeps z of original", true, V + "when gameStarts { scene.spawnCopy(\"T\",1,2)\n r = vectors.part(\"z\", vectors.positionOf(objects.lastCopy())) }", (s,_) => At(s,"T",0,0,5), v => Near(v("r"),5));
        Add("goToObject", false, V+"when gameStarts { movement.goToObject(\"T\")\n r = movement.x() }", (s,_) => At(s,"T",3,4), v => Near(v("r"),3));
        Add("moveToward/distanceTo", false, V+"when gameStarts { movement.moveToward(\"T\",2)\n r = movement.x()\n q = movement.distanceTo(\"T\") }", (s,_) => At(s,"T",5,0), v => Near(v("r"),2)&&Near(v("q"),3));
        Add("setX setY changeY", false, V+"when gameStarts { movement.setX(2)\n movement.setY(3)\n movement.changeY(2)\n r = movement.x()\n q = movement.y() }", null, v => Near(v("r"),2)&&Near(v("q"),5));
        Add("jump/velocityY/grounded", false, V+"when gameStarts { wait 1\n if physics.isGrounded() { q = 1 }\n movement.jump(9)\n wait 0.05\n r = physics.velocityY() }", (s,m) => { Floor2(s); Body2(m); }, v => v("q").AsNumber()==1&&v("r").AsNumber()>5, 90);
        Add("dash", false, V+"when gameStarts { movement.dash(10)\n wait 0.1\n r = physics.velocityX() }", (_,m)=>Body2(m), v => Near(v("r"),10,1));
        Add("applyImpulse", false, V+"when gameStarts { physics.setGravity(0)\n physics.applyImpulse(4,0)\n wait 0.1\n r = physics.velocityX() }", (_,m)=>Body2(m), v => Near(v("r"),4,0.3));
        Add("raycast", false, V+"when gameStarts { wait 0.1\n r = physics.raycast(1,0,10)\n q = physics.raycast(-1,0,10) }", (s,_)=>{ At(s,"W",5,0).AddComponent(new BoxCollider2D()); }, v => Near(v("r"),4.5)&&Near(v("q"),10));
        Add("turnSpeed/setCanRotate", false, V+"when gameStarts { physics.setGravity(0)\n physics.setCanRotate(true)\n physics.setTurnSpeed(90)\n wait 0.5\n r = transform.rotation()\n q = physics.turnSpeed() }", (_,m)=>Body2(m), v => Near(v("r"),45,4)&&Near(v("q"),90,2));
        Add("twist", false, V+"when gameStarts { physics.setGravity(0)\n physics.setCanRotate(true)\n repeat 20 { physics.twist(5)\n wait 0 }\n r = physics.turnSpeed() }", (_,m)=>Body2(m), v => v("r").AsNumber()>10);
        Add("rope", false, V+"when gameStarts { physics.addRope(\"T\",3)\n wait 2\n r = movement.y() }", (s,m)=>{ Body2(m); At(s,"T",0,2); }, v => Near(v("r"),-1,0.4), 150);
        Add("glue+removeJoints", false, V+"when gameStarts { physics.glueTo()\n wait 0.7\n q = movement.y()\n physics.removeJoints()\n wait 0.7\n r = movement.y() }", (_,m)=>Body2(m), v => Near(v("q"),0,0.1)&&v("r").AsNumber()<-1, 120);
        Add("hinge angle + broken", false, V+"when gameStarts { physics.setCanRotate(true)\n physics.addHinge(\"T\")\n physics.setMotor(90)\n wait 0.5\n r = physics.hingeAngle()\n if physics.jointBroken() { q = 1 } }", (s,m)=>{ Body2(m); At(s,"T",0,0); }, v => Math.Abs(v("r").AsNumber())>20&&v("q").AsNumber()==0, 60);
        Add("hit direction/point", false, V+"when collision(\"Ground\") { r = physics.hitDirectionY()\n q = physics.hitPointY()\n w = physics.hitDirectionX() }", (s,m)=>{ Floor2(s); Body2(m); }, v => Math.Abs(Math.Abs(v("r").AsNumber())-1)<0.05&&Near(v("q"),-1.5,0.1), 90);
        Add("otherName/otherTag", false, V+"when collision { r = events.otherName()\n q = events.otherTag() }", (s,m)=>{ Floor2(s); Body2(m); }, v => v("r").AsText()=="Floor"&&v("q").AsText()=="Ground", 90);
        Add("changeScale/scale", false, V+"when gameStarts { transform.setScale(2)\n transform.changeScale(1)\n r = transform.scale() }", null, v => Near(v("r"),3));
        Add("timescale/timer/myName/exists", false, V+"when gameStarts { scene.setTimeScale(0.5)\n q = scene.timeScale()\n wait 0.3\n r = scene.timer()\n w = scene.myName() }", null, v => Near(v("q"),.5)&&Near(v("r"),.3,0.05)&&v("w").AsText()=="Me", 90);
        Add("setTag/named/delete", false, V+"when gameStarts { objects.setTag(\"T\",\"X\")\n q = objects.count(\"X\")\n objects.delete(objects.named(\"T\"))\n wait 0.1\n if not scene.objectExists(\"T\") { r = 1 } }", (s,_)=>At(s,"T",0,0), v => v("r").AsNumber()==1&&v("q").AsNumber()==1);
        Add("camera goTo/position/zoom", false, V+"when gameStarts { camera.goTo(vectors.make(5,6))\n camera.setZoom(200)\n wait 0.1\n r = vectors.part(\"x\", camera.position())\n q = camera.zoom() }", null, v => Near(v("r"),5)&&Near(v("q"),200));
        Add("divide by zero/sqrt/item out of range", false, V+"var l = [1]\nwhen gameStarts { r = 5 / 0\n q = math.sqrt(-1)\n w = lists.item(9, l)\n r = 7 }", null, v => v("r").AsNumber()==7);
        Add("math", false, V+"when gameStarts { r = math.max(math.min(5,9),3) + math.floor(2.7) + math.ceiling(2.1) + math.abs(-1) + math.round(2.5) + math.sin(90) + math.cos(0) + 7 % 4 + 2 ^ 3 + math.clamp(9,0,4) }", null, v => Near(v("r"),5+2+3+1+3+1+1+3+8+4,1.01));
        Add("endless loop guard", false, V+"when gameStarts { forever { q += 1 } }\nwhen gameStarts { wait 0.2\n r = 1 }", null, v => v("r").AsNumber()==1, 30);
        Add("endless recursion guard", false, V+"define f() { f() }\nwhen gameStarts { f() }\nwhen gameStarts { wait 0.2\n r = 1 }", null, v => v("r").AsNumber()==1, 30);
        Add("applyForce", false, V+"when gameStarts { physics.setGravity(0)\n repeat 60 { physics.applyForce(6,0) }\n r = physics.velocityX() }", (_,m)=>Body2(m), v => Near(v("r"),6,0.8), 90);
        Add("actionPressed in forever", false, V+"when gameStarts { forever { if input.actionPressed(\"Jump\") { r += 1 } } }", null, v => v("r").AsNumber()==1, 40, (i,k)=>{ if(i==5) k.SetKey(Key.Space,true); });
        Add("same in an instant custom block", false, V+"define f() instant { repeat 1000 { q += 1 } }\nwhen gameStarts { f()\n r = 1 }", null, v => v("q").AsNumber()==1000, 5);
        Add("missing costume warns", false, V+"when gameStarts { costume.switch(\"nosuch\")\n r = 1 }", null, v => _warnings.Count > 0);
        Add("missing effect warns", false, V+"when gameStarts { vfx.spawn(\"nosuch\",0,0)\n r = 1 }", null, v => _warnings.Count > 0);
        Add("clone lifecycle", false, V+"scene var n = 0\nwhen createdAsCopy { n += 1\n wait 0.2\n scene.destroySelf() }\nwhen gameStarts { wait 0.1\n scene.spawnCopy(\"Me\",0,0)\n scene.spawnCopy(\"Me\",1,0) \n wait 0.1\n q = objects.count(\"M\")\n wait 0.5\n r = objects.count(\"M\") }", (s,m)=>m.Tag="M", v => v("q").AsNumber()==3&&v("r").AsNumber()==1, 90);
        Add("stop this script leaves others", false, V+"when gameStarts { r = 1\n stop\n }\nwhen gameStarts { wait 0.1\n q = 1 }", null, v => v("q").AsNumber()==1&&v("r").AsNumber()==1);
        Add("dynamic box pushed in 3d by another", true, V+"when gameStarts { repeat 40 { motion3d.setVelocity(4,0,0) }\n r = motion3d.x()\n q = vectors.part(\"x\", vectors.positionOf(\"B\")) }", (s,m)=>{ Floor3(s,-1); Body3(m); Body3(At(s,"B",2,0,0)); }, v => v("q").AsNumber()>2.1, 60);
        // Smooth changes
        Add("glideTo waits, evenly", false, V+"when gameStarts { wait 0.5\n q = movement.x() }\nwhen gameStarts { movement.glideTo(4,2,1,\"evenly\",\"and wait\")\n r = movement.x()\n w = movement.y() }", null, v => Near(v("q"),2,0.15)&&Near(v("r"),4,0.001)&&Near(v("w"),2,0.001), 70);
        Add("glideTo and go on, with a turn", false, V+"when gameStarts { movement.glideTo(4,0,1,\"smoothly\",\"and go on\")\n transform.turnBy(90,0.5,\"smoothly\",\"and wait\")\n q = movement.x()\n r = transform.rotation()\n if movement.isChanging() { w = 1 } }", null, v => Near(v("q"),2,0.2)&&Near(v("r"),90,0.001)&&v("w").AsNumber()==1, 40);
        Add("glideToObject inside a turned parent", false, V+"when gameStarts { movement.glideToObject(\"T\",0.3)\n r = movement.x()\n q = movement.y() }", (s,m)=>{ At(s,"T",3,4); var p = At(s,"P",10,0); p.Transform!.Rotation = new(0,0,90); m.ParentId = p.Id; }, v => Near(v("r"),3,0.01)&&Near(v("q"),4,0.01));
        Add("a new glide takes over, the old script goes on", false, V+"when gameStarts { movement.glideTo(100,0,9)\n q = 1 }\nwhen gameStarts { wait 0.2\n movement.glideTo(-5,0,0.2)\n r = movement.x() }", null, v => v("q").AsNumber()==1&&Near(v("r"),-5,0.01));
        Add("stopChanges", false, V+"when gameStarts { movement.glideTo(10,0,1,\"evenly\",\"and go on\")\n wait 0.3\n movement.stopChanges()\n q = movement.x()\n wait 0.3\n r = movement.x() - q }", null, v => Near(v("q"),3,0.3)&&Near(v("r"),0,0.0001));
        Add("glide holds a falling body", false, V+"when gameStarts { movement.glideTo(3,0,0.5)\n r = movement.y()\n q = physics.velocityY() }", (_,m)=>Body2(m), v => Near(v("r"),0,0.02)&&Near(v("q"),0,0.5));
        Add("turnTo takes the shorter way", false, V+"when gameStarts { transform.setRotation(350)\n transform.turnTo(10,0.4,\"evenly\",\"and go on\")\n wait 0.2\n q = transform.rotation()\n wait 0.3\n r = transform.rotation() }", null, v => Near(v("q"),360,2)&&Near(v("r"),370,0.01));
        Add("scaleTo in no time", false, V+"when gameStarts { transform.scaleTo(3,0)\n r = transform.scale() }", null, v => Near(v("r"),3));
        Add("fadeTo", false, V+"when gameStarts { graphics.fadeTo(0,0.5)\n r = 1 }", (_,m)=>m.AddComponent(new SpriteRenderer()), v => v("r").AsNumber()==1, 60, null);
        Add("fade on a 3D shape says that it can't", true, V+"when gameStarts { graphics.fadeTo(0,0.5)\n r = 1 }", (_,m)=>m.AddComponent(new Rendering3D.MeshRenderer()), v => v("r").AsNumber()==1&&_warnings.Count(w => w.Contains("can't be see-through")) == 1, 5);
        Add("fade without a picture warns and goes on", false, V+"when gameStarts { graphics.fadeTo(0,0.5)\n r = 1 }", null, v => v("r").AsNumber()==1&&_warnings.Count(w => w.Contains("can't fade")) == 1, 5);
        Add("3d glideTo", true, V+"when gameStarts { motion3d.glideTo(1,2,3,0.4)\n r = motion3d.x()\n q = motion3d.y()\n w = motion3d.z() }", (_,m)=>Body3(m), v => Near(v("r"),1,0.02)&&Near(v("q"),2,0.02)&&Near(v("w"),3,0.02), 26);
        Add("3d turnBy", true, V+"when gameStarts { motion3d.turnBy(0,90,0,0.3)\n motion3d.moveForward(2)\n r = motion3d.x() }", null, v => Near(v("r"),-2));
        Add("3d glideToObject uses z", true, V+"when gameStarts { movement.glideToObject(\"T\",0.3)\n r = motion3d.z() }", (s,_)=>At(s,"T",0,0,5), v => Near(v("r"),5,0.01));
        // Fast loops
        Add("a loop that calculates runs at once", false, V+"when gameStarts { repeat 1000 { q += 1\n if q % 2 == 0 { w += q } }\n r = 1 }", null, v => v("q").AsNumber()==1000&&v("w").AsNumber()==250500&&v("r").AsNumber()==1, 1);
        Add("a loop that moves takes a frame per turn", false, V+"when gameStarts { repeat 100 { q += 1\n movement.changeX(1) } }", null, v => v("q").AsNumber()==10, 10);
        Add("a loop that waits for another script takes a frame per turn", false, V+"when gameStarts { repeat until w == 1 { q += 1 }\n r = 1 }\nwhen gameStarts { wait 0.1\n w = 1 }", null, v => v("r").AsNumber()==1&&v("q").AsNumber() is > 4 and < 10, 20);
        Add("repeat until that ends itself runs at once", false, V+"define add(n) { q += n }\nwhen gameStarts { repeat until q > 500 { add(5) }\n r = 1 }", null, v => v("r").AsNumber()==1, 1);
        Add("a very long loop is spread over frames, not stopped", false, V+"when gameStarts { repeat 100000 { q += 1 }\n r = 1 }", null, v => v("r").AsNumber()==1&&v("q").AsNumber()==100000&&_warnings.Count==0, 12);
        Add("a loop that never ends by itself lets others run", false, V+"when gameStarts { repeat until q < 0 { q += 1 } }\nwhen gameStarts { wait 0.1\n r = 1 }", null, v => v("r").AsNumber()==1&&_warnings.Count==0, 10);
        Add("forEach that calculates runs at once", false, V+"var l = [1, 2, 3]\nvar i = 0\nwhen gameStarts { lists.forEach(i, l) { q += i }\n r = 1 }", null, v => v("q").AsNumber()==6&&v("r").AsNumber()==1, 1);
        // Known broken
        Add("3d camera.goTo", true, V + "when gameStarts { camera.goTo(vectors.make(5,6,7))\n wait 0.2\n r = vectors.part(\"x\", vectors.positionOf(\"Main Camera\"))\n q = vectors.part(\"z\", vectors.positionOf(\"Main Camera\")) }", null, v => Near(v("r"),5) && Near(v("q"),7));
        Add("3d whenCollision", true, V + "when collision(\"Ground\") { r += 1\n q = events.otherName() }", (s,m) => { Floor3(s); Body3(m); }, v => v("r").AsNumber()==1, 120);
        Add("3d whenTriggerEnter", true, V + "when triggerEnter(\"Coin\") { r += 1 }", (s,m) => { Body3(m); var c = At(s,"C",0,-2); c.Tag="Coin"; c.AddComponent(new BoxCollider3D{IsTrigger=true}); }, v => v("r").AsNumber()==1);
        Add("3d physics.isTouching", true, V + "when gameStarts { wait 1.5\n if physics.isTouching(\"Ground\") { r = 1 } }", (s,m) => { Floor3(s); Body3(m); }, v => v("r").AsNumber()==1, 120);
        Add("3d physics block on 3D body", true, V + "when gameStarts { physics.setVelocity(3,0)\n wait 0.5\n r = motion3d.x() }", (_,m) => Body3(m), v => Near(v("r"),1.5,0.2));
        Add("3d turned box is a ramp", true, V + "when gameStarts { wait 2\n r = motion3d.x() }", (s,m) => { var f = At(s,"R",0,-3); f.Transform!.Rotation = new(0,0,-35); f.AddComponent(new BoxCollider3D{Size=new(20,1,20)}); Body3(m); }, v => Math.Abs(v("r").AsNumber())>0.5, 150);
        Add("missing sound warns", false, V+"when gameStarts { sound.play(\"nosuch\")\n r = 1 }", null, v => _warnings.Count(w => w.Contains("There is no sound named 'nosuch'")) == 1);
    }
}
