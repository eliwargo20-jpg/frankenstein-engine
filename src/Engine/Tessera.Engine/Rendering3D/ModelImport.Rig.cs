using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Tessera.Rendering3D;

// Skeletons, animations and pictures of glTF files.
public static partial class ModelImporter
{
    public static partial class Gltf
    {
        private sealed partial class Reader
        {
            /// <summary>From a node's number in the file to its place in <see cref="_nodes"/>.</summary>
            private readonly Dictionary<int, int> _parts = new();
            private readonly List<ModelNode> _nodes = new();
            /// <summary>Where each node is when nothing plays.</summary>
            private readonly List<Matrix4x4> _worlds = new();
            private readonly List<(int Mesh, int Part, int? Skin)> _drawn = new();
            private readonly List<ModelAnimation> _animations = new();
            private readonly List<(int Node, Matrix4x4 Bind)> _bones = new();
            /// <summary>The bones when nothing plays.</summary>
            private Matrix4x4[] _rest = [];
            private readonly Dictionary<int, int[]?> _skins = new();
            private readonly Dictionary<int, ushort> _stiff = new(); // the bone of a node whose mesh has no skin
            private readonly List<Vector3> _ownPoints = new(), _ownNormals = new();
            private readonly List<ushort> _boneOf = new();
            private readonly List<float> _weights = new();
            private readonly Dictionary<int, ModelPicture?> _pictures = new();
            private readonly HashSet<string> _warned = new();

            private static string? Text(JsonNode? n) => n is JsonValue v && v.TryGetValue(out string? s) && s.Length > 0 ? s : null;
            private void WarnOnce(string message) { if (_warned.Add(message)) issues.Warning(Model3DIssueCodes.Unsupported, message); }

            /// <summary>Bones may stand outside the scene. They are needed, but what they draw is not.</summary>
            private void VisitLooseBones(JsonArray nodes)
            {
                if (root["skins"] is not JsonArray skins) return;
                var parents = new Dictionary<int, int>();
                for (int i = 0; i < nodes.Count; i++)
                    if (nodes[i]?["children"] is JsonArray children) foreach (var c in children) parents[c!.GetValue<int>()] = i;
                foreach (var skin in skins)
                {
                    if (skin?["joints"] is not JsonArray joints) continue;
                    foreach (var j in joints)
                    {
                        int top = j!.GetValue<int>();
                        if (_parts.ContainsKey(top)) continue;
                        for (int steps = 0; steps < 256 && parents.TryGetValue(top, out var up); steps++) top = up;
                        Visit(nodes, top, Matrix4x4.Identity, -1, 0, drawn: false);
                    }
                }
            }

            /// <summary>The bones of a skin, as places in <see cref="_bones"/>. Null when the skin can't be used.</summary>
            private int[]? Skin(int index)
            {
                if (_skins.TryGetValue(index, out var known)) return known;
                int[]? made = null;
                if (root["skins"] is JsonArray skins && index >= 0 && index < skins.Count && skins[index]?["joints"] is JsonArray { Count: > 0 } joints)
                {
                    var binds = skins[index]!["inverseBindMatrices"] is JsonValue b ? ReadMatrices(b.GetValue<int>()) : null;
                    if (_bones.Count + joints.Count > ModelRig.MaxBones) WarnOnce($"The model has more than {ModelRig.MaxBones} bones, so a part of it doesn't move.");
                    else if (joints.All(j => _parts.ContainsKey(j!.GetValue<int>())))
                    {
                        made = new int[joints.Count];
                        for (int i = 0; i < joints.Count; i++)
                        {
                            made[i] = _bones.Count;
                            _bones.Add((_parts[joints[i]!.GetValue<int>()], binds is not null && i < binds.Length ? binds[i] : Matrix4x4.Identity));
                        }
                        _rest = _bones.Select(x => x.Bind * _worlds[x.Node]).ToArray();
                    }
                }
                return _skins[index] = made;
            }

            /// <summary>Four bones and their weights for each point. Null when the mesh doesn't say.</summary>
            private (ushort[] Of, float[] Weight)? Weights(JsonObject attributes, int[] skin, int count)
            {
                if (attributes["JOINTS_0"] is not JsonValue ja || attributes["WEIGHTS_0"] is not JsonValue wa) return null;
                if (attributes["JOINTS_1"] is not null) WarnOnce("Some points of the model follow more than four bones. The first four are used.");
                var joints = ReadVec4(ja.GetValue<int>()); var weights = ReadVec4(wa.GetValue<int>());
                if (joints.Length < count || weights.Length < count) throw new InvalidDataException("The mesh has points without bones.");
                var of = new ushort[count * 4]; var weight = new float[count * 4];
                for (int i = 0; i < count; i++)
                {
                    var w = Vector4.Max(weights[i], Vector4.Zero);
                    float sum = w.X + w.Y + w.Z + w.W;
                    w = sum > 1e-6f ? w / sum : Vector4.UnitX;
                    for (int k = 0; k < 4; k++)
                    {
                        int joint = (int)joints[i][k];
                        if (joint >= skin.Length || joint < 0) { if (w[k] > 0) throw new InvalidDataException("A point follows a bone that does not exist."); joint = 0; }
                        of[i * 4 + k] = (ushort)skin[joint];
                        weight[i * 4 + k] = w[k];
                    }
                }
                return (of, weight);
            }

