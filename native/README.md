# Private play deployment

The Unity plugin targets .NET Framework 3.5. Its C entry points are built separately against Epic's native Online Services SDK. The SDK binaries, developer product and credentials are external dependencies. This source tree alone supports LAN and simulated relay tests.

## Build

Use a desktop EOS SDK with Connect Device ID, lobby ID overrides, JoinLobbyById, and forced P2P relays. Choose a library matching the **game process** architecture. The Windows Duskers fixture used for local tests is x86. A 64-bit-only SDK cannot be loaded into that executable.

For a Windows x86 build with CMake and Visual Studio C tools, run from CoopPlay

```powershell
cmake -S native -B obj/eos -A Win32 -DEOS_SDK="C:/path/to/SDK"
cmake --build obj/eos --config Release
```

Place `CoopPlayEOS.dll` and its matching `EOSSDK-Win32-Shipping.dll` beside the game executable. Keep the managed plugin in its ordinary BepInEx folder. Other platforms need their own compatible native build and loader path. Do not overwrite an existing storefront SDK with an incompatible version.

## Configure

Use a dedicated EOS product, sandbox and deployment shared by the Steam and Epic installations. Configure a game client policy for Connect, lobbies and P2P. Use only credentials intended for distribution in a game client. Keep developer accounts and administrative service credentials out of the game and source control.

Start the plugin once to create `BepInEx/config/ayayrom.duskers.coopplay.cfg`. With the game closed, set the five values in the `[EOS]` section.

```ini
[EOS]
ProductId =
SandboxId =
DeploymentId =
ClientId =
ClientSecret =
```

The bridge uses [Connect device identity](https://dev.epicgames.com/docs/epic-online-services/eos-fundamentals/connect-interface/connect-reference), so use distinct devices for the live test. The code is an 80-bit random lobby ID. [Join via presence](https://dev.epicgames.com/docs/epic-online-services/multiplayer/lobbies-and-sessions/security-considerations) keeps it out of general searches. Presence publishing is disabled. Anyone with the code can occupy a lobby seat before the session password check. Share it privately.

The plugin checks [forced relays](https://dev.epicgames.com/docs/api-ref/enums/eos-e-relay-control) before starting the session. It uses one reliable ordered P2P channel, with a stream generation and fragment sequence per connection. LAN uses separate TCP code. [Steam invitations](https://partner.steamgames.com/doc/api/ISteamFriends) carry only the join argument and lobby ID. The game owns Steam initialization and callback pumping.

## Release checks still required

1. Build and load the native bridge against the selected SDK on each supported architecture. Verify device creation, repeat login, token renewal, lobby creation, teardown and rejoin.
2. Host on Steam and join on Epic, then reverse roles. Check the roster limit, incorrect passwords, a large resumed campaign, mandatory boarding and automatic reconnect during a mission.
3. Test Steam invitations with the recipient in the main menu and with the game closed. Verify the code is prefilled and password entry remains local.
4. Confirm the negotiated connection type is relayed. Disable relay access in a controlled test and check that no peer address is contacted directly and no TCP listener starts. Restore access and verify reconnect or an explicit error.
5. Run a storefront build without Steamworks. Verify profile isolation, gameplay and saves. The local `--no-steam` fixture checks only the missing bindings.
