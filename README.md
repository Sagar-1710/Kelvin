# Kelvin

Kelvin is a Windows app for controlling laptop fans. It is built with C# and WPF(.NET 8).

## What it does

- Show live fan speeds and temperature.
- Set a custom fan curve for each fan.
- Add a panic rule that raises fans fast when a temperature limit is reached.
- Switch between fan profiles(Silent, Balanced, Max).
- Run a fan max test to check the fans.
- Keep a small overlay that shows the current fan speed or profile.
- Start with Windows, start minimized, and run from the system tray.
- Log activity for troubleshooting.

## Hardware support

Kelvin is made for Dell Alienware laptops and Dell G series laptops.

It talks to Alienware hardware through the same interfaces Alienware Command Center uses. It may work on some Dell G series laptops. It does not work on all Dell laptops. On other laptops these interfaces are not available, so the app may not be able to read fan speeds or control fans.

## Function keys

You can use the three normally unused function keys to control fan speed.

Default mapping:
- Key 1: fan speed up (+10%)
- Key 2: fan speed down (-10%)
- Key 3: cycle profile(Silent, Balanced, Max)

You can change the key mapping in Settings.

When the app is hidden in the tray, the keys still work. Each press shows a short overlay with the new fan speed or the new profile name.

## Manual mode

When you press a fan key, Kelvin enters Manual mode with a manual duty percent. In this mode, the selected percent is kept, but the panic rule still overrides it when temperature gets high.

## Safety

Kelvin tries to restore fan control on exit, hide, or crash.

## Technical notes

- Runtime: .NET 8, Windows x64
- Installer: Inno Setup
- Single-file published executable

## Installer

Files:
- `artifacts/KelvinSetup.exe`
- `artifacts/publish/Kelvin.exe`
- `installer/Kelvin.iss`

## Download

Releases are at https://github.com/Sagar-1710/Kelvin/releases

Windows SmartScreen may show an "unknown publisher" warning because the app is not code-signed. If that happens, click **More info**, then click **Run anyway**.

This app is made for Alienware laptops and Dell G series laptops. It does not work on all Dell laptops. Fan control is used at your own risk. Behavior can differ on other models.

Run the app as administrator. Hardware access needs it.

## Limitations

This app is for Dell Alienware and Dell G series laptops only. It is not a general fan control tool for any Windows laptop.

## License

This project does not include a license yet.