            /// <summary>Keeps the points as they are before a bone moves them. A mesh without a skin follows its node.</summary>
            private void KeepForRig(Vector3[] points, Vector3[]? normals, (ushort[] Of, float[] Weight)? bones, int part)
            {
                if (part < 0) return;
                _ownPoints.AddRange(points);
                for (int i = 0; i < points.Length; i++) _ownNormals.Add(normals is not null && i < normals.Length ? SafeNormalize(normals[i]) : Vector3.UnitY);
                if (bones is { } b) { _boneOf.AddRange(b.Of); _weights.AddRange(b.Weight); return; }
                if (!_stiff.TryGetValue(part, out var bone))
                {
                    _stiff[part] = bone = (ushort)_bones.Count;
                    _bones.Add((part, Matrix4x4.Identity));
                }
                for (int i = 0; i < points.Length; i++) { _boneOf.AddRange([bone, bone, bone, bone]); _weights.AddRange([1, 0, 0, 0]); }
            }

            private ModelRig? MakeRig()
            {
                if (_animations.Count == 0 || _ownPoints.Count != _p.Count || _bones.Count == 0) return null;
                if (_bones.Count > ModelRig.MaxBones) { WarnOnce($"The model has more than {ModelRig.MaxBones} moving parts, so its animations can't be used."); return null; }
                // Without normals in the file they are worked out from the triangles, before the bones move them.
                var points = _ownPoints.ToArray();
                var normals = _missingNormals ? Mesh.ComputeNormals(points, _idx.ToArray()) : _ownNormals.ToArray();
                var reach = Enumerable.Repeat(BoundingBox.Empty, _bones.Count).ToArray();
                for (int i = 0; i < _boneOf.Count; i++) if (_weights[i] > 0) reach[_boneOf[i]] = reach[_boneOf[i]].Include(points[i / 4]);
                // What the lists of body parts offer: not the things that only hang on a body part, such as a sword.
                var moved = _animations.SelectMany(a => a.Tracks).Select(t => t.Node).Concat(_nodes.Select(n => n.Parent)).ToHashSet();
                foreach (var (_, part, skin) in _drawn) if (skin is not null || !moved.Contains(part)) _nodes[part] = _nodes[part] with { IsBodyPart = false };
                return new ModelRig(_nodes, _bones.Select((b, i) => new ModelBone(b.Node, b.Bind, reach[i])).ToList(), points, normals, _boneOf.ToArray(), _weights.ToArray(), _animations);
            }

