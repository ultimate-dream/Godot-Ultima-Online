// SPDX-License-Identifier: BSD-2-Clause
using System;
using Godot;
using GUO.Assets;
using GUO.Configuration;
using GUO.Game;
using GUO.Game.Data;
using GUO.Game.GameObjects;
using Uohd.World;
using Uohd.Enclosures;
using System.Collections.Generic;

namespace GUO.Renderer.Uohd;

internal sealed partial class WorldView
{
    // Match WorldLighting3D.AddLight. Keep Godot's depth-tested shadow maps,
    // but use the actual light.mul footprint, flame height and colour ramp.
    private const int MaxLights = 24;
    private readonly record struct Source(Vector3 Point, float Flame, float Reach, bool Carried,
        float Energy, int Ramp, Vector4 Atlas, int WindowAxis);
    private readonly Image _lightImage = Image.CreateEmpty(4, MaxLights + 3, false, Image.Format.Rgbaf);
    private readonly ImageTexture _lightData = new();
    private Texture2D _lightAtlas;
    private float _outside;
    private Vector3 _outdoorColor;
    private readonly DirectionalLight3D _sun = new()
    {
        Visible = false, LightSpecular = 0, ShadowEnabled = true,
        DirectionalShadowBlendSplits = true, ShadowBias = .035f, ShadowNormalBias = .35f,
        SkyMode = DirectionalLight3D.SkyModeEnum.LightOnly
    };

    private CelestialCycle.Frame? UpdateDaylight(World world, Profile profile)
    {
        CelestialCycle.Frame? cycle = null;
        Vector3 ambient = Vector3.One * Math.Clamp(world.Light.IsometricLevel, 0, 1);
        _outside = ambient.X;
        _outdoorColor = ambient;
        bool direct = false;
        bool fixture = false;
#if DEBUG
        fixture = Host.UohdShot.CheckClock || Host.UohdShot.CelestialMinutes.HasValue;
#endif
        if (_shaded && profile.UseCelestialCycle && CelestialCycle.UseSky(world.Light.RealOverall,
            profile.UseCustomLightLevel && profile.LightLevelType == 0, fixture))
        {
            // The local sky moves with longitude, but both Britannian moons
            // keep the same phase everywhere. Advance in whole game minutes.
            var utc = DateTime.UtcNow;
            var clock = world.CelestialClock;
            double local = Math.Floor(clock.LocalMinutes(utc, world.MapIndex, world.Player.X));
            double orbital = Math.Floor(clock.LocalMinutes(utc, 0, 0));
#if DEBUG
            if (Host.UohdShot.CelestialMinutes is { } fixedTime) local = orbital = fixedTime;
#endif
            var frame = CelestialCycle.Evaluate(local, world.MapIndex, orbital);
            cycle = frame;
            ambient = new Vector3(frame.Ambient.X, frame.Ambient.Y, frame.Ambient.Z);
            if (profile.UseDarkNights) ambient -= Vector3.One * .04f;
            if (!fixture)
            {
                float minimum = profile.UseCustomLightLevel ? (32 - profile.LightLevel) / 32f : world.Light.Personal / 32f;
                ambient = ambient.Max(Vector3.One * minimum);
            }
            var color = frame.DirectColor;
            _outdoorColor = ambient + new Vector3(color.X, color.Y, color.Z);
            _outside = Math.Max(_outdoorColor.X, Math.Max(_outdoorColor.Y, _outdoorColor.Z));
            if (color.LengthSquared() > .000001f)
            {
                // Map axes are east, south, up. Stretch the ray for Godot's
                // shadow map only. Lambert lighting uses the physical normal.
                var d = frame.Direction;
                var toSun = new Vector3(d.X, d.Z, d.Y);
                _sun.Basis = Basis.LookingAt(-(_stretch * toSun).Normalized(), Vector3.Up);
                _sun.DirectionalShadowMaxDistance = _camera.Position.Length() + 65;
                _lightImage.SetPixel(0, MaxLights + 2, new Color(toSun.X, toSun.Y, toSun.Z));
                _lightImage.SetPixel(1, MaxLights + 2, new Color(color.X, color.Y, color.Z));
                direct = true;
            }
        }
        if (_sun.Visible != direct) _sun.Visible = direct;
        if (ambient != _daylight)
        {
            _daylight = ambient;
            foreach (var material in _materials.Values) material.SetShaderParameter(DaylightParameter, ambient);
        }
        return cycle;
    }

    private static bool Forge(ushort id) => id is 0x0fb1 or 0x426d
        or >= 0x1996 and <= 0x199d or >= 0x19a2 and <= 0x19a9;

