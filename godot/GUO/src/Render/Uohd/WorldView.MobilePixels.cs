// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Godot;
using GUO.Game.GameObjects;
using GUO.Renderer.Uohd.Skeletal;

namespace GUO.Renderer.Uohd;

internal sealed partial class WorldView
{
    private readonly MobilePixels _pixels = new();

    // Resolve at sprite scale, or twice that density for close views.
    // Each layer gets private samples. Only its visible portion contributes to
    // its edge, even when it is in front of another part of the outfit.
    private sealed class MobilePixels
    {
        private int _samples;
        private int _resolution = 1;
        private int Size => 576 * _resolution;
        private int AnchorX => 288 * _resolution;
        private int AnchorY => 368 * _resolution;
        private Vector3 _center, _right, _down, _toward, _depthAxis;
        private Basis _stretch, _inverse;
        private float _inverseDistance;

        private readonly record struct Vertex(Vector3 Point, Vector3 Normal, Vector2 Uv, Color Tint, float Grey, float Gloss);
        private Vertex[] _vertices = [];
        private int _left, _rightEdge, _top, _bottom;

        private struct Sample
        {
            internal int Face; // One based. Zero means uncovered.
            internal float Z, U, V;
        }

        // Reuse the clipped rectangle, including a one-pixel border for the
        // coverage kernel. Mount and body remain available as depth tests.
        private sealed class Plane
        {
            internal int X, Y, Width, Height;
            internal Sample[] Data = [];
            internal float[] Coverage = [];
            private int _stride;
            internal void Reset(int x, int y, int w, int h, int samples, bool filter)
            {
                X = x;
                Y = y;
                Width = w;
                Height = h;
                int length = w * h;
                _stride = samples * samples;
                if (filter)
                {
                    if (Coverage.Length < length) Coverage = new float[length + 128];
                    else Array.Clear(Coverage, 0, length);
                }
                if (Data.Length < length * _stride) Data = new Sample[(length + 128) * _stride];
                else Array.Clear(Data, 0, length * _stride);
            }

            internal int Offset(int x, int y) => (uint)(x - X) < Width && (uint)(y - Y) < Height
                ? ((y - Y) * Width + x - X) * _stride : -1;
        }

        private readonly Plane _mount = new(), _body = new(), _gear = new();
        private CpuSkinnedMesh _bodyMesh;
        private float[] _allowance = [];
        private int[] _index = [];
        // Only creature layers carry a bind-space field. Keep this out of
        // the cached player and equipment pixel records.
        private Vector4[] _flow = [];
        private readonly List<Pixel> _visible = new();
        private readonly record struct Pixel(int Id, WorldSurface Surface, Vector3 Normal, Vector2 Uv,
            Color Tint, Vector2 Hue, int Priority, float Depth);

        // Reuse only the most recent resolved pose of a visible actor. Pixel
        // coordinates are local to its feet, so zoom and camera translation
        // require only reprojecting the stored depths. At the helm, track
        // the relative camera and rudder as well as the visible equipment.
        internal readonly record struct HelmPose(uint Boat, int Rudder, int Pitch, int Roll,
            float CameraPitch, float Distance, bool Relief);
        internal readonly record struct Key(GltfModel Body, GltfModel Mount, byte Action, float Frame,
            byte MountAction, float MountFrame, int Facing, float Yaw, WorldProjection Mode, ushort Hue,
            ushort MountHue, ushort Highlight, bool Light, HelmPose Helm);
        private sealed class CachedPose
        {
            internal Key Key;
            internal Basis Deck;
            internal int Seen, Above, Resolution;
            internal readonly List<Garment> Outfit = new();
            internal readonly List<Pixel> Pixels = new();
        }

        private readonly Dictionary<uint, CachedPose> _cache = new();
        private CachedPose _current;
        private Basis _normalRotation;

        internal void Retire(int frame)
        {
            foreach (var (id, pose) in _cache)
                if (pose.Seen != frame) _cache.Remove(id);
        }

