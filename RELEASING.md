# Releasing CoopPlay

Increase `<Version>` in [CoopPlay.csproj](CoopPlay.csproj) and push to `main`.
GitHub compares the numeric `major.minor.patch` values before and after the
whole push. An unchanged version skips packaging. A decrease fails the
release check. The plugin and EOS client use the same version.

After [Network tests](.github/workflows/network-tests.yml) pass on Linux
and Windows, a version increase builds `CoopPlay-<version>-Windows.zip`
and `SHA256SUMS.txt`. The build extracts the ZIP and runs an offline
relay check. GitHub tags the tested commit with the version number
(no `v` prefix) and publishes the files with generated release notes.

To preview the current build, select **Actions → Network tests → Run workflow**
on `main` and leave the publish box unchecked. To publish the current
untagged version, check the box. Existing releases are left alone.
Review any existing tag or draft before retrying.

## Build inputs

The commit pinned in the `release` job selects both the shared DuskersAPI
workflow and the API source bundled with CoopPlay. Update the full commit
hash there when upgrading the bundled API. Preview the change before
bumping CoopPlay.

The `release` environment allows only `main`. Its `DUSKERS_INPUTS_KEY`
deploy key grants read-only access to a pinned private checkout of compiler
references and EOS build files. Pull requests run the headless tests
without access to that environment. Public builds include the self-contained
Windows x64 helper and omit EOS client configuration. See [INSTALL.md](INSTALL.md).

## Package locally

On 64-bit Windows, use the .NET 10 SDK with Duskers, BepInEx 5 x86 and a
sibling DuskersAPI checkout. Set `DUSKERS_GAME_DIR` to your game directory
and `EosSdkRoot` to the EOS C# SDK directory containing `Source` and `Bin`.
Alternatively, point `EosBindingsDir` at the prepared EOS build files.

Run `dotnet run --project tools/PackageWindows -c Release` from the repository
root. This replaces `Package-Windows.ps1`. Find the public ZIP and checksums
in `bin/Release/Platforms/<version>/`.

For a private local build only, append `-- --client-config <path-to-config>`.
The resulting archive contains credentials. Keep it under
`bin/Release/Private/<version>/` and never upload it to GitHub. This option is
disabled in GitHub Actions.
