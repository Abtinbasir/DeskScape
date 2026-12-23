# DeskScape

![DeskScape logo](assets/DeskScape.png)

A lightweight Windows wallpaper app for Lively HTML wallpapers, images, and videos. It supports interactive wallpaper settings and duplicate, span, or per-display layouts.

## Download

Get the latest self-contained Windows build from [Releases](https://github.com/Abtinbasir/DeskScape/releases). HTML wallpapers and GIFs require the Microsoft WebView2 Runtime.

## Run

Unzip and launch `DeskScape.exe`. DeskScape loads the Lively library from its default Windows location. Close the window to keep wallpapers running from the system tray. Choose **Start with Windows** in the tray menu to launch DeskScape when you sign in.

## Build

Requires the .NET 9 SDK:

```powershell
dotnet publish DeskScape.csproj -c Release -r win-x64 --self-contained true -o bin/Release/net9.0-windows/win-x64/publish
```
