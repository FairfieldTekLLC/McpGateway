# Release Notes - 12.12.2026

## Added

- **Administrator configuration page** (`/Configuration`). Admins can view and edit all stored settings in one place.
  - Existing settings show their key, value, and source (Database or appsettings.json). Blank rows add new settings.
  - Settings can be marked for deletion.
  - `ConnectionStrings:*` settings are always written to `appsettings.json`. All other settings are written to `dbo.AppSettings`.
  - Values are displayed in plain text.
  - Saving shows a restart banner with a **Restart gateway** button.
  - Post-save validation warnings are shown after saving.
  - Each save writes a `CONFIGURATION_UPDATED` audit row that lists changed key names only. Values are never audited.
  - Access requires the `GatewayAdmin` policy.
- **Certificate tools on the configuration page.** Each `*CertificateFile` setting has:
  - A dropdown of `.pfx` files in the app root, with a `(none)` option. Values missing from the folder are still shown.
  - **New** button: opens a dialog that creates a self-signed `.pfx` (subject, password, expiry). On success, the file is selected in the dropdown and the password is filled into the matching `*CertificatePassword` row. Changes take effect when you click **Save configuration**.
  - **Download .cer** button: downloads the public certificate. The password in the matching password row must be entered first.
- New services and endpoints: `AppConfigurationService` (registered in `Program.cs`), `ConfigurationController`, `Views/Configuration/Index.cshtml`, and `Models/ConfigurationViewModels.cs`.

## Changed

- **Navigation:** Repaired the malformed "Logged-in Users" link in `Views/Shared/_Layout.cshtml`. The Configuration link is included.
- **Layout:** Removed the 1100px width cap and auto side margins from `body`. The page now spans the window with 3rem (about 0.5 inch) of padding on each side.
- **Configuration table:** Widened the Value column. Value fields use the `config-value` class (minimum width 45rem, monospace). Column widths for Delete, Key, and Source are fixed.

## Fixed

- **Lost theming:** Three rules in `wwwroot/css/style.css` (`.config-value`, `th, td`, `input, select`) were left incomplete by earlier edits. This broke parsing of the stylesheet, which removed the theme colors and the nav bar styling. The rules are restored.

## Known Issues


- Restart relies on a process supervisor (IIS, a Windows service, or a launcher) to start the gateway again. Under Visual Studio, the restart may only stop the app.
- Numeric and boolean settings saved from the configuration page are written to `appsettings.json` as strings.
