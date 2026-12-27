using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tessera.Core;
using Tessera.Validation;

namespace Tessera.Rendering3D;

/// <summary>Issue codes for 3D models and materials (TS20xx).</summary>
public static class Model3DIssueCodes
{
    /// <summary>The model file cannot be read or parsed.</summary>
    public const string InvalidModel = "TS2001";
    /// <summary>The model uses a feature that is not supported (it is ignored, the rest loads).</summary>
    public const string Unsupported = "TS2002";
    /// <summary>The model exceeds size limits.</summary>
    public const string TooLarge = "TS2003";
    /// <summary>A material file is invalid.</summary>
    public const string InvalidMaterial = "TS2004";
    /// <summary>A material references a missing or wrong-type texture.</summary>
    public const string MaterialTexture = "TS2005";
    /// <summary>Two material files use the same id.</summary>
    public const string DuplicateMaterial = "TS2006";
    /// <summary>A ModelAnimator without a model that has animations.</summary>
    public const string NothingToAnimate = "TS2007";
    /// <summary>A ModelAnimator starts with an animation that its model does not have.</summary>
    public const string UnknownAnimation = "TS2008";
    /// <summary>An AttachToModel whose parent object has no animated model, or not the chosen part.</summary>
    public const string NothingToAttachTo = "TS2009";
    /// <summary>A MeshRenderer hides a part that its model does not have.</summary>
    public const string UnknownPart = "TS2010";
    /// <summary>A 3D component is used in a 2D scene (or the other way round) or is missing something it needs.</summary>
    public const string Setup3D = "TS2007";
}

/// <summary>
/// Reads 3D model files into <see cref="Mesh"/>es: Wavefront OBJ (with MTL diffuse colors) and glTF 2.0 (.gltf with
/// embedded or neighbouring .bin buffers, and .glb). Model files are untrusted input: sizes are limited, external files
/// must sit next to the model, and problems are reported instead of thrown.
/// </summary>
public static partial class ModelImporter
{
    public const long MaxFileBytes = 256L * 1024 * 1024;

