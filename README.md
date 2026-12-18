# IdleHide

A small Windows 11 tray app that clears your screen when you are really away, and makes the taskbar look the way you want.

- **Hides the desktop icons, the taskbar and your open windows** when you are idle, or only the ones you choose, and brings
  them back the moment you touch the mouse or keyboard.
- **Fades the taskbar**, with separate sliders for its background and for its icons, from normal to completely invisible.
- **Liquid glass taskbar** that bends the wallpaper behind it, including live wallpapers.

| In use | Idle |
| :---: | :---: |
| ![Desktop with icons and a glass taskbar](docs/images/desktop-in-use.png) | ![The same desktop with only the wallpaper left](docs/images/desktop-idle.png) |

## Settings
Double-click the moon in the tray. Changes take effect immediately and are remembered.

![The two pages of the settings window](docs/images/settings-window.png)

Right-click the moon to turn hiding on or off, to hide everything now, or to exit. The icon is grey while hiding is off.

## Hiding when idle
IdleHide waits until there has been no mouse or keyboard input for the time you choose (5 minutes by default). It does not count
you as idle while:
- sound is playing,
- an app is using the microphone or camera, such as a call,
- an app is fullscreen on any monitor, even if it is not the one you used last.

Choose what gets hidden on the **Idle** page: desktop icons, taskbar, open windows, or any mix. Open windows are minimized, and
on your return they go back to how they were: same order, same size, and the same one active. Windows that were already
minimized stay that way. Untick **Bring them back when I return** to leave them all minimized.

Programs that run as administrator may stay open, because Windows protects them from ordinary apps.

## Taskbar transparency
On the **Taskbar** page, the background and the icons (with the tray and clock) fade separately:

![The taskbar at different transparency settings](docs/images/transparency.png)

If you make the icons invisible, the moon is invisible too. To get the settings back, start `IdleHide.exe` again.

## Liquid glass
On the **Taskbar** page, choose **Liquid glass** as the background, then pick a preset or set it up yourself. Default, Alien, Pulse, Frost and Edge come from
[liquidGL](https://github.com/naughtyduk/liquidGL); Pill is a clearer, floating bar.

![The glass presets](docs/images/glass-looks.png)

| Option | What it does |
| --- | --- |
| Edge bend | How strongly the picture bends right at the rim |
| Edge width | How far the bend reaches into the bar |
| Refraction | A gentler bend across that whole edge |
| Frost | Blur |
| Colour fringe | Splits red and blue at the edges, like a prism |
| Tint | Colours the glass. **Colour** picks the colour |
| Round corners, Gap around | Turn the bar into a floating pill |
| Shine | Soft highlights and a lit rim |
| Ripple with mouse | The glass is dragged along by the pointer and springs back |

**Windows behind the taskbar are not shown in the glass.** It refracts a live picture of the desktop only: the wallpaper and
the desktop icons. A picture of the whole screen would include the taskbar and the glass itself, which would then be reflected
in the glass over and over. So if you drag a window partly behind the taskbar, you see wallpaper there instead of the window.
Maximized windows end above the taskbar and are not affected. Neither is plain transparency, without glass.

## Install
You need 64-bit Windows 11 and, to build it, the [Visual Studio Build Tools](https://visualstudio.microsoft.com/downloads/) with
**Desktop development with C++**. The C# part uses the compiler that comes with Windows.

1. Put this repository in `%LocalAppData%\Programs\IdleHide`.
2. Run `src-tap\build.cmd`.
3. Start `IdleHide.exe`, and tick **Start with Windows** in its settings if you like.

To remove it, untick **Start with Windows**, choose **Exit** in the tray menu, restart Explorer (or sign out and in), and delete the folder and
`%AppData%\IdleHide`.

## How it works
| File | Purpose |
| --- | --- |
| `IdleHide.exe` | The app itself, and the only thing you start |
| `IdleHideTap.v2.dll` | Fades parts of the taskbar |
| `IdleHideGlass.exe` | Draws the glass. IdleHide starts and stops it |

Windows 11 has no setting for this. Its taskbar is drawn with XAML inside `explorer.exe`, so IdleHide loads the DLL into
Explorer through Microsoft's XAML diagnostics interface, and the DLL changes the opacity of two elements. This happens only once
you use transparency or glass. When IdleHide exits or crashes, the DLL restores the normal taskbar.

The glass is drawn with Direct3D in a click-through window directly under each taskbar.

- A Windows update can rename the taskbar's elements, and the effects then stop working until IdleHide is updated.
- It was made and tested on one PC, with Windows 11 26H2 (build 26300).
- Security software may object to a program that loads a DLL into Explorer.
- Explorer keeps the DLL loaded, so after changing it, raise its version as described at the top of `src-tap/IdleHideTap.cpp`.

## License
[MIT](LICENSE). The glass shader and five presets are adapted from liquidGL, also MIT: see
[THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