    private void AddFixture(GameObject obj, ushort id, in StaticTiles tile)
    {
        Vector3 at = Position(obj);
        float flame = Math.Clamp((int)tile.Height, 4, 20), energy = 1;
        int shape = obj is Item item ? item.LightID : tile.Layer;
        if (Forge(id))
        {
            shape = id == 0x0fb1 ? 2 : 29;
            if (id == 0x0fb1)
            {
                at += new Vector3(1.25f / 22, 0, 1.25f / 22);
                flame = 5.75f;
            }
            else if (id == 0x426d)
            {
                at -= new Vector3(.5f, 0, .5f);
                flame = 16;
            }
            else
            {
                energy = .47f;
                flame = 11.5f;
            }
        }
        else if (id is >= 0x3e02 and <= 0x3e0b or >= 0x3914 and <= 0x3929 or 0x0b1d)
            shape = 2;
        else if (shape == 0 && obj is Item { OnGround: true, IsMulti: false })
        {
            int fallback = tile.IsWearable ? tile.LightIndex : tile.Layer;
            if (fallback is 1 or 2 or 29) shape = fallback;
            if (id == 0x0b26 && shape == 29) energy = .15f;
        }

        if (Shapes.GetStructure(id) is { Class: "light", Facing: "east" or "south" } mount)
        {
            at += (mount.Facing == "east" ? Vector3.Right : Vector3.Back) * (3f / Shapes.Cells - .5f);
            flame = 4;
        }
        else flame = Math.Min(flame, CeilingClearance(obj));
        AddSource(at, flame, id, shape, energy, false);
    }

    private readonly Dictionary<RoomRecord, bool> _litRooms = new();
    private readonly Dictionary<(int X, int Y, int Z), (RoomRecord Room, int Outward)> _openings = new();
    private long _roomRefresh;
    private int _roomMap = -1;
    private int _roomVersion = -1;

    // Only exterior openings exchange light. Sample opposite sides at the
    // pane height so a lamp upstairs cannot illuminate a ground-floor window.
    private void WindowLight(World world, GameObject obj, int height)
    {
#if DEBUG
        if (!Host.UohdShot.WindowLights) return;
#endif
        if (!world.Enclosures.TopologyAvailable) return;
        var center = Position(obj);
        float distance = new Vector2(center.X - _target.X, center.Z - _target.Z).Length();
        if (distance >= 20) return;
        float fade = 1 - Mathf.SmoothStep(14, 20, distance);
        int z = obj.Z + Math.Clamp(height, 4, 20) / 2;
        long now = System.Environment.TickCount64;
        if (_roomMap != world.MapIndex || _roomVersion != world.Enclosures.TopologyVersion)
        {
            _openings.Clear();
            _roomMap = world.MapIndex;
            _roomVersion = world.Enclosures.TopologyVersion;
            _roomRefresh = 0;
        }
        if (now >= _roomRefresh)
        {
            _litRooms.Clear();
            _roomRefresh = now + 500;
        }
        var key = ((int)obj.X, (int)obj.Y, z);
        if (!_openings.TryGetValue(key, out var opening))
        {
            if (_openings.Count >= 1024) _openings.Clear();
            _openings[key] = opening = FindOpening(world, obj, z);
        }
        if (opening.Room == null) return;
        int axis = opening.Outward;
        var inside = center - (Math.Abs(axis) == 1 ? Vector3.Right : Vector3.Back) * (.9f * Math.Sign(axis));
        float day = .55f * CelestialCycle.WindowDaylight(_outside) * fade;
        if (day > .005f) AddSource(inside, z - obj.Z, 0, 1, day, false, 3);
        float spill = CelestialCycle.WindowSpill(_outside, true) * fade;
        if (spill > .005f && RoomHasLamp(world, opening.Room))
            // Walls sit at the positive edge of their map tile. Keep the
            // emitter about half a tile behind either face of the pane.
            AddSource(axis > 0 ? center : inside, Math.Clamp(height, 4, 20) * .8f, 0, 1, spill, false, axis);
    }

    private static (RoomRecord Room, int Outward) FindOpening(World world, GameObject obj, int z)
    {
        var store = world.Enclosures.Store;
        RoomRecord Room(int dx, int dy)
        {
            int x = obj.X + dx, y = obj.Y + dy;
            foreach (var table in store.AuthoritativeAt(world.MapIndex, x, y))
            foreach (var room in table.Rooms)
            {
                if (room.Boundary || room.Type is not (VolumeType.EnclosedRoom or VolumeType.AtriumOrMezzanine)) continue;
                foreach (var box in room.Boxes)
                    if (box.Contains(x * 22 + 11, y * 22 + 11, z)) return room;
            }
            return null;
        }
        for (int axis = 1; axis <= 2; axis++)
        {
            int dx = axis == 1 ? 1 : 0, dy = 1 - dx;
            var a = Room(-dx, -dy);
            var b = Room(dx, dy);
            if ((a == null) == (b == null)) continue;
            return (a ?? b, a == null ? -axis : axis);
        }
        return default;
    }

