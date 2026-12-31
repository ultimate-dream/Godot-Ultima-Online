// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using Godot;
using GUO.Configuration;
using GUO.Game;
using GUO.Game.GameObjects;
using GUO.Game.Map;
using GUO.Input;
using Point = GUO.Compat.Point;

namespace GUO.Renderer.Uohd;

internal enum WorldProjection { Original, Classic, Dimetric, Perspective }

internal sealed partial class WorldView : IDisposable
{
    internal const float Pixels = 31.1127f, Height = 4f / Pixels;
    internal static readonly bool Available = System.Environment.GetEnvironmentVariable("GUO_UOHD_WORLD") == "1" ||
        OperatingSystem.IsBrowser() && Array.IndexOf(OS.GetCmdlineUserArgs(), "--uohd-world") >= 0;
    internal const string WorldModelsLabel = "3D world models (experimental)";
    internal const string PropsLabel = "3D Props models (experimental)";
    internal const string MobilesLabel = "Draw characters from 3D models (when installed in models3d)";
    internal const string LightingLabel = "3D lighting and shadows";
    internal const string FollowLabel = "Lock view to heading";
    internal static readonly string[] Views = { "Original", "Classic", "2:1 isometric", "Perspective" };
    internal static WorldProjection Mode(Profile p) => Available && p.UohdView is >= 1 and <= 3
        ? (WorldProjection)p.UohdView : WorldProjection.Original;

    private readonly SubViewport _viewport = new()
    {
        OwnWorld3D = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Always,
        // A near pair can use 512px per hemisphere. The remaining
        // quadrants hold 48 maps at 256px, enough for 24 omni lights.
        PositionalShadowAtlasSize = 2048,
        PositionalShadowAtlasQuad0 = Viewport.PositionalShadowAtlasQuadrantSubdiv.Subdiv4,
        PositionalShadowAtlasQuad1 = Viewport.PositionalShadowAtlasQuadrantSubdiv.Subdiv16,
        PositionalShadowAtlasQuad2 = Viewport.PositionalShadowAtlasQuadrantSubdiv.Subdiv16,
        PositionalShadowAtlasQuad3 = Viewport.PositionalShadowAtlasQuadrantSubdiv.Subdiv16,
        CanvasItemDefaultTextureFilter = Viewport.DefaultCanvasItemTextureFilter.Nearest
    };
    private readonly Node3D _root = new();
    private readonly Camera3D _camera = new() { Fov = 30, Near = .1f, Far = 1024 };
    private Vector3 _daylight = Vector3.One;
    private readonly Godot.Environment _sky = new()
    {
        BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = new Color(.11f, .14f, .18f),
        AmbientLightSource = Godot.Environment.AmbientSource.Disabled
    };
    private readonly List<OmniLight3D> _lights = new();
    private readonly List<Source> _sources = new();
    private readonly Comparison<Source> _compareLights;
    private static readonly StringName DaylightParameter = new("daylight");
    private readonly HashSet<Texture2D> _live = new();
    private readonly List<Texture2D> _unused = new();
    private readonly Dictionary<Texture2D, ShaderMaterial> _materials = new();
    private Shader _flowShader;
    private readonly Shader _shader = GD.Load<Shader>("res://src/Render/Uohd/world.gdshader");
    private readonly Dictionary<Chunk, Batch> _chunks = new();
    private readonly List<Chunk> _retired = new();
    private readonly List<Mobile> _mobiles = new();
    private WorldModels _models;
    private Basis _stretch;
    private Vector3 _right, _back, _target;
    private float _yaw = 45, _pitch = 35;
    internal float Yaw { get => _yaw; set => _yaw = Mathf.PosMod(value, 360); }
    internal int FacingOffset => (int)MathF.Round((_yaw - 45) / 45);
    internal float Pitch { get => _pitch; set => _pitch = Math.Clamp(value, 0, 80); }
    private int _frame;
    private bool _shaded;
    private bool _lowPages;
    private bool _magnifyMobiles;
    private float _mobileCloseup;
    private float _gridWeight;
    private WorldProjection _mode;

    internal WorldView(Node host)
    {
        _compareLights = CompareLights;
        _lightData.SetImage(_lightImage);
        host.AddChild(_viewport);
        _viewport.AddChild(_root);
        _viewport.AddChild(_camera);
        _viewport.AddChild(_sun);
        _camera.Environment = _sky;
        _camera.Current = true;
    }

