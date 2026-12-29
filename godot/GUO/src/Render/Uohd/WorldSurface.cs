// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Godot;
using GUO.Game.GameObjects;

namespace GUO.Renderer.Uohd;

// One indexed surface per atlas and chunk. Keep CPU positions and indices for
// ray selection, with one bounds test per object before visiting triangles.
internal sealed class WorldSurface : IDisposable
{
    private readonly List<Vector3> _points = new(), _normals = new();
    private readonly List<Vector2> _uv = new(), _hues = new();
    private readonly List<Color> _colors = new();
    private List<Vector4> _flow;
    private readonly List<int> _indices = new();
    private readonly List<Part> _parts = new();
    private readonly record struct Part(GameObject Owner, Aabb Bounds, int Start, int End, ushort? Art, float DepthOffset);
    private readonly MeshInstance3D _instance;
    private readonly ArrayMesh _mesh = new();
    private Aabb _bounds;
    private int _firstVertex, _firstIndex;
    private bool _dynamic;
    internal int Count => _points.Count;
    internal void ShadowsOnly() => _instance.CastShadow = GeometryInstance3D.ShadowCastingSetting.ShadowsOnly;
    internal void SetVisible(bool visible) => _instance.Visible = visible;

    // Retention includes the CPU picking lists and an estimate of the packed GPU mesh.
    internal long RetainedBytes => 512L + 12L * (_points.Capacity + _normals.Capacity)
        + 8L * (_uv.Capacity + _hues.Capacity) + 48L * _parts.Capacity + 4L * _indices.Capacity
        + 32L * Count + 4L * _indices.Count + 16L * ((_flow?.Capacity ?? 0) + (_flow?.Count ?? 0));
    // A surface batches one atlas. Avoid a native call for every billboard
    // while still picking up atlas changes on the next frame.
    private Vector2? _atlasSize;
    internal Vector2 AtlasSize(Texture2D atlas) => _atlasSize ??= atlas.GetSize();
    internal const int SingleSided = 16;
    // Packed pages do not use terrain's diamond bit. Identify actual roof
    // faces separately from gable patches owned by the same roof object.
    internal const int RoofFace = 32;
    // Low seven bits and the fraction of UV2.y belong to the material.
    // Keep this encoding in sync with world.gdshader.
    private const int DepthCode = 128;
    private const float DepthStep = .0001f;
    private const int MaxRank = 50;
    // ClassicUO's CanopyLead. Foliage must win even on maps where the
    // trunk follows the leaves in the tile chain.
    private const int CanopyRank = 200;
    internal const int CanopyLead = CanopyRank * DepthCode;

    internal static int DepthLayer(GameObject owner, bool slab)
    {
        int layer = 0;
        for (var prev = owner.TPrevious; prev != null && layer < 10; prev = prev.TPrevious)
            if (prev is Static or Multi or Item) layer++;
        // Coprime strides keep all four tile parities distinct. Limit
        // displacement to .005 tiles, below the gap between floor layers.
        int parity = (owner.X & 1) + 2 * (owner.Y & 1);
        int rank = 1 + 3 * parity + 4 * layer;
        return (slab ? rank - MaxRank : rank) * DepthCode;
    }

    private readonly Bitmap _mask;

    internal WorldSurface(Node parent, ShaderMaterial material, Bitmap mask, bool emitter, bool actor)
    {
        _mask = mask;
        _instance = new MeshInstance3D
        {
            Mesh = _mesh, MaterialOverride = material,
            Layers = actor ? 2u : 1u,
            CastShadow = emitter ? GeometryInstance3D.ShadowCastingSetting.Off : GeometryInstance3D.ShadowCastingSetting.DoubleSided
        };
        parent.AddChild(_instance);
    }

    internal void Vertex(Vector3 p, Vector3 normal, Vector2 uv, Vector2 hue)
    {
        _points.Add(p);
        _normals.Add(normal);
        _uv.Add(uv);
        _hues.Add(hue);
    }

    internal void Tint(Color color) => _colors.Add(color);