        internal bool Begin(WorldView world, Mobile mobile, Key key, bool reuse, out int above)
        {
            _center = world._actorCenter;
            _stretch = world._stretch;
            _inverse = _stretch.Inverse();
            _right = world._right;
            _down = -world._camera.Basis.Y;
            _toward = _depthAxis = world._camera.Basis.Z;
            _inverseDistance = 0;
            if (world._mode == WorldProjection.Perspective)
            {
                var eye = world._target + world._camera.Position - _center;
                _inverseDistance = 1 / Math.Max(.1f, eye.Dot(_depthAxis));
                _toward = eye * _inverseDistance;
            }
            _bodyMesh = null;
            // The rider, mount and all layers must share their sample grid.
            // Use the smaller kernel for the large ClassicUO canvases.
            _samples = mobile.Graphic is 9 or 10 or 38 or 40 or 43 or 102 or 746 or 784 or 785 or 792
                or 12 or 46 or 49 or 59 or 60 or 61 or 62 or 105 or 106 or 172 or 180 or 797 or 798 ? 4 : 8;
            // Repartition the same samples onto a finer grid at close zoom.
            // This must apply to every layer and to cached pixel coordinates.
            _resolution = world._magnifyMobiles || world._flightScenery && mobile == mobile.World.Player ? 2 : 1;
            _samples /= _resolution;
            if (_index.Length < Size * Size) _index = new int[Size * Size];
            _mount.Width = _body.Width = 0;
            _current = null;
            _normalRotation = Basis.Identity;
            above = 0;
            if (!reuse) return false;
            if (!_cache.TryGetValue(mobile.Serial, out _current))
            {
                if (_cache.Count >= 64) return false;
                _cache.Add(mobile.Serial, _current = new CachedPose());
            }
            bool hit = _current.Resolution == _resolution && _current.Seen == world._frame - 1 && _current.Key == key &&
                CollectionsMarshal.AsSpan(_current.Outfit).SequenceEqual(CollectionsMarshal.AsSpan(world._outfit));
            _current.Seen = world._frame;
            _current.Resolution = _resolution;
            if (key.Helm.Boat != 0)
            {
                var deck = world._deck[mobile].Rotation;
                if (hit) _normalRotation = deck * _current.Deck.Transposed();
                else _current.Deck = deck;
            }
            if (hit)
            {
                above = _current.Above;
                return true;
            }
            _current.Key = key;
            _current.Outfit.Clear();
            _current.Outfit.AddRange(world._outfit);
            return false;
        }

        internal void BeginLayer(int count)
        {
            if (_vertices.Length < count) _vertices = new Vertex[count];
            _left = _top = Size;
            _rightEdge = _bottom = 0;
        }

        internal void Add(int index, Vector3 point, Vector3 normal, Vector2 uv, Color tint, float grey, float gloss)
        {
            Vector3 delta = _stretch * point;
            float z = delta.Dot(_depthAxis);
            var p = (delta - _toward * z) * (Pixels * _resolution / Math.Max(.25f, 1 - z * _inverseDistance));
            float x = p.Dot(_right) + AnchorX, y = p.Dot(_down) + AnchorY;
            _vertices[index] = new(new Vector3(x * _samples, y * _samples, z), normal, uv, tint, grey, gloss);
            _left = Math.Min(_left, (int)MathF.Floor(x));
            _top = Math.Min(_top, (int)MathF.Floor(y));
            _rightEdge = Math.Max(_rightEdge, (int)MathF.Ceiling(x));
            _bottom = Math.Max(_bottom, (int)MathF.Ceiling(y));
        }

