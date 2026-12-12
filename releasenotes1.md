## Release Notes: Database-Backed Settings and Certificate Storage

**Configuration**
- `appsettings.json` now holds only `ConnectionStrings:Gateway`.
- All other settings are stored in the new `dbo.AppSettings` table and loaded at startup. The setup wizard manages them.
- Setup works when the table is empty or missing.

**Certificates**
- OpenIddict signing and encryption certificates, the Data Protection key-ring protection certificate, and the optional Entra client certificate are stored as base64 PFX data in the database.
- Certificate passwords are stored alongside them in the database.
- The gateway no longer needs `.pfx` files in the app root at runtime. The setup wizard imports the selected file into the database when the step is saved.

**Database**
- New `AppSettings` entity and EF Core model configuration.
- New migration `20261212000000_AddAppSettings` creates the table idempotently.
- The EF model snapshot includes the `AppSetting` entity.

**Entra authentication**
- The Entra client certificate is loaded from the database through Microsoft.Identity.Web's Base64-encoded certificate source.
- The Entra token cache migration (`20261210000000_AddEntraTokenCache`) is unchanged.

**Setup wizard**
- Required-field checks for certificates test the data keys instead of file names.
- The setup entry point redirects to the first step that still has problems.

**Upgrade notes**
- Existing deployments must move their non-connection-string settings and `.pfx` files into the setup wizard, or into `dbo.AppSettings`, before the file-based values are removed.
- Startup applies the new migration automatically, unless `Database:ApplyMigrationsOnStartup` is set to `false`.
- Database credentials need permission to create the `AppSettings` table.
- Certificate passwords and PFX data are sensitive. Restrict read access to `dbo.AppSettings`.

**Known limitations**
- `Logging` and `AllowedHosts` are still in `appsettings.json`.

