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

Sidebars matched to Source 2 Viewer: map, model, particle, material, texture, animation graph, navmesh.
Not compared yet: the other viewers.

- Graphs have no Ctrl+C copy, Ctrl+S save or F11 fullscreen, which Source 2 Viewer has through its texture viewer.
- Material parameters go one level deeper than Source 2 Viewer: the shader's groups are shown under each heading.

## Per-frame allocations

Measured with `--bench-allocs` in Release after 2000 warm-up frames, bytes per frame: zero on every thread in
the startup, package, model, material, particle, text and map views. The texture view allocates about 22 bytes
on the UI thread while it zooms, as the zoom label is a new string per step.

- Before 2000 frames, tiered JIT and caches such as icon and text layouts still allocate, and loading on
  background threads (game scan, parsing) shows up in the all threads total.
- A lambda capturing a local allocates its closure at the start of the method, on every frame, even when it
  never runs. Builders pass values through `SceneView.Post<T>` overloads instead; a scan of the IL for
  `DisplayClass` allocations in `Build*` methods finds new ones.
- In Debug builds, `UniformBuffer.WriteToCpuBuffer` boxes its struct through `Marshal.SizeOf(object)` in a
  `Debug.Assert` on every upload (208 bytes per frame for `CullParams` alone), so Debug numbers read high.
