# OpenHOI3: two ways to keep a game's history - measured

Their Finest Hour, no mods, an **enhanced** game, AI only, recorded from 1 January 1936 to 1 January 1945, played back,
and played back again with a history extractor. OpenHOI3 `main` at `f972d032` (1 December 2026) plus three local
commits on branch `history-experiment` (nothing pushed):

- `c3dc71cb` SaveCheck `headless` gets `saves=FOLDER` (a save each 1 January; tool only)
- `e5837043` **the one engine change**: a tool-only hook `StrengthLostTrace` for strength lost by cause (12 files)
- `82a3d7c4` the extractor, `tools/OpenHOI3.HistoryCheck`

Units: 1 MB = 1,000,000 bytes, 1 kB = 1,000 bytes. Times include each run's midnight hash check (about 5 s per game
year in every run, measured on 1936).

## The table

| Year | Play time | Playback time | Playback + extractor | Recording size | Save size | History, with moves | History, without moves |
| --- | --- | --- | --- | --- | --- | --- | --- |
| 1936 | 70 s | 46 s | 48 s | 3.5 MB | 11.3 MB | 162 kB | 104 kB |
| 1937 | 87 s | 61 s | 62 s | 7.6 MB | 12.4 MB | 253 kB | 163 kB |
| 1938 | 82 s | 58 s | 60 s | 11.4 MB | 13.1 MB | 182 kB | 131 kB |
| 1939 | 97 s | 66 s | 68 s | 15.8 MB | 14.3 MB | 352 kB | 190 kB |
| 1940 | 139 s | 92 s | 94 s | 21.8 MB | 15.2 MB | 700 kB | 326 kB |
| 1941 | 136 s | 83 s | 85 s | 27.5 MB | 16.5 MB | 672 kB | 259 kB |
| 1942 | 150 s | 91 s | 93 s | 33.6 MB | 17.7 MB | 806 kB | 295 kB |
| 1943 | 202 s | 123 s | 126 s | 41.7 MB | 19.1 MB | 1,376 kB | 566 kB |
| 1944 | 264 s | 174 s | 177 s | 51.0 MB | 20.5 MB | 1,794 kB | 824 kB |
| **total** | **20.4 min** | **13.2 min** | **13.5 min** | **51.0 MB** | **20.5 MB** | **6.3 MB** | **2.9 MB** |

- Recording size: the recording file at the end of the year. Save size: the save written on 1 January after the year
  (the start's, 1 January 1936, is 9.5 MB). History: that year's events, packed a block a year as the battle record
  is (`CCombatReportBlock`: column by column, zigzag varints, deflate at smallest size).
- **"Without moves"** drops the "unit moved to a province" events (every province change, hour by hour) and keeps the
  monthly snapshots of every unit's province.
- **Checks: 3,285 of 3,285 midnight hashes identical** in all three runs. The playback rebuilds the recorded game
  exactly, writing saves changes nothing, and the extractor (with the hook in place) changes nothing. 0 Lua errors.

## 1. Strategy A's cost at a 1945 save (rebuild from the replay)

- **Time to rebuild the history on load: 13.5 minutes** on this machine - the whole recording played back from
  1936 with the extractor (13.2 min without it; about 45 s of it the hash check, which a real load would not do).
  A slower PC takes proportionally longer; nothing of it can start before the game's first hour, and it grows with
  every year played - the war years cost about twice the peace years.
- **Disk: 51.0 MB of recording**, 2.5 times the save, growing about 4 MB a year before the war and 6-9 MB in it.
- A playback costs **about two thirds** of playing (65%), not the third `docs/replay.md` mentions: in an AI-only game
  most of the time is the simulation itself, which a playback still runs; only the AI's own thinking is skipped.

## 2. Strategy B's cost at a 1945 save (record live into the save)

| | Packed | In the save as text (base64, as the statistics blocks are) | Share of the 1945 save (20.5 MB) |
| --- | --- | --- | --- |
| with every move | 6.3 MB | 8.5 MB | **+41%** |
| without moves (monthly snapshots only) | 2.9 MB | 3.9 MB | **+19%** |

- **Time: the capture cost 26.7 s over the nine years**, 2-4 s a year - about 2% of playing the game. Live
  recording is cheap.
- **Memory**: the nine years' events unpacked, as the extractor holds them (a `long[]` a row), take about 150 MB.
  Live, only the current year would have to stay unpacked - 1944 alone is 521,220 events - with each finished year
  packed as it closes, as the battle record does.

## 3. What takes the space

| Event type | Events, 1936-1944 | Packed | Share |
| --- | --- | --- | --- |
| unit moved to a province | 1,206,446 | 3,441 kB | **54.3%** |
| monthly snapshot per unit (strength, province, theatre, front) | 271,460 | 659 kB | 10.4% |
| unit in a battle (side, damage dealt and taken) | 102,299 | 522 kB | 8.2% |
| battle ended (every country each side, commanders, result, losses) | 29,724 | 360 kB | 5.7% |
| strength lost by cause, monthly per unit and cause | 197,237 | 356 kB | 5.6% |
| monthly snapshot per country (IC, manpower, 7 goods) | 10,806 | 234 kB | 3.7% |
| unit moved under another headquarters | 83,805 | 230 kB | 3.6% |
| battle started | 29,744 | 130 kB | 2.1% |
| brigade moved between units (merge, split, transfer) | 20,853 | 90 kB | 1.4% |
| monthly front line, a province a row | 190,229 | 89 kB | 1.4% |
| unit created / unit removed | 9,322 / 9,958 | 65 / 58 kB | 1.0 / 0.9% |
| monthly snapshot per front (enemy, hot, length) | 44,469 | 30 kB | 0.5% |
| ship sunk | 3,729 | 22 kB | 0.4% |
| leader changes, promotions, traits, killed | 9,669 | 36 kB | 0.6% |
| ministers, laws | 2,382 | 14 kB | 0.2% |
| wars started, ended, joined or left | 84 | 1 kB | 0.0% |
| **all** | **2,222,216** | **6.34 MB** | 100% |

- **Moves are more than half** of everything. Monthly snapshots alone cost a fifth of them.
- **Strength lost: 12,183,615 individual losses** were reported by the hook in nine years (attrition and rotation
  hit every brigade every day). One row each is out of the question; summed per unit, cause and month they are
  197,237 rows, 356 kB - which is what request 4 (a running total per brigade, by cause) amounts to.
- For comparison, the engine's own records in the same 1945 save: the **statistics record 2.8 MB (13.7% of the
  save)** - daily per-country series that already cover the "monthly snapshot per country" - the **battle record
  419 kB**, and the **province history 687 kB (3.3%)**.