    internal void Orbit(bool up, bool tilt)
    {
        if (tilt && _mode == WorldProjection.Perspective)
            Pitch += up ? 5 : -5;
        else Yaw += up ? 15 : -15;
    }

    private Vector3 Position(GameObject o)
    {
        if (_deck.TryGetValue(o, out var deck)) return deck.Center;
        float x = o.Offset.X + o.BoatPresentationPixels.X;
        float y = o.Offset.Y + o.BoatPresentationPixels.Y;
        return new(o.X + .5f + (x + y) / 44, (o.Z + o.Offset.Z / 4) * Height, o.Y + .5f + (y - x) / 44);
    }

    private readonly ChaseCamera _chase = new();
    private float _chaseZoom;
    private Point _lookStart;
    private bool _looking;
    internal bool Chasing => _chase.Active;

    internal bool LookAround()
    {
        if (!Chasing || Client.Game.UO.GameCursor.ItemHold.Enabled) return false;
        _lookStart = Mouse.Position;
        return _looking = true;
    }

    internal void ChaseZoom(bool up) => _chaseZoom *= up ? 1.1f : 1 / 1.1f;

    private void FollowSubject(Mobile player, Camera camera, Vector2I size)
    {
#if DEBUG
        if (Host.UohdShot.FixedCamera) return;
#endif
        var ships = player.World.Ships;
        ChaseCamera.Subject subject = default;
        if (player.Flight.Active)
        {
            var flight = player.Flight;
            bool large = player.Graphic is 12 or 49 or 59 or 60 or 61 or 62 or 104;
            subject = new(ChaseMode.Flight, player.FlightHeading, _target + Vector3.Up * (large ? 2.6f : 2.15f),
                flight.Speed, flight.Pitch, flight.Roll, large);
        }
        else if (ships.Piloting || player.IsDrivingBoat)
        {
            var ship = ships.Find(player);
            float heading = ship?.PoseHeading / 10f ?? player.FineFacing * 22.5f;
            var centre = ship != null && player.World.Items.Get(ship.State.Boat) is { } root
                ? new Vector3(ship.PoseX, root.Z * Height, ship.PoseY) : _target;
            var (sin, cos) = MathF.SinCos(Mathf.DegToRad(heading));
            bool moving = ship == null || Math.Abs(ship.ToX - ship.FromX) + Math.Abs(ship.ToY - ship.FromY) > .001f;
            subject = new(ChaseMode.Helm, heading, centre + new Vector3(sin, 4.4f, -cos), moving ? 1 : 0);
        }
        if (!Chasing && subject.Mode == ChaseMode.None) return;

        _looking &= Mouse.MButtonPressed;
        if (_looking)
        {
            var delta = Mouse.Position - _lookStart;
            Yaw -= delta.X * .3f;
            _pitch = Math.Clamp(_pitch + delta.Y * .3f, -65, 85);
            _lookStart = Mouse.Position;
        }
        bool perspective = _mode == WorldProjection.Perspective;
        float pitch = perspective ? (Chasing ? _chase.Saved.Pitch : _pitch) : _mode == WorldProjection.Classic ? 45 : 26.565f;
        float zoom = perspective ? 1.25f / camera.Zoom : 24.853f * Pixels / (size.Y * camera.Zoom);
        var view = new ChaseCamera.View(_yaw, _pitch, Chasing ? _chaseZoom : zoom, _camera.Fov, perspective, false, null);
        var orbit = _chase.Step(view, subject, _target, pitch, zoom, Time.Delta, _looking);
        (_yaw, _pitch, _chaseZoom, _camera.Fov) = (orbit.Yaw, orbit.Pitch, orbit.Zoom, orbit.Fov);
        if (!Chasing) return;
        _target = _chase.Focus;
        _mode = WorldProjection.Perspective;
    }

