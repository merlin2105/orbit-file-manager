using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Xml;
using System.Xml.Linq;

namespace Orbit;

internal static class CadPreviewMesh
{
    const int MaxTriangles = 1_000_000;
    const int MaxXmlCharacters = 64 * 1024 * 1024;
    internal readonly record struct Triangle(Vector3 A, Vector3 B, Vector3 C);

    internal static bool Supports(string path) =>
        Path.GetExtension(path)?.ToLowerInvariant() is ".stl" or ".3mf" or ".step" or ".stp";

    internal static IReadOnlyList<Triangle> Load(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        switch (Path.GetExtension(path)?.ToLowerInvariant())
        {
            case ".step":
            case ".stp":
                return LoadStep(path, ct);
            case ".stl":
                using (var stream = File.OpenRead(path)) return LoadStl(stream, ct);
            case ".3mf":
                using (var stream = File.OpenRead(path))
                using (var package = new ZipArchive(stream, ZipArchiveMode.Read))
                    return Load3mf(package, ct);
            default:
                return null;
        }
    }

    static IReadOnlyList<Triangle> LoadStep(string path, CancellationToken ct)
    {
        var helper = Path.Combine(AppContext.BaseDirectory, "orbit-step-mesh");
        if (!File.Exists(helper)) return null;
        var start = new ProcessStartInfo(helper) { UseShellExecute = false, RedirectStandardOutput = true };
        start.ArgumentList.Add(path);
        using var process = Process.Start(start);
        using var cancellation = ct.Register(() =>
        {
            try { process.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        });
        try
        {
            using var reader = new BinaryReader(process.StandardOutput.BaseStream);
            if (reader.ReadBytes(80).Length != 80) return null;
            var triangles = ReadBinaryStl(reader, reader.ReadUInt32(), ct);
            process.WaitForExit();
            return process.ExitCode == 0 ? triangles : null;
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }
            ct.ThrowIfCancellationRequested();
        }
    }