        // The world shader sees constant UVs on each emitted pixel quad. Derive
        // the tangent frame from the winning skinned triangle before emitting it.
        private void Relief(CpuSkinnedMesh mesh, in Vertex a, in Vertex b, in Vertex c,
            Vector2 uv, ref Vector3 normal, ref Color tint)
        {
            Vector2 ab = b.Uv - a.Uv, ac = c.Uv - a.Uv;
            float det = ab.Cross(ac);
            float facing = normal.Dot(_depthAxis);
            if (Math.Abs(det) < 1e-10f || Math.Abs(facing) < .03f) return;
            Vector3 edge = (b.Point - a.Point) * ac.Y - (c.Point - a.Point) * ab.Y;
            Vector3 projected = _right * edge.X + _down * edge.Y;
            Vector3 tangent = (projected - _depthAxis * (normal.Dot(projected) / facing)).Normalized();
            Vector3 bitangent = normal.Cross(tangent) * -Math.Sign(facing);
            var slope = mesh.BaseColorTexture.Relief(uv.X, uv.Y) * Mathf.SmoothStep(.03f, .28f, Math.Abs(facing));
            float area = (b.Point.X - a.Point.X) * (c.Point.Y - a.Point.Y)
                       - (b.Point.Y - a.Point.Y) * (c.Point.X - a.Point.X);
            // The triangle winding also determines the sign of the inverse Jacobian.
            tangent *= Math.Sign(det);
            bitangent *= Math.Sign(area);
            Vector3 detail = (normal * MathF.Sqrt(Math.Max(.05f, 1 - slope.LengthSquared()))
                + tangent * slope.X + bitangent * slope.Y).Normalized();
            var h = mesh.LightHalf;
            Vector3 key = 2 * h.Z * (_right * h.X - _down * h.Y + _depthAxis * h.Z) - _depthAxis;
            float gain = 1 + .55f * (detail - normal).Dot(key);
            tint.R *= gain;
            tint.G *= gain;
            tint.B *= gain;
            normal = detail;
        }

        internal void Resolve(WorldSurface surface, CpuSkinnedMesh mesh, int[] indices, bool folds,
            int slot, Vector2 hue, bool animal, bool donor, float scale, int layer, GarmentCoverage anatomy, ElementFlow flow)
        {
            int x0 = Math.Max(0, _left), y0 = Math.Max(0, _top);
            int x1 = Math.Min(Size, _rightEdge), y1 = Math.Min(Size, _bottom);
            if (x1 <= x0 || y1 <= y0) return;
            if (flow.Active)
            {
                int limit = _visible.Count + (x1 - x0) * (y1 - y0);
                if (_flow.Length < limit) Array.Resize(ref _flow, limit + limit / 4);
            }
            Plane plane = slot == -2 ? _mount : slot == -1 ? _body : _gear;
            int stride = _samples * _samples;
            var half = mesh.LightHalf;
            var skinHalf = _right * half.X - _down * half.Y + _depthAxis * half.Z;
            // The double-density flight sheet uses a 2x2 box with no
            // neighbouring taps. For an unmounted body, the resolve already
            // counts exactly these samples, without a second coverage pass.
            bool box = _samples == 2 && slot == -1 && _mount.Width == 0;
            plane.Reset(x0 - 1, y0 - 1, x1 - x0 + 2, y1 - y0 + 2, _samples, !box);
            if (slot == -1) _bodyMesh = mesh;
            if (slot >= 0 && _bodyMesh != null)
            {
                int faces = _bodyMesh.Indices.Length / 3;
                if (_allowance.Length < faces) _allowance = new float[faces];
                var eligible = anatomy.EligibleTriangles(_bodyMesh, layer);
                var covered = donor ? null : anatomy.BodyCover(_bodyMesh, mesh);
                float allowance = anatomy.BodyDepthFor(layer) * scale;
                for (int i = 0; i < faces; i++)
                    _allowance[i] = covered?[i] == true ? float.PositiveInfinity : eligible?[i] == true ? allowance : 0;
            }
            for (int j = 0; j < indices.Length; j += 3)
            {
                if (mesh.Culled[j / 3]) continue;
                Raster(plane, j / 3 + 1, _vertices[folds ? j : indices[j]].Point,
                    _vertices[folds ? j + 1 : indices[j + 1]].Point,
                    _vertices[folds ? j + 2 : indices[j + 2]].Point, mesh, flow);
            }
            if (!box) Filter(plane, slot, _samples == 2 ? Box2 : animal
                ? (_samples == 4 ? Animal4 : Animal8) : (_samples == 4 ? Human4 : Human8));
            // A large flight pose can cover 90k pixels. Reserve their final
            // offsets in raster order so independent rows can shade in parallel.
            // No Godot objects or mutable layer lists are touched by the workers.
            if (box && _visible.Count == 0 && (x1 - x0) * (y1 - y0) >= 65536 &&
                !OperatingSystem.IsBrowser() && System.Environment.ProcessorCount > 1)
            {
                int count = 0;
                for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    int offset = plane.Offset(x, y);
                    var data = plane.Data;
                    if ((data[offset].Face | data[offset + 1].Face | data[offset + 2].Face | data[offset + 3].Face) != 0)
                        _index[y * Size + x] = ++count;
                }
                CollectionsMarshal.SetCount(_visible, count);
                const int rows = 32;
                System.Threading.Tasks.Parallel.For(0, (y1 - y0 + rows - 1) / rows, i =>
                {
                    int first = y0 + i * rows;
                    ResolveRows(first, Math.Min(first + rows, y1), true);
                });
            }
            else ResolveRows(y0, y1, false);

