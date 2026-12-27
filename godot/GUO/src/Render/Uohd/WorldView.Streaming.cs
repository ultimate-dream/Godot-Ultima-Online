// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using Godot;
using GUO.Game.Map;

namespace GUO.Renderer.Uohd;

internal sealed partial class WorldView
{
    private readonly List<(Chunk Chunk, uint Age, long Bytes)> _spare = new();
    private static readonly long SpareBytes = Math.Clamp(
        GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 32, 64L << 20, 512L << 20);

    // Keep recently flown routes ready for a turn. Hidden instances retain
    // their pages but have no shadows, picking, billboard or lighting work.
    private void RetireBlocks()
    {
        uint retention = _nativeLand ? 8000u : 90000u;
        long bytes = 0;
        _retired.Clear();
        _spare.Clear();
        foreach (var (chunk, batch) in _chunks)
        {
            if (batch.Seen == _frame) continue;
            uint age = unchecked(Time.Ticks - batch.LastDraw);
            if (chunk.IsDestroyed || age > retention || batch.Stamp != chunk.StructureStamp)
            {
                _retired.Add(chunk);
                continue;
            }
            batch.SetHidden(true);
            _spare.Add((chunk, age, batch.Bytes));
            bytes += batch.Bytes;
        }
        const int capacity = 8192;
        if (bytes > SpareBytes || _chunks.Count - _retired.Count > capacity)
        {
            _spare.Sort(static (a, b) => b.Age.CompareTo(a.Age));
            foreach (var entry in _spare)
            {
                if (bytes <= SpareBytes && _chunks.Count - _retired.Count <= capacity) break;
                _retired.Add(entry.Chunk);
                bytes -= entry.Bytes;
            }
        }
        foreach (var chunk in _retired)
        {
            _chunks.Remove(chunk, out var batch);
            batch.Dispose();
        }
    }

    private readonly List<Vector2I> _previews = new();
    private WorldSurface _preview;
    private ImageTexture _previewTexture;

    private void QueuePreview(int x, int y)
    {
        _waiting++;
        if (_flightScenery) _previews.Add(new Vector2I(x, y));
    }

    // One visual-only mesh covers both map-load and mesh-build gaps. Never
    // add approximate land to the map, picking lists or shadow casters.
    private void DrawPreviews(Map map)
    {
        if (_previews.Count == 0)
        {
            if (_preview?.Count > 0) _preview.Reset();
            return;
        }
        if (_preview == null)
        {
            using var white = Image.CreateFromData(1, 1, false, Image.Format.Rgba8, [255, 255, 255, 255]);
            _previewTexture = ImageTexture.CreateFromImage(white);
            var material = Material(_previewTexture);
            material.SetShaderParameter("terrain_preview", true);
            _preview = new WorldSurface(_root, material, null, true, false);
        }
        _preview.Reset();
        var files = Client.Game.UO.FileManager;
        int right = files.Maps.MapBlocksSize[map.Index, 0] - 1;
        int bottom = files.Maps.MapBlocksSize[map.Index, 1] - 1;
        var cache = map.Terrain;
        Color Tint(int x, int y)
        {
            x = Math.Clamp(x, 0, right);
            y = Math.Clamp(y, 0, bottom);
            ref var index = ref map.GetIndex(x, y);
            return index.IsValid() ? cache.Tint(x, y, index, files.Hues).ToGodot() : new Color(.314f, .337f, .318f);
        }
        float Z(int x, int y) => map.GetTileZ(Math.Min(x, right * 8 + 7), Math.Min(y, bottom * 8 + 7)) * Height;
        int Vertex(int x, int y, float z, Color tint)
        {
            _preview.Vertex(new Vector3(x, z, y), Vector3.Up, Vector2.Zero, new Vector2(0, 64));
            _preview.Tint(tint);
            return _preview.Count - 1;
        }

        foreach (var block in _previews)
        {
            int x = block.X, y = block.Y;
            if (!map.GetIndex(x, y).IsValid()) continue;
            // The four contributors at each corner agree across block borders.
            Color mid = Tint(x, y);
            Color north = Tint(x, y - 1), south = Tint(x, y + 1);
            Color west = Tint(x - 1, y), east = Tint(x + 1, y);
            Color nw = (Tint(x - 1, y - 1) + north + west + mid) * .25f;
            Color ne = (north + Tint(x + 1, y - 1) + mid + east) * .25f;
            Color sw = (west + mid + Tint(x - 1, y + 1) + south) * .25f;
            Color se = (mid + east + south + Tint(x + 1, y + 1)) * .25f;
            int ox = x * 8, oy = y * 8;
            int centre = Vertex(ox + 4, oy + 4, Z(ox + 4, oy + 4), mid);
            // Keep every height break along the edge adjoining full detail.
            // Flat ocean needs just four triangles for the whole 8x8 block.
            void Edge(int i, int j, int dx, int dy, Color start, Color end)
            {
                float a = Z(i, j);
                int last = Vertex(i, j, a, start);
                for (int step = 1; step <= 8; step++)
                {
                    i += dx;
                    j += dy;
                    float b = Z(i, j);
                    if (step < 8 && a == b && Z(i + dx, j + dy) == a) continue;
                    int next = Vertex(i, j, b, start.Lerp(end, step / 8f));
                    _preview.Index(centre);
                    _preview.Index(last);
                    _preview.Index(next);
                    last = next;
                    a = b;
                }
            }
            Edge(ox, oy, 1, 0, nw, ne);
            Edge(ox + 8, oy, 0, 1, ne, se);
            Edge(ox + 8, oy + 8, -1, 0, se, sw);
            Edge(ox, oy + 8, 0, -1, sw, nw);
        }
        _preview.Upload();
    }
}
