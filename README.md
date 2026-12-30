# Lost Temple — Third-Person Realistic Survival Prototype

![Unity 6.4](https://img.shields.io/badge/Unity-6.4%20(6000.4.7f1)-000000?logo=unity&logoColor=white)
![HDRP](https://img.shields.io/badge/Render%20Pipeline-HDRP%2017.4.0-1f6feb)
![API](https://img.shields.io/badge/Graphics-DirectX%2012-107c10)
![Language](https://img.shields.io/badge/Language-C%23-512bd4)
![Input](https://img.shields.io/badge/Input-New%20Input%20System%20%2B%20DualSense-003087)
![Target](https://img.shields.io/badge/Target-1080p%2060%20FPS%20(RTX%205050%208GB)-76b900)

![Lost Temple — Stormy Night Lantern Gameplay](docs/media/hero_storm_lantern.jpg)

An atmospheric third-person survival and exploration vertical slice built in **Unity 6.4 HDRP**. The project focuses on photorealistic lighting, real-time dynamic weather, grounded human locomotion, secondary physics (pendulum lantern inertia and hair aerodynamics), and a modular graphics/performance framework targeting stable **1080p 60 FPS** on an **RTX 5050 Laptop GPU (8 GB VRAM)**.

---

## In-Game Showcase

All frames below are captured directly in real-time inside Unity 6.4 HDRP from the `ForestResearchFacility` scene (recorded at native 4K `3840×2160` @ 60 FPS and resized to 1080p for web viewing).

### Storm Atmosphere & Action Traversal

| Storm Road & Puddle Reflections | Sprint Barrier Vault + 3D Lightning |
| :---: | :---: |
| ![Stormy night forest road with wet puddle reflections](docs/media/storm_road_puddles.jpg) | ![Action barrier jump during lightning strike](docs/media/action_barrier_jump_lightning.jpg) |

### Hero Vehicle — Abandoned Land Rover Defender 90

| Stormy Night (Red Beacon Reflections) | Golden Hour (Clearcoat PBR Detail) |
| :---: | :---: |
| ![Abandoned Defender 90 at night in the rain](docs/media/defender90_storm_night.jpg) | ![Abandoned Defender 90 in golden hour sunlight](docs/media/defender90_golden_hour.jpg) |

### Real-Time Dynamic Weather Engine (Live Switch)

| Stormy Rainy Night (`weatherMode = 0`) | Pacific Northwest Golden Hour (`weatherMode = 1`) |
| :---: | :---: |
| ![Dynamic weather — Stormy Night](docs/media/weather_storm_night.jpg) | ![Dynamic weather — Golden Hour](docs/media/weather_golden_hour.jpg) |

### Secondary Physics, Foliage & Wet Surface Details

| Lantern Ground Pickup (Frame-Accurate Reach) | Hair Aerodynamics, Canopy & Lantern Momentum |
| :---: | :---: |
| ![Lucy bending down to pick up the Vintage Storm Lantern](docs/media/lantern_ground_pickup.jpg) | ![Dynamic braid swing, lantern carry, and volumetric foliage canopy](docs/media/hair_and_lantern_momentum.jpg) |

| Storm Sprint Lantern Swing & Puddle Reflections | Wet Road & Rain-Drop Ripple Surface Detail |
| :---: | :---: |
| ![Stormy night sprint with hinged lantern momentum and puddle reflections](docs/media/sprint_lantern_swing_puddles.jpg) | ![Stormy night road with wet puddle reflections](docs/media/storm_road_puddles.jpg) |

- **Foliage, Canopy & Wind Motion:** Dense ferns, wild shrubs, forest-floor undergrowth, and multi-species trees driven by `EnvironmentWindMotion.cs` and `VegetationDensityController.cs`, with volumetric light shafts filtering through leaf geometry.
- **Wet Surfaces & Real-Time GPU Puddle Ripples:** Road puddles powered by `RainRippleNormalGen.shader` and `StormWeatherController.cs` generate live GPU normal-map raindrop impact rings, paired with HDRP Screen Space Reflections of streetlamps and the warm lantern flame.
- **Frame-Accurate Ground Lantern Pickup & Put-Down:** `VintageLanternPickup.cs` walks Lucy smoothly to the exact Frame-50 reach offset, blends `LanternPickup` / `LanternPutDown` into `LanternHoldLayer` without snapping, and locks the upright handle in a natural palm-down grip.
- **Hinged Lantern Pendulum Momentum:** `Lantern_Handle` stays fixed in Lucy's hand while the lantern body swings freely on its eyelet hinge (`Lantern_BodySwingPivot`), reacting to linear acceleration inertia, turn whip, sprint stride, and storm wind gusts.
- **Procedural Hair Aerodynamics:** `PlayerHairDynamics.cs` simulates Lucy's braid momentum across walk/sprint transitions, sharp stops, and dynamic wind speeds while clamping against body penetration.

---

## Key Technical Systems

### 1. Third-Person Character, Camera & Movement Feel
- **`ThirdPersonPlayerController.cs`** — Grounded `CharacterController` driven by the New Input System with nonlinear braking (`plant` and `catch` phases), 3-tier gait jumps (`Stand`, `Walk`, `Run`), coyote time, jump buffering, dynamic turn banking, and crouch capsule transitions.
- **`ThirdPersonCameraController.cs`** — Over-the-shoulder Cinemachine 2 (`2.10.7`) camera with shoulder swap, wall deocclusion, handheld breathing/walk/sprint sway, subtle turn dutch roll, landing dip inertia, and DualSense right-stick curve tuning.
- **`PlayerBiomechanicsController.cs`**, **`PlayerFootIK.cs`**, **`PlayerIKController.cs`**, **`PlayerTraversalController.cs`**, **`PlayerFeelAudio.cs`**, **`DualSenseController.cs`** — Foot placement IK, upper-body IK adjustments, contextual traversal support, movement foley, and PlayStation DualSense haptic/rumble feedback.

### 2. Interactive Props & Secondary Physics
- **`VintageLanternPickup.cs`** — Seamless ground pickup and put-down interaction using exact reach-offset approach, synchronized Animator layer blending (`LanternHoldLayer`), upright fixed handle grip, and a hinged pendulum physics pivot that reacts to acceleration, turn whip, run stride, and storm wind.
- **`PlayerHairDynamics.cs`** — Procedural hair aerodynamics reacting to character velocity, sprint stops, and dynamic weather wind intensity while preventing body clipping.
- **`PlayerChestFlashlight.cs`** — Toggleable chest-mounted flashlight with smooth, heavy mouse-tracked inertia while walking/running.
- **`FacilityGeneratorController.cs` & `GeneratorPullAnimDriver.cs`** — Interactive pull-cord power generator system that energizes the facility's electrical lighting.
- **`WorldInteractMarker.cs`** — Proximity-based hollow ring world-space interaction prompt that scales dynamically with distance.

### 3. Dynamic HDRP Weather & Atmosphere
- **`StormWeatherController.cs`** — Heavy camera-following slanted rain, ground splashes, drifting rain mist, real-time GPU normal-map wave ripple generation for puddles, jagged 3D lightning bolts with volumetric sky flashes, distance-delayed procedural thunder audio, flickering storm-damaged lamps, and optional DualSense thunder rumble.
- **`HDRPEnvironmentController.cs`** — Live runtime weather switcher transitioning seamlessly between **Stormy Night** and **Golden Hour** (directional lighting, volumetric fog, physically based sky aerosols, wind speed, and exposure tuning).
- **`EnvironmentAtmosphereFX.cs`**, **`EnvironmentWindMotion.cs`**, **`EnvironmentAmbienceAudio.cs`** — Coordinated foliage wind response, atmospheric polish, and layered ambient audio beds.

### 4. Modular Graphics & Performance Framework (`Assets/LostTemple/Graphics/`)
- **`GraphicsManager.cs` & `GraphicsQualityProfile.cs`** — Profile-driven configuration (`High`, `Medium`, `Low`) persisting user preferences via `PlayerPrefs`.
- **`DynamicResolutionController.cs`** — Frame-timing-aware dynamic resolution scaling with hysteresis to protect the 60 FPS target under GPU load.
- **`PerformanceMonitor.cs`**, **`FrameTimeMonitor.cs`**, **`MemoryMonitor.cs`** — Real-time FPS, 1% low, CPU/GPU frame time, draw call, and VRAM telemetry.
- **`TextureMemoryController.cs` & `VegetationDensityController.cs`** — Scalable texture and vegetation budgets for 8 GB VRAM laptops.
- **`GraphicsSettingsUI.cs`** — Runtime graphics settings menu wired directly to live HDRP parameters and weather selection.

### 5. Custom Hero Asset Pipeline
- **Abandoned Land Rover Defender 90** — Refined in **Blender 5.3** with vertex welding, tris-to-quads cleanup, crease-preserving Catmull-Clark Subdivision Surface and weighted normals, **Cycles OPTIX** baked PBR textures (`4K` body paint + `2K` tires/fenders, metal gear, and interior trim with packed HDRP `MaskMap`: Metallic / AO / Detail / Smoothness), **3-tier LODs** (`LOD0` / `LOD1` / `LOD2`), transparent rain-wet glass, and double-sided cabin rendering for solid interior sightlines in HDRP.

---

## Repository Structure

> **Note:** This is a **lightweight source & configuration repository** (~5 MB) intended for code review and portfolio presentation. Heavy raw binary assets (`Assets/Textures/`, `Assets/Environment/`, `Assets/Characters/`, `Assets/Props/`, `Assets/Scenes/`, `*.fbx`, `*.blend`, `*.mp4`, etc.) are excluded via `.gitignore`.

```text
ThirdPersonRealisticGameUnity/
├── Assets/
│   ├── Editor/                                # Scene & import automation tools
│   │   ├── LucyAndLanternImportSetup.cs
│   │   ├── EnvironmentSetup/
│   │   │   └── ForestFacilitySceneBuilder.cs
│   │   └── PlayerSetup/
│   │       ├── CharacterImportConfigurator.cs
│   │       ├── PlayerAnimatorBuilder.cs
│   │       └── PlayerTestSceneBuilder.cs
│   ├── LostTemple/
│   │   ├── Character/                         # Hair dynamics & lantern pickup physics
│   │   └── Graphics/                          # Modular HDRP graphics & perf framework
│   │       ├── Core/
│   │       ├── Editor/
│   │       ├── Optimization/
│   │       ├── Performance/
│   │       ├── Rendering/
│   │       └── UI/
│   └── Scripts/
│       ├── Environment/                       # Storm weather, generator, flashlight, wind
│       └── Player/                            # Controller, Cinemachine camera, IK, DualSense
├── Packages/                                  # Unity manifest & lockfile
├── ProjectSettings/                           # HDRP, Quality, Input & Graphics settings
├── docs/
│   └── media/                                 # 1080p in-game showcase screenshots
├── .gitattributes
├── .gitignore
└── README.md
```

---

## Controls

| Action | Keyboard / Mouse | DualSense / Gamepad |
| :--- | :---: | :---: |
| Move | `W A S D` | Left Stick |
| Look | `Mouse` | Right Stick |
| Sprint | `Left Shift` | `L3` |
| Crouch | `Left Ctrl` | — |
| Jump / Vault Barrier | `Space` | — |
| Interact / Pickup Lantern / Generator | `E` | `Triangle (△)` |
| Put Down Lantern | `G` / `E` | `Triangle (△)` |
| Toggle Chest Flashlight | `F` | `R3` |
| Shoulder Swap | `Q` | `R1` |
| Release Cursor | `Esc` | — |

---

## Tech Stack & Requirements

- **Engine:** Unity `6.4` (`6000.4.7f1`)
- **Render Pipeline:** High Definition Render Pipeline (`com.unity.render-pipelines.high-definition` `17.4.0`)
- **Core Packages:** `Cinemachine 2.10.7`, `Input System 1.19.0`, `Animation Rigging 1.4.1`, `Timeline 1.8.12`, `Unity Pipeline 1.2.0`
- **Platform:** Windows PC (`DirectX 12`)
- **Reference Hardware:** NVIDIA GeForce RTX 5050 Laptop GPU (8 GB VRAM) — targeted for `1920×1080 @ 60 FPS`

---

## License & Asset Credits

- All C# gameplay, weather, graphics framework, and editor automation scripts in this repository are part of the **Lost Temple** prototype.
- Third-party 3D base model credit (excluded from this source-only repo): *Land Rover Defender 90 Lowpoly* by **kekomag** on Sketchfab (CC Attribution), customized with expedition gear, crease-preserving high-poly subdivision, baked multi-layer PBR weathering, and LODs in Blender.