    // Non-textured wisps share the white atlas with ordinary vertex colors.
    // Populate CUSTOM0 only on batches containing animated material.
    internal void FlowQuad(Vector4 value)
    {
        _flow ??= new();
        while (_flow.Count < Count - 4) _flow.Add(default);
        for (int i = 0; i < 4; i++) _flow.Add(value);
    }

#if DEBUG
    // Inspect the actual submitted mobile vertices, including cached frames.
    internal bool CheckPixels(out bool edge, out bool solid)
    {
        edge = solid = false;
        if (Count == 0) return _mesh.GetSurfaceCount() == 0;
        if (_mesh.GetSurfaceCount() != 1) return false;
        if (Count % 4 != 0 || _indices.Count != Count / 4 * 6 || _submittedCount != Count) return false;
        for (int i = 0; i < Count; i += 4)
        {
            float coverage = (_modes[i].Y - MathF.Floor(_modes[i].Y)) * 4;
            if (coverage < .0624f || coverage > 1.001f) return false;
            edge |= coverage < .65f;
            solid |= coverage > .99f;
            for (int j = 1; j < 4; j++)
                if (_modes[i] != _modes[i + j] || _tints[i] != _tints[i + j] || _uv[i] != _uv[i + j]) return false;
        }
        return true;
    }
#endif

    internal void Index(int index) => _indices.Add(index);

    internal void Quad(int start, int stride = 2)
    {
        Index(start); Index(start + 1); Index(start + stride);
        Index(start + 1); Index(start + stride + 1); Index(start + stride);
    }

    internal void Finish(GameObject owner, ushort? art = null)
    {
        if (_firstVertex == Count) return;
        var min = _points[_firstVertex];
        var max = min;
        foreach (var p in CollectionsMarshal.AsSpan(_points)[(_firstVertex + 1)..])
        {
            min = min.Min(p);
            max = max.Max(p);
        }
        var box = new Aabb(min, max - min).Grow(.001f);
        _bounds = _parts.Count == 0 ? box : _bounds.Merge(box);
        float offset = MathF.Floor(_hues[_firstVertex].Y / DepthCode) * DepthStep;
        _parts.Add(new Part(owner, box, _firstIndex, _indices.Count, art, offset));
        _firstVertex = Count;
        _firstIndex = _indices.Count;
    }

    internal void Reset()
    {
        _dynamic = true;
        _flow?.Clear();
        _atlasSize = null;
        if (!_localMesh) _mesh.ClearSurfaces();
        _points.Clear(); _colors.Clear(); _normals.Clear(); _hues.Clear(); _uv.Clear(); _indices.Clear(); _parts.Clear();
        _firstIndex = _firstVertex = 0;
    }

    // Godot copies packed arrays on submission. Reuse staging arrays for
    // animated meshes, whose topology usually stays fixed across frames.
    private Vector3[] _vertices, _directions;
    private Vector2[] _texcoords, _modes;
    private Color[] _tints;
    private int[] _triangles;
    private bool _localMesh;
    private bool _submittedFlow;
    private int _submittedCount, _submittedIndices, _submittedColors;