    private bool RoomHasLamp(World world, RoomRecord room)
    {
        if (_litRooms.TryGetValue(room, out bool lit)) return lit;
        var data = Client.Game.UO.FileManager.TileData.StaticData;
        foreach (var box in room.Boxes)
        for (int x = box.X0 / 22; x <= (box.X1 - 1) / 22; x++)
        for (int y = box.Y0 / 22; y <= (box.Y1 - 1) / 22; y++)
        for (var o = world.Map.GetTile(x, y, false); o != null; o = o.TNext)
        {
            if (o.IsDestroyed || o is not (Static or Multi or Item { OnGround: true, IsMulti: false })
                || o.Z < box.Floor - 1 || o.Z >= box.Cap || o.Graphic >= data.Length) continue;
            if (data[o.Graphic].IsLight && !data[o.Graphic].IsWindow || Forge(o.Graphic))
                return _litRooms[room] = true;
        }
        return _litRooms[room] = false;
    }

    private void AddSource(Vector3 at, float flame, ushort id, int shape, float energy, bool carried, int windowAxis = 0)
    {
        int ramp = 0;
        if (windowAxis == 0 && ProfileManager.CurrentProfile.UseColoredLights)
        {
            if (shape > 200)
            {
                ramp = shape - 200;
                shape = 1;
            }
            if (Forge(id) && id != 0x0fb1) ramp = id == 0x426d ? 2 : 30;
            else if (LightColors.GetHue(id, out ushort color, out bool hue)) ramp = hue ? -color : color;
        }
        if ((uint)shape >= LightsLoader.MAX_LIGHTS_DATA_INDEX_COUNT) return;
        ref readonly var sprite = ref Client.Game.UO.Lights.GetLight((uint)shape);
        if (sprite.Texture == null) return;
        if (_lightAtlas == null)
        {
            _lightAtlas = sprite.Texture;
            foreach (var material in _materials.Values) material.SetShaderParameter("light_atlas", _lightAtlas);
        }
        var uv = sprite.UV;
        float reach = uv.Width * .5f / Pixels;
        var rect = new Vector4(uv.X + uv.Width * .5f, uv.Y + uv.Height * .5f, uv.Width * .5f, uv.Height * .5f);
        _sources.Add(new(at + Vector3.Up * (flame * Height), flame * Height, reach, carried, energy, ramp, rect, windowAxis));
    }

    // Cover the full cylinder from the fixture's base to its flame, including
    // the projection stretch. The shader removes Godot's radial fade.
    private float LightRange(Source source) => (source.Reach + source.Flame) * _stretch.Y.Y * 1.1f;

    // Test the entire light pool, not just the flame. An offscreen lamp
    // can still cast a visible shadow through a window. Allow two more
    // tiles for camera movement before a pool comes into view.
    private void CullPerspectiveLights()
    {
        var view = _camera.Basis.Transposed();
        var eye = _target + _camera.Position; // perspective has no projection stretch
        float tanY = MathF.Tan(Mathf.DegToRad(_camera.Fov * .5f));
        float tanX = tanY * _viewport.Size.Aspect();
        int kept = 0;
        for (int i = 0; i < _sources.Count; i++)
        {
            var s = _sources[i];
            var p = view * (s.Point - eye);
            float radius = s.Reach + Math.Abs(s.Flame) + 2;
            float depth = radius - p.Z;
            if (depth <= 0 || Math.Abs(p.X) > depth * tanX + radius ||
                Math.Abs(p.Y) > depth * tanY + radius) continue;
            _sources[kept++] = s;
        }
        _sources.RemoveRange(kept, _sources.Count - kept);
    }

    private void UploadLights(int count)
    {
        // A single shared table avoids updating every material every frame.
        // Rows 0 and MaxLights+1 convert between rendered and physical
        // units. The final row holds the directional light independently.
        var inverse = _stretch.Inverse();
        for (int axis = 0; axis < 3; axis++)
        {
            var v = inverse[axis];
            _lightImage.SetPixel(axis, 0, new Color(v.X, v.Y, v.Z));
            v = _stretch[axis];
            _lightImage.SetPixel(axis, MaxLights + 1, new Color(v.X, v.Y, v.Z));
        }
        for (int i = 0; i < count; i++)
        {
            var s = _sources[i];
            var p = s.Point - _target;
            var uv = s.Atlas;
            _lightImage.SetPixel(0, i + 1, new Color(p.X, p.Y, p.Z, s.Flame));
            _lightImage.SetPixel(1, i + 1, new Color(uv.X, uv.Y, uv.Z, uv.W));
            _lightImage.SetPixel(3, i + 1, new Color(s.WindowAxis, _outdoorColor.X, _outdoorColor.Y, _outdoorColor.Z));
            _lightImage.SetPixel(2, i + 1, new Color(s.Reach, s.Energy, s.Ramp, LightRange(s)));
        }
        _lightData.Update(_lightImage);
    }
}