            void ResolveRows(int first, int end, bool reserved)
            {
                var output = reserved ? CollectionsMarshal.AsSpan(_visible) : default;
                for (int y = first; y < end; y++)
                for (int x = x0; x < x1; x++)
                {
                    int offset = plane.Offset(x, y);
                    float coverage = box ? 1 : plane.Coverage[offset / stride];
                    if (coverage < .0625f) continue;
                    Color sum = new(0, 0, 0, 0);
                    float depth = float.NegativeInfinity, grey = 0, gloss = 0;
                    Vector3 normal = default;
                    Vector2 uv = default;
                    System.Numerics.Vector3 bind = default;
                    bool painted = false;
                    int hits = 0, winner = 0;
                    for (int i = offset; i < offset + stride; i++)
                    {
                        ref var sample = ref plane.Data[i];
                        if (sample.Face == 0) continue;
                        int j = (sample.Face - 1) * 3;
                        ref var a = ref _vertices[folds ? j : indices[j]];
                        ref var b = ref _vertices[folds ? j + 1 : indices[j + 1]];
                        ref var c = ref _vertices[folds ? j + 2 : indices[j + 2]];
                        float u = sample.U, v = sample.V, w = 1 - u - v;
                        Color tint = a.Tint * w + b.Tint * u + c.Tint * v;
                        if (mesh.SourceTrimFaces?[sample.Face - 1] == true)
                        {
                            var trim = mesh.SourceTrimTint;
                            tint *= new Color(trim.X, trim.Y, trim.Z);
                        }
                        if (mesh.SkinDetail is { } skin)
                        {
                            tint = skin.Shade(a.Uv * w + b.Uv * u + c.Uv * v, tint, ref painted);
                            gloss += a.Gloss * w + b.Gloss * u + c.Gloss * v;
                        }
                        sum += tint;
                        grey += a.Grey * w + b.Grey * u + c.Grey * v;
                        hits++;
                        if (sample.Z <= depth) continue;
                        depth = sample.Z;
                        winner = j;
                        normal = a.Normal * w + b.Normal * u + c.Normal * v;
                        // Keep UVs on one triangle at paint seams.
                        uv = a.Uv * w + b.Uv * u + c.Uv * v;
                        if (flow.Active)
                            bind = mesh.Positions[indices[j]] * w + mesh.Positions[indices[j + 1]] * u +
                                mesh.Positions[indices[j + 2]] * v;
                    }
                    if (hits == 0) continue;
                    if (box) coverage = hits * .25f;
                    int id = y * Size + x;
                    int priority = Math.Min(0, slot);
                    depth += Math.Max(0, slot + 1) * .0005f * scale;
                    int previous = _index[id] - 1;
                    if (!reserved && previous >= 0)
                    {
                        var old = _visible[previous];
                        if (old.Priority > priority || old.Priority == priority && old.Depth >= depth) continue;
                    }
                    var mode = hue;
                    if (flow.Active)
                    {
                        mode.Y += 64;
                        _flow[previous >= 0 ? previous : _visible.Count] = new Vector4(bind.X, bind.Y, bind.Z, flow.Code);
                    }
                    if (painted)
                    {
                        // One painted sample makes this an eight-bit pixel. For
                        // partial hue, count only the samples that reached it.
                        mode.Y += 32;
                        if (((int)hue.Y & 3) == 2) mode.Y -= grey * 2 >= hits ? 1 : 2;
                    }
                    // Reserve the fractional part for coverage. Every corner of
                    // the emitted pixel has the same value, including at high zoom.
                    mode.Y += .25f * Math.Min(1, coverage);
                    normal = normal.Normalized();
                    if (mesh.PaintedLight != null)
                    {
                        // Match the painted-skin lobe in MobileMesh.fx. Alpha carries
                        // diffuse gain during sampling, so visibility travels separately.
                        float lobe = MathF.Pow(Math.Clamp(normal.Dot(skinHalf), 0, 1), 17);
                        float lift = .082f * .82f * gloss * lobe * (.48f + lobe * (.56f + .45f * lobe * lobe)) - .023f * hits;
                        sum.R = .997f * sum.R + lift;
                        sum.G = .997f * sum.G + lift;
                        sum.B = .997f * sum.B + lift;
                    }
                    if (mesh.BaseColorTexture?.PackedNormals == true)
                        Relief(mesh, _vertices[folds ? winner : indices[winner]],
                            _vertices[folds ? winner + 1 : indices[winner + 1]],
                            _vertices[folds ? winner + 2 : indices[winner + 2]], uv, ref normal, ref sum);
                    var pixel = new Pixel(id, surface, normal, uv, sum / hits, mode, priority, depth);
                    if (reserved) output[previous] = pixel;
                    else if (previous >= 0) _visible[previous] = pixel;
                    else
                    {
                        _visible.Add(pixel);
                        _index[id] = _visible.Count;
                    }
                }
            }
        }

