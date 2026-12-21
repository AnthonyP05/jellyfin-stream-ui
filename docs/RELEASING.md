# Releasing a new version

Jellyfin installs the plugin from the zip on the GitHub release and checks it against the MD5 in `manifest.json`. Never replace a
zip that is already published: the checksum would no longer match and installs would fail. Release a new version instead.

1. **Set the version.** In `Jellyfin.Plugin.StreamUI/Jellyfin.Plugin.StreamUI.csproj`, change `Version`, `AssemblyVersion` and
   `FileVersion` to the same four-part number, for example `2.1.0.0`. Browsers cache the plugin's scripts per version, so every
   release needs a new number.
2. **Write the changelog.** Add a section for the version at the top of `CHANGELOG.md`. The packaging script copies it into the
   release.
3. **Build the zip** from a clean checkout:
   - Linux or macOS (local .NET 10 SDK, or Docker without one):
     ```bash
     scripts/package-plugin.sh --test
     ```
   - Windows (.NET 10 SDK):
     ```powershell
     powershell -ExecutionPolicy Bypass -File scripts\package-plugin.ps1 -Test
     ```
   The script writes the zip and a `manifest-entry_<version>.json` to `dist/`. It never changes `manifest.json`.
4. **Try the zip** on a test server: extract it into a new folder inside the server's `plugins` directory and restart Jellyfin.
5. **Publish the release.** Create a GitHub release with the tag `v<version>` and upload the zip under its exact file name.
6. **Update the plugin repository.** Add the contents of `dist/manifest-entry_<version>.json` as the first item of `versions` in
   `manifest.json`, then commit and push it to `main`. Servers see the update once this is on `main`, so do it last.

The name, GUID, descriptions and repository come from `scripts/plugin-metadata.conf`.