    private void Follow(Mobile player, Camera camera, Vector2I size)
    {
        _viewport.Size = size;
        _target = _helmTarget ?? Position(player);
        if (player.IsJumping) _target.Y += (player.CameraVerticalOffset - player.Offset.Z) / Pixels;
        FollowSubject(player, camera, size);
        float yaw = Mathf.DegToRad(_yaw);
        _right = new Vector3(MathF.Sin(yaw), 0, -MathF.Cos(yaw));
        _back = new Vector3(MathF.Cos(yaw), 0, MathF.Sin(yaw));
        bool perspective = _mode == WorldProjection.Perspective;
        _magnifyMobiles = camera.Zoom <= 1f / 1.5f;
        float closeup = Mathf.SmoothStep(1, 2, 1f / camera.Zoom);
        if (closeup != _mobileCloseup)
        {
            _mobileCloseup = closeup;
            foreach (var material in _materials.Values) material.SetShaderParameter("mobile_closeup", closeup);
        }
        _lowPages = perspective ? 1.25f / camera.Zoom <= .6f : camera.Zoom <= 1.5f;
        // Keep crisp texels on aligned diamonds. Ease into mip filtering as
        // the camera leaves the grid instead of flipping the whole atlas.
        float grid = perspective || camera.Zoom > 1.05f ? 0 :
            1 - Mathf.SmoothStep(0, 4, MathF.Abs(_yaw % 90 - 45));
        if (grid != _gridWeight)
        {
            _gridWeight = grid;
            foreach (var material in _materials.Values) material.SetShaderParameter("grid_weight", grid);
        }
        float pitch = perspective ? Mathf.DegToRad(_pitch) : MathF.Atan(_mode == WorldProjection.Classic ? 1 : .5f);
        float cos = MathF.Cos(pitch);
        // The parallel UO projections retain 4 pixels/Z and 22 or 11 pixels
        // per receding tile. Stretch only the camera's depth and vertical axes.
        Basis axes = new(_right, Vector3.Up, _back);
        _stretch = perspective ? Basis.Identity : axes * Basis.FromScale(new(1, 1 / cos, 1 / cos)) * axes.Transposed();
        _root.Transform = new Transform3D(_stretch, -(_stretch * _target));
        float distance = 100;
        if (perspective)
        {
            _camera.Projection = Camera3D.ProjectionType.Perspective;
            float zoom = Chasing ? _chaseZoom : 1.25f / camera.Zoom;
#if DEBUG
            zoom = Host.UohdShot.CameraZoom ?? zoom;
#endif
            distance = 24.853f / (2 * Math.Max(.1f, zoom) * MathF.Tan(Mathf.DegToRad(_camera.Fov / 2)));
        }
        else
        {
            _camera.Projection = Camera3D.ProjectionType.Orthogonal;
            _camera.Size = size.Y * camera.Zoom / Pixels;
        }
        _camera.Position = (_back * cos + Vector3.Up * MathF.Sin(pitch)) * distance;
        _camera.LookAt(Vector3.Zero);
        if (Chasing) _camera.RotateObjectLocal(Vector3.Back, -Mathf.DegToRad(_chase.Roll));
        // In classic projection every diamond edge passes through a row
        // of pixel centres. Keep that tie off the sample grid on both
        // sides of the aligned yaw, without crossing a texel centre.
        if (_mode == WorldProjection.Classic) _camera.Position += _right * (.125f / Pixels);
    }

    internal bool PointsBelowHorizon(Camera camera) => _mode == WorldProjection.Perspective &&
        _camera.ProjectRayNormal(new Vector2(Mouse.Position.X - camera.Bounds.X, Mouse.Position.Y - camera.Bounds.Y)).Y < 0;

    private (Vector3 Origin, Vector3 Direction) Ray(Vector2 pixel)
    {
        Basis inverse = _stretch.Inverse();
        return (_target + inverse * _camera.ProjectRayOrigin(pixel),
            (inverse * _camera.ProjectRayNormal(pixel)).Normalized());
    }

    internal Point MovementVector(int dx, int dy)
    {
        // Work relative to the target to avoid losing small angles at large map coordinates.
        // Multiplying through by -ray.Y also keeps the heading stable near the horizon.
        var pixel = (Vector2)_viewport.Size / 2 + new Vector2(dx, dy);
        Basis inverse = _stretch.Inverse();
        Vector3 origin = inverse * _camera.ProjectRayOrigin(pixel);
        Vector3 ray = inverse * _camera.ProjectRayNormal(pixel);
        Vector3 delta = ray * origin.Y - origin * ray.Y;
        return new Point((int)((delta.X - delta.Z) * 100), (int)((delta.X + delta.Z) * 100));
    }