        private void Raster(Plane plane, int face, Vector3 a, Vector3 b, Vector3 c, CpuSkinnedMesh mesh, ElementFlow flow)
        {
            int S = _samples;
            b -= a;
            c -= a;
            float det = b.X * c.Y - b.Y * c.X;
            if (MathF.Abs(det) < 1e-8f) return;
            int x0 = Math.Max((plane.X + 1) * S, (int)MathF.Ceiling(a.X + Math.Min(0, Math.Min(b.X, c.X)) - .5f));
            int x1 = Math.Min((plane.X + plane.Width - 1) * S - 1, (int)MathF.Floor(a.X + Math.Max(0, Math.Max(b.X, c.X)) - .5f));
            int y0 = Math.Max((plane.Y + 1) * S, (int)MathF.Ceiling(a.Y + Math.Min(0, Math.Min(b.Y, c.Y)) - .5f));
            int y1 = Math.Min((plane.Y + plane.Height - 1) * S - 1, (int)MathF.Floor(a.Y + Math.Max(0, Math.Max(b.Y, c.Y)) - .5f));
            float du = c.Y / det, dv = -b.Y / det;
            for (int y = y0; y <= y1; y++)
            {
                float u = du * (x0 + .5f - a.X) - c.X / det * (y + .5f - a.Y);
                float v = dv * (x0 + .5f - a.X) + b.X / det * (y + .5f - a.Y);
                int row = ((y / S - plane.Y) * plane.Width - plane.X) * S * S + y % S * S;
                for (int x = x0; x <= x1; x++, u += du, v += dv)
                {
                    if (u < 0 || v < 0 || u + v > 1) continue;
                    float z = a.Z + u * b.Z + v * c.Z;
                    ref var s = ref plane.Data[row + x / S * S * S + x % S];
                    if (s.Face != 0 && z <= s.Z) continue;
                    if (flow.CutsFlames)
                    {
                        int j = (face - 1) * 3;
                        int i0 = mesh.Indices[j], i1 = mesh.Indices[j + 1], i2 = mesh.Indices[j + 2];
                        var chart = mesh.BaseColorTexture.Uv;
                        float w = 1 - u - v;
                        if (chart[i0].X * w + chart[i1].X * u + chart[i2].X * v >= .5f &&
                            flow.Discard(mesh.Positions[i0] * w + mesh.Positions[i1] * u + mesh.Positions[i2] * v)) continue;
                    }
                    s = new Sample { Face = face, Z = z, U = u, V = v };
                }
            }
        }

