# Icons

- `app.ico` is compiled as the executable icon.
- `tray-muted.ico` is embedded for the muted tray state.
- `tray-unmuted.ico` is embedded for the unmuted tray state.

Each ICO file should contain 16x16, 20x20, 24x24 and 32x32 images with 32-bit transparency.

Tray icons are embedded as managed resources and loaded by `TrayApplicationContext`.
