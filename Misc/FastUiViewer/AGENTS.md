## UI thread

FastUi builds and draws every window on one thread, so anything that blocks it freezes the whole app, 3D views included.

- Never block in a build: no waiting on tasks (banned in `FastUi/BannedSymbols.txt`), no sleeps, no long file or network work. Move slow work to a thread and hand the result back with `AppHost.Post`.
- Messages and questions go through `MessageDialog`, file and folder pickers through `FileDialog`. The answer arrives in a callback before a later frame, so write the follow-up in that callback. Never call the dialog functions of SDL or Windows from anywhere else.
- State can change between asking and answering, as other windows and automation keep running; a callback that acts on a tab checks the tab is still open.
- Debug builds log a warning when building the UI takes over 250 ms.

## Systems

The app runs on Windows and Linux through SDL3, which gives it windows, input, GL contexts, the clipboard, file dialogs, sound, links and the light or dark theme.

- Reach for SDL before a system API. Code for one system is guarded by `OperatingSystem.IsWindows()` or `IsLinux()` and needs an answer for the other: do it another way, or hide the control.
- SDL wants most calls on the main thread; its header `threadsafety` notes tell which. From other threads use `AppHost.Post`.
- To test on Linux from Windows, publish with `-r linux-x64 --self-contained -p:PublishAot=false` and run it in WSL. Its Mesa may only reach OpenGL 4.5, which `MESA_GL_VERSION_OVERRIDE=4.6 MESA_GLSL_VERSION_OVERRIDE=460` gets past. Use a Release build, as Debug builds read the shaders from the folder they were built in.
- `SDL_VIDEO_DRIVER=x11` or `wayland` picks the window system. Check both, as moving, focusing and placing windows differ.
