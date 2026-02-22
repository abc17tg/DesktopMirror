# Desktop Mirror

[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](https://opensource.org/licenses/MIT)
[![.NET Version](https://img.shields.io/badge/.NET-9.0-blue.svg)](https://dotnet.microsoft.com/download/dotnet/9.0)

**Desktop Mirror** is a lightweight Windows utility that provides a compact, interactive view of your desktop, enabling quick access to icons and files without minimizing open windows. It solves the common problem of cluttered workspaces by allowing users to launch files/programs from desktop. Built with C# and .NET 9, it supports multi-monitor setups, DPI scaling for high-resolution displays.

This project is open-source and free for everyone to use, modify, and distribute under the MIT License.

## Features

- **Interactive Desktop Preview**: Displays a live mirror of your desktop (wallpaper and icons, no windows).
- `Left-click` on mirrored icons to simulate a `double-click` on the actual desktop, opening files or launching applications.
- **Multi-Monitor Support**: Cycle through connected monitors with the `Tab` key to mirror different desktops.
- **DPI-Aware Scaling**: Automatically adjusts window size based on the active monitor's resolution and DPI settings.
- **Draggable window and Always-On-Top**
- **Keyboard Shortcuts**

## Screenshots

*(Screenshots coming soon. In the meantime, imagine a compact window mirroring your desktop with interactive icons and a subtle border for visibility.)*

## Releases

Releases are available on the [GitHub Releases page](https://github.com/abc17tg/DesktopMirror/releases).

### Standalone Executable
- `DesktopMirror.exe` – a single self-contained file with all dependencies included.
- No installation required.

### Slim Version (Requires .NET 9 Runtime)
- `DesktopMirror-slim.exe` – a smaller file.
- Requires [.NET 9 Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/9.0/runtime) installed.
- Run the EXE after installing .NET 9. 
- No installation required

## Building

The project includes a Visual Studio solution file (`DesktopMirror.sln`).

## Usage
1. Launch the EXE file.
2. The mirror window appears centered on your active monitor, displaying the primary desktop.

    ### **Interact**:
    - `Left-click` an icon to launch a program or file form desktop (it will close itself after desktop icon hit).
    - `Right-click` and **drag** with mouse to move the window.
    - `ESC` or `Right-double-click` to close.
    - `Tab`: Cycle to the next monitor's desktop.
    - `H`: Display help message.

## Contributing

Contributions are welcome! Fork the repository, make your changes, and submit a pull request.

## License

This project is licensed under the [**MIT License**](https://opensource.org/licenses/MIT)

Copyright (c) 2025 [**abc17tg**](https://github.com/abc17tg)
