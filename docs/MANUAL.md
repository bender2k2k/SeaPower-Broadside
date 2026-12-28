# Broadside — fighting under sail

Source code: https://github.com/bender2k2k/SeaPower-Broadside

**Version 0.5.10** · a BepInEx plugin for Sea Power · needs a loader (**Keel**, or **Anchor Chain**) and **Sailing** · works with **Boarding Parties**

Sea Power's AI was written for missiles and turrets. It points the bow at the enemy and fires. A ship of 1805 has
almost no guns that fire ahead. Her guns are in two long batteries, one on each beam, and she must turn her side to the
enemy to use them. Broadside teaches the game how such a ship fights. She closes with the enemy and turns abeam to
fight her. She chooses her ammunition, rakes when she gets the chance and keeps her station in a line of battle. When
she is beaten, she strikes her colours.

The plugin contains no ships. Ships come in separate mods; the first is **Hearts of Oak**.

---

## 1. What it does

### The fight abeam
A **broadside ship** is any ship whose gun batteries fire on the beam: a weapon system whose firing arc is centred
between 45° and 135° from the bow.

- **The AI** goes for the nearest known enemy ship within `AiSearchNm` (15 nm), when its weapons are free.
- **Your ships** do the same when you order an attack with a gun battery or with the weapons list.

Then the tactics take the helm:

1. **Outside `ApproachRangeM` (1200 m)** she steers to come up alongside the enemy.
2. **Inside it** she steers to bring the enemy abeam on the side whose battery is loaded. She uses the other battery
   when that one is empty and the other is ready.
3. **At `BattleRangeM` (300 m)** she holds the enemy abeam. She shortens sail when she is too close and makes sail when
   she is too far.
4. **Raking.** When the enemy is in stays, wearing or slow, or when we are already near her fore-and-aft line, she
   crosses her bow or stern.

All steering goes through Sailing's helm. A heading inside the wind's dead arc becomes close-hauled on the tack she is
on, so she never asks for a course she cannot sail. Sailing decides whether to tack or to wear.

**The player stays in charge:**
- If you change the telegraph while the tactics fight your ship, the speed is yours from then on.
- The right-click menu has **Helm in action: captain's**: the tactics then only fire, and you steer.
- When you take the helm yourself (a course order), the tactics stand aside for that target.

### Collision avoidance
The game's collision avoidance kept sailing ships hundreds of metres apart and made close action impossible. It is
**off** for broadside ships. You can switch it back on for one ship from her menu.

### Rounds
Every gun has four rounds:

| Round | What it does | AI uses it |
|---|---|---|
| **Ball** (normal shot) | Damages the hull, the guns and the men. Longest reach. | Beyond the other rounds' ranges |
| **Double shot** | Two balls in one charge. Twice the weight of metal, short reach. | Under `DoubleShotM` (350 m) |
| **Chain shot** | Two half-balls on a chain. Hits on masts, yards and sails count `ChainRigFactor` (×5) times. | Against a ship under sail, under `ChainShotM` (600 m), for a captain who prefers it (`ChainChance` 0.5) |
| **Grape shot** | A bag of small balls. Puts men down (`GrapeMen`: 7 for an 18-pdr hit, scaled by the square root of the calibre), does not harm timbers, never starts a fire. | Under `GrapeShotM` (300 m), for a captain who prefers it (`GrapeChance` 0.4) |

- **The weapons list** shows **one entry per calibre** ("32 pdr", "24 pdr"…), not one per round.
- **Choosing a round**: right-click the entry and pick Normal, Double, Chain or Grape shot (the loaded one is ticked).
  Batteries already firing change to the new round at once.

### Gunnery by eye (0.4.7)
- **Trajectories from the range tables.** Each round's muzzle velocity and greatest reach are fitted to the range
  tables of the period by calibre: long guns reach = 1428 × w^0.2465 m at 485 m/s (a 32-pounder: point blank 400 yards,
  1,200 yards at 2°, 1,500 at 3°); carronades and Spanish obusiers 1204 × w^0.2036 m at 300 m/s; double shot ×0.72 speed
  and ×0.57 reach, chain ×0.75 / ×0.54, grape ×0.79 / ×0.40. The calibre comes from the round's name.
- **Laying by eye.** For each broadside of a deck the gunners misjudge the range by a common error
  (`RangeEstimateError`, 20 %), and every gun is laid (`LayErrorDeg`) and trained (`TrainErrorDeg`) with its own error.
  At 300 m most shots hit; at a mile, few.