    private void ProjectAnchor(GameObject obj, Camera camera)
    {
        var pixel = _camera.UnprojectPosition(_stretch * (Position(obj) - _target));
        var pos = camera.ScreenToWorld(new Point((int)pixel.X, (int)pixel.Y));
        obj.RealScreenPosition = new Point(pos.X - 22 - (int)obj.Offset.X, pos.Y - 22 - (int)(obj.Offset.Y - obj.Offset.Z));
        obj.UpdateTextCoordsV();
    }

    private ShaderMaterial Material(Texture2D texture, bool translucent = false)
    {
        if (_materials.TryGetValue(texture, out var material)) return material;
        // Writing ALPHA moves a Godot material to the transparent queue even
        // if it is always 1. Keep opaque terrain and actors on the original pass.
        if (translucent)
            _flowShader ??= new Shader { Code = "#define UOHD_FLOW_ALPHA\n" + _shader.Code };
        material = new ShaderMaterial { Shader = translucent ? _flowShader : _shader };
        bool page = _models?.Mask(texture) != null;
        material.SetShaderParameter(page ? "page_art" : "art", texture);
        material.SetShaderParameter("grid_weight", _gridWeight);
        material.SetShaderParameter("mobile_closeup", _mobileCloseup);
        if (page)
        {
            material.SetShaderParameter("packed_page", true);
            if (_models.Coverage(texture) is { } mask) material.SetShaderParameter("page_coverage", mask);
        }
        material.SetShaderParameter("hues", Client.Game.WorldHueTexture);
        material.SetShaderParameter("light_ramps", Client.Game.WorldLightTexture);
        material.SetShaderParameter("light_data", _lightData);
        if (_lightAtlas != null) material.SetShaderParameter("light_atlas", _lightAtlas);
        material.SetShaderParameter("shaded", _shaded);
        material.SetShaderParameter(DaylightParameter, _daylight);
        _materials.Add(texture, material);
        return material;
    }

    // Height above a town must not collapse all the distance differences
    // between its lamps. Prioritize the ground footprint while flying.
    private float LightDistanceSquared(Source source)
    {
        var delta = source.Point - _target;
        if (source.Carried && delta.LengthSquared() < 6) return 0;
        if (_flightScenery) delta.Y = 0;
        return delta.LengthSquared();
    }

    private int CompareLights(Source a, Source b)
    {
        int result = LightDistanceSquared(a).CompareTo(LightDistanceSquared(b));
        return result != 0 ? result : a.Point.X != b.Point.X ? a.Point.X.CompareTo(b.Point.X) : a.Point.Z.CompareTo(b.Point.Z);
    }