    // Skinned vertices are already relative to the camera target. Compare
    // the exact bytes Godot received, without allocating a second snapshot.
    private static bool Unchanged<T>(List<T> current, T[] submitted) where T : unmanaged =>
        current.Count <= (submitted?.Length ?? 0) && MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(current)).SequenceEqual(
            MemoryMarshal.AsBytes(submitted.AsSpan(0, current.Count)));

    private Span<T> Stage<T>(List<T> values, ref T[] buffer, bool snapshot)
    {
        if (!snapshot) return CollectionsMarshal.AsSpan(values);
        if (!_dynamic) return values.ToArray();
        // A flapping wing changes the covered pixel count every frame.
        // Reuse the backing arrays and submit just the populated span.
        if (buffer == null || buffer.Length < values.Count) buffer = new T[values.Count + values.Count / 4];
        values.CopyTo(buffer);
        return buffer.AsSpan(0, values.Count);
    }

    internal void Upload(Vector3? localOrigin = null)
    {
        // Picking data was rebuilt even on a pose-cache hit. Reuse only the
        // GPU mesh, and clear it when the last mobile leaves this atlas.
        if (_localMesh)
        {
            if (!_submittedFlow && _flow is not { Count: > 0 } && localOrigin is { } position && _submittedCount == Count &&
                _submittedIndices == _indices.Count && _submittedColors == _colors.Count &&
                Unchanged(_points, _vertices) &&
                Unchanged(_normals, _directions) && Unchanged(_uv, _texcoords) &&
                Unchanged(_hues, _modes) && Unchanged(_colors, _tints) &&
                Unchanged(_indices, _triangles))
            {
                _instance.Position = position;
                return;
            }
            _mesh.ClearSurfaces();
            _localMesh = false;
        }
        if (_indices.Count == 0) return;
        // A new skin can be uploaded before its first Reset. Keep the first
        // snapshot too, including when the optional tint channel is absent.
        _dynamic |= localOrigin.HasValue;
        using var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        // Rotate small coordinates on the GPU. Directly transforming map
        // coordinates thousands of tiles out loses the separation at joints.
        var vertices = Stage(_points, ref _vertices, true);
        if (localOrigin is { } origin) _instance.Position = origin;
        else
        {
            var anchor = vertices[0].Floor();
            _instance.Position = anchor;
            for (int i = 0; i < vertices.Length; ++i) vertices[i] -= anchor;
        }
        arrays[(int)Mesh.ArrayType.Vertex] = Variant.CreateFrom(vertices);
        if (_colors.Count > 0) arrays[(int)Mesh.ArrayType.Color] = Variant.CreateFrom(Stage(_colors, ref _tints, localOrigin.HasValue));
        arrays[(int)Mesh.ArrayType.Normal] = Variant.CreateFrom(Stage(_normals, ref _directions, localOrigin.HasValue));
        arrays[(int)Mesh.ArrayType.TexUV] = Variant.CreateFrom(Stage(_uv, ref _texcoords, localOrigin.HasValue));
        arrays[(int)Mesh.ArrayType.TexUV2] = Variant.CreateFrom(Stage(_hues, ref _modes, localOrigin.HasValue));
        arrays[(int)Mesh.ArrayType.Index] = Variant.CreateFrom(Stage(_indices, ref _triangles, localOrigin.HasValue));
        Mesh.ArrayFormat format = 0;
        _submittedFlow = _flow is { Count: > 0 };
        if (_submittedFlow)
        {
            while (_flow.Count < Count) _flow.Add(default);
            arrays[(int)Mesh.ArrayType.Custom0] = Variant.CreateFrom(MemoryMarshal.Cast<Vector4, float>(CollectionsMarshal.AsSpan(_flow)));
            format = (Mesh.ArrayFormat)((ulong)Mesh.ArrayCustomFormat.RgbaFloat << (int)Mesh.ArrayFormat.FormatCustom0Shift);
        }
        _mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays, flags: format);
        _submittedCount = Count;
        _submittedIndices = _indices.Count;
        _submittedColors = _colors.Count;
        _localMesh = localOrigin.HasValue;
        _colors.Clear();
        _normals.Clear();
        if (_mask == null) _hues.Clear();
    }

    internal bool Pick(Vector3 origin, Vector3 ray, ref float nearest, ref GameObject hit, float rayScale = 1)
    {
        var end = origin + ray * MathF.Min(1024, nearest + (CanopyRank + MaxRank) * DepthStep * rayScale);
        if (!_bounds.IntersectsSegment(origin, end)) return false;
        bool roof = false;
        foreach (var part in _parts)
        {
            if (!part.Bounds.IntersectsSegment(origin, end)) continue;
            for (int i = part.Start; i < part.End; i += 3)
            {
                int a = _indices[i], b = _indices[i + 1], c = _indices[i + 2];
                var e = _points[b] - _points[a];
                var f = _points[c] - _points[a];
                var h = ray.Cross(f);
                float det = e.Dot(h);
                // Godot uses clockwise front faces. Match the page shader
                // when picking through an opening in a single-sided mesh.
                if (_mask != null && ((int)_hues[a].Y & SingleSided) != 0 && det > 0) continue;
                if (MathF.Abs(det) < 1e-8f) continue;
                var s = origin - _points[a];
                float u = s.Dot(h) / det, v = ray.Dot(s.Cross(e)) / det;
                if (u < 0 || v < 0 || u + v > 1) continue;
                float t = f.Dot(s.Cross(e)) / det - part.DepthOffset * rayScale;
                if (t <= 0 || t > nearest) continue;
                if (_mask != null)
                {
                    var uv = _uv[a] * (1 - u - v) + _uv[b] * u + _uv[c] * v;
                    var size = _mask.GetSize();
                    if (!_mask.GetBitv(((Vector2I)(uv * size)).Clamp(Vector2I.Zero, size - Vector2I.One))) continue;
                }
                else if (part.Art is ushort id)
                {
                    var sprite = Client.Game.UO.Arts.GetArt(id);
                    var uv = _uv[a] * (1 - u - v) + _uv[b] * u + _uv[c] * v;
                    var pixel = (Vector2I)(uv * sprite.Texture.GetSize());
                    if (!Client.Game.UO.Arts.PixelCheck(id, pixel.X - sprite.UV.X, pixel.Y - sprite.UV.Y)) continue;
                }
                roof = _mask != null && ((int)_hues[a].Y & RoofFace) != 0;
                hit = part.Owner;
                nearest = t;
            }
        }
        return roof;
    }

    public void Dispose()
    {
        if (GodotObject.IsInstanceValid(_instance)) _instance.QueueFree();
        _mesh.Dispose();
    }
}
