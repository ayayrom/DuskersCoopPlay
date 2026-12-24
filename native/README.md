# Private play deployment

## Windows

The 32-bit Unity plugin runs on .NET Framework 3.5. It launches a 64-bit helper for each private session. The helper loads Epic's C# bindings and native Windows library. Configuration and packets travel over redirected process pipes. The helper receives no credentials on the command line and opens no local TCP listener. Windows packages include a private x64 .NET 10 runtime. Standalone helper builds require an installed runtime. LAN works without the helper.

Build with the .NET 10 SDK on x64 Windows. Extract the EOS C# SDK next to the CoopPlay checkout as `EOS-SDK-CSharp-61511980-Release-v1.20.1.3`. For a different location, append `-p:EosSdkRoot="C:/path/to/SDK"` to the publish command, pointing at the directory containing `Source` and `Bin`. Run from CoopPlay with the game libraries available.

```powershell
dotnet build -c Release
dotnet publish eos -c Release --no-self-contained -o bin/Release/net35/CoopPlayEOS
dotnet run -c Release --project tests/Integration/Runner -- --eos-check --no-steam --four
```

The optional test uses isolated copies of Duskers and placeholder settings. It loads EOS, creates a platform, sets and reads back forced relays, and sends 257 full-size frames and a close message through each host pipe. It checks that a second helper using the same Windows account and lobby code is rejected while the host keeps responding. It skips device creation and login. The players then exercise the ordinary LAN scenario.

Install `bin/Release/net35/CoopPlay.dll` in `BepInEx/plugins/CoopPlay/`. Copy the entire published `CoopPlayEOS` directory beside `Duskers.exe`. Keep the helper outside BepInEx's plugin directory. Leave the storefront's own libraries in place. SDK sources and published binaries stay out of source control.

The Windows helper now permits EOS lobby ownership transfers. It reports authenticated membership to Unity using per-lobby SHA-256 fingerprints and local indices. Device identifiers and native handles stay in the helper. Relay policy checks continue across every owner change. Verify actual owner selection, lobby departure, reconnection and relay type on distinct authenticated devices before distribution.

## Other platforms

The plugin uses the C bridge in this directory on non-Windows systems. Use CMake with `-DEOS_SDK=/path/to/SDK` and a matching native C SDK with `Include`, `Lib` and `Bin`. Build for the game process architecture. Place the bridge and EOS shared library on the game's loader path. This legacy bridge lacks the new membership and migration features. Use matching Windows helpers for private sessions with this version.

## Game client for Windows releases

The release maintainer sets up one dedicated EOS product, sandbox and deployment shared by Steam and Epic players. Use a player client with **User required** and the permissions needed for Connect device identity, lobbies and P2P. Check [Epic’s client policy guide](https://dev.epicgames.com/docs/epic-online-services/eos-fundamentals/client-and-client-policy/client-policy-guide). Never distribute a client with a trusted server policy.

Save the following as `game-client.ini` outside source control and supply it to the [release environment or local packager](../RELEASING.md#release-environment). All five fields are visible to anyone who downloads the build.

```ini
[EOS]
ProductId =
SandboxId =
DeploymentId =
ClientId =
ClientSecret =
```

The plugin loads the complete deployment from `CoopPlayEOS/game-client.ini` for hosting and joining. An unpackaged developer build without this file can use the same section in `BepInEx/config/ayayrom.duskers.coopplay.cfg`. A malformed bundle stops the connection before the plugin starts the helper.

The bridge uses [Connect device identity](https://dev.epicgames.com/docs/epic-online-services/eos-fundamentals/connect-interface/connect-reference), so use distinct devices for the live test. The code is an 80-bit random lobby ID. [Join via presence](https://dev.epicgames.com/docs/epic-online-services/multiplayer/lobbies-and-sessions/security-considerations) keeps it out of general searches. Presence publishing is disabled. Anyone with the code can occupy a lobby seat before the session password check. Share it privately.

The plugin checks [forced relays](https://dev.epicgames.com/docs/api-ref/enums/eos-e-relay-control) before starting the session. It uses one reliable ordered P2P channel, with a stream generation and fragment sequence per connection. LAN uses separate TCP code.

## Release checks still required

1. Run the offline check on Windows and verify the native bridge on other supported architectures. With the deployment configured, test device creation, repeat login, token renewal, lobby creation, teardown and rejoin.
2. Host on Steam and join on Epic, then reverse roles. Check the roster limit, incorrect passwords, a large resumed campaign, mandatory boarding and automatic reconnect during a mission.
3. Create a private lobby with **H** and copy its code with **P**. On another device, enter the password with **W** and the code with **J**. Check that both players see the same roster and admission status.
4. Confirm the negotiated connection type is relayed. Disable relay access in a controlled test and check that no peer address is contacted directly and no TCP listener starts. Restore access and verify reconnect or an explicit error.
5. Run a storefront build without Steamworks. Verify profile isolation, gameplay and saves. The local `--no-steam` fixture checks only the missing bindings.