- **Province changes of hands**, kept by the engine already (`CProvinceHistory`), not captured again: 10,774 changes
  of owner or controller in nine years (140, 995, 875, 836, 2,597, 635, 605, 1,989, 2,102 per year); 13,855 history
  entries with cores, manpower and leadership, **687 kB, 3.3% of the 1945 save**.

## 4. Each data item

**As is** = read from the game's state by the tool, no engine change. **Engine change** = needs the hook commit.

| Data item | Captured | How, and the limits |
| --- | --- | --- |
| unit created (date, province, type) | as is | hourly: a new unit id. Province at creation; type = first brigade's. A unit created and removed within one hour is missed |
| unit removed, and why | as is | the existing tool tap `UnitRemovedTrace` (every removal passes `CCombatRetreat.RemoveFromGame`). **The reason is not passed**: the tool reads which engine routine removed it off the call stack - a tool trick, not something for the engine. 9,958 removals: merged by join orders 6,073, fleet sunk 2,086, no retreat 466, cut off while moving 390+67, government in exile 235, merged 209, sunk in port by bombing 203, annexation 130, empty headquarters disbanded 41, air wing lost away from base 34, overloaded transport 8, shattered with no home 8, passengers of a lost carrier 3; **5 units vanished without passing the tap**, not explained |
| merged, split, brigade moved between divisions | as is | hourly: which unit each brigade is in. Several moves of one brigade within an hour count as one |
| moved under another headquarters | as is | hourly: the unit's parent |
| moved to a province (every move) | as is | hourly: the unit's province. **A unit crossing more than one province in an hour has the ones between missed** - an engine hook in `CMovement.Enter` would catch all |
| leader changed | as is | hourly: the unit's leader. A leader removed and given back within the hour is missed |
| strength lost by cause, every country | **engine change** | hook `StrengthLostTrace` at each place strength is taken: land, air and naval combat; bombing (bombed, and bombers to defences); nuclear bombs; transports hit; attrition; rotation; shattered in a retreat. Commit `e5837043`: `CGameState` (the tap), new `Units/CStrengthTrace.cs` and `Units/ELossCause.cs`, one call each in `CCombatDamage.SettleUnit` (gains an optional cause), `CAirBattle`, `CBombing` (3), `CNavalLosses` (2), `CTransport`, `CAttrition`, `CUnitUpkeep`, `CCombatRetreat.Shatter`, `CNukeMission` (2). Ships sunk come from `state.SunkShips`, brigades lost whole from the removals |
| monthly snapshot per unit (strength, province, theatre or front) | as is | first of each month: strength summed over its brigades, province, the province's theatre, and the index of the owner's front holding that province (−1 if none) |
| battle started | as is | hourly: a new battle in `state.Combats` (land, naval, air, bombing). **Convoy raids are not there** and are missed; the engine's own battle record has them. A naval battle broken off in its first hour can be missed |
| battle ended, every country each side, commanders | as is | when the battle leaves `state.Combats`; every country each side from the battle (`CCombatSide.Countries`, which the battle report cuts to the first). Commanders = each side's highest-ranked leader, read each hour and at `CombatConcluded` while the units are still there - after the end it is empty |
| unit took part, side, damage dealt and taken | as is, partly | participants: every unit seen on a side, hourly. **Damage only for land battles, and only in enhanced games** - the engine keeps `CBattleDamage` for nothing else, so naval and air units get participation without figures. A unit that leaves before the end keeps the figures of its last hour seen; hooking `CCombatSide.Remove` would give its last hour too |
| leader promoted | as is | daily: rank (includes being put in service, rank 0 → n) |
| leader gained a trait | as is | daily: traits list |
| leader killed | as is | daily: left the country's active leaders (`kill_leader`) |
| leader retired | **not capturable** | the engine has no retirement |
| war started / ended | as is | hourly: a new war in `state.Wars` (never removed). **A war has no end event**: ended = one side empty. `CWar.Started` exists but is **not saved**, so after a load nobody knows when a war began - needed for strategy B's war pages |
| country joined or left a war | as is | hourly: the two sides' lists. A join and leave within one hour is missed; an engine event in `CWarSides.Join/Leave` would be exact |
| minister changed | as is | daily: `CCountry.Government` |
| law changed | as is | daily: `CCountry.Laws` |
| monthly snapshot per country (industry, resources) | as is | IC, manpower, the stockpile's 7 goods. Mostly duplicates the engine's statistics record in an enhanced game |
| province changed hands | already kept | counted, not captured (see above) |
| front lines, monthly, with the enemy faced | as is | every country's theatres and fronts (computed for every country, AI or not), each with its enemy, whether it is hot and its provinces. Fronts have no id: theatre id and index, and a theatre's id changes when it is rebuilt |

