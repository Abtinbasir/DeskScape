# DeskScape

A lightweight Windows app for Lively HTML wallpapers, images, and videos.

## Run

Launch `bin/Release/net9.0-windows/win-x64/publish-mouse-telemetry/DeskScape.exe`. DeskScape reads the Lively wallpaper library from its default location.

- Choose a wallpaper from the library and select **Apply layout**.
- Choose to duplicate one wallpaper on every display, span it across displays, or assign a different wallpaper to each display.
- Use **Add image or video** to add local media.
- Closing the window keeps DeskScape in the system tray. Open settings again from the tray icon; choose **Exit** to stop playback.
- Custom wallpaper properties are saved to `%LOCALAPPDATA%\DeskScape\state.json`; the Lively source files are not changed.

## Supported wallpaper properties

The settings panel reads `LivelyProperties.json` controls of type `label`, `slider`, `checkbox`, `dropdown`, `folderDropdown`, `textbox`, `color`, and `button`. Changed values are sent to HTML wallpapers through `window.livelyPropertyListener`. Wallpapers that declare `--system-information` in `LivelyInfo.json` receive CPU, GPU, and RAM data through `window.livelySystemInformation`.

HTML and WebM playback require the WebView2 Runtime. Still images use WPF, GIF and HTML use WebView2, and other video formats use WPF MediaElement.

## Build

Requires the .NET 9 Desktop Runtime and WebView2 Runtime. Publish a compact Windows executable with:

```powershell
dotnet publish DeskScape.csproj -c Release -r win-x64 --self-contained false /p:PublishSingleFile=true /p:IncludeNativeLibrariesForSelfExtract=true -o bin/Release/net9.0-windows/win-x64/publish-interactive
```
