## UI thread

FastUi builds and draws every window on one thread, so anything that blocks it freezes the whole app, 3D views included.

- Never block in a build: no waiting on tasks (banned in `FastUi/BannedSymbols.txt`), no sleeps, no long file or network work. Move slow work to a thread and hand the result back with `AppHost.Post`.
- Native dialogs go through `MessageDialog` and `FileDialog`. They show on `DialogThread`, and the answer arrives in a callback before a later frame, so write the follow-up in that callback. Never call `MessageBox` or the file dialog functions from anywhere else.
- State can change between asking and answering, as other windows and automation keep running; a callback that acts on a tab checks the tab is still open.
- Debug builds log a warning when building the UI takes over 250 ms.
