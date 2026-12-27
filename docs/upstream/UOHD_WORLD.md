# UOHD visual pack sources

The workspace ClassicUO checkout at 8240469817d4cd84e643ddfb52e4704ee4b1aec8
supplied the BSD-2-Clause sources under
`src/ClassicUO.Client/Game/WorldModels/`. The [ClassicUO licence](LICENSE-ClassicUO-BSD-2)
applies. The UOHD world pass in `godot/GUO/src/Render/Uohd/` uses the following files.

- `WorldModelPack.cs` uses a local namespace and internal visibility. It skips
  reserved vertex bytes by seeking in the validated stream.
- `PropCategories.cs` retains the category and digest validation.
- `WorldModel.cs`, `WorldModelDebugCamera.cs` and `WorldModelTerrainSurface.cs`
  supply the conventions for rotation, scale, camera projection and terrain.

The shared pack validators in Game/WorldModels/Shared remain managed by
UltimateProtocol. The client copies of `Game/GameObjects/HangingArt.cs` and
`Game/WorldModels/ArtPlacement.cs` come from `UltimateProtocol/shared/worldmodels/art`.
They share ClassicUO's hanging art classifier and the floor and tabletop
rules from `WorldModelPerspectiveGeometry.cs`. The face and support tests in
`WorldView.Geometry.cs` follow `WorldModelDebugCamera.cs`.
No game data or baked pack is included.

The player controls use the same ClassicUO revision. The sources under
`src/ClassicUO.Client/Game/UI/Gumps/` are `CameraPadGump.cs`, `CameraDial.cs`,
the key drawing and art loader from `WorldCameraGump.cs`, `EmoteGump.cs`,
`ShipHelmGump.cs` and `TopBarGump.cs`. The standard helm interception is
adapted from `Network/PacketHandlers.cs`. The Godot project embeds the two
camera PNGs and two ship PNGs from the sibling client's Resources directory
when present. Without them, the controls use native gump art.

The same revision supplies the glTF loader, CPU mesh and animation routines,
outfit validation, equipment motion, body paint, mount seats, jump clips and
coverage contracts in `src/ClassicUO.Client/Game/Skeletal3D/`. The port under
`Render/Uohd/Skeletal/` uses SharpGLTF.Core 1.0.7, Godot image decoding and
Godot world geometry. `EquipmentCoverage.cs` adapts the idle skin and mask
calculations from `PoseBuilder.cs`. The draw integration follows
`SkeletalImpostorRenderer.cs`, the horse mapping in `Game/Data/Mounts.cs`
and the timing in `Game/GameObjects/Mobile.Dance.cs` and `Mobile.Jump.cs`.
Jump packets, motion sampling and clip IDs use UltimateProtocol's
`shared/physics/CharacterJump.cs` and its physics dependencies through
the workspace shared-source sync.
The port reads installed GLBs and sidecars at runtime. No models are bundled.

The same checkout supplies the seat and fabric solvers in `Game/Skeletal3D`,
including ChairPose, LimbPose, the seated and mounted cloth routines,
FlowingGarmentFit, ClothLayerFit, CloakBillow and CloakMotion. Pilot contacts
follow PoseBuilder and ShipLayout. Travel timing follows Mobile.Dance and
PlayerMobile. Terrain sampling follows WorldModelSlopeAtlas and the debug
camera's LandAtlas. Source clearance and the glass and flame colour key
come from WorldLighting3D and the renderer's IsometricWorld.fx.

Mobile projection and lighting follow ImpostorView, CpuSkinnedMesh,
WorldModelMobileSprites and MobileMesh.fx. The fold normals use the
closed-shell test and 60-degree cloak crease from PoseBuilder. GarmentCoverage,
GarmentOverlap, PosedInsetSurface, TrouserCuffs and MountedFootwearFit
come from the sibling client's Skeletal3D directory. WorldModelRenderer
and IsometricWorld.fx supply the atlas selection, hue and cutout rules.

WorldView.MobilePixels adapts the sample kernels from PoseBuilder, the
canvas sizes from ImpostorCanvas and the layer depth and coverage passes
from MobileMeshRenderer and MobileMesh.fx. The Godot port resolves samples
in managed code and applies the coverage curve in world.gdshader.
WorldModels.SeatTop follows FurnitureSittingBounds.BroadTop.

## Sitting and lying down

ClassicUO revision `97f3978c3ff5998ca963efa7edc73714f781d9cd` supplied
the BSD-2-Clause bed and chair behavior. The adaptations use
`Mobile.BedPose.cs`, `Mobile.SeatSnap.cs`, `FurnitureSittingBounds.cs`,
`WorldModelBedPlacement.cs` and `WorldModelFurnitureJoins.cs` for placement.
The skeletal renderer uses the same revision's `RestPoseMath.cs`,
`LyingDownPoses.cs`, `ChairPose.cs`, `ChairClothDrape.cs`, `SeatedLegFit.cs`
and the leg coverage test from `RidingSkirt.cs`.
`Game/BedPose/BedDefinition.cs` and `Game/BedPose/BedWire.cs` are verbatim
copies from `UltimateProtocol/shared/bedpose/`. The pose data comes from
the installed model pack.

## Flight and extended 3D views

The flight port follows the workspace ClassicUO client at
`8dee7c2d18df710f2c60cc11b2d2ff3d7167b076` plus its local December 26
flight and rendering changes. The [ClassicUO licence](LICENSE-ClassicUO-BSD-2)
covers the ported C# and shader sources. The flight controls, pilot panel,
attitude indicator and chase camera come from Game/Scenes, Game/UI/Gumps
and Game/WorldModels. The creature motion, ground contacts, wing geometry,
gift and coal meshes, and body simulation follow Game/Skeletal3D, Game/Geometry
and Game/Physics. The Godot sky implements the cloud layers in PerspectiveSky.fx.
`godot/art/uohd` contains the matching UOHD pilot control chart and cloud
height field from Resources/Ships and ClassicUO.Renderer/textures.
Both are project artwork. Players supply their own UO installation and model packs.

Keep FlightWire.cs and BodyWire.cs identical to UltimateProtocol/shared/physics
and FixtureWire.cs identical to UltimateProtocol/shared/movement. The client
accepts flight snapshots only after the server enables the flight policy.

### Flight scenery streaming

The terrain block cache, coarse terrain fans and offscreen mesh retention
follow the workspace ClassicUO changes on top of `7258aef17` in
`Game/Map/TerrainBlockCache.cs`, `Game/Scenes/GameScene.cs` and
`Game/WorldModels/WorldModelDebugCamera.{Batches,TerrainPreview}.cs`.
GUO checks the map loader's data revision for live updates and the source
file and block offset when the editor applies or removes an overlay.
Preview colours come from the installed radar palette. Preview meshes are
visual only. The real terrain and detailed scenery use separate frame budgets.

The offline `flight-turn` case checks cache hits, slot reuse, invalidation,
preview coverage and mesh reuse after turning away and back. Allow at least
16 world frames. For timing, run `flight-chase` and `flight-door` with
`GUO_UOHD_PERF=80` and no fixed frame rate. The probe skips 60 warmup frames.