            private void ReadAnimations()
            {
                if (root["animations"] is not JsonArray list) return;
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i] is not JsonObject a || a["channels"] is not JsonArray channels || a["samplers"] is not JsonArray samplers) continue;
                    var full = Text(a["name"]) ?? $"Animation {i + 1}";
                    var tracks = new List<ModelTrack>();
                    foreach (var c in channels)
                    {
                        if (c?["target"] is not JsonObject target || target["node"] is not JsonValue nv || !_parts.TryGetValue(nv.GetValue<int>(), out var node)) continue;
                        TrackKind kind;
                        switch (Text(target["path"]))
                        {
                            case "translation": kind = TrackKind.Place; break;
                            case "rotation": kind = TrackKind.Turn; break;
                            case "scale": kind = TrackKind.Size; break;
                            case "weights": WarnOnce("The model has shape keys (morph targets), such as faces that move. They are not imported; the rest is."); continue;
                            default: continue;
                        }
                        int s = c["sampler"]?.GetValue<int>() ?? -1;
                        if (s < 0 || s >= samplers.Count || samplers[s] is not JsonObject sampler) continue;
                        var steps = Text(sampler["interpolation"]) switch { "STEP" => TrackSteps.Jump, "CUBICSPLINE" => TrackSteps.Curve, _ => TrackSteps.Smooth };
                        var times = ReadNumbers(sampler["input"]!.GetValue<int>());
                        var values = kind == TrackKind.Turn ? ReadVec4(sampler["output"]!.GetValue<int>()) : ReadVec3(sampler["output"]!.GetValue<int>()).Select(v => new Vector4(v, 0)).ToArray();
                        bool inOrder = times.Length > 0 && times[0] >= 0;
                        for (int k = 1; k < times.Length && inOrder; k++) inOrder = times[k] >= times[k - 1];
                        if (!inOrder || values.Length < times.Length * (steps == TrackSteps.Curve ? 3 : 1)) { WarnOnce($"Animation '{full}' has a damaged part, which is left out."); continue; }
                        tracks.Add(new ModelTrack(node, kind, steps, times, values));
                    }
                    if (tracks.Count == 0) continue;
                    // "Armature|Walk" is shown as "Walk", unless there are two of them.
                    var name = full[(full.LastIndexOf('|') + 1)..].Trim();
                    if (name.Length == 0 || _animations.Any(x => x.Matches(name))) name = full;
                    for (int n = 2; _animations.Any(x => x.Matches(name)); n++) name = $"{full} {n}";
                    _animations.Add(new ModelAnimation(name, full, tracks.Max(t => t.Times[^1]), tracks));
                }
            }

            /// <summary>The picture of a texture, inside the file or next to it. Null when it can't be used.</summary>
            private ModelPicture? Picture(int texture)
            {
                if (_pictures.TryGetValue(texture, out var known)) return known;
                byte[]? file = null;
                string? why = null;
                try
                {
                    if ((root["textures"] as JsonArray)?[texture]?["source"] is JsonValue source && (root["images"] as JsonArray)?[source.GetValue<int>()] is JsonObject image)
                    {
                        if (image["bufferView"] is JsonValue view)
                        {
                            var bv = (root["bufferViews"] as JsonArray)?[view.GetValue<int>()] as JsonObject ?? throw new InvalidDataException("its data is missing");
                            file = Buffer(bv["buffer"]!.GetValue<int>()).AsSpan(bv["byteOffset"]?.GetValue<int>() ?? 0, bv["byteLength"]!.GetValue<int>()).ToArray();
                        }
                        else if (Text(image["uri"]) is { } uri)
                        {
                            if (uri.StartsWith("data:", StringComparison.Ordinal)) file = Convert.FromBase64String(uri[(uri.IndexOf(',') + 1)..]);
                            else if (Sibling(path, Uri.UnescapeDataString(uri)) is { } full && File.Exists(full) && new FileInfo(full).Length <= MaxFileBytes) file = File.ReadAllBytes(full);
                            else why = $"'{uri}' is not next to the model";
                        }
                    }
                    else why = "its format is not supported";
                    if (file is not null && !(file.Length > 4 && (file[0] == 0x89 && file[1] == 'P' || file[0] == 0xFF && file[1] == 0xD8))) (file, why) = (null, "only PNG and JPG are supported");
                }
                catch (Exception ex) when (ex is InvalidDataException or ArgumentException or FormatException or InvalidOperationException or IOException or UnauthorizedAccessException or NullReferenceException) { (file, why) = (null, ex.Message); }
                if (file is null) WarnOnce($"A picture of the model can't be used: {why ?? "it is missing"}. The surface keeps its plain color.");
                return _pictures[texture] = file is null ? null : new ModelPicture("model-picture:" + Convert.ToHexString(SHA256.HashData(file)), file);
            }

            private Vector4[] ReadVec4(int index)
            {
                var a = Accessor(index);
                if (a.Type != "VEC4") throw new InvalidDataException($"Accessor {index} must be VEC4.");
                int cs = ComponentSize(a.ComponentType);
                var r = new Vector4[a.Count];
                for (int i = 0; i < a.Count; i++)
                    for (int k = 0; k < 4; k++)
                    {
                        float f = ReadFloat(a.Data, a.Offset + i * a.Stride + k * cs, a.ComponentType, a.Normalized);
                        r[i][k] = float.IsFinite(f) ? f : 0;
                    }
                return r;
            }

            private float[] ReadNumbers(int index)
            {
                var a = Accessor(index);
                if (a.Type != "SCALAR") throw new InvalidDataException($"Accessor {index} must be SCALAR.");
                var r = new float[a.Count];
                for (int i = 0; i < a.Count; i++) r[i] = ReadFloat(a.Data, a.Offset + i * a.Stride, a.ComponentType, a.Normalized) is var f && float.IsFinite(f) ? f : -1;
                return r;
            }

            private Matrix4x4[] ReadMatrices(int index)
            {
                var a = Accessor(index);
                if (a.Type != "MAT4" || a.ComponentType != 5126) throw new InvalidDataException($"Accessor {index} must be MAT4 of floats.");
                var r = new Matrix4x4[a.Count];
                for (int i = 0; i < a.Count; i++) r[i] = System.Runtime.InteropServices.MemoryMarshal.Read<Matrix4x4>(a.Data.AsSpan(a.Offset + i * a.Stride, 64));
                return r;
            }
        }
    }
}