    static List<Triangle> LoadStl(Stream stream, CancellationToken ct)
    {
        using var reader = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        if (stream.Length >= 84)
        {
            var prefix = reader.ReadBytes(80);
            var count = reader.ReadUInt32();
            long binaryLength = 84L + 50L * count;
            bool asciiHeader = prefix.AsSpan().StartsWith("solid"u8);
            if (binaryLength == stream.Length || (!asciiHeader && binaryLength <= stream.Length))
                return ReadBinaryStl(reader, count, ct);
        }

        stream.Position = 0;
        using var text = new StreamReader(stream);
        var triangles = new List<Triangle>();
        var points = new Vector3[3];
        int vertices = 0;
        while (text.ReadLine() is { } line)
        {
            ct.ThrowIfCancellationRequested();
            var trimmed = line.AsSpan().TrimStart();
            if (!trimmed.StartsWith("vertex", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Length <= 6 || !char.IsWhiteSpace(trimmed[6])) continue;
            var values = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (values.Length != 4) throw new InvalidDataException("Invalid STL vertex.");
            points[vertices++] = new Vector3(Float(values[1]), Float(values[2]), Float(values[3]));
            if (vertices != 3) continue;
            Add(triangles, points[0], points[1], points[2]);
            vertices = 0;
        }
        if (vertices != 0) throw new InvalidDataException("Incomplete STL triangle.");
        return triangles;
    }

    static List<Triangle> ReadBinaryStl(BinaryReader reader, uint count, CancellationToken ct)
    {
        if (count > MaxTriangles) throw new InvalidDataException("The preview mesh is too large.");
        var triangles = new List<Triangle>((int)count);
        for (int i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            reader.ReadSingle();
            reader.ReadSingle();
            reader.ReadSingle();
            var a = ReadVertex();
            var b = ReadVertex();
            var c = ReadVertex();
            reader.ReadUInt16();
            Add(triangles, a, b, c);
        }
        return triangles;

        Vector3 ReadVertex() => new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
    }

    sealed class ModelPart
    {
        internal XElement Model { get; }
        internal Dictionary<string, XElement> Objects { get; }

        internal ModelPart(XElement model)
        {
            Model = model;
            Objects = Children(Child(model, "resources"), "object").ToDictionary(e => Attr(e, "id"));
        }
    }

    static List<Triangle> Load3mf(ZipArchive package, CancellationToken ct)
    {
        var entries = package.Entries.ToDictionary(e => e.FullName, StringComparer.OrdinalIgnoreCase);
        string start = null;
        if (entries.TryGetValue("_rels/.rels", out var relationships))
        {
            start = Children(ReadXml(relationships), "Relationship")
                .FirstOrDefault(e => Attr(e, "Type")?.EndsWith("/3dmodel", StringComparison.OrdinalIgnoreCase) == true)
                ?.Attribute("Target")?.Value;
        }
        var startPath = start != null ? PartPath("", start) :
            entries.ContainsKey("3D/3dmodel.model") ? "3D/3dmodel.model" :
            entries.Keys.FirstOrDefault(p => p.EndsWith(".model", StringComparison.OrdinalIgnoreCase));
        if (startPath == null) return new List<Triangle>();

        var parts = new Dictionary<string, ModelPart>(StringComparer.OrdinalIgnoreCase);
        var meshes = new Dictionary<(ModelPart, string), List<Triangle>>();
        var output = new List<Triangle>();
        var model = ReadPart(startPath);
        foreach (var item in Children(Child(model.Model, "build"), "item"))
            AddObject(ReferencedPart(startPath, item), Attr(item, "objectid"), Transform(item), 0);
        return output;

        ModelPart ReadPart(string part)
        {
            ct.ThrowIfCancellationRequested();
            if (parts.TryGetValue(part, out var known)) return known;
            if (!entries.TryGetValue(part, out var entry)) throw new InvalidDataException("Missing 3MF model part.");
            var loaded = new ModelPart(ReadXml(entry));
            parts.Add(part, loaded);
            return loaded;
        }

        void AddObject(string part, string id, Matrix4x4 transform, int depth)
        {
            ct.ThrowIfCancellationRequested();
            if (depth >= 64) throw new InvalidDataException("Invalid 3MF component hierarchy.");
            var modelPart = ReadPart(part);
            if (id == null || !modelPart.Objects.TryGetValue(id, out var obj))
                throw new InvalidDataException("Missing 3MF object.");
            var mesh = Child(obj, "mesh");
            if (mesh != null)
            {
                if (!meshes.TryGetValue((modelPart, id), out var triangles))
                {
                    var vertices = Children(Child(mesh, "vertices"), "vertex").Select(v =>
                    {
                        ct.ThrowIfCancellationRequested();
                        return new Vector3(Float(Attr(v, "x")), Float(Attr(v, "y")), Float(Attr(v, "z")));
                    }).ToArray();
                    triangles = new List<Triangle>();
                    foreach (var face in Children(Child(mesh, "triangles"), "triangle"))
                    {
                        ct.ThrowIfCancellationRequested();
                        Add(triangles, Vertex("v1"), Vertex("v2"), Vertex("v3"));

                        Vector3 Vertex(string name)
                        {
                            if (!int.TryParse(Attr(face, name), NumberStyles.None, CultureInfo.InvariantCulture, out int index) ||
                                (uint)index >= (uint)vertices.Length)
                                throw new InvalidDataException("Invalid 3MF triangle index.");
                            return vertices[index];
                        }
                    }
                    meshes.Add((modelPart, id), triangles);
                }
                foreach (var triangle in triangles)
                {
                    ct.ThrowIfCancellationRequested();
                    Add(output, Vector3.Transform(triangle.A, transform), Vector3.Transform(triangle.B, transform),
                        Vector3.Transform(triangle.C, transform));
                }
            }

            foreach (var component in Children(Child(obj, "components"), "component"))
                AddObject(ReferencedPart(part, component), Attr(component, "objectid"), Transform(component) * transform, depth + 1);
        }
    }

    static XElement ReadXml(ZipArchiveEntry entry)
    {
        if (entry.Length > MaxXmlCharacters) throw new InvalidDataException("The 3MF model part is too large.");
        using var stream = entry.Open();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            MaxCharactersInDocument = MaxXmlCharacters
        });
        return XDocument.Load(reader).Root;
    }

    static string ReferencedPart(string modelPart, XElement item)
    {
        var path = item.Attributes().FirstOrDefault(a => a.Name.LocalName == "path")?.Value;
        return path == null ? modelPart : PartPath(modelPart, path);
    }

    static string PartPath(string modelPart, string target)
    {
        // Resolve OPC paths entirely inside the package. Never open a file relative to the archive on disk.
        var packageRoot = new Uri("https://3mf.invalid/");
        if (!Uri.TryCreate(new Uri(packageRoot, modelPart), target, out var resolved) ||
            !packageRoot.IsBaseOf(resolved) || resolved.Query.Length != 0 || resolved.Fragment.Length != 0)
            throw new InvalidDataException("Invalid 3MF model part path.");
        return Uri.UnescapeDataString(resolved.AbsolutePath.TrimStart('/'));
    }

    static Matrix4x4 Transform(XElement element)
    {
        string value = Attr(element, "transform");
        if (string.IsNullOrEmpty(value)) return Matrix4x4.Identity;
        var m = value.Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Select(Float).ToArray();
        if (m.Length != 12) throw new InvalidDataException("Invalid 3MF transform.");
        return new Matrix4x4(m[0], m[1], m[2], 0, m[3], m[4], m[5], 0,
            m[6], m[7], m[8], 0, m[9], m[10], m[11], 1);
    }

    static IEnumerable<XElement> Children(XElement parent, string name) =>
        parent?.Elements().Where(e => e.Name.LocalName == name) ?? Enumerable.Empty<XElement>();

    static XElement Child(XElement parent, string name) => Children(parent, name).FirstOrDefault();
    static string Attr(XElement element, string name) => element.Attribute(name)?.Value;
    static float Float(string s) => float.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);

    static void Add(List<Triangle> triangles, Vector3 a, Vector3 b, Vector3 c)
    {
        if (triangles.Count >= MaxTriangles) throw new InvalidDataException("The preview mesh is too large.");
        if (IsFinite(a) && IsFinite(b) && IsFinite(c)) triangles.Add(new Triangle(a, b, c));
    }

    static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}
