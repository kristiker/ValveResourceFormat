# Porting Source 2 Viewer to FastUiViewer: what is left

## MCP automation (`--mcp`, Debug only)

Ported tools: get_status, open_file, close_tab, select_tab, reload_tab, get_info, select_sub_tab,
list_package, get_log, quit, screenshot, compare_screenshots, camera, frame, set_viewport,
reload_shaders, pause, step, pick, trace, find_entities, get_entity, set_simulation, fire_input,
fire_output, get_particles, spawn_particle, set_particles, list_controls, set_controls, eval.

Not ported:

- `record_video`: steps the clock per frame, reads frames back with two pixel buffers and pipes them to ffmpeg.
- `get_render_stats`: needs frame timing averaging (`Timings.StartAveraging`, `LastFrameDistributions`,
  `PerfStats.Snapshot`), which this branch's renderer does not have yet.

Gaps in ported tools, compared to Source 2 Viewer:

- `screenshot` returns a full PNG. It has no downscaled JPEG, no `.raw` BGRA output, and no capture of a
  whole texture or graph without the window around it.
- `pick` only queries. Its select, add, open, details and clear actions are missing.
- `frame` takes an entity or a box. It has no `node` and no `select`.
- `get_entity` has no `nodes` listing of the entity's scene nodes.
- `camera` cannot save or restore cameras by name.
- `get_info` lists file, viewer and inner tabs, but no scene, map or entity count.
- `compare_screenshots` gives the differing pixel count and the largest difference, but no mean difference
  and no box around the differences.
- `list_controls` names a dropdown without a label "Dropdown N". Checkbox tree rows are listed twice: once
  as the tree and once as their checkboxes. Number fields, vectors and text fields are not reported.
- `fire_input` and `fire_output` were only tested on an entity without a live instance.

## Viewers

Sidebars matched to Source 2 Viewer: map, model, particle, material. Not compared yet: texture,
animation graph, navmesh and the other viewers.

## Per-frame allocations

Measured with `--bench-allocs` in Release, steady state after warm-up, bytes per frame:

| View | UI thread | Render thread |
|---|---|---|
| Map | 259 | not measured, it only renders on change |
| Model | 196 | 47 |
| Material | 160 | 47 |
| Particle | 152 | not measured |
| Text | 56 | 0 |
| Package | 49 | 0 |
| Texture | 43 | 48 |
| Startup, no file | 2 | 0 |

- The UI bytes all come from the tab content build of each view, not the title bar, tab strip or status bar.
  The four 3D views share the most, so `RenderView.Build` and the scene sidebars are the place to look next.
- 32 of the 47 render-thread bytes in model and material views come from `UpdatePerViewGpuBuffers`.
- In Debug builds, `UniformBuffer.WriteToCpuBuffer` boxes its struct through `Marshal.SizeOf(object)` in a
  `Debug.Assert` on every upload (208 bytes per frame for `CullParams` alone), so Debug numbers read high.
