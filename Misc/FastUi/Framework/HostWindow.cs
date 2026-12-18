namespace FastUi;

/// <summary>Window actions for apps that draw their own title bar.</summary>
internal interface IHostWindow
{
    bool IsMaximized { get; }

    void Minimize();

    void ToggleMaximize();

    void Close();

    /// <summary>Moves the window with the cursor until the mouse button is released. Call from a press handler.</summary>
    void BeginMove();
}
