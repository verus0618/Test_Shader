# Flow Map Baker

Bakes flow map textures from Particle Systems (namespace `VFX.Tools`, asmdefs `VFX.FlowMap` / `VFX.FlowMap.Editor`).

## Folder layout

Everything the tool uses or creates stays inside `Assets/Tools/FlowMap`:

| Folder | Content |
| --- | --- |
| `Runtime/` | Component and bake code (asmdef `VFX.FlowMap`). |
| `Editor/` | Inspector, export and menus (asmdef `VFX.FlowMap.Editor`). |
| `Shaders/` | Preview shader and `FlowMap.hlsl`. |
| `Materials/` | `MT_FlowMapPreview` and `MT_FlowMapParticles`, created on first use. |
| `Textures/` | Default output folder for baked flow maps. |
| `Demo/` | Demo scene and its baked texture. |

The tool finds its folder from the preview shader, so the whole folder can be moved.

## How it works

1. `FlowMapBaker` defines a bake area: a rectangle on its local XZ plane (`Area Size`), U along +X, V along +Z.
2. The sources (explicit list, or every child Particle System) are simulated deterministically with
   `ParticleSystem.Simulate` in fixed steps: `Warmup Time` first, then `Capture Time` at `Sample Rate`.
   Collisions, force fields, noise and sub-emitters all work, because the real particle simulation runs.
3. Each captured step, every particle's planar velocity (`totalVelocity` projected on the area) is splatted
   into a weighted grid. Weight = time step x optional alpha / size x height falloff (`Capture Height`).
4. Processing: Gaussian blur of the weighted sums (`Brush Radius`), averaging, empty-area fill
   (push-pull pyramid) or fade to zero, optional `Smoothing`, and normalization (`Direction` or `Velocity`
   divided by `Max Speed`, automatic = 98th percentile).
5. Encoding: `RG = flow * 0.5 + 0.5`, B / A = Speed, Coverage, 0 or 1. Saved as linear PNG 8-bit or EXR 16-bit
   (sRGB off, no NPOT scaling).

## Files

| File | Role |
| --- | --- |
| `Runtime/FlowMapBaker.cs` | Component: settings, bake entry point, preview via MaterialPropertyBlock, gizmos. |
| `Runtime/FlowMapBakeSettings.cs` | Serializable bake parameters and enums. |
| `Runtime/FlowMapSimulator.cs` | Steps the particle systems and splats particles into the field. |
| `Runtime/FlowMapField.cs` | Padded (or wrapping) accumulation grid with bilinear splats. |
| `Runtime/FlowMapBlur.cs` | Three-box Gaussian blur, cost independent of radius. |
| `Runtime/FlowMapProcessor.cs` | Averaging, push-pull fill, smoothing, normalization. |
| `Runtime/FlowMapResult.cs` | Final field, encoding to colors / Texture2D. |
| `Editor/FlowMapBakerEditor.cs` | Inspector, bake buttons, preview, Scene View area handles and flow arrows. |
| `Editor/FlowMapExporter.cs` | PNG / EXR writing and importer setup. |
| `Editor/FlowMapFactory.cs` | Menus: baker, sources, vortex, obstacle, demo scene. |
| `Shaders/FlowMap.hlsl` | `FlowMapDecode` and `FlowMapUV` (two-phase flow) for shaders and Shader Graph Custom Function nodes. |
| `Shaders/FlowMapPreview.shader` | `VFX/FlowMap Preview`: animated pattern, flow color, channels, arrow grid. |

## Menus

- **GameObject > Effects > Flow Map Baker** and **Tools > VFX > Flow Map > Create Flow Map Baker**
- **Tools > VFX > Flow Map > Create Demo Scene** builds `Demo/FlowMapDemo.unity`, bakes and saves `Demo/FlowMap_Demo.png`.

## Notes

- Bakes stop and clear the source systems afterwards; with `Deterministic` on, seeds are restored.
- The baker's scale is ignored: the area size is explicit.
- The preview material is shared (`Materials/MT_FlowMapPreview.mat`); each baker sets its texture through a
  MaterialPropertyBlock, so several bakers can use it at once.
