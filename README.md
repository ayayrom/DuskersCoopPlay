# CoopPlay

Play a **Duskers** campaign with up to four players on Windows. Fly different drones at the same time, each with your own map and cameras. Everyone can repair and equip the fleet. The host handles travel, boarding, extraction and saves.

**Experimental.** Tests so far have run on one PC. Multiplayer across separate PCs and live host transfers still need verification.

## Install

1. Close **Duskers 1.205**. Install **BepInEx 5 x86** and [set its entry point](INSTALL.md#configure-bepinex) to `Type = MonoBehaviour` before launching. The default `Type = Application` can crash Duskers while loading DuskersAPI.
2. Download the Windows ZIP from [Releases](https://github.com/ayayrom/DuskersCoopPlay/releases). Extract `BepInEx/` and `CoopPlayEOS/` beside `Duskers.exe`. The ZIP includes DuskersAPI.
3. Launch Duskers and open **Online Play** from the main menu with **F9** (or **F10** if F9 is taken).

Matching builds and gameplay mods are recommended. Different Duskers, DuskersAPI or gameplay mod versions and missing mods trigger crew chat warnings when you join. Shared mods with the same version still need matching content and settings. A different CoopPlay protocol prompts a warning on the guest's screen and login continues. Incompatible packet formats can still cause disconnects or sync issues.

Upgrading? Back up your saves and follow the [upgrade instructions](INSTALL.md).

## Connect

### Private online

The Windows ZIP for 0.12.1 and later includes everything needed for lobby codes. Open **Online Play** on each PC. Private online is selected by default. You can leave your name and password unchanged.

- **Host** — Press **H** to create the lobby, then **P** to copy the code. Share it privately with your crew.
- **Guests** — Press **J** and enter the 20-character code.

CoopPlay signs in automatically on each device. There’s no Epic account, configuration file or port forwarding to set up. **N** changes your name. For a password, everyone enters the same one with **W** before connecting.

PCs on the same Wi-Fi can use a private code. Two copies running under the same Windows account on one PC share a player identity. To play together on one PC, switch both games to **LAN / Direct** and keep the default address `127.0.0.1`.

### LAN or private VPN

LAN works independently of the online service. Use a trusted network because the connection is unencrypted.

1. Press **L** to switch to **LAN / Direct**.
2. On every PC, press **A** and enter the host's LAN or VPN IPv4 address. Leave the port at `27835`. The default address `127.0.0.1` only works on the same computer.
3. The host presses **F5**. Guests press **F6**.

## Start playing

The host can close or reopen the lobby with **O**. Once everyone's in, press **S** to start a new campaign in the Nursery. Every new campaign starts with the four guided ships. Press **R** to resume the displayed save or **C** to switch saves. Older campaigns keep their original opening.

New campaigns use upgrade history from games hosted on this computer, including completed campaigns. Under the default Duskers rules, you start with Motion until you use it, then Stealth until you use it. Interface is also guaranteed until first use. After that, Duskers rolls from discovered upgrades, so repeats are possible. Gather, Generator and Tow remain standard equipment. Solo saves and games you only joined stay separate.

- **Pilot a drone** by selecting it. If someone else is flying it, try moving to join the queue. Switch drones or enter schematic view to give up control.
- **Chat** with **F4** in the lobby, on the map or during boarding. In a mission, type `say I found a generator`.
- **Check who's flying** with `coop pilots`. If your game falls out of sync, type `coop sync`.

[Command reference](COMMANDS.md) · [Source guide](src/README.md) · [Build and release](RELEASING.md) · [Test results](PROGRESS.md)
