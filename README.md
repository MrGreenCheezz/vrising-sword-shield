# Sword and Shield (SwordShield) for V Rising

A two-part mod (server + client) for V Rising on BepInEx IL2CPP. It adds two new weapon types:

- **Sword and shield** — a sword in the right hand and a shield on the left arm, with its own animations, a parry
  and a shield bash.
- **Throwing axes** — axes you throw, and they come back to you.

Every weapon is a copy of one of the game's own items under a new id: sword and axe models, durability and level are
taken from the game's weapon of the same tier. Shields, icons and animations are the mod's own.

Version: 0.12.2.

In-game names and descriptions are in Russian.

## Weapons

### Sword and shield

| Tier | Weapon | Keys |
|---|---|---|
| T03 | Copper sword and shield | LMB, Q |
| T04 | Merciless copper sword and shield | LMB, Q |
| T05 | Iron sword and shield | LMB, Q, E |
| T06 | Merciless iron sword and shield | LMB, Q, E |
| T07 | Dark silver sword and shield | LMB, Q, E |
| T08 | Sanguine sword and shield | LMB, Q, E |
| T06 | Ancestral sword and shield | LMB, Q, E, random properties |
| T08 | Ancestral sword and shield (greater) | LMB, Q, E, random properties |
| T08 | "Bone Guardian" (legendary) | LMB, empowered Q and E |

- **LMB** — three sword strikes in a row.
- **Q "Parry"** — one second of block to the front: strikes and projectiles are stopped, a melee attacker is stunned.
- **E "Shield Bash"** — a dash with a strike, and a barrier for a few seconds.
- Attack power is slightly lower than the game's sword of the same tier, but the weapon adds health.
- With "Bone Guardian" the parry heals and sends projectiles back at the shooter, and the dash is covered by the
  shield.

### Throwing axes

| Tier | Weapon | Keys |
|---|---|---|
| T01 | Bone throwing axes | LMB |
| T02 | Reinforced bone throwing axes | LMB |
| T03 | Copper throwing axes | LMB, Q |
| T04 | Merciless copper throwing axes | LMB, Q |
| T05 | Iron throwing axes | LMB, Q, E |
| T06 | Merciless iron throwing axes | LMB, Q, E |
| T07 | Dark silver throwing axes | LMB, Q, E |
| T08 | Sanguine throwing axes | LMB, Q, E |
| T06 | Ancestral throwing axes | LMB, Q, E, random properties |
| T08 | Ancestral throwing axes (greater) | LMB, Q, E, random properties |
| T08 | "Crimson Whirl" (legendary) | LMB, empowered Q and E |

- **LMB "Axe Throw"** — the axe flies straight and, after a hit, comes back in an arc. Catch it and the next throw
  has no cooldown and deals more damage (stacks up to 5 times).
- **Q "Barbed Throw"** — the axe sticks in the target for 5 seconds and makes it bleed, then comes back. The stuck
  axe is visible in the target.
- **E "Rip Out"** — a hop back; every stuck axe is torn out, the target takes a hit and is slowed.
- With "Crimson Whirl" a stuck axe sets the target on fire, and a torn-out axe gives one heated throw.

## How to get them

The recipes sit in the game's own stations and unlock the same way as the game's sword recipe (for sword and shield)
or axe recipe (for throwing axes) of the same tier: copper, iron and dark silver come with the station, "merciless"
and sanguine ones need the same research as the game's weapon.

| Tier | Station | Sword and shield | Throwing axes |
|---|---|---|---|
| T01 | Simple Workbench | — | 16 bones |
| T02 | Simple Workbench | — | bone axes, 4 planks, 128 stone |
| T03 | Simple Workbench | 16 copper ingots, 8 planks | same |
| T04 | Simple Workbench | copper sword and shield, 2 crude sapphires, 12 whetstones, 4 leather | copper axes, 2 crude rubies, 12 whetstones, 4 leather |
| T05 | Smithy | 12 iron ingots, 8 planks | same |
| T06 | Smithy | iron sword and shield, 1 sapphire, 4 greater blood essences, 4 reinforced planks | iron axes, 1 ruby, 4 greater blood essences, 4 reinforced planks |
| T07 | Anvil | 12 dark silver ingots, 8 reinforced planks, 1 primal blood essence | same |
| T08 | Anvil | the T07 weapon, 1 flawless sapphire, 12 gold ingots | the T07 weapon, 1 flawless ruby, 12 gold ingots |
| Ancestral T06 | Smithy | the T06 weapon, 4 sapphires, 12 greater blood essences | the T06 weapon, 4 rubies, 12 greater blood essences |
| Ancestral T08 | Anvil | the T08 weapon, 4 flawless sapphires, 4 primal blood essences, 12 gold ingots | the T08 weapon, 4 flawless rubies, 4 primal blood essences, 12 gold ingots |
| Legendary | Anvil | the ancestral T08 weapon, 8 onyx tears, 8 primal blood essences | same |

The T01–T08 recipes repeat the game's recipes (materials, time). The prices of ancestral and legendary weapons are
the mod's own: the game has no recipes for such weapons. Every recipe is written in the weapon files
(`Shared/Packs/*.json`, section `recipe`) and can be changed there.

## Installation

Requires BepInEx (IL2CPP) for V Rising, and VampireCommandFramework on the server.

- Server: put `SwordShield.dll` into the server's `BepInEx/plugins`.
- Client: put `SwordShieldClient.dll` into the game's `BepInEx/plugins`. Every player needs the client part: without
  it the game does not know the mod's items.

The two parts must be the same version: on start both write a fingerprint of the weapon files to the log, and the two
must match.

A world that already holds the mod's weapons may not load without the mod. Back up the world before installing and
before removing it.

## Commands

Admin-only commands (for debugging):

- `.ss give <what>` — put a weapon into the bag: `3`–`8`, `a6`, `a8`, `u` for sword and shield; `ax1`–`ax8`, `axa6`,
  `axa8`, `axu8` for throwing axes.
- `.ss flash [N | set N | set 0]` — pick the effect shown when an axe is caught.

For every player: `.ss info` — a short help.

## Client settings

The file `BepInEx/config/local.swordshield.client.cfg`, re-read while playing:

- `[Look]` — animations, stance, whether the shield is shown.
- `[Shield]` — size and place of the shield on the arm.
- `[StuckAxe]` — the axe stuck in a target: height, offset, tilt, how deep it sits; `BladeOut` turns it the other
  way round.

## Building

```
dotnet build SwordShield.Server.csproj -c Release -p:ServerDir="X:\path\to\server"
dotnet build SwordShield.Client.csproj -c Release -p:ClientDir="X:\path\to\VRising"
```

The projects build without NuGet: BepInEx and the generated game assemblies (`BepInEx/interop`) are referenced from
the server and game folders. Output: `bin/Server/SwordShield.dll` and `bin/Client/SwordShieldClient.dll`.

## Layout

- `Shared/` — common to both parts: copies of items and abilities, weapon files (`Packs/*.json`), recipes.
- `Server/` — returning axes, reflected projectiles, commands, self-tests (`SWORDSHIELD_SELFTEST`).
- `Client/` — the shield on the arm, animations, icons and names, the axe in a target; `Client/Assets` — icons and
  shield models.
- `web/` — a page for fitting the shield and the animations.
- `tools/` — preparing shield models (Blender).
- `docs/JOURNAL.md` — the development journal by version (in Russian).

## License

MIT, see `LICENSE`. The bundled three.js in `web/vendor/three` keeps its own license. V Rising and its assets belong to
Stunlock Studios; this mod ships none of the game's files.
