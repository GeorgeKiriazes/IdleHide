# IdleHide

A small Windows 11 tray app that clears your screen when you are really away, and makes the taskbar look the way you want.

- **Hides the desktop icons, the taskbar, the mouse cursor and your open windows** when you are idle, or only the ones you choose, and brings
  them back the moment you touch the mouse or keyboard.
- **Notifications your way while you are away**: the usual Windows ones, a pop-up in the middle of the screen, or none.
- **Fades the taskbar**, with separate sliders for its background and for its icons, from normal to completely invisible.
- **Liquid glass taskbar** that bends the wallpaper behind it, including live wallpapers.
- **Retro or modern**, light or dark, in your own colours.

| In use | Idle |
| :---: | :---: |
| ![Desktop with icons and a glass taskbar](docs/images/desktop.png) | ![The same desktop with only the wallpaper left](docs/images/desktop-hidden.png) |

## Install
You need 64-bit Windows 11.

1. Download **IdleHideSetup.exe** from the [latest release](https://github.com/GeorgeKiriazes/IdleHide/releases/latest).
2. Run it. It installs for your account only, so it doesn't ask for administrator rights. To update, run a newer one.

![The installer](docs/images/installer.png)

The installer isn't signed, so Windows may warn about an unknown publisher: choose **More info**, then **Run anyway**.

To remove IdleHide, use **Settings > Apps > Installed apps**. Explorer keeps one file loaded until you sign out or restart it.

## Settings
Double-click the moon in the tray. Changes take effect immediately and are remembered.

![The Idle and Taskbar pages of the settings window](docs/images/settings.png)

Right-click the moon to turn hiding on or off, to hide everything now, or to exit. The icon is grey while hiding is off.

### Appearance
On the **Appearance** page you choose how IdleHide's own windows look: retro or modern, light or dark or the same as Windows, and
which window and accent colours. It applies to the settings, the tray menu, the notification pop-up and the installer's updates.

![The settings and a notification in four themes](docs/images/themes.png)

## Hiding when idle
IdleHide waits until there has been no mouse or keyboard input for the time you choose (5 minutes by default). It does not count
you as idle while:
- sound is playing,
- an app is using the microphone or camera, such as a call,
- an app is fullscreen on any monitor, even if it is not the one you used last.

Choose what gets hidden on the **Idle** page: desktop icons, taskbar, the tray's hidden icon menu, the mouse
cursor, open windows, or any mix. Open windows are minimized, and
on your return they go back to how they were: same order, same size, and the same one active. Windows that were already
minimized stay that way. Untick **Bring them back when I return** to leave them all minimized.

Programs that run as administrator may stay open, because Windows protects them from ordinary apps.

### If something goes wrong while hidden
You should never be left with an empty screen, so a second small program, `IdleHideGuard.exe`, runs while things are hidden:

| What happens | What brings everything back |
| --- | --- |
| IdleHide crashes or is ended | The guard, at once |
| IdleHide freezes | The guard, about 3 seconds after you touch the mouse or keyboard. It then restarts IdleHide |
| Both are ended together | The taskbar and icons return by themselves, then the rest, in about 2 seconds |
| Explorer restarts | Explorer shows its taskbar and icons, and the rest returns when you do |
| Shutdown, sign-out, sleep, lock screen, administrator prompt | IdleHide, before or as it happens |
| Power cut or forced restart | Windows starts with its normal screen, and IdleHide undoes what is left when you sign in |
| IdleHide is updated or removed | The installer |

IdleHide hides nothing if the guard can't start.

### Waking without input
Touching the mouse or keyboard always brings everything back. These can do it too, and are off until you tick them:

| Option | What it does |
| --- | --- |
| Wake for apps that keep the screen on | Wakes when an app asks Windows to keep the display on, such as a video player or remote desktop, and doesn't hide while it does |
| Also wake for these apps | Wakes when one of the apps you choose starts |

Scripts can bring everything back with `IdleHide.exe --wake`. It does nothing if IdleHide isn't running.

### Notifications while hidden
| Choice | What happens |
| --- | --- |
| Standard Windows notifications | They show in the corner as always |
| IdleHide style | They show one at a time in the middle of the main monitor, for as long as Windows shows its own |
| No notifications | Nothing shows |

![A notification in the IdleHide style](docs/images/notification-popup.png)

On the hidden desktop it looks like this:

![The pop-up in the middle of an otherwise empty desktop](docs/images/desktop-notification.png)

The pop-up shows a picture only if the notification came with one, such as the sender of a message. A click on it opens the app, but not the exact message. Buttons and reply boxes are not shown.

For the last two, IdleHide turns on Windows' Do Not Disturb while the screen is hidden, and turns it off when you return.
Everything is still in the notification centre afterwards. Alarms always show the standard way. If you turned on Do Not Disturb
yourself, IdleHide leaves it alone and shows nothing either.

## Taskbar transparency
On the **Taskbar** page, the background and the icons (with the tray and clock) fade separately:

![The taskbar at different transparency settings](docs/images/taskbar-transparency.png)

If you make the icons invisible, the moon is invisible too. To get the settings back, start `IdleHide.exe` again.

## Liquid glass
On the **Taskbar** page, choose **Liquid glass** as the background, then pick a preset or set it up yourself. Default, Alien, Pulse, Frost and Edge come from
[liquidGL](https://github.com/naughtyduk/liquidGL); Pill is a clearer, floating bar.

![The glass presets](docs/images/glass-presets.png)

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

Pill also sets the tint, corners and gap. Choosing another preset puts those back to what they were before.

**Windows behind the taskbar are not shown in the glass.** It refracts a live picture of the desktop only: the wallpaper and
the desktop icons. A picture of the whole screen would include the taskbar and the glass itself, which would then be reflected
in the glass over and over. So if you drag a window partly behind the taskbar, you see wallpaper there instead of the window.
Maximized windows end above the taskbar and are not affected. Neither is plain transparency, without glass.

## How it works
| File | Purpose |
| --- | --- |
| `IdleHide.exe` | The app itself, and the only thing you start |
| `IdleHideGuard.exe` | Brings everything back if IdleHide can't. Runs only while things are hidden |
| `IdleHideTap.v3.dll` | Fades parts of the taskbar, and shows it again if everything else was ended |
| `IdleHideGlass.exe` | Draws the glass. IdleHide starts and stops it |
| `Uninstall.exe` | Removes IdleHide; a copy of the installer |

Windows 11 has no setting for fading the taskbar. It is drawn with XAML inside `explorer.exe`, so IdleHide loads the DLL into
Explorer through Microsoft's XAML diagnostics interface, and the DLL changes the opacity of two elements. This happens only if
you use transparency or glass, or hide the taskbar or the desktop icons. When IdleHide exits or crashes, the DLL restores the normal taskbar.

The glass is drawn with Direct3D in a click-through window directly under each taskbar.

Notifications are read through Windows' notification listener. It leaves out a notification's own picture, such as the sender of a
message, so IdleHide looks that up in Windows' notification database on your PC. Nothing is stored or sent anywhere.

- A Windows update can rename the taskbar's elements, and the effects then stop working until IdleHide is updated.
- Do Not Disturb has no official interface for apps either, so a Windows update can also break the notification choices.
- It was made and tested on one PC, with Windows 11 26H2 (build 26300).
- Security software may object to a program that loads a DLL into Explorer.
- Explorer keeps the DLL loaded, so after changing it, raise its version as described at the top of `src-tap/IdleHideTap.cpp`.

## Build it yourself
You need the [Visual Studio Build Tools](https://visualstudio.microsoft.com/downloads/) with **Desktop development with C++**. The C#
part uses the compiler that comes with Windows.

Exit IdleHide if you run it from this folder, then run `src-tap\build.cmd`. It makes the programs, and the installer in `dist`.

## License
[MIT](LICENSE). The glass shader and five presets are adapted from liquidGL, also MIT: see
[THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