    private void Illuminate()
    {
        if (_shaded && _mode == WorldProjection.Perspective && _sources.Count != 0)
            CullPerspectiveLights();
        _sources.Sort(_compareLights);
        // Bounce light is secondary. Reserve at least three quarters of
        // the atlas for lamps, and fade the last windows out before eviction.
        int windows = 0, kept = 0;
        float windowCutoff = float.PositiveInfinity;
        for (int i = 0; i < _sources.Count; i++)
        {
            var source = _sources[i];
            if (source.WindowAxis != 0 && ++windows > MaxLights / 4)
            {
                windowCutoff = Math.Min(windowCutoff, MathF.Sqrt(LightDistanceSquared(source)));
                continue;
            }
            _sources[kept++] = source;
        }
        _sources.RemoveRange(kept, _sources.Count - kept);
        int count = _shaded ? Math.Min(MaxLights, _sources.Count) : 0;
        // Fade before a source leaves the shadow budget. The torch in
        // hand stays at full strength even in a crowded room.
        if (count > 0 && (_sources.Count > count || float.IsFinite(windowCutoff)))
        {
            float globalLimit = _sources.Count > count ? MathF.Sqrt(LightDistanceSquared(_sources[count])) : float.PositiveInfinity;
            for (int i = 0; i < count; i++)
            {
                var s = _sources[i];
                if (s.Carried && LightDistanceSquared(s) == 0) continue;
                float cutoff = s.WindowAxis == 0 ? globalLimit : Math.Min(globalLimit, windowCutoff);
                if (!float.IsFinite(cutoff)) continue;
                float margin = cutoff - MathF.Sqrt(LightDistanceSquared(s));
                float weight = Mathf.SmoothStep(0, Math.Min(3, Math.Max(.1f, cutoff * .2f)), margin);
                _sources[i] = s with { Energy = s.Energy * weight };
            }
        }
        if (count > 0 || _sun.Visible) UploadLights(count);
        for (int i = 0; i < Math.Max(count, _lights.Count); i++)
        {
            if (i == _lights.Count)
            {
                var lamp = new OmniLight3D
                {
                    // In light(), LIGHT_COLOR / PI identifies this row of
                    // the source table. The UO atlas supplies the actual colour.
                    LightEnergy = i + 1, OmniAttenuation = 0, LightSpecular = 0,
                    ShadowEnabled = true, ShadowBias = .035f, ShadowNormalBias = .25f
                };
                _root.AddChild(lamp);
                _lights.Add(lamp);
            }
            // Ties at the budget boundary can fade a source all the way
            // out. Keep its row, but don't render an invisible shadow map.
            bool active = i < count && _sources[i].Energy > 0;
            if (_lights[i].Visible != active) _lights[i].Visible = active;
            if (!active) continue;
            var source = _sources[i];
            var light = _lights[i];
            light.Position = source.Point;
            light.OmniRange = LightRange(source);
            // A hand-held flame is inside the dressed body's shadow volume.
            // Retain world occlusion without the carrier eclipsing its own torch.
            light.ShadowCasterMask = source.Carried ? 1u : 3u;
        }
    }

    internal int Draw(World world, Camera camera, UltimaBatcher2D batcher, RenderTargets targets,
        WorldProjection mode, int maxZ, int maxGround, bool hideRoofs)
    {
#if DEBUG
        long start = Host.UohdShot.Measuring ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
#endif
        _frame++;
        _mode = mode;
        var profile = ProfileManager.CurrentProfile;
        if (_shaded != profile.UohdLighting)
        {
            _shaded = profile.UohdLighting;
            foreach (var mat in _materials.Values) mat.SetShaderParameter("shaded", _shaded);
        }
        if (profile.UohdWorldModels || profile.UohdProps) _models ??= new WorldModels();
        var output = targets.WorldRenderTarget;
        BeginModels();
        PrepareShips(world);
#if DEBUG
        if (_frame == 1)
        {
            if (Host.UohdShot.CameraYaw is { } yaw) Yaw = yaw;
            if (Host.UohdShot.CameraPitch is { } pitch) _pitch = Math.Clamp(pitch, -89, 89);
        }
        if (Host.UohdShot.Orbit != null) CaptureOrbit();
        if (Host.UohdShot.CheckStreaming && _frame is 12 or 16) Yaw += 180;
        if (Host.UohdShot.CheckClock) SetProbeTime(world, profile);
#endif
        Follow(world.Player, camera, new Vector2I(output.Width, output.Height));
        var cycle = UpdateDaylight(world, profile);
        _sources.Clear();
        _mobiles.Clear();
        int objects = Gather(world, profile, maxZ, maxGround, hideRoofs);
        UpdateSky(world, _mode == WorldProjection.Perspective ? cycle : null);
#if DEBUG
        if (Host.UohdShot.CheckStreaming) CheckStreaming(world.Map);
        if (_frame == 16 && Host.UohdShot.CheckSeams) CheckTileSeams();
        if (_frame == 16 && Host.UohdShot.RoofCheck == "vesper") CheckGableSurface();
#endif
        _terrain.Flush();
        var mouse = new Vector2(Mouse.Position.X - camera.Bounds.X, Mouse.Position.Y - camera.Bounds.Y);
#if DEBUG
        if (Host.UohdShot.Exercise)
            mouse = _camera.UnprojectPosition(_stretch * Vector3.Up * .95f);
#endif
        var (origin, ray) = Ray(mouse);
        GameObject hit = null;
        float nearest = float.PositiveInfinity;
        float rayScale = 1 / (_stretch * ray).Dot(-_camera.Basis.Z);
        foreach (var chunk in _drawn)
            foreach (var surface in chunk.Surfaces.Values)
                surface.Pick(origin, ray, ref nearest, ref hit, rayScale);
        foreach (var surface in _dynamic.Surfaces.Values) surface.Pick(origin, ray, ref nearest, ref hit, rayScale);
        DrawMobiles(camera, batcher, origin, ray, ref nearest, ref hit);
        if (_frame % 120 == 0) RetirePages();
        if (hit != null) ProjectAnchor(hit, camera);
        SelectedObject.Object = hit;
        Illuminate();
#if DEBUG
        if (_frame == 30 && Host.UohdShot.CheckWindow is { } expected)
        {
            int day = _sources.FindAll(s => s.WindowAxis == 3).Count;
            int night = _sources.FindAll(s => Math.Abs(s.WindowAxis) is 1 or 2).Count;
            GD.Print($"[UOHD] Window lights: {day} daylight, {night} spill.");
            if (expected != (night > 0 ? "spill" : day > 0 ? "day" : "none"))
                throw new InvalidOperationException($"Expected {expected} window lighting.");
        }
        if (Host.UohdShot.CheckClock) CheckTime(world, cycle);
        if (Host.UohdShot.CrewReplay is { } ship && _frame is 6 or 12 or 18 or 24 or 30) CheckCrew(world, ship);
        if (Host.UohdShot.Exercise) CheckView(world, camera, hit);
#endif
        if (_frame == 1) GD.Print($"[UOHD] {mode}, {output.Width}x{output.Height} bounds={camera.Bounds} zoom={camera.Zoom} day={world.Light.IsometricLevel}, {objects} objects, {_mobiles.Count} mobiles ({_modelCount} skeletal, {_gearCount} equipment), {_sources.Count} lights, {_materials.Count} materials");
        targets.LightOverride = null;
        targets.SpeedLightBlend = null;
        targets.SetLightsConfiguration(null, null);
        batcher.SetRenderTarget(targets.LightRenderTarget);
        batcher.Clear(Colors.Transparent);
        batcher.SetRenderTarget(output);
        batcher.Begin();
        batcher.Draw(_viewport.GetTexture(), new GUO.Compat.Rectangle(0, 0, output.Width, output.Height), Vector3.Back, 0);
        batcher.End();
        batcher.SetRenderTarget(null);
#if DEBUG
        if (start != 0)
        {
            Host.UohdShot.DrawTicks += System.Diagnostics.Stopwatch.GetTimestamp() - start;
            Host.UohdShot.Draws++;
        }
#endif
        return objects;
    }