### Merchantmen (0.4.7)
A sailing ship with no guns on the beam is a merchantman. With an armed enemy within 9 km she crowds sail and runs
away from her, as near as the wind lets her; she strikes when she is hit (75 % after each burst) or when the enemy is
within 450 m (60 % every 30 s). A struck merchantman is a prize, like a beaten warship.

### Raking
A hit that comes in within `ArcDeg` (20°) of the target's fore-and-aft line sweeps her decks from end to end:

- over the stern, it does ×`SternRakeFactor` (3) damage;
- over the bow, ×`BowRakeFactor` (2).

### Penetration (0.5.2)
Round shot is judged against the side it strikes (`Penetration.cs`):

- **The ball:** oak penetrated P = 42 x (D / 6.4) x (v / 459)^1.7 inches, D the ball's diameter in inches, v its striking
  velocity, which falls as exp(-k x range) with k = 6.1e-4 x 6.4 / D per metre. Fitted on the period figures: a
  32-pounder 42 in at 100 yards and 31.5 in at 400; an 18-pounder nearly 30 in at 400 and over 12 in at 1,000.
- **The side:** `SideInches` in her [Sail] profile, or 0.9 x displacement^0.4 inches (a 74 about 22, a frigate 14-16,
  a sloop 9-10, a schooner 6-7), x0.75 for an unarmed merchantman; each hit takes x0.6-1.15 of it (a port lid, a wale).
