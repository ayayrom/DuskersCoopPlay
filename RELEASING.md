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

## Release environment

The `package` job in [network-tests.yml](.github/workflows/network-tests.yml) pins both the DuskersAPI commit and the compiler inputs. The `release` environment allows only `main`. Pull requests run the headless tests without these inputs.

Set these two GitHub Actions secrets in the repository’s **release** environment.

| Secret | Value |
| --- | --- |
| `DUSKERS_INPUTS_KEY` | Read-only deploy key for the pinned private compiler references and SDK files. Used only at checkout. |
| `COOPPLAY_EOS_GAME_CLIENT` | The complete [game client INI](native/README.md#game-client-for-windows-releases), including the `[EOS]` header. The five client values ship to every player. |

**Treat the game client as public.** Use an untrusted player client authorized for distribution. Never use trusted server credentials, administrative credentials or personal tokens. Check the policy in the Epic Developer Portal before provisioning or rotating the game client.

To set the secret once from a reviewed, game-client-only file in PowerShell, run

```powershell
Get-Content -LiteralPath .\game-client.ini -Raw | gh secret set COOPPLAY_EOS_GAME_CLIENT --repo ayayrom/DuskersCoopPlay --env release
```

The workflow passes the INI to the packager through a temporary file. A missing or invalid client stops packaging. The ZIP contains `CoopPlayEOS/game-client.ini` and leaves player settings in `BepInEx/config/` alone. The extracted host and guest must initialize EOS and pass the offline relay check before publishing. This check skips device login and live lobbies.

## Package locally

On 64-bit Windows, use the .NET 10 SDK with Duskers, BepInEx 5 x86 and a sibling DuskersAPI checkout. Set `DUSKERS_GAME_DIR` to your game directory and `EosSdkRoot` to the EOS C# SDK directory containing `Source` and `Bin`. Alternatively, point `EosBindingsDir` at the prepared EOS build files.

The command below expects a [public game client INI](native/README.md#game-client-for-windows-releases)
beside `CoopPlay.csproj`. Git ignores this file. If you keep it one folder
above CoopPlay, use `..\game-client.ini` instead. You can also pass an
absolute path. The ZIP includes all five values.

```powershell
dotnet run --project tools/PackageWindows -c Release -- --public-game-client .\game-client.ini
```

Find the ZIP and checksums in `bin/Release/Platforms/<version>/`. For a private deployment, use `--client-config <path-to-config>` in place of `--public-game-client .\game-client.ini`. Private builds stay in `bin/Release/Private/<version>/` and are disabled in GitHub Actions.
