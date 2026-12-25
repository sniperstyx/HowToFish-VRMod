# How To Fish — VR Mod (`v1.1.0`)

> **Disclaimer:** This mod is made with AI. `v1.0.0` was created by **Google Gemini 4 Argon** via **Antigravity CLI**. The menu, UI and manual reloading rework in `v1.1.0` was done by **Claude Opus 5.6** via **Claude Code**.
>
> **A note from me:** *"I am aware that using AI won't make me a developer or coder, but I am just a warehouse worker doing a 10pm-6am night shift job for a slightly-above minimum wage pay. Hating on me and/or the tools used will not make you a better person either. AI is unfortunately, as much as it also disappoints me to say this, here to stay and it might not go away for a long time. Don't waste your time leaving a hate comment, ignore this repo entirely or just download the mod and play in VR and enjoy it. For any issues, open up a ticket and I'll try to get the issue sorted as soon as possible."*

---

## About the Mod

This mod brings full 6DOF Virtual Reality support to **How to Fish** — playable from start to finish in singleplayer and online multiplayer. You can physically cast your fishing rod, crank the reel by hand, drive the boat by grabbing the wheel and throttle, reload your guns by hand, swing knives or throw punches with your real arms, and play right alongside unmodded flatscreen friends or other VR players.

**Current Version:** `v1.1.0` — new menus, new UI and rebuilt manual reloading ([what changed](../../releases/tag/v1.1.0))

> **Heads up:** `v1.1.0` was tested in the real game with simulated headset and controllers, not on a physical headset yet. If a hand sits at a weird angle or something is hard to reach, please [open an issue](../../issues) and say which headset and controllers you use.

*(Note: All features, UI panels, and interactions in this mod are written from scratch in code on top of How to Fish itself — any other VR games mentioned below are strictly design inspirations for how certain mechanics or HUD layouts feel, with zero assets taken from any other game.)*

---

## How to Install

Every release `.zip` on the [**Releases**](../../releases) page lets you install the mod whichever way you feel most comfortable with: either with a one-click batch script, or completely manually by dragging and dropping three items yourself.

### Option A: One-Click Install (`Install-HowToFishVR.bat`)

If you just want to get into the game quickly without hunting down folders:

1. Download `HowToFish-VRMod-vX.Y.Z.zip` from [**Releases**](../../releases).
2. **Right-click** the `.zip` file and choose **Extract All...** so it's unpacked into a normal folder.
3. Open that folder and double-click **`Install-HowToFishVR.bat`**.
   - It automatically checks your Steam library folders to find *How to Fish* (or pops open a normal Windows folder picker if your game is stored somewhere custom) and copies the mod files in for you.
4. Start up **SteamVR**, **Quest Link / Air Link**, or **Virtual Desktop**, and launch **How to Fish** from Steam!

---

### Option B: Manual Step-by-Step Install (No Scripts Needed)

If you're skeptical about running `.bat` scripts from the internet — which is totally fair given what people run into online — you don't have to touch the installer script at all. Here is how to install it yourself in about 20 seconds:

