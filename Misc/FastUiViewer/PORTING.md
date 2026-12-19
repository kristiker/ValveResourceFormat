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