## 5. What limits strategy A

- **A recording holds only while the rules do not change** (`docs/replay.md`, section 1). Any engine update that changes
  what a rule does - a fix, a balance change, a new AI behaviour - makes older recordings unplayable, and with them the
  history Strategy A would rebuild. Player games outlive engine versions; recordings do not. Strategy A's history
  would have to be extracted and stored before any update anyway - which is Strategy B with extra steps.
- **A recording no save leads to is deleted at the main menu** (`CReplayClearing`, section 10.1): the history of a
  game is only as safe as the save chain that points at its recording.
- **The recording also records the files**: a playback with other game files is warned about (play checksum,
  section 17) - a mod updated mid-campaign is the same problem as an engine update.
- **The cost grows with the game, not with what is asked**: one unit's page needs the whole game played back from the
  start. A start is kept at each save's crossing (section 18), but history from the beginning still needs every hour.
- **Mods are heavier**: the docs measured BlackICE's recording at 560 kB for its first six days, against about 320 kB
  a month for the base game - about 9 times as much a day, before the war (not measured here).
- Strategy A runs the whole simulation again - 13 minutes here on a fast CPU - where Strategy B's live capture cost 2%.

## 6. Machine

AMD Ryzen 7 9800X3D, 8 cores / 16 threads, up to 5.27 GHz; 30 GB RAM; Arch Linux (kernel 7.3.5); .NET 8.0.33;
OpenHOI3 built in Release. The game install was not changed.

## Method, briefly

- **Phase 1** - `OpenHOI3.SaveCheck headless <install> 1945 enhanced hash record=campaign.rec.gz saves=saves`
- **Phase 2** - `... headless <install> 1945 enhanced hash replay=campaign.rec.gz`
- **Phase 3** - `OpenHOI3.HistoryCheck <install> 1945 replay=campaign.rec.gz enhanced hash out=phase3`
- The extractor builds the same new game as the headless run, plays the recording back hour by hour and only reads:
  the state each hour (units, brigades, battles, wars), at each day's turn (leaders, ministers, laws, province
  history) and each month's (snapshots); the tool-only taps `UnitRemovedTrace` and the new `StrengthLostTrace`; and the
  display event `CombatConcluded`. Battles get a number as they are first seen, and the unit-in-a-battle rows refer
  to it. Each type is a table of rows (the hour, then integers; texts by number), packed a block a year.
- What a live Strategy B would differ in: events within one hour are seen exactly where the engine raises them
  (requests section 3), not by comparing hours; the per-move rows here are hourly snapshots, which is already close.