        // PoseBuilder's normalized Gaussian convolved with a one-pixel box.
        // For each subpixel, distribute its energy across adjacent pixels.
        private static readonly Vector3[] Human8 = Kernel(8, .9f, 4), Animal8 = Kernel(8, .18f, 1);
        private static readonly Vector3[] Human4 = Kernel(4, .45f, 2), Animal4 = Kernel(4, .09f, 1);
        private static readonly Vector3[] Box2 = Kernel(2, 1, 0);
        private static Vector3[] Kernel(int S, float sigma, int radius)
        {
            var kernel = new Vector3[S];
            for (int i = 0; i < S; i++)
            {
                Vector3 weights = default;
                for (int j = -radius; j <= radius; j++)
                    weights[(i + S + j) / S] += MathF.Exp(-.5f * j * j / (sigma * sigma));
                kernel[i] = weights / ((weights.X + weights.Y + weights.Z) * S);
            }
            return kernel;
        }

        private void Filter(Plane p, int slot, Vector3[] kernel)
        {
            int S = _samples;
            for (int y = 1; y < p.Height - 1; y++)
            for (int x = 1; x < p.Width - 1; x++)
            {
                int cell = y * p.Width + x;
                int mount = slot > -2 ? _mount.Offset(p.X + x, p.Y + y) : -1;
                int body = slot >= 0 ? _body.Offset(p.X + x, p.Y + y) : -1;
                for (int j = 0; j < S; j++)
                {
                    Vector3 row = default;
                    for (int i = 0; i < S; i++)
                    {
                        int k = j * S + i;
                        ref var s = ref p.Data[cell * S * S + k];
                        if (s.Face == 0) continue;
                        if (mount >= 0 && _mount.Data[mount + k].Face != 0 && _mount.Data[mount + k].Z > s.Z)
                            s.Face = 0;
                        if (body >= 0)
                        {
                            ref var skin = ref _body.Data[body + k];
                            if (skin.Face != 0 && skin.Z - _allowance[skin.Face - 1] > s.Z) s.Face = 0;
                        }
                        if (s.Face != 0) row += kernel[i];
                    }
                    if (row.Y == 0) continue;
                    for (int k = 0; k < 3; k++)
                    {
                        int dest = cell + (k - 1) * p.Width;
                        var weights = row * kernel[j][k];
                        p.Coverage[dest - 1] += weights.X;
                        p.Coverage[dest] += weights.Y;
                        p.Coverage[dest + 1] += weights.Z;
                    }
                }
            }
        }

        internal void Emit(bool cached, int above, Vector3 target)
        {
            if (!cached && _current != null)
            {
                _current.Pixels.Clear();
                _current.Pixels.AddRange(_visible);
                _current.Above = above;
            }
            // Preserve subpixel edges even thousands of tiles from the map origin.
            // Adjacent pixels have independent depths, so rounding each corner
            // in absolute coordinates can expose the scenery between rows.
            var center = _center - target;
            var right = _inverse * _right;
            var down = _inverse * _down;
            var toward = _inverse * _toward;
            var pixels = CollectionsMarshal.AsSpan(cached ? _current.Pixels : _visible);
            for (int index = 0; index < pixels.Length; index++)
            {
                ref readonly var pixel = ref pixels[index];
                _index[pixel.Id] = 0;
                float step = (1 - pixel.Depth * _inverseDistance) / (Pixels * _resolution);
                Vector3 dx = right * step, dy = down * step;
                // Cover one raster subpixel across a shared edge to absorb
                // projection roundoff where neighbouring depths differ.
                const float pad = 1f / 512;
                Vector3 p = center + toward * pixel.Depth +
                    dx * (pixel.Id % Size - AnchorX - pad) + dy * (pixel.Id / Size - AnchorY - pad);
                dx *= 1 + 2 * pad;
                dy *= 1 + 2 * pad;
                var surface = pixel.Surface;
                int start = surface.Count;
                Vector3 normal = cached && _current.Key.Helm.Boat != 0 ? _normalRotation * pixel.Normal : pixel.Normal;
                surface.Vertex(p, normal, pixel.Uv, pixel.Hue);
                surface.Vertex(p + dx, normal, pixel.Uv, pixel.Hue);
                surface.Vertex(p + dy, normal, pixel.Uv, pixel.Hue);
                surface.Vertex(p + dx + dy, normal, pixel.Uv, pixel.Hue);
                for (int i = 0; i < 4; i++) surface.Tint(pixel.Tint);
                if (((int)pixel.Hue.Y & 64) != 0) surface.FlowQuad(_flow[index]);
                surface.Quad(start);
            }
            _visible.Clear();
        }
    }
}