    /// <summary>Loads a model file. Returns null (with an issue) when it cannot be used.</summary>
    public static Mesh? Load(string path, IssueList issues)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) { issues.Error(Model3DIssueCodes.InvalidModel, $"Model file not found: {Path.GetFileName(path)}."); return null; }
            if (info.Length > MaxFileBytes) { issues.Error(Model3DIssueCodes.TooLarge, $"Model file is larger than {MaxFileBytes / (1024 * 1024)} MB."); return null; }
            return Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".obj" => Obj.Load(path, File.ReadAllText(path), issues),
                ".gltf" => Gltf.Load(path, File.ReadAllBytes(path), binary: false, issues),
                ".glb" => Gltf.Load(path, File.ReadAllBytes(path), binary: true, issues),
                _ => Fail(issues, $"'{Path.GetExtension(path)}' models are not supported. Use .gltf, .glb or .obj."),
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            issues.Error(Model3DIssueCodes.InvalidModel, $"Cannot read model: {ex.Message}");
            return null;
        }
    }

    private static Mesh? Fail(IssueList issues, string message, string? hint = null)
    {
        issues.Error(Model3DIssueCodes.InvalidModel, message, null, hint);
        return null;
    }

    /// <summary>Resolves a file referenced by a model (MTL, .bin) next to it; null if it escapes the model's folder.</summary>
    private static string? Sibling(string modelPath, string reference)
    {
        if (reference.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(reference) || reference.Contains(':')) return null;
        var dir = Path.GetDirectoryName(Path.GetFullPath(modelPath))!;
        var full = Path.GetFullPath(Path.Combine(dir, reference.Replace('/', Path.DirectorySeparatorChar)));
        return full.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    private static readonly string[] CompanionTypes = [".bin", ".png", ".jpg", ".jpeg", ".mtl"];

    /// <summary>The files next to a model that belong to it (its points, pictures and colors), relative to its folder. Never throws.</summary>
    public static IReadOnlyList<string> Companions(string path)
    {
        var found = new List<string>();
        try
        {
            if (new FileInfo(path).Length > MaxFileBytes) return found;
            IEnumerable<string?> named = Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".gltf" when System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path)) is System.Text.Json.Nodes.JsonObject root =>
                    new[] { "buffers", "images" }.SelectMany(k => root[k] as System.Text.Json.Nodes.JsonArray ?? []).Select(x => x?["uri"]?.GetValue<string>())
                        .Where(u => u?.StartsWith("data:", StringComparison.Ordinal) == false).Select(u => Uri.UnescapeDataString(u!)),
                ".obj" => File.ReadLines(path).Where(l => l.StartsWith("mtllib ", StringComparison.Ordinal)).Select(l => l[7..].Trim()),
                _ => [],
            };
            foreach (var name in named.Take(1000))
                if (name is not null && CompanionTypes.Contains(Path.GetExtension(name).ToLowerInvariant()) && Sibling(path, name) is { } full && File.Exists(full)
                    && !found.Contains(name, StringComparer.OrdinalIgnoreCase)) found.Add(name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException or ArgumentException) { }
        return found;
    }

    // ============================================================================================================ OBJ

    /// <summary>Wavefront OBJ: v, vt, vn, f (polygons are fanned into triangles, negative indices allowed), usemtl, mtllib.</summary>
    public static class Obj
    {
        public static Mesh? Load(string path, string text, IssueList issues)
        {
            var pos = new List<Vector3>(); var tex = new List<Vector2>(); var nor = new List<Vector3>();
            var outP = new List<Vector3>(); var outN = new List<Vector3>(); var outT = new List<Vector2>(); var idx = new List<int>();
            var map = new Dictionary<(int, int, int), int>();
            var subMeshes = new List<SubMesh>();
            var materialNames = new List<string>();
            var mtlColors = new Dictionary<string, Color>(StringComparer.Ordinal);
            int currentMaterial = 0, subStart = 0;
            bool anyNormals = true;
            var face = new List<int>(8);
            int lineNo = 0;

            void CloseSub()
            {
                if (idx.Count > subStart) subMeshes.Add(new SubMesh(subStart, idx.Count - subStart, currentMaterial));
                subStart = idx.Count;
            }

            foreach (var raw in text.Split('\n'))
            {
                lineNo++;
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                switch (parts[0])
                {
                    case "v" when parts.Length >= 4: pos.Add(new Vector3(F(parts[1]), F(parts[2]), F(parts[3]))); break;
                    case "vt" when parts.Length >= 3: tex.Add(new Vector2(F(parts[1]), 1 - F(parts[2]))); break;
                    case "vn" when parts.Length >= 4: nor.Add(new Vector3(F(parts[1]), F(parts[2]), F(parts[3]))); break;
                    case "f" when parts.Length >= 4:
                        face.Clear();
                        for (int i = 1; i < parts.Length; i++)
                        {
                            var refs = parts[i].Split('/');
                            int vi = Resolve(refs[0], pos.Count), ti = refs.Length > 1 && refs[1].Length > 0 ? Resolve(refs[1], tex.Count) : -1,
                                ni = refs.Length > 2 && refs[2].Length > 0 ? Resolve(refs[2], nor.Count) : -1;
                            if (vi < 0)
                            {
                                issues.Error(Model3DIssueCodes.InvalidModel, $"Line {lineNo}: face refers to a vertex that does not exist.", $"line {lineNo}");
                                return null;
                            }
                            if (ni < 0) anyNormals = false;
                            var key = (vi, ti, ni);
                            if (!map.TryGetValue(key, out var outIndex))
                            {
                                outIndex = outP.Count;
                                if (outIndex >= Mesh.MaxVertices) { issues.Error(Model3DIssueCodes.TooLarge, $"More than {Mesh.MaxVertices} vertices."); return null; }
                                map[key] = outIndex;
                                outP.Add(pos[vi]);
                                outT.Add(ti >= 0 ? tex[ti] : Vector2.Zero);
                                outN.Add(ni >= 0 ? nor[ni] : Vector3.Zero);
                            }
                            face.Add(outIndex);
                        }
                        for (int i = 1; i + 1 < face.Count; i++) idx.AddRange([face[0], face[i], face[i + 1]]);
                        break;
                    case "usemtl" when parts.Length >= 2:
                        CloseSub();
                        var name = string.Join(' ', parts.Skip(1));
                        currentMaterial = materialNames.IndexOf(name);
                        if (currentMaterial < 0) { materialNames.Add(name); currentMaterial = materialNames.Count - 1; }
                        break;
                    case "mtllib" when parts.Length >= 2:
                        var mtl = Sibling(path, string.Join(' ', parts.Skip(1)));
                        if (mtl is not null && File.Exists(mtl) && new FileInfo(mtl).Length < 16 * 1024 * 1024) ReadMtl(File.ReadAllText(mtl), mtlColors);
                        else issues.Warning(Model3DIssueCodes.Unsupported, $"Material library '{parts[1]}' was not found next to the model; default colors are used.", $"line {lineNo}");
                        break;
                }
            }
            CloseSub();
            if (idx.Count == 0) { issues.Error(Model3DIssueCodes.InvalidModel, "The OBJ file has no faces."); return null; }
            var materials = materialNames.Select(n => new MeshMaterialInfo(n, mtlColors.GetValueOrDefault(n, Color.White))).ToList();
            return new Mesh(Path.GetFileNameWithoutExtension(path), outP.ToArray(), anyNormals ? outN.ToArray() : null, outT.ToArray(), idx.ToArray(), subMeshes, materials);
        }

        private static float F(string s) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) && float.IsFinite(f) ? f : 0f;

        private static int Resolve(string s, int count)
        {
            if (!int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) || i == 0) return -1;
            int r = i > 0 ? i - 1 : count + i;
            return r >= 0 && r < count ? r : -1;
        }

        private static void ReadMtl(string text, Dictionary<string, Color> colors)
        {
            string? current = null;
            foreach (var raw in text.Split('\n'))
            {
                var parts = raw.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0) continue;
                if (parts[0] == "newmtl" && parts.Length >= 2) current = string.Join(' ', parts.Skip(1));
                else if (parts[0] == "Kd" && parts.Length >= 4 && current is not null)
                    colors[current] = new Color(Math.Clamp(F(parts[1]), 0, 1), Math.Clamp(F(parts[2]), 0, 1), Math.Clamp(F(parts[3]), 0, 1), colors.TryGetValue(current, out var before) ? before.A : 1);
                // "d" is how solid it is, "Tr" how see-through. Some programs write 0 for both, which can't be meant.
                else if (parts[0] is "d" or "Tr" && parts.Length >= 2 && current is not null && float.TryParse(parts[^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var part)
                    && (parts[0] == "d" ? part : 1 - part) is > 0 and <= 1 and var solid)
                    colors[current] = (colors.TryGetValue(current, out var color) ? color : Color.White) with { A = solid };
            }
        }
    }

    // =========================================================================================================== glTF

    /// <summary>
    /// glTF 2.0: the default scene's node hierarchy is flattened into one mesh (node transforms applied). Triangle
    /// primitives with POSITION, NORMAL, TEXCOORD_0 and indices are read; each primitive becomes a sub-mesh with its
    /// material's base color and picture. Skins and animations go into <see cref="Mesh.Rig"/>. Morph targets and other
    /// pictures (bumps, shine) are not imported (reported as TS2002).
    /// </summary>
    public static partial class Gltf
    {
        public static Mesh? Load(string path, byte[] data, bool binary, IssueList issues)
        {
            JsonObject? root;
            byte[]? glbBin = null;
            try
            {
                string json;
                if (binary)
                {
                    if (data.Length < 20 || BitConverter.ToUInt32(data, 0) != 0x46546C67) return Fail(issues, "Not a GLB file (bad magic number).");
                    int jsonLen = BitConverter.ToInt32(data, 12);
                    if (BitConverter.ToUInt32(data, 16) != 0x4E4F534A || jsonLen <= 0 || 20 + jsonLen > data.Length) return Fail(issues, "GLB file has no JSON chunk.");
                    json = System.Text.Encoding.UTF8.GetString(data, 20, jsonLen);
                    int off = 20 + jsonLen;
                    if (off + 8 <= data.Length && BitConverter.ToUInt32(data, off + 4) == 0x004E4942)
                    {
                        int binLen = BitConverter.ToInt32(data, off);
                        if (binLen < 0 || off + 8 + binLen > data.Length) return Fail(issues, "GLB binary chunk is truncated.");
                        glbBin = data.AsSpan(off + 8, binLen).ToArray();
                    }
                }
                else json = System.Text.Encoding.UTF8.GetString(data);
                root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { MaxDepth = 64, CommentHandling = JsonCommentHandling.Skip }) as JsonObject;
            }
            catch (JsonException ex) { return Fail(issues, $"Invalid glTF JSON: {ex.Message}"); }
            if (root is null) return Fail(issues, "glTF root must be a JSON object.");
            if ((root["asset"]?["version"]?.GetValue<string>() ?? "") is var version && !version.StartsWith('2'))
                return Fail(issues, $"glTF version '{version}' is not supported; only glTF 2.0.");

            try { return new Reader(path, root, glbBin, issues).Read(); }
            catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or FormatException or ArgumentException or IndexOutOfRangeException or KeyNotFoundException)
            {
                return Fail(issues, $"Invalid glTF: {ex.Message}");
            }
        }

        private sealed partial class Reader(string path, JsonObject root, byte[]? glbBin, IssueList issues)
        {
            private readonly Dictionary<int, byte[]> _buffers = new();
            private readonly List<Vector3> _p = new(); private readonly List<Vector3> _n = new(); private readonly List<Vector2> _t = new();
            private readonly List<int> _idx = new();
            private readonly List<SubMesh> _subs = new();
            private readonly List<MeshMaterialInfo> _materials = new();
            private readonly Dictionary<int, int> _materialMap = new();
            private bool _missingNormals;

            public Mesh? Read()
            {
                var nodes = root["nodes"] as JsonArray;
                var roots = new List<int>();
                int sceneIndex = root["scene"]?.GetValue<int>() ?? 0;
                if (root["scenes"] is JsonArray scenes && sceneIndex < scenes.Count && scenes[sceneIndex]?["nodes"] is JsonArray sn)
                    roots.AddRange(sn.Select(x => x!.GetValue<int>()));
                else if (nodes is not null) roots.AddRange(Enumerable.Range(0, nodes.Count));

                if (nodes is null || roots.Count == 0)
                {
                    // No node hierarchy: import every mesh untransformed.
                    if (root["meshes"] is JsonArray ms) for (int i = 0; i < ms.Count; i++) AddMesh(i, Matrix4x4.Identity, -1, null);
                }
                else
                {
                    foreach (var r in roots) Visit(nodes, r, Matrix4x4.Identity, -1, 0, drawn: true);
                    VisitLooseBones(nodes);
                    ReadAnimations();
                    foreach (var (mesh, node, skin) in _drawn) AddMesh(mesh, _worlds[node], node, skin);
                }

                if (_idx.Count == 0) { issues.Error(Model3DIssueCodes.InvalidModel, "The glTF file contains no triangle meshes."); return null; }
                return new Mesh(Path.GetFileNameWithoutExtension(path), _p.ToArray(), _missingNormals ? null : _n.ToArray(), _t.ToArray(), _idx.ToArray(), _subs, _materials, MakeRig());
            }

            private void Visit(JsonArray nodes, int index, Matrix4x4 parent, int parentPart, int depth, bool drawn)
            {
                if (depth > 256 || index < 0 || index >= nodes.Count || nodes[index] is not JsonObject node || _parts.ContainsKey(index)) return;
                var (place, turn, size) = (Vector3.Zero, Quaternion.Identity, Vector3.One);
                Matrix4x4? whole = null;
                var local = Matrix4x4.Identity;
                if (node["matrix"] is JsonArray m && m.Count == 16)
                {
                    var f = m.Select(x => (float)x!.GetValue<double>()).ToArray();
                    // glTF matrices are column-major column vectors = row-major row vectors (System.Numerics convention).
                    local = new Matrix4x4(f[0], f[1], f[2], f[3], f[4], f[5], f[6], f[7], f[8], f[9], f[10], f[11], f[12], f[13], f[14], f[15]);
                    if (Matrix4x4.Decompose(local, out var ds, out var dr, out var dt)) (place, turn, size) = (dt, dr, ds);
                    else whole = local;
                }
                else
                {
                    var s = Vec3(node["scale"], Vector3.One);
                    var t = Vec3(node["translation"], Vector3.Zero);
                    var r = node["rotation"] is JsonArray q && q.Count == 4
                        ? new Quaternion((float)q[0]!.GetValue<double>(), (float)q[1]!.GetValue<double>(), (float)q[2]!.GetValue<double>(), (float)q[3]!.GetValue<double>())
                        : Quaternion.Identity;
                    local = Matrix4x4.CreateScale(s) * Matrix4x4.CreateFromQuaternion(r) * Matrix4x4.CreateTranslation(t);
                    (place, turn, size) = (t, r, s);
                }
                var world = local * parent;
                int part = _nodes.Count;
                _parts[index] = part;
                _nodes.Add(new ModelNode(Text(node["name"]) ?? MeshName(node["mesh"]) ?? $"part {index}", parentPart, place, turn, size, whole));
                _worlds.Add(world);
                if (drawn && node["mesh"] is JsonValue mv) _drawn.Add((mv.GetValue<int>(), part, node["skin"]?.GetValue<int>()));
                if (node["children"] is JsonArray children)
                    foreach (var c in children) Visit(nodes, c!.GetValue<int>(), world, part, depth + 1, drawn);
            }

            private string? MeshName(JsonNode? mesh) => mesh is JsonValue v && v.TryGetValue(out int i) && i >= 0 && root["meshes"] is JsonArray all && i < all.Count ? Text(all[i]?["name"]) : null;

            private static Vector3 Vec3(JsonNode? n, Vector3 fallback) =>
                n is JsonArray a && a.Count == 3 ? new Vector3((float)a[0]!.GetValue<double>(), (float)a[1]!.GetValue<double>(), (float)a[2]!.GetValue<double>()) : fallback;

            private void AddMesh(int meshIndex, Matrix4x4 world, int part, int? skinIndex)
            {
                if (root["meshes"] is not JsonArray meshes || meshIndex < 0 || meshIndex >= meshes.Count) return;
                if (meshes[meshIndex]?["primitives"] is not JsonArray prims) return;
                Matrix4x4.Invert(world, out var inv);
                var normalMatrix = Matrix4x4.Transpose(inv);
                bool flip = world.GetDeterminant() < 0;
                var skin = skinIndex is { } si ? Skin(si) : null;
                // A comma separates the names in the list of hidden parts.
                var name = ((part >= 0 ? _nodes[part].Name : null) ?? Text(meshes[meshIndex]!["name"]) ?? $"part {meshIndex}").Replace(',', ' ').Trim();
                foreach (var primNode in prims)
                {
                    if (primNode is not JsonObject prim) continue;
                    int mode = prim["mode"]?.GetValue<int>() ?? 4;
                    if (mode != 4) { issues.Warning(Model3DIssueCodes.Unsupported, $"A primitive uses draw mode {mode}; only triangles (4) are imported."); continue; }
                    if (prim["attributes"] is not JsonObject attrs || attrs["POSITION"] is not JsonValue posAcc) continue;
                    var positions = ReadVec3(posAcc.GetValue<int>());
                    var normals = attrs["NORMAL"] is JsonValue na ? ReadVec3(na.GetValue<int>()) : null;
                    var uvs = attrs["TEXCOORD_0"] is JsonValue ta ? ReadVec2(ta.GetValue<int>()) : null;
                    int[] indices = prim["indices"] is JsonValue ia ? ReadIndices(ia.GetValue<int>()) : Enumerable.Range(0, positions.Length).ToArray();
                    if (normals is null) _missingNormals = true;
                    if (_p.Count + positions.Length > Mesh.MaxVertices) throw new InvalidDataException($"More than {Mesh.MaxVertices} vertices.");

                    if (prim["targets"] is JsonArray { Count: > 0 }) WarnOnce("The model has shape keys (morph targets), such as faces that move. They are not imported; the rest is.");
                    var bones = skin is null ? null : Weights(attrs, skin, positions.Length);
                    bool turned = flip && bones is null; // a skin ignores where its node is

                    int baseVertex = _p.Count, start = _idx.Count;
                    for (int i = 0; i < positions.Length; i++)
                    {
                        if (bones is { } b)
                        {
                            var normal = normals is not null && i < normals.Length ? normals[i] : Vector3.UnitY;
                            var (p, n) = ModelRig.Move(_rest, b.Of.AsSpan(i * 4, 4), b.Weight.AsSpan(i * 4, 4), positions[i], normal);
                            _p.Add(p); _n.Add(n);
                            _t.Add(uvs is not null && i < uvs.Length ? uvs[i] : Vector2.Zero);
                            continue;
                        }
                        _p.Add(Vector3.Transform(positions[i], world));
                        _n.Add(normals is not null && i < normals.Length ? SafeNormalize(Vector3.TransformNormal(normals[i], normalMatrix)) : Vector3.UnitY);
                        _t.Add(uvs is not null && i < uvs.Length ? uvs[i] : Vector2.Zero);
                    }
                    for (int i = 0; i + 2 < indices.Length; i += 3)
                    {
                        int a = indices[i], b = indices[i + 1], c = indices[i + 2];
                        if ((uint)a >= positions.Length || (uint)b >= positions.Length || (uint)c >= positions.Length) throw new InvalidDataException("An index is out of range.");
                        if (turned) (b, c) = (c, b);
                        _idx.Add(baseVertex + a); _idx.Add(baseVertex + b); _idx.Add(baseVertex + c);
                    }
                    _subs.Add(new SubMesh(start, _idx.Count - start, MaterialIndex(prim["material"]?.GetValue<int>())) { Part = name });
                    if (_animations.Count > 0) KeepForRig(positions, normals, bones, part);
                }
            }

            private static Vector3 SafeNormalize(Vector3 v) => v.LengthSquared() > 1e-20f ? Vector3.Normalize(v) : Vector3.UnitY;

            private int MaterialIndex(int? gltfMaterial)
            {
                int key = gltfMaterial ?? -1;
                if (_materialMap.TryGetValue(key, out var existing)) return existing;
                var color = Color.White;
                string name = "default";
                float metallic = 0, roughness = 0.6f;
                ModelPicture? picture = null;
                if (gltfMaterial is { } gm && root["materials"] is JsonArray mats && gm >= 0 && gm < mats.Count && mats[gm] is JsonObject mat)
                {
                    name = mat["name"]?.GetValue<string>() ?? $"material {gm}";
                    // Only a material that says so is see-through. Many files have a number there that is meant to be ignored.
                    bool seeThrough = mat["alphaMode"] is JsonValue mode && mode.TryGetValue<string>(out var how) && how == "BLEND";
                    if (mat["pbrMetallicRoughness"] is JsonObject pbr)
                    {
                        if (pbr["baseColorFactor"] is JsonArray f && f.Count == 4)
                            color = new Color(LinearToSrgb(f[0]!.GetValue<double>()), LinearToSrgb(f[1]!.GetValue<double>()), LinearToSrgb(f[2]!.GetValue<double>()), seeThrough ? (float)Math.Clamp(f[3]!.GetValue<double>(), 0, 1) : 1);
                        metallic = (float)(pbr["metallicFactor"]?.GetValue<double>() ?? 1.0);
                        roughness = (float)(pbr["roughnessFactor"]?.GetValue<double>() ?? 1.0);
                        if (pbr["baseColorTexture"]?["index"] is JsonValue texture) picture = Picture(texture.GetValue<int>());
                    }
                }
                _materials.Add(new MeshMaterialInfo(name, color, Math.Clamp(metallic, 0, 1), Math.Clamp(roughness, 0.04f, 1), picture));
                _materialMap[key] = _materials.Count - 1;
                return _materials.Count - 1;
            }

            private static float LinearToSrgb(double c) => (float)(c <= 0.0031308 ? c * 12.92 : 1.055 * Math.Pow(c, 1 / 2.4) - 0.055);

            // ---- accessors ------------------------------------------------------------------------------------

            private (byte[] Data, int Offset, int Stride, int Count, int ComponentType, string Type, bool Normalized) Accessor(int index)
            {
                var acc = (root["accessors"] as JsonArray)?[index] as JsonObject ?? throw new InvalidDataException($"Accessor {index} does not exist.");
                int count = acc["count"]!.GetValue<int>();
                if (count is < 0 or > 16 * 1024 * 1024) throw new InvalidDataException($"Accessor {index} is too large.");
                int ctype = acc["componentType"]!.GetValue<int>();
                string type = acc["type"]!.GetValue<string>();
                bool normalized = acc["normalized"]?.GetValue<bool>() ?? false;
                if (acc["sparse"] is not null) issues.Warning(Model3DIssueCodes.Unsupported, "Sparse accessors are not supported; their values are ignored.");
                if (acc["bufferView"] is not JsonValue bvIndex) return (new byte[ElementSize(ctype, type) * count], 0, ElementSize(ctype, type), count, ctype, type, normalized);
                var bv = (root["bufferViews"] as JsonArray)?[bvIndex.GetValue<int>()] as JsonObject ?? throw new InvalidDataException("Missing bufferView.");
                var buffer = Buffer(bv["buffer"]!.GetValue<int>());
                int offset = (bv["byteOffset"]?.GetValue<int>() ?? 0) + (acc["byteOffset"]?.GetValue<int>() ?? 0);
                int stride = bv["byteStride"]?.GetValue<int>() ?? ElementSize(ctype, type);
                int needed = count == 0 ? 0 : offset + stride * (count - 1) + ElementSize(ctype, type);
                if (count < 0 || offset < 0 || needed > buffer.Length) throw new InvalidDataException($"Accessor {index} reads past the end of its buffer.");
                return (buffer, offset, stride, count, ctype, type, normalized);
            }

            private static int Components(string type) => type switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, "MAT4" => 16, _ => throw new InvalidDataException($"Unsupported accessor type {type}.") };
            private static int ComponentSize(int ctype) => ctype switch { 5120 or 5121 => 1, 5122 or 5123 => 2, 5125 or 5126 => 4, _ => throw new InvalidDataException($"Unsupported component type {ctype}.") };
            private static int ElementSize(int ctype, string type) => ComponentSize(ctype) * Components(type);

            private static float ReadFloat(byte[] d, int o, int ctype, bool normalized) => ctype switch
            {
                5126 => BitConverter.ToSingle(d, o),
                5121 => normalized ? d[o] / 255f : d[o],
                5120 => normalized ? Math.Max((sbyte)d[o] / 127f, -1f) : (sbyte)d[o],
                5123 => normalized ? BitConverter.ToUInt16(d, o) / 65535f : BitConverter.ToUInt16(d, o),
                5122 => normalized ? Math.Max(BitConverter.ToInt16(d, o) / 32767f, -1f) : BitConverter.ToInt16(d, o),
                5125 => BitConverter.ToUInt32(d, o),
                _ => 0,
            };

            private Vector3[] ReadVec3(int index)
            {
                var a = Accessor(index);
                if (a.Type != "VEC3") throw new InvalidDataException($"Accessor {index} must be VEC3.");
                var cs = ComponentSize(a.ComponentType);
                var r = new Vector3[a.Count];
                for (int i = 0; i < a.Count; i++)
                {
                    int o = a.Offset + i * a.Stride;
                    r[i] = new Vector3(ReadFloat(a.Data, o, a.ComponentType, a.Normalized), ReadFloat(a.Data, o + cs, a.ComponentType, a.Normalized), ReadFloat(a.Data, o + 2 * cs, a.ComponentType, a.Normalized));
                    if (!float.IsFinite(r[i].X) || !float.IsFinite(r[i].Y) || !float.IsFinite(r[i].Z)) r[i] = Vector3.Zero;
                }
                return r;
            }

            private Vector2[] ReadVec2(int index)
            {
                var a = Accessor(index);
                if (a.Type != "VEC2") throw new InvalidDataException($"Accessor {index} must be VEC2.");
                var cs = ComponentSize(a.ComponentType);
                var r = new Vector2[a.Count];
                for (int i = 0; i < a.Count; i++)
                {
                    int o = a.Offset + i * a.Stride;
                    r[i] = new Vector2(ReadFloat(a.Data, o, a.ComponentType, a.Normalized), ReadFloat(a.Data, o + cs, a.ComponentType, a.Normalized));
                }
                return r;
            }

            private int[] ReadIndices(int index)
            {
                var a = Accessor(index);
                if (a.Type != "SCALAR") throw new InvalidDataException($"Index accessor {index} must be SCALAR.");
                var r = new int[a.Count];
                for (int i = 0; i < a.Count; i++)
                {
                    int o = a.Offset + i * a.Stride;
                    long v = a.ComponentType switch { 5121 => a.Data[o], 5123 => BitConverter.ToUInt16(a.Data, o), 5125 => BitConverter.ToUInt32(a.Data, o), _ => throw new InvalidDataException("Indices must be unsigned byte, short or int.") };
                    if (v > int.MaxValue) throw new InvalidDataException("Index too large.");
                    r[i] = (int)v;
                }
                return r;
            }

            private byte[] Buffer(int index)
            {
                if (_buffers.TryGetValue(index, out var cached)) return cached;
                var buf = (root["buffers"] as JsonArray)?[index] as JsonObject ?? throw new InvalidDataException($"Buffer {index} does not exist.");
                byte[] data;
                var uri = buf["uri"]?.GetValue<string>();
                if (uri is null)
                    data = glbBin ?? throw new InvalidDataException("Buffer without uri needs a GLB binary chunk.");
                else if (uri.StartsWith("data:", StringComparison.Ordinal))
                {
                    int comma = uri.IndexOf(',');
                    if (comma < 0 || !uri[..comma].EndsWith(";base64", StringComparison.Ordinal)) throw new InvalidDataException("Only base64 data URIs are supported.");
                    data = Convert.FromBase64String(uri[(comma + 1)..]);
                }
                else
                {
                    var file = Sibling(path, Uri.UnescapeDataString(uri)) ?? throw new InvalidDataException($"Buffer file '{uri}' must be next to the model (no '..' or absolute paths).");
                    if (!File.Exists(file)) throw new InvalidDataException($"Buffer file '{uri}' not found.");
                    if (new FileInfo(file).Length > MaxFileBytes) throw new InvalidDataException("Buffer file too large.");
                    data = File.ReadAllBytes(file);
                }
                int declared = buf["byteLength"]?.GetValue<int>() ?? data.Length;
                if (declared > data.Length) throw new InvalidDataException($"Buffer {index} is shorter than its byteLength.");
                _buffers[index] = data;
                return data;
            }
        }
    }
}