    private void RetirePages()
    {
        _live.Clear();
        if (_previewTexture != null) _live.Add(_previewTexture);
        foreach (var key in _dynamic.Surfaces.Keys) _live.Add(key.Texture);
        foreach (var batch in _chunks.Values)
        {
            foreach (var key in batch.Surfaces.Keys) _live.Add(key.Texture);
            foreach (var key in batch.Blockers.Keys) _live.Add(key.Texture);
        }
        _unused.Clear();
        foreach (var pair in _actors)
            if (pair.Value.Count == 0) _unused.Add(pair.Key.Texture);
        foreach (var texture in _unused)
        {
            _actors.Remove((texture, false), out var surface);
            surface.Dispose();
        }
        foreach (var key in _actors.Keys) _live.Add(key.Texture);
        RetireModels();
        _unused.Clear();
        foreach (var texture in _materials.Keys)
            if (!_live.Contains(texture)) _unused.Add(texture);
        foreach (var texture in _unused)
        {
            _materials.Remove(texture, out var material);
            material.Dispose();
        }
        _models?.RetireUnused(_live);
    }

    public void Dispose()
    {
        _dynamic.Dispose();
        _preview?.Dispose();
        _previewTexture?.Dispose();
        _coalPage?.Dispose();
        _giftPage?.Dispose();
        foreach (var chunk in _chunks.Values) chunk.Dispose();
        foreach (var surface in _actors.Values) surface.Dispose();
        DisposeModels();
        if (GodotObject.IsInstanceValid(_viewport)) _viewport.QueueFree();
        foreach (var material in _materials.Values) material.Dispose();
        _flowShader?.Dispose();
        _models?.Dispose();
        _terrain.Dispose();
        _lightData.Dispose();
        _lightImage.Dispose();
        DisposeSky();
        _sky.Dispose();
    }
}