1. Download `HowToFish-VRMod-vX.Y.Z.zip` from [**Releases**](../../releases) and open or extract it.
2. In **Steam**, right-click **How to Fish** in your library and click **Manage -> Browse local files**.
3. Open the inner **`How to Fish`** folder — the one that actually has **`How to Fish.exe`** inside it (for example: `...\Steam\steamapps\common\How to Fish\How to Fish\`).
4. From the `.zip`, drag and drop **only these 3 things** into that folder right next to `How to Fish.exe`:
   - **`BepInEx`** *(folder)*
   - **`doorstop_config.ini`** *(file)*
   - **`winhttp.dll`** *(file)*
   *(You can completely ignore or delete `Install-HowToFishVR.bat` and `Uninstall-HowToFishVR.bat`.)*
5. When you're done, your game folder should look like this:
   ```text
   How to Fish/
   ├── BepInEx/
   │   ├── core/                        (BepInEx 5.4.23.6 x64 mod loader)
   │   └── plugins/
   │       └── HowToFishVR/
   │           ├── HowToFishVR.dll       (The VR mod plugin)
   │           ├── HowToFishVRNative.dll (OpenXR + DirectX 11 VR bridge)
   │           └── openxr_loader.dll     (Official Khronos OpenXR loader)
   ├── How to Fish_Data/
   ├── doorstop_config.ini               (Tells BepInEx to load when the game starts)
   ├── winhttp.dll                       (Standard BepInEx loader file)
   └── How to Fish.exe
   ```
6. Start your VR headset runtime (SteamVR, Quest Link, Virtual Desktop, etc.) and launch **How to Fish** through Steam!

> **Want to verify what the script does?** You can right-click `Install-HowToFishVR.bat` and click **Edit in Notepad**. It's plain, readable text — it doesn't connect to the internet, doesn't change your Windows registry, and never touches your save files. All it does is copy `BepInEx\`, `doorstop_config.ini`, and `winhttp.dll` into your game folder.

### Playing in Flatscreen Mode or Uninstalling
- **Play on flatscreen temporarily without uninstalling:** Open `How to Fish\BepInEx\config\com.howtofish.vrmod.cfg` in Notepad and change `EnableVR = true` to `EnableVR = false`.
- **Uninstall manually:** Delete `winhttp.dll`, `doorstop_config.ini`, and the `BepInEx` folder from next to `How to Fish.exe`. Your save files are stored separately and won't be affected.
- **Uninstall in one click:** Run `Uninstall-HowToFishVR.bat`.

---

## What's in the Mod

- **Full OpenXR 6DOF Headset & Controller Support**:
  - Works with SteamVR, Meta Quest (Link, Air Link, and Virtual Desktop / VDXR), Valve Index, HTC Vive, PICO, and Windows Mixed Reality headsets.
  - Proper 3D stereo rendering, working red-dot sights, and a zoomed picture-in-picture lens on sniper scopes.
- **Menus Made for VR**:
  - Point at any menu with either controller and pull the trigger. Dragging sliders, scrolling lists and typing all work. **`B`** always goes one step back.
  - Menus stay put in front of you instead of following your head. If you turn away or walk off, a **Bring the menu here** button shows up.
  - A **VR settings** panel sits next to the main menu and the pause menu: manual or automatic reloading, reload hints, snap or smooth turning, main hand, seated or standing, HUD style, and recenter.
  - An **on-screen keyboard** pops up for save names, lobby IDs and chat, so you never have to reach for the real one.
  - The boat and waves behind the main menu are slowed down so you don't get motion sick before you're even in a game.
- **Wrist Menu**:
  - While playing, turn the **wrist of your free hand** (left, if you're right-handed) toward your face and look at it. Point at it with your other hand for **Pause menu**, **Journal**, **Reloading: Manual / Automatic**, **Drop item**, **Empty hands**, **Chat** and **Recenter view**.
  - It also tells you what your gun needs next while you're reloading.
  - Prefer less stuff floating around? Set **HUD: ON WRIST** and health, money and inventory move above your free hand, only visible when you look at it.
- **Physical Fishing & Boat Driving**:
  - Hold Left Trigger to open the bail, swing your arm forward to cast, and let go to send the line flying. You can physically crank the fishing reel with your off-hand (with little haptic clicks as you spin it) or hold Right Trigger to reel in, and pull the rod upward to help fight fish.
  - Grab the boat's steering wheel and throttle lever directly with your VR hands to drive around, or use the thumbstick and triggers if you prefer sitting back.
- **Manual Weapon Reloading (with an Automatic Option)**:
  - **Manual (on by default)** — inspired by VR shooters like *Pavlov VR* and *H3VR*. Guns don't reload themselves, you do it:

    | Gun | How to reload |
    | :--- | :--- |
    | **Pistol** | `X` drops the mag → grab a new one from your belt → push it in → pull the slide back and let go *(or press `X` to drop a locked slide)* |
    | **SMG** | `X` drops the mag → new mag from your belt → push it in → pull the bolt back |
    | **Assault rifle** | `X` drops the mag → new mag from your belt → push it in → pull the charging handle and let go |
    | **Sniper rifle** | `X` drops the mag → new mag from your belt → push it in → pull the bolt back, then push it forward |
    | **Shotgun** | `X` opens the barrels → grab shells from your belt → push them in → flick the gun up to close it *(or push the barrels up by hand, or press `X`)* |

    - You can also pull a magazine out by hand. If there's still a round in the chamber you keep it and don't have to rack the gun.
    - Your **belt** is anywhere around your waist or lower chest, so it works sitting down too. **Reload hints** show a spare mag there and a glowing dot on the part to grab next. Turn them off once you've got the hang of it.
  - **Automatic**: guns reload by themselves when empty, or when you press `X`, like on desktop. Switch any time on the wrist menu or in **VR settings**, even in the middle of a reload.
- **Real Melee & Punching**: in Manual mode, knives and fists need an actual swing of your arm. In Automatic mode the trigger works too.
- **Desktop Spectator HUD for Streaming & Recording**:
  - Inspired by how *Half-Life: Alyx* presents clean 2D info for people watching on a monitor — with a custom twist: the desktop window shows a crisp static 2D overlay (health, hunger/fullness, poison/fire warnings, hotbar & bait icons, ammo counter, money, and boss health) for Discord screenshares or OBS recordings without cluttering your VR headset lenses.
  - **Gaze Fade Twist**: Whenever you look directly at your in-game 3D UI (like your Wrist Menu, pause/shop screens, or floating HUD), the desktop overlay smoothly **fades out** so viewers aren't seeing duplicate UI, and **fades right back in** once you look back out at the world.
- **Natural Hands, VR Controller Prompts & Full Multiplayer**:
  - Properly aligned playermodel hands and finger curling, plus custom VR controller button icons instead of Xbox controller prompts.
  - **100% Multiplayer Compatible**: Join or host regular unmodded lobbies with flatscreen players with no issues. If other players in the lobby also have the VR mod installed, you'll automatically see each other's full two-handed 6DOF arm and finger movements too.

---

## VR Controls

| VR Control | What It Does |
| :--- | :--- |
| **Turn your free wrist toward your face** | **Open the wrist menu** *(while playing)* |
| **Point + Trigger (or `A`)** | Click, drag and type in menus |
| **Left Thumbstick** | Walk / Move • Steer boat |
| **Left Stick Click** | Sprint *(`Left Grip + Left Stick Click`: Push-To-Talk)* |
| **Right Thumbstick Left / Right** | Snap or smooth turn *(flips pages in the journal)* |
| **Right Thumbstick Up / Down** | Switch hotbar slot *(scrolls lists when pointing at a menu)* |
| **Right Stick Click** | `Tap`: Crouch • `Hold`: **Recenter view and height** *(also `F12`)* |
| **Main-Hand Trigger** | Shoot / Reel in / Draw bow / Eat *(also swings melee in Automatic mode)* |
| **Off-Hand Trigger** | Open bail & cast rod / Aim down sights / Boat reverse |
| **Swing your arms** | Slash a knife or punch |
| **Off-Hand Grip at your belt** | **Grab a magazine or shells** *(when the gun needs them)* |
| **Off-Hand Grip on the gun** | **Rack the slide, bolt or charging handle** • Pull the mag out • Hold the front of the gun with two hands |
| **Main-Hand Grip** | Grab the item you're reaching for *(when empty-handed)* • Grab boat wheel or throttle |
| **Left `X`** | Pick up / Interact • **Drop the mag / Open the shotgun** *(Manual)* • **Reload** *(Automatic)* |
| **Left `Y`** | `Tap`: Next hotbar slot • `Hold`: Empty hands • `Left Grip + Y`: Change bait / Inspect weapon |
| **Right `A`** | Jump |
| **Right `B`** | **Back / Close menu** • `Tap`: Drop item or release fish • `Hold + swing`: Throw • Exit boat |
| **Left Grip + Right `A`** | Open / Close the journal |
| **Left Grip + Right `B`** | Open / Close the pause menu |

*Left-handed? Set **Main hand: LEFT** in VR settings. Triggers, grips and the wrist menu swap sides; the `X` / `Y` / `A` / `B` buttons and thumbsticks stay where they are.*

---

## Version Numbering & Updates

Each update gets its own separate release on GitHub:
- **Small / Hotfix updates** go up by `+0.0.1` (`v1.0.0` -> `v1.0.1`).
- **Bigger feature updates** go up by `+0.1.0` (`v1.0.x` -> `v1.1.0`).
- Digits cap out at `9`, so after `v1.9.9` it rolls over to `v2.0.0`.

If you run into a bug or something feels off in VR, please [**open an Issue**](../../issues) with a quick description of what happened (and what headset/controllers you're on) and I'll try to get it sorted out as soon as I can!

---

## Building from Source (Optional)

If you want to compile the mod yourself instead of downloading the pre-built release `.zip`:
1. Install the **.NET 8+ SDK** and **Visual Studio 2022 C++ Build Tools** (x64).
2. Make sure *How to Fish* is installed on Steam (if your game isn't on `D:\SteamLibrary`, update `<ManagedDir>` inside `src/HowToFishVR/HowToFishVR.csproj` to point to your `How to Fish_Data\Managed` folder).
3. Run:
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\scripts\build_all.ps1
   ```
   That builds both the C++ OpenXR bridge and the C# BepInEx plugin and packages everything into `dist\HowToFish-VRMod-v1.1.0.zip`.
