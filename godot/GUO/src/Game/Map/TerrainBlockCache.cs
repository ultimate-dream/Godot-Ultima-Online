// SPDX-License-Identifier: BSD-2-Clause
using System.IO;
using GUO.Assets;
using GUO.Utility;
using GUO.Compat;

namespace GUO.Game.Map
{
    // Per facet. A 1024-tile window fits the entire flight horizon, including
    // the view behind the player. Slots wrap as we travel, without retaining
    // any of the much larger live Land / Static objects or GPU buffers.
    internal sealed class TerrainBlockCache(MapLoader loader)
    {
        internal const int Side = 128;
        private struct Slot
        {
            internal int X, Y;
            internal long Revision;
            internal GUO.IO.FileReader Source;
            internal ulong Address;
            internal MapBlock Block;
            internal Color Tint;
        }

        private readonly Slot[] _slots = new Slot[Side * Side];
        private ref Slot At(int x, int y) => ref _slots[(y & (Side - 1)) * Side + (x & (Side - 1))];

        internal ref readonly MapBlock Read(int x, int y, in IndexMap index)
        {
            ref var slot = ref At(x, y);
            // GUO increments DataRevision for both server patches and UltimaLive writes.
            // Editor overlays can redirect the same coordinates to another file or offset.
            if (!ReferenceEquals(slot.Source, index.MapFile) || slot.Address != index.MapAddress ||
                slot.Revision != loader.DataRevision || slot.X != x || slot.Y != y)
            {
                index.MapFile.Seek((long)index.MapAddress, SeekOrigin.Begin);
                slot.Block = index.MapFile.Read<MapBlock>();
                slot.X = x;
                slot.Y = y;
                slot.Tint = default;
                slot.Revision = loader.DataRevision;
                slot.Source = index.MapFile;
                slot.Address = index.MapAddress;
            }
            return ref slot.Block;
        }

        // Average radar colours in RGB, not tile IDs. A coastline naturally
        // mixes the two materials, and custom facets use their own palette.
        internal Color Tint(int x, int y, in IndexMap index, HuesLoader hues)
        {
            ref readonly var block = ref Read(x, y, index);
            ref var slot = ref At(x, y);
            if (slot.Tint.A == 0)
            {
                int r = 0, g = 0, b = 0;
                for (int i = 0; i < 64; i++)
                {
                    ushort color = hues.GetRadarColorData(block.Cells[i].TileID & 0x3FFF);
                    uint rgb = HuesHelper.Color16To32(color);
                    r += (byte)rgb;
                    g += (byte)(rgb >> 8);
                    b += (byte)(rgb >> 16);
                }
                slot.Tint = new Color((byte)(r / 64), (byte)(g / 64), (byte)(b / 64));
            }
            return slot.Tint;
        }
    }
}