- **The outcome** (multiplies the game's hull damage and the men down):

| Outcome | Hull | Men |
|---|---|---|
| Stuck in the timbers (P < side) | `StuckHull` 0.08 | 0.25 |
| Through her side (up to 2.5 x side) | `ThroughHull` 0.35 | 1 |
| Through and through | 0.35 + 0.2 x (ratio - 2.5), at most 1.2 | 1.2 |
| Grape and canister | `GrapeHull` 0.03 | 1.6 - range/250 m, 0.15-1.5 |

- Men down also x sqrt(men per metre of her length / 8), between 0.5 and 1.5: a crowded ship suffers more.
- Raking: the full factor on the men, its square root on the hull.
- Rounds named `*_rocket_*` (Congreve rockets): `RocketFireChance` (0.4) of setting the target afire, one man down.
- The log shows the first hits of each kind: `<ship>: <round> through her side (24 in of oak against 15, 420 m)`.

### Casualties and the gun crews
With Sailing, each hit puts men down: a ball about 1.5 men, a double shot 2.5, chain 0.6 and grape 7, each scaled by
the square root of the calibre over 18. A raking hit multiplies this too.

Casualties are drawn by chance, so small calibres hurt from the first hit. A 12-pounder ball puts down one or two men,
not zero.

The time to reload a broadside depends on three things:

- **The crew's training:**

  | Green | Trained | Seasoned | Veterans | Ultra |
  |---|---|---|---|---|
  | ×1.8 | ×1 | ×0.85 | ×0.75 | ×0.6 |

- **The damage she has taken:** up to ×1.8.
- **The men left:** once a fifth of the crew is down, the guns are served more slowly.

### Fire and the magazine
- **Fires.** The game gives every projectile hit a 20 % chance of fire. Round shot keeps only `FireChance` (0.06) of
  that, about one hit in 80; grape never starts a fire.
- **The magazine.** A severe fire left burning for `MagazineFireMinutes` (3) game minutes threatens the powder. The
  captain is warned, and from then on, every 30 s, `MagazineChance` (0.06) that she blows up, like L'Orient at the Nile.
- **Flooding it.** The menu item **Flood the magazine** removes the danger, and the powder with it. An AI captain may
  order it.

### Striking the colours
**AI ships.** After every broadside she receives (a burst of hits, then a lull of 6 s), the AI captain weighs her state:

- s = 0.6 × hull damage + men down + 0.12 per mast lost + being raked + fire + magazine threatened ± crew experience.
- Above `StrikeThreshold` (0.25) she may strike, with probability (s − threshold) × 1.2, at most 50 %.

A ship that strikes passes to the side of the ship that beat her. She has no crew of her own to work her, because her
people are now prisoners. Her guns are silent and her canvas comes in.

She also **hoists her captor's colours**: the material of the captor's `Flag1`. This is less historical than hauling
hers down, but at a glance you can see whose she is now.

**Your ships** never strike on their own. Their menu has **Strike the colours** (to the nearest enemy).

With **Boarding Parties**, ships can also be taken by boarding. A prize crew put aboard can sail her away.

### Line of battle
A line is one of the game's formations, with the ships keeping station astern of the leader.

- **Speed.** The leader signals the speed: every ship repeats her telegraph. A ship astern of her station sets one
  notch more, and one ahead one notch less. An AI leader sails at the "8 knots" notch, keeping some canvas in hand, and
  shortens sail when a ship astern has fallen out of station.
- **Turns.** How the line turns is chosen from the leader's menu (**Line turns**):

  | Mode | What the line does |
  |---|---|
  | **Succession** (default) | Every ship follows the leader's wake and turns where she turned. Line ahead stays line ahead. |
  | **Together** | Every ship turns at once to the leader's heading. The line becomes a line of bearing. |
  | **Formation** | The game's own station-keeping: each ship makes for her station, cutting corners. |

### The captain's view and the telescope (0.5.10)
On a sailing ship the optical view key (**Z**) puts you on the quarterdeck, in the captain's place:
- **First, his own eyes.** No mask, no instruments: the deck, the crew and the rigging around you, the sea beyond. Drag
  with the left mouse button to look about, down at the deck as well. The view turns with the ship.
- **Wheel up: the telescope**, 10x and then 20x: a round field with a brass rim. **Wheel down** goes back to his eyes.
- **Z** again leaves the view.

Only sailing ships have it, and only your own: there is no view, naked eye or telescope, from the deck of an enemy or a
neutral under sail. A prize is yours from the moment she strikes. A modern ship in the same mission keeps her own binoculars. *Amerigo Vespucci* has the
captain's view and then her binoculars; the triremes have the trierarch's eyes only.

Settings, in the `[View]` section of the configuration: `CaptainView` (off: the telescope at once, as before),
`CaptainFov`, `CaptainHeightM`, `CaptainTurnsWithShip`.

### Sea mortars and red-hot shot (0.5.0)
- **Rounds**: `<prefix>_<shell|carcass>_<bore>in` (for example `gra_shell_13in`). The weapons list shows one entry per
  mortar ("13-in mortar"); right-click it for **Shell** or **Carcass**. Mortars already in action change round at once.
- **Range table**: elevation fixed at 45 degrees, range set by the charge. From the ini's `MaxRange` Broadside builds
  80 rows from the least charge (560 m) to the full one, each with its muzzle velocity and time of flight
  (Falconer 1780: 612 yd in 12 s, 2,057 yd in 22 s, 3,821 yd in 30 s for the 13-inch). No shot outside the table.
- **Fall of shot** (replaces the game's CEP for mortars): first estimate 10 % off (sigma); after each shell 60 % of the
  error is left; judged anew if target or mortar move more than 60 m; 4 % scatter in range and 1 degree in line;
  +50 % scatter per knot under way; against a moving ship the lead is 50 % off; 15 % burst in the air.
- **Aboard**: a shell puts down 6 men (13-inch, scaled by bore^1.5) and may start a fire; give it `Penetration=Heavy`
  to go through the decks. A carcass sets the ship on fire in 80 % of hits.
- **Red-hot shot**: rounds `<prefix>_hot_<cal>pdr` (shore batteries with a furnace) start a fire in 35 % of hits,
  besides the game's roll. Shown as "Hot shot".
- **Modern towns** (0.5.1): in a mission with sailing ships the city autogen of the terrain is switched off for that
  mission only (`[Scenery] NoModernTowns`).

### Fireships and explosion vessels (0.5.4 - 0.5.6)
- A ship whose fire room (a weapon system) holds a **train** - a round named `*_fireship_*` - is a fireship; a train
  named `*_fireship_explosion*` makes her an explosion vessel. Usually a loadout of her own ("Fireship").
- **Aiming:** choose the train in her weapons list. On the map a yellow curve shows where she can be when she takes
  fire and a red one where she blows up, from the wind and her sailing (circles at her present speed without
  Sailing 0.5.11). Right-click an enemy ship (she leads a moving target) or any point of the sea.
- **The run:** all sail, no more helm or telegraph for you. She takes fire after `FuseS` (45 s), grapples a ship she
  touches (`ContactM` 45 m), sets fire to ships within `SpreadM` (90 m) and blows up after `BurnS` (300 s), damaging
  everything within `BlastM` (150 m) with `BlastPower`. Her people leave her when she is lit (Sailing 0.5.11).
- **Explosion vessel:** fuse 180 s, blaze 20 s, blast 250 m, power 80.
- **Cease fire** before she is alight puts the train out and gives her back to you.
- **AI:** brings its fireship toward the enemy and lights it within about 300 m; its other ships keep clear of a lit one.
- Per-ship values in `[Fireship]` / `[Explosion]` of her ini: `FuseS`, `BurnS`, `SpreadM`, `ContactM`, `BlastM`, `BlastPower`.

### The prize court (0.5.3)
In Task Force Mode campaigns the game lets a mission give the player ships (`JoinTaskForce=True`). Under sail only a
real prize joins: an enemy that struck or was carried by boarding. One that was not taken stays the enemy's, and a ship
of yours that the enemy took is lost. In the next missions a prize flies her new owner's colours.

### Messages and the log
The plugin tells you what your ships are doing, for example "Broadside: closing Redoutable", rounds changed, raking
hits and fires near the magazine. With `VerboseLog`, `BepInEx\Broadside.log` records every ship's tactics every 10 s.

### Right-click menu of your broadside ships
- What she is doing, and against whom
- Under **Ship > Assists** (0.4.9, shared with Sailing): Helm in action: automatic / captain's; Collision avoidance: off / on
- Line turns: Succession / Together / Formation (on the leader of a line)
- Flood the magazine (lose the powder)
- Strike the colours

---

## 2. Settings
File: `BepInEx\config\com.silvio.seapower.broadside.cfg`, written at the first start.

| Section | Key | Default | Meaning |
|---|---|---|---|
| Tactics | BattleRangeM | 300 | Range kept abeam once alongside (m) |
| Tactics | ApproachRangeM | 1200 | Inside: bring the enemy abeam; outside: come up alongside (m) |
| Tactics | AiSearchNm | 15 | An AI ship goes for the nearest known enemy within this range (nm) |
| Ammunition | DoubleShotM | 350 | AI: double shot under this range (m) |
| Ammunition | ChainShotM | 600 | AI: chain shot against a ship under sail under this range (m) |
| Ammunition | ChainChance | 0.5 | AI: chance that a captain prefers chain shot |
| Ammunition | ChainRigFactor | 5 | Chain shot: rig damage × this |
| Ammunition | GrapeShotM | 300 | AI: grape under this range (m) |
| Ammunition | GrapeChance | 0.4 | AI: chance that a captain prefers grape at close range |
| Ammunition | GrapeMen | 7 | Grape: men down per hit of an 18-pdr |
| Raking | SternRakeFactor | 3 | Damage of a hit over the stern |
| Raking | BowRakeFactor | 2 | Damage of a hit over the bow |
| Raking | ArcDeg | 20 | A shot within this angle of her fore-and-aft line rakes her |
| Fire | FireChance | 0.06 | Share of the game's fire rolls kept by round shot |
| Fire | MagazineFireMinutes | 3 | A severe fire burning this long threatens the magazine |
| Fire | MagazineChance | 0.06 | Chance every 30 s that the fire reaches the powder |
| Surrender | StrikeThreshold | 0.25 | Morale score above which an AI ship may strike |
| Gunnery | HistoricalBallistics | true | Trajectories from the range tables |
| Gunnery | RangeEstimateError | 0.2 | Range misjudged per broadside (share of the range) |
| Gunnery | LayErrorDeg | 0.8 | Elevation error of each gun (deg) |
| Gunnery | TrainErrorDeg | 1.0 | Training error of each gun (deg) |
| Gunnery | VolleyGapS | 8 | A pause this long starts a new broadside (s) |
| Gunnery | MuzzleVelocityFactor / ReachFactor | 1 | Scale the tables |
| Fire | HotShotFireChance | 0.35 | Chance that a red-hot shot sets the ship on fire |
| Mortars | ElevationDeg | 45 | Fixed elevation of sea mortars |
| Mortars | Gravity | 7.77 | Fits Falconer's table: range = g/2 x time of flight squared |
| Mortars | MinRangeM | 560 | Range of the least charge; no shot inside it (m) |
| Mortars | RangeEstimate | 0.10 | Error of the first estimate of the range (share) |
| Mortars | Correction | 0.6 | Share of the range error left after each shell |
| Mortars | RerangeM | 60 | Target or mortar moved this far: the range is judged anew (m) |
| Mortars | RangeScatter / TrainErrorDeg | 0.04 / 1.0 | Scatter of each shell along / across the line of fire |
| Mortars | UnderWayFactor | 0.5 | Extra scatter per knot of the bomb vessel above half a knot |
| Mortars | LeadError | 0.5 | Against a moving target: error as a share of her run during the flight |
| Mortars | EarlyBurst | 0.15 | Share of shells bursting harmlessly in the air |
| Mortars | ShellMen | 6 | Men down from a 13-inch shell bursting aboard (x bore^1.5) |
| Mortars | CarcassFireChance | 0.8 | Chance that a carcass sets the ship on fire |
| Penetration | On | true | Judge round shot against the thickness of her side |
| Penetration | Factor | 1 | Scales the oak a ball goes through |
| Penetration | StuckHull / ThroughHull / GrapeHull | 0.08 / 0.35 / 0.03 | Hull damage (share of the game's) |
| Penetration | RocketFireChance | 0.4 | Chance that a rocket hit sets the target afire |
| Scenery | NoModernTowns | true | Hide the game's modern towns in missions with sailing ships |
| Debug | VerboseLog | true | Tactics of every ship to `BepInEx\Broadside.log` |

---

## 3. For modders: making a ship fight with Broadside

Broadside needs nothing of its own in your files. It recognises a ship by what she carries. A ship that follows the
points below fights abeam, uses the four rounds and strikes when beaten. Hearts of Oak is a complete example
(`vessels/gbr_bellona.ini` is the simplest).

### 3.1 The ship must sail
Give her a `[Sail]` profile (see Sailing's README). Broadside steers through Sailing's helm and uses Sailing's numbers:
the wind, the dead arc, her best speed and the crew count (`Complement`). Without the crew count there are no
casualties.

### 3.2 Batteries on the beam
Make one weapon system per calibre and per side. Its firing arc must be centred on the beam (45°–135° either side):

```ini
[WeaponSystem1]  #32-pdr battery, starboard
Type=Gun
SystemName=XYZ_Gun_32pdr
Mount=Dummy
MountPosition=0,0.08,0.02
IsMountRotatable=True
ContainerBase=Dummy
NumberOfGuns=15
Gun1=Gun_L_S_1
...
Gun15=Gun_L_S_15
AreContainersRotatable=False
FiringArcs=60,120              ; port side: -120,-60
ElevationArc=-8,10
EngageOnlyInsideArc=True
AssociatedMagazine=Magazine_32pdr_S
FireProbability=3
ExplosionProbability=0
ExplosionPower=0
```

- **Guns.** Each `GunN` is a submodel: one barrel object whose local +Y points out of the port. The game fires from it.
- **`systems/weapons.ini`.** Give the system `FireSequential=True`, for a rolling broadside, and the `ReloadTime` of a
  trained crew. Broadside scales the reload with training, damage and men.

### 3.3 The four rounds, by name
Rounds are recognised **by the file name**: `<prefix>_<ball|double|chain|grape>_<calibre>pdr`, for example
`xyz_ball_32pdr`, `xyz_chain_32pdr`.

- **The calibre.** The digits before `pdr` give the calibre used for casualties. A prefix is allowed:
  `xyz_ball_obus24pdr` is a 24-pdr howitzer, listed apart from the 24-pdr long guns.
- **The magazine.** Each battery's magazine carries the four rounds:

```ini
[Magazine_32pdr_S]
NumberOfAmmunitionTypes=4
Ammunition1=xyz_ball_32pdr
Ammunition1_Count=600
Ammunition2=xyz_double_32pdr
Ammunition2_Count=150
Ammunition3=xyz_chain_32pdr
Ammunition3_Count=150
Ammunition4=xyz_grape_32pdr
Ammunition4_Count=150
ModuleType=SmallMagazine
FireProbability=5
ExplosionProbability=0          ; the magazine explosion is Broadside's (fire left burning)
ExplosionPower=0
```

The ammunition file is an ordinary projectile:

- `Mass`, `MuzzleVelocity`, `MaxRange`, `Power` and `Penetration` as for any gun.
- `WarheadType=1` (solid shot, no shell burst).
- Remember that the game fits gravity so that `MaxRange` is reached at 45°. Use `GravityFactor` to give the true
  reach of a flat trajectory.

**Rough values we use:**

| Round | Mass | Velocity | Range | Power |
|---|---|---|---|---|
| 32-pdr ball | 14.5 kg | 480 m/s | 2000 m | 2.6 |
| 32-pdr double | 29 kg | 340 m/s | 650 m | 4.4 |
| 32-pdr chain | 14.8 kg | 360 m/s | 600 m | 0.8 |
| 32-pdr grape | 15 kg | 380 m/s | 400 m | 0.15 |

### 3.4 Colours, magazine, view
- **Captor's colours.** Name the flag submodel `Flag1`. The captor's flag material is copied onto the prize.
- **The magazine explosion.** It uses `[Particles] MagazineExplosionEffect=` of the unit ini (default: the game's
  ammunition-ship explosion).
- **The captain's place.** For the ships of Hearts of Oak, its companions, *Amerigo Vespucci* and the triremes it is in the
  plugin. On any other ship with a `[Sail]` section it is two metres before the submodel named `Crew_helm`, whose origin
  must be on the deck at the wheel. A ship without that part goes straight to her optical views.
- **The telescope.** It is shown on sailing ships only. Add an optical view whose file name contains `spyglass` and point the unit's `[OpticalView]` to
  it. With Broadside the view gets the telescope mask; without it, the periscope's round mask.

```ini
; optical_views/xyz_spyglass.ini
[General]
DisplayName=Telescope
OverlayTexture=ui/hud/periscope
FOVs=5.0,2.6
Labels=TELESCOPE 10x,TELESCOPE 20x
```

### 3.5 Boarding (optional)
For boarding, add Boarding Parties' grappling hooks:

- a weapon system `SystemName=BP_Grapples` of `Type=Missile`;
- a magazine with `Ammunition1=grappling_hooks`.

See the Boarding Parties README. While a ship is boarding, Boarding Parties steers her and Broadside stands aside.

### 3.6 What Broadside changes in the game for these ships only
- Collision avoidance is off unless switched on from the menu.
- The game's "turn the ship to bring the weapon to bear" is replaced by the tactics.
- Formation keeping and attack manoeuvres go through the sailing helm.
- In a line, the game's station-keeping speed orders are replaced by the leader's signals.

Ships without beam batteries are not touched.

---

## 4. Installation
1. Subscribe to **Keel** (or **Anchor Chain**), **Sailing** and **Broadside**. In the Mods menu enable Broadside **below the
   loader and Sailing**, then restart the game fully.
2. Subscribe to a ship mod that uses it, such as **Hearts of Oak**. **Boarding Parties** is optional.

## 5. Version history
- **0.5.10** the captain's view: Z on a sailing ship shows the sea from the quarterdeck with the naked eye, and the wheel takes
  up the telescope. The telescope is for sailing ships only.
- **0.5.9** allied squadrons of several nations keep their own flags. The prize colours, meant for ships taken in a Task
  Force campaign, were also being hoisted in single missions: every ship of the player's side whose nation differed from
  the flagship's changed flag a few seconds after the start.
- **0.5.8** the triremes of Classical Trireme, which now sail with Sailing, are not taken for merchantmen.
- **0.5.7**
  - Close action, gun by gun: inside 150 m each gun is trained on the part of the enemy's hull that lies in front of it, within its arc; a gun with nothing in front of it holds its fire. Before, the whole battery looked for the enemy's centre, and two ships side by side at pistol shot could stay silent.
  - Within 150 m a ship edges away gently, with her guns still bearing, instead of turning her stern.
  - Her own grape, bursting alongside, no longer hurts her own people.
- **0.5.3 – 0.5.6**
  - Fireships and explosion vessels, aimed from the map; the prize court for campaigns.
- **0.5.2**
  - Penetration of round shot against the thickness of her side; grape against men only; raking against men.
  - Congreve rockets set fires.
- **0.5.0 – 0.5.1**
  - Sea mortars (shell and carcass), red-hot shot.
  - Modern towns hidden in missions under sail.
- **0.4.8 – 0.4.9**
  - Line in succession; helm in action and collision avoidance in Ship > Assists.
- **0.4.7**
  - Trajectories from the range tables; laying by eye.
  - Merchantmen run and strike.
  - Ships at anchor or in tow left to Sailing; studding sails struck in action.
  - Menu under Ship > Broadside.
- **0.4.6**
  - Telescope view for age-of-sail ships.
  - Casualties drawn by chance, so small calibres count from the first hit.
- **0.4.5**
  - A ship that strikes or is taken hoists her captor's colours.
- **0.4.4**
  - The player's telegraph is respected while the tactics fight his ship.
- **0.4.3**
  - Striking the colours.
  - The magazine.
  - Fire chance of round shot.
  - One weapons-list entry per calibre, with the round chosen from its menu.
- **0.4.0 – 0.4.2**
  - Line of battle.
  - Raking.
  - Grape shot.
  - Casualties.
- **0.1 – 0.3**
  - Fighting abeam.
  - Double and chain shot.
  - Collision avoidance off.
