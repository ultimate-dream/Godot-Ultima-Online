// SPDX-License-Identifier: BSD-2-Clause

using GUO.Game.GameObjects;
using Uohd.Physics;

namespace GUO.Game.Physics
{
    // Feeds the shared sphere physics land and static tiles from the client's map, the same inputs
    // the server reads, so both simulations see the same terrain. Projectile and jump queries add
    // multis and ground items. Moving items (`bodies`) land on all of those too, roofs included.
    // Statics are only known for loaded chunks; elsewhere the land height comes from the map file.
    internal sealed class ClientSphereTerrain : IJumpTerrain
    {
        private readonly World _world;
        private readonly bool _bodies;

        public ClientSphereTerrain(World world, bool bodies = false)
        {
            _world = world;
            _bodies = bodies;
            // The first sweep needs the model overhang before it asks for nearby tiles.
            Movement.ClientFootprintSource.EnsureShapes();
        }

        private GameObject FirstObject(int x, int y)
        {
            if (x < 0 || y < 0)
            {
                return null;
            }

            return _world.Map?.GetChunk(x, y, false)?.GetHeadObject(x % 8, y % 8);
        }

        public bool GetLand(int x, int y, out int z, out bool impassable)
        {
            z = 0;
            impassable = false;

            var map = _world.Map;

            if (map == null || x < 0 || y < 0)
            {
                return false;
            }

            for (var obj = FirstObject(x, y); obj != null; obj = obj.TNext)
            {
                if (obj is Land land)
                {
                    z = land.Z;
                    impassable = land.TileData.IsImpassable;

                    return true;
                }
            }

            // Chunk not loaded: the land height is still in the map file.
            var fileZ = map.GetTileZ(x, y);

            if (fileZ == -125)
            {
                return false;
            }

            z = fileZ;

            return true;
        }

        public bool TryGetJumpLandZ(int x, int y, out int z)
        {
            for (var obj = FirstObject(x, y); obj != null; obj = obj.TNext)
            {
                if (obj is Land land && !land.TileData.IsImpassable && !land.TileData.IsWet)
                {
                    z = land.AverageZ;
                    return true;
                }
            }
            z = 0;
            return false;
        }

        // Bodies meet each other in StepWorld, so they are no obstacle in the terrain.
        private static bool IsBody(Item item) => item.InMotion || item.CanBeKnocked;

        public int GetStatics(int x, int y, SphereStatic[] buffer)
        {
            if (!_bodies)
            {
                return ReadStatics(x, y, buffer);
            }

            var count = GetProjectileStatics(x, y, buffer);

            for (var i = 0; i < count; i++)
            {
                buffer[i].Surface |= buffer[i].Roof;
            }

            return count;
        }

        private int ReadStatics(int x, int y, SphereStatic[] buffer)
        {
            var count = 0;

            for (var obj = FirstObject(x, y); obj != null && count < buffer.Length; obj = obj.TNext)
            {
                if (obj is not Static s)
                {
                    continue;
                }

                ref var data = ref s.ItemData;

                buffer[count++] = new SphereStatic
                {
                    Graphic = s.Graphic,
                    Roof = data.IsRoof,
                    Z = s.Z,
                    Height = data.Height,
                    Impassable = data.IsImpassable,
                    Surface = data.IsSurface,
                    Bridge = data.IsBridge,
                    Wet = data.IsWet,
                    Wall = data.IsWall
                };
            }

            return count;
        }

        public int GetProjectileStatics(int x, int y, SphereStatic[] buffer)
        {
            Movement.ClientFootprintSource.EnsureShapes();
            var count = ReadStatics(x, y, buffer);
            for (var obj = FirstObject(x, y); obj != null && count < buffer.Length; obj = obj.TNext)
            {
                if (obj is not Item && obj is not Multi
                    || _bodies && obj is Item body && IsBody(body))
                {
                    continue;
                }
                ref var data = ref Client.Game.UO.FileManager.TileData.StaticData[obj.Graphic];
                buffer[count++] = new SphereStatic { Graphic = obj.Graphic, Z = obj.Z, Height = data.Height,
                    SubX = obj is Item it ? (sbyte)it.SubX : (sbyte)0,
                    SubY = obj is Item it2 ? (sbyte)it2.SubY : (sbyte)0,
                    Impassable = data.IsImpassable, Surface = data.IsSurface, Bridge = data.IsBridge,
                    Roof = data.IsRoof, Wall = data.IsWall, Wet = data.IsWet };
            }
            return count;
        }
    }
}
