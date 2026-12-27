using System.Text;
using System.Text.Json.Nodes;

namespace Tessera.Projects;

/// <summary>Puts the description and the numbers of a glTF model into one .glb file.</summary>
internal static class GlbFile
{
    /// <param name="root">The glTF description. Its "buffers" are filled in here.</param>
    /// <param name="data">Everything that the buffer views point into.</param>
    public static byte[] Pack(JsonObject root, MemoryStream data)
    {
        while (data.Length % 4 != 0) data.WriteByte(0);
        root["buffers"] = new JsonArray(new JsonObject { ["byteLength"] = data.Length });
        var json = Encoding.UTF8.GetBytes(root.ToJsonString());
        int padded = (json.Length + 3) / 4 * 4;
        var file = new MemoryStream();
        var w = new BinaryWriter(file);
        w.Write(0x46546C67u); w.Write(2u); w.Write((uint)(12 + 8 + padded + 8 + data.Length));
        w.Write((uint)padded); w.Write(0x4E4F534Au); w.Write(json);
        for (int i = json.Length; i < padded; i++) w.Write((byte)' ');
        w.Write((uint)data.Length); w.Write(0x004E4942u); w.Write(data.ToArray());
        return file.ToArray();
    }
}
