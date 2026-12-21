# CLAUDE.md

## Project: KingshotAuto
Windows desktop app for game automation using C# (.NET 10), WPF, LDPlayer emulator, OpenCV, and Tesseract OCR. Open source under the MIT license. It was previously a paid product; the licensing/activation, analytics/telemetry, and auto-update systems have all been removed, so a build contacts no servers and sends no data.

This file is committed: instructions for Claude Code working on this repo.

## Commands
| Command | Purpose |
|---------|---------|
| `dotnet restore BotApp.sln` | Restore dependencies |
| `dotnet build Bot.GUI/Bot.GUI.csproj -c Debug` | Debug build (output: `Bot.GUI/bin/x64/Debug/net10.0-windows/win-x64/KingshotAuto.exe`) |
| `dotnet run --project Bot.GUI/Bot.GUI.csproj` | Run app |
| `KingshotAuto.exe --schedule` / `--new-cycle` / `--once` | Start and press Run on schedule (continues the saved countdown to the next cycle, `data/cycle_next.txt`; a cycle at once when none is left) / New cycle (a cycle at once) / Run once (`--cycle` = `--schedule`; `--launch` = Launch on every instance) |
| `KingshotAuto.exe --task MysticTrial --character llsa` | Start and press ▶ for one task on one character (name matched like the roster; runs even when the task's switch is off) |
| `KingshotAuto.exe --rally --character Asli` | Start and press Rally mode (stops the cycle; own Terror rallies on that character, `ModeQueues` at once, until Stop or `ModeHours`) |
| `KingshotAuto.exe --bear-hunt [--bear-at 20:00] [--character Asli]` | Start the Bear Hunt mode: the saved bear, or with `--bear-at` another bear today at that UTC time (e.g. the other trap when ours was missed; start it ~10 min before for the prep) |
| `KingshotAuto.exe --flamedragon [--character Asli]` | Start the Flamedragon Tyrant battle mode on a battlefield already entered (Escort hunt, joins, heals) |
| `KingshotAuto.exe --castle-battle` | Start and press Castle Battle (stops the cycle; joins rallies and heals on every ticked character until Stop) |
| `dotnet test Bot.Core.Tests` | Unit tests (code only, no emulator) |
| `dotnet test Bot.Core.IntegrationTests` | Screenshot tests: task detection on saved screenshots |
| `.\Build.ps1 -Version "x.x.x"` | Package a portable zip + NSIS installer into `dist/` |
| `.\Build.ps1 -Version "x.x.x" -SkipInstaller` | Portable zip only |

- SDK pinned in `global.json` (11.0.100, rollForward latestFeature); the projects still target net10.0 (LTS).
- Code analysis: `SonarAnalyzer.CSharp` (in `Directory.Build.props`) reports SonarQube's C# rules as build warnings (`Sxxxx`). **Keep Sonar issues and compiler warnings (including nullable `CS86xx`) at 0**: build before finishing a change and fix what it adds, in `Bot.Core`, `Bot.GUI` and the test projects. Don't add `NoWarn`s or `#pragma` suppressions without a comment giving the reason (e.g. WPF binds to an instance property, so S2325 stays). An intentionally empty `catch` gets its reason as a comment inside the braces.
  - Cyclomatic (S1541, max 10) and cognitive (S3776, max 15) complexity are enabled in `.editorconfig`. Keep new methods under both limits by extracting helpers.
  - Each warning shows twice in the build output (the WPF temp project repeats Bot.GUI's); count unique `file(line)` pairs.
- The build fails while KingshotAuto.exe is running (locked DLLs): ask the user to close the GUI first. To only check that the GUI compiles while it runs, build into a scratch folder: `dotnet build Bot.GUI/Bot.GUI.csproj -c Debug -o <scratch>`.
- Run the tests per project, not `dotnet test BotApp.sln`: the solution build includes Bot.GUI, whose output is locked while the GUI runs. The test projects reference only Bot.Core.

## Tests
- `Bot.Core.Tests` (NUnit 4): pure logic, e.g. `CharacterRoster` name matching, `DailyGate`/`Schedule`, `TaskRunHistory`, task registration and run order. The `InstanceManager*` fixtures drive LDPlayer and are `[Explicit]`: a plain `dotnet test` never touches the emulator.
  - Don't construct `TaskManager` in a test: its `InstanceManager` searches for the LDPlayer install and never finishes without one. Use `TaskManager.CreateTaskModules` / `GetRunOrder`.
  - `DailyGate` and `TaskRunHistory` save under `data/` in the test output folder; use a unique account key per test.
- `Bot.Core.IntegrationTests` (NUnit 4): task detection on saved 720x1280 screenshots in `Screenshots/` (PNG, the same bytes `TakeScreenshotAsync` gives the matchers). Make the detection step of a task `internal` (e.g. `AllianceMobilizationTask.CheckCards`, `EventsThreshold`; `InternalsVisibleTo` is set for both projects) and assert the result.
  - Expected results come from what the user confirmed in the game, never from what the code returned when the test was written.
  - Black out other players' names (chat lines) in a screenshot before adding it: the repo is public.
  - Check that a new test fails when the threshold is broken (e.g. lower `KeepThreshold` below the yellow gem's 0.42), then restore it.

## Project Structure
```
Bot.GUI/              # WPF UI (MVVM pattern)
  ViewModels/         # UI logic
  Views/              # XAML views
  Converters/         # WPF value converters (TaskTypeToDisplayNameConverter = task display names)
Bot.Core/             # Core automation logic
  Tasks/              # Task system (TaskManager, BaseTask, Modules/)
  Services/           # Business services (CycleManagement, etc.)
  ImageDetection/     # Template matching (Unified/Color/Grayscale services, DecodedScreenshotCache)
  LDPlayer/           # Emulator control (AdbControllerV2)
  Config/             # Configuration management
  Utils/              # OcrService, LocatorService (view detection/recovery), helpers
configs/              # default_config.example.json. The GUI keeps the live accounts/tasks in configs/default_config.json
                      #   next to the exe (Bot.GUI/bin/.../configs/); configs/config.json is optional and usually absent
templates/images/     # Template images for CV, one folder per task (copied to output as Content)
logs/                 # logs.txt (rolls over at 10 MB into logs_001.txt, ...) + log-<Instance>-dd-MM-yy.txt (3-day retention)
data/                 # next to the exe, created at runtime: daily_gates.json, task_history.json, other gate dates, suggestion_box_answers.json
```

## Tech Stack
- **OpenCVSharp4**: Template matching (CCoeffNormed) and image processing
- **Tesseract**: OCR for text extraction
- **Serilog**: Structured logging
- **AdvancedSharpAdbClient**: ADB communication

## Adding a task
1. Class in `Bot.Core/Tasks/Modules/`, inheriting `BaseTaskWithCommonPatterns`. Templates load from `templates/images/<tasktype lowercase>/`.
2. Register it in five places (`TaskRegistrationTests` checks the first three):
   - `TaskType` enum in `Bot.Core/Models/AccountSettings.cs`
   - `TaskManager.CreateTaskModules` in `TaskManager.cs`
   - the priority dictionary in `TaskManager.cs`
   - `GetUserFriendlyTaskName` in `RecoveryTask.cs`
   - `DisplayNames` in `Bot.GUI/Converters/TaskTypeToDisplayNameConverter.cs`

   The GUI's task list is built from the enum. The priority sets the run order (lower first): Journey early (the Idle Journey only runs while the game stays on the character), CollectOnlineRewards before AutoHunt (stamina for the Intel missions), SuggestionBox before ResidentWelcome (its zoom-out shrinks the envelope), ChangeAccount at both ends.
3. Common pattern, as in `JourneyTask` and `WaterEssenceTask`:
   - Start with `LocatorService.EnsureViewAsync(ViewType.BaseView, ...)` and finish with it again.
   - Use a private `MatchAsync` helper: `UnifiedTemplateMatchingService`, scale 1.0, a tight `searchArea`.
   - Tap with `ClickAsync` / `ClickCenterInRectAsync`.
   - Return `TaskExecutionDetails.Succeeded/Failed(...)`.
4. Many daily tasks start from the side panel (the arrow at the left edge, then the Daily tab at (370,268)). With "Hide after mission completion" on, a row disappears once its mission is done. A missing row usually means "already done", not a failure.
5. Number boxes (e.g. the Mystic Trial troop ratio): tap the box, then `TypeIntoFocusedFieldAsync` (clears it and types via adb), then the input bar's OK.
6. OCR of coloured text: mask the colour with HSV `InRange` into a white-on-black image first, then run `OcrService` with a whitelist and `PageSegMode.SingleLine` (`SingleBlock` for multi-line text, as in `SuggestionBoxTask.ReadText`).
7. Once-a-day tasks: the game resets at 00:00 UTC. Use `DailyGate` (saved in `data/daily_gates.json`, keyed per game account via `Schedule.AccountKey(AccountDetectionTask.GetCachedAccountId(...), account)`): `if (DailyGate.DoneToday(TaskType, key)) return TaskExecutionDetails.SkippedBecause("Already done today");` first, `DailyGate.MarkDone(TaskType, key)` after the run (CollectVip, ClaimMail, NomadicMerchant, TruegoldCrucible, SuggestionBox, MysticTrial, Arena; Arena can also wait for a UTC time of day, `ArenaSettings.RunAfterUtc`, and skips opponents with our alliance tag, `SkipAllianceMembers`, on by default). Older gates: AllianceTriumph (memory), CollectRewards (disk). A gate or timer skip must return `SkippedBecause` / `Skipped = true`, or the dashboard shows it as a real run.
   Any task with a gate or timer implements `IScheduledTask`: `GetNextRunUtc` (next run for the dashboard; deterministic, no file reads) and `ClearSchedule` (the ▶ button runs regardless).
8. Suggestion Box: the letters come from a fixed list. The built-in answer table is `KnownAnswers` in `SuggestionBoxTask`; learned answers go to `data/suggestion_box_answers.json`. Result: +3% right, 0% neutral (some letters have no +3% answer), -2% wrong.
9. Collect Bank (`CollectBankTask`, a bank-only mode of `CollectRewardsTask`): the Deals hub's bank vault on its own 24 h timer (`data/collect_rewards_bank_times.json`, due 24 h + 1 min after the last deposit; a visit that finds nothing to do looks again after 2 h). The store task (`CollectRewards`) is once a day and no longer touches the bank. The switch for Collect Bank is on the Bot tab and off until ticked.
10. VIP time (`CollectVipTask.Buy.cs`, setting `VipSettings.Buy30DayVip`, off by default, Settings tab): after the VIP claims, the VIP screen's teal bottom button opens "Get More" ("Ends in: 20:09:29"; rows 24h 1,000 / 7d 3,000 / 30d 10,000 gems, Monthly Card "Go" never tapped). With less than 24 h left, or "Locked" in place of the time (lapsed VIP), Buy & Use on the 30d row (label and 10,000 button matched on the same row, screenshot tested), then the "Purchase: Confirm to spend 10,000 gems" popup's 10,000 button (never "Don't show this again today"). An unreadable time buys nothing. Calibrated on llsa 2026-12-14/15 (first bot buy 2026-12-15, Locked > 29d 23:59).
11. Truegold Crucible: the daily Refines, then Super Refine x1 `TruegoldCrucibleSettings.SuperRefinesFor(UTC weekday)` times (Settings tab; default 20 on Monday, when the weekly Super Refines reset, 1 on the other days; the -50% daily one counts as one). A covered screen after a tap stops the Super Refines; Super Refine x N is never tapped.

## Castle Battle (beta)
- Its own mode, not a cycle task: the Bot tab's **⚔ Castle Battle** button (or `--castle-battle [--character <name>]`) stops the cycle and runs `CastleBattleTask` passes on every ticked character until Stop or the max hours (`MainViewModel.RunCastleBattleAsync`). `TaskType.CastleBattle` is a system task in the GUI, so it never shows in the cycle list.
- A pass: read the heal % and the Marching tracker. **Garrisoned** (the tracker's first row: we hold a turret/castle): no rally joins; every 2 minutes with a queue free (`GarrisonInterval`; 1 min left too little time for heals, `ShouldReinforceGarrison`, unit-tested) one more march goes in (`CastleBattleTask.Garrison.cs`, walked by hand on Asli 2026-12-19): the row's tower icon (36,266) > building popup **Garrison** (template only: orange Recall is next to it) > **Dispatch Troops** > the defensive flag > Deploy; then heal. Otherwise below 70% with no march out, join one rally (the game allows one at a time). A red "Rally" row gets the offensive flag, a blue "Def. Lineup" row the defensive flag; the flags keep their own troops and ratio, so there is no Balance step. Then heal.
- Healing: the Heal Injured popup's right button alternates Heal and Help. The batch goes in one troop box, the others at 0: Cancel healing and the popup refill every row to the max, also rows below the fold (llsa has 6 rows, a hidden one at 42,282 made every batch "too many"), so Quick Select clears them first (any filled → all 0 and the list back at the top, but a popup refilled to the max needed 3 taps, the first two changing nothing; none filled → all to the max; "Select a target to heal" = none filled; only tapped next to Heal, as the spot is Cancel healing while a batch heals). Each pass first tries the character's batch + ~10% (`CastleBattleSettings.HealAmounts`, `RaiseHealAmount`); Speedups after Help = too big: the Healing bar timer read right after Heal and after the help gives the share it covered, next batch = 90% of that (`NextHealAmount`; half the batch when the timer does not read, `LowerHealAmount`, min 50), then Cancel healing > Confirm ( 2026-12-19 the help covered only ~120 against a saved 1,100). Never tap Speedups, Finish (gems) or the Cancel spot unless Speedups shows (it is Quick Select otherwise).
  - Batch per pass (`HealBatch`): starts at the saved batch + ~10%, climbs 25% after every 5 covered batches in a row (`ClimbHealAmount`; 60 → 290 in one pass, 2026-12-19, ~240 free then). Help is tapped 500 ms after Heal without a look; the check after Help guards Speedups. Injured counts are read every 10th round, the timer only for a new batch (~2.5 s a batch; an auto-clicker on the button was the by-hand way). 15 s or less left after the help: waited out, then the batch the help covers (no cancel). Garrisoned: heal first, then at 70%+ injured recall the garrison (`HandleGarrisonAsync`), else reinforce.
- Scheduled like Viking Vengeance: "Read events" saves the Task List's "Castle Battle" row (not "Sanctuary Battle") in `CastleBattleSettings.NextBattleUtc`; the 30 s timer (`CastleBattleMode`, unit-tested) starts the mode `PrepMinutes` (15) before it, the Castle Battle tab's "Castle Battle on" switch (`Enabled`). Prep (`CastleBattleStatus.Preparing`): each character recalls every march, waits until the Marching tracker is empty, then teleports; then the mode waits for the start and runs the passes until start + `MaxHours`. A battle the mode already ran for (also stopped by hand) isn't started again (`MarkHandled`, in memory).
- Teleport near the castle (next to the alliance's cities, not the first row around the castle): not built yet, `TeleportNearCastleAsync` saves `logs/screenshots/castlebattle/teleport-*.png` and asks for a teleport by hand.
- Home spot: before the teleport each character reads its city's coordinates from the map pill ("#196 X:588 Y:592", Town > World centres the map on our city; `CastleBattleTask.Home.cs`) into `CastleBattleSettings.HomeSpots` with a screenshot (`logs/screenshots/castlebattle/home-*.png`); a prep run again in the same battle keeps the first spot. After the battle (time up) the mode shows where to move each city back. A battle in our own kingdom has no go-back button (only cross-kingdom ones do), so moving back is by hand until the teleport is automated; the old spot can be taken by a beast or Terror, then retry later.
- Not built yet: the garrison swap after a win (recall the offensive march ~3 s before the defensive one arrives), resources from the Backpack.

## Flamedragon Tyrant (beta)
- A battlefield event (Task List row "Flamedragon Tyrant" with an arrow, no time; 2026-12-20: Palace contested 12:00-17:00 UTC). Played by hand on Asli and llsa 2026-12-20, then a draft: the Castle Battle mode with `CastleBattleStatus.Flamedragon` (`--flamedragon [--character <name>]`, `MainViewModel.RunCastleBattleAsync(flamedragon: true)`, until 17:00 UTC), pass in `CastleBattleTask.Flamedragon.cs`.
- User's order: 1) Dragonborn Escort hunt at every :00/:30 UTC refresh (`FlamedragonHunt`, unit-tested; the crowd takes them all within ~1.5 min): search icon (45,958) > panel (Escort tile, Lv. 1 forced: the panel keeps tile and level) > Search > the card's Attack (template, the card follows the Escort; a miss searches again, 3 tries) > Deploy, until no target or no queue (6/6 live 13:00 UTC); 2) rally joins only while the red rally icon shows and injured < 150,000; garrison reinforce as in Castle Battle; 3) heals in between (the battlefield heal icon has no %; the count "Severely Injured 122,926/∞" is read in the Heal Injured popup, screenshot tested).
- On the battlefield **Town** asks "Leave Flamedragon Tyrant battlefield now? You can return ... through Events later". The pass skips the auto tasks (Alliance Help / Auto Heal go to the city) and cancels that warning when it finds it. Never "Leave Battlefield" on the event page.
- Two characters (`--flamedragon` without `--character`): the switch needs the city, so each pass ends with Town > Confirm (`FlamedragonLeaveAfterPass`; marches out keep going), and the next pass comes back through the right column's Flamedragon icon > event page > **Go Occupy** (World lands on the **home** kingdom map). Go Occupy drops the camera on the Palace and the heal icon draws late there (passes read 0 injured), so with the crowd's lag the rotation did little: on 2026-12-20 from 15:40 UTC only Asli ran (`--character Asli`, stays on the battlefield) and hunted 5/6 at 16:00 and 16:30 UTC.
- Battlefield vs home map: the coordinate pill reads "X:257 Y:195" on the battlefield, "#196 X:774 Y:729" at home; the battlefield's right column has the Crystal Skills button, the home map a compass in its place (taken for a battlefield marker for two hours: the hunts then found the home search panel, Beasts/Terror, and stopped). The search icon moved in the left column during the day (y 847/930/997). No auto tasks at all during the mode: the start-up's Alliance Help matched a city (0.647) and opened another player's card (Scout/Rally/Attack) over the search icon.
- Injured troops above the infirmary's room die when the battlefield closes (user 2026-12-20; a leave for a switch keeps them). The user kept the simple rule (heal between joins), no heal-only last hour.
- "You won't arrive in time without a Speedup!" after a join's Deploy (41 km away): `RallyTaskBase` taps Cancel (dimmed Deploy, as Terror Rally's same-target popup).
- Not built yet: prep (recall, auto-join off, Enter Battlefield > Battle Tips > guide X), teleport (Border Region tile > Teleport > Advanced Teleporter), the Task List schedule, Pyrocrystals (others attack the node: troops lost; left alone). The first pass after a restart hunts again within 4 min of a refresh (the hunted marker is in memory).

## Bear Hunt (beta)
- Two parts. The cycle task `BearHuntTask` (its Bot tab switch = the "Bear Hunt on" switch) reads the map's Task List once a day after reset (tap the UTC banner at the top of the map; date headers + "Bear Hunt - Trap N / UTC 13:00" rows, `BearHuntSchedule`) and saves `BearHuntSettings.NextBearUtc` for our trap. `MainViewModel.CheckBearScheduleAsync` (30 s timer) then starts the Bear Hunt mode 10 min before the bear (stops the cycle like Castle Battle, restarts the schedule after). Button **🐻 Bear Hunt** / `--bear-hunt [--character <name>]` starts it by hand.
- Mode: `BearHuntRunner` loop + `BearHuntPlanner` (pure, unit-tested) pick the character; each pass is `BearHuntTask` with `BearHuntStatus.BearStartUtc` set. Prep (once per character): Alliance > War > Auto-Join > Stop, recall every Marching-panel row with a return arrow (gatherers), then the battle pet skills (paw > Pet Skill > a red-badge skill > Quick Use > Use: all battle skills for 2 h). Marches still out after the prep are looked at and recalled again every 30 s until the bear (`CheckMarchesHomeAsync`, `MarchesLookUtc`; another character than the first only until 2 min before), and leftovers are recalled before the joins during the bear (2026-12-12: 3 of Asli's 4 gatherers recalled, 4/6 out at the start; `marches-out-*.png`). Bear up: own rally with the own flag (default 3, set 5/10/85 in the game once) when the troops are home (estimate sent + 5:30), never after start + 24:30; then join the top rallies of War with the join flags (up to 6 slots, default only slot 1 = 4; the n-th join still out takes the n-th set flag, repeating from the first: `TeamFlags`, `BearHuntPlanner.JoinsOut` leaves out our own rally), up to 6 / free queues. First character goes first; switch early when another character's own rally is due.
- Own rally (calibrated on the bear of 2026-11-08): bear icon (left of the mail, "30min" under it; centres the map on the bear) > tap the bear (360,480) > "Lv. 1 Raging Bear" card > Rally > Hold a rally (5 min is ticked) > flag > Deploy. The trap opened ~5 min after the Task List time: with no bear icon yet, every own rally waits 20 s (`BearHuntStatus.BearNotUpUntil`), no switching. Joins only take War rows with "Raging Bear" under the members (Titan Roc rallies are skipped) and skip our own rally (leader name OCR, `IsOwnRally`).
- Live test notes (2026-11-08, llsa only): Bear Hunt passes skip the Alliance Help/Auto Heal auto tasks (base and back timed out with the bear crowd and recovery restarted the game); the bear is drawn a few seconds after a switch, so the bear tap retries; a join counts once the deploy screen closes. Failed steps save a screenshot to `logs/screenshots/bearhunt/` (kept while in beta). Not yet seen live: character switching, the scheduled start.
- Gear swap (optional, per character, Bear Hunt tab > Gear swap; `BearHuntSettings.GearSwaps`, `HeroGearSwapper`): in the prep the gear moves from the normal hero to the bear hero (Hero's Gear tab: Unequip All on one, Quick Equip on the other, which dresses the hero with the best free gear), after the bear a restore pass per prepared character moves it back (`BearHuntStatus.RestoringGear`; not run when the mode is stopped by hand). Heroes are found by the name in the Hero screen's title (OCR, `HeroCatalog`, 37 heroes): Heroes > first card > Gear tab, then the `>` arrow steps through the ring (~1 s each). Both buttons grey out when there is nothing to do, so a repeat is harmless.
- Deploy flags: the game has 12. The deploy screen shows 1-7 whole and 8 cut off; for 9-12 `RallyTaskBase.SelectFlagAsync` drags the strip to its end first, and taps at estimated spots (`FlagPoint`, not calibrated yet; each such tap saves `logs/screenshots/flags/flag-N-*.png`).
- Shared with Castle Battle: `RallyTaskBase` (War list, join "+", deploy flags, Marching tracker OCR, march recall, cross-folder `MatchAsync`). The Task List reader returns every event row, so Castle Battle and other events can be scheduled from it later.
- The Bear Hunt task shows as **"Read events"** in the GUI (`TaskType.BearHunt` is kept for the config): its daily Task List read also saves the next Viking Vengeance, and reads again every 4 h while Viking Vengeance is on and none is known.

## Alliance Championship (after a Monday/Tuesday bear)
- Registration runs Monday and Tuesday (UTC; the page's countdown ended Tuesday 23:00 UTC on 2026-12-07). The deployment is a snapshot of the troops' power when it is sent, so `AllianceChampionshipTask` runs only from the Bear Hunt mode: after the bear and the gear restore, while the bear prep's pet buffs are on (`MainViewModel.JoinAllianceChampionshipAsync`, every character, the active one first). Switch: Bear Hunt tab, `BearHuntSettings.JoinAllianceChampionship` (on by default; `JoinsChampionshipAfter(start)` checks the UTC weekday). A system task like Castle Battle: never in the cycle list, and a cycle run is skipped (`RunByHand` only). Test with `--task AllianceChampionship --character <name>`.
- Flow: Events > the tab (found by its icon) > **Register** (or **Troops** once registered: "(Already registered)") > Team Deployment: tapping the Middle Lane card toggles it; selected, **Dispatch** (or **Update Troops**) shows over the troops > deploy screen (back at 33/33/33 every time) > Balance 40/20/40 (shared `BaseTaskWithCommonPatterns.SetTroopRatioAsync`, also Mystic Trial; the popup opens at the last ratio typed anywhere) > Deploy > the card reads "Middle Lane(Mine)". Repeatable: each run replaces the deployment.
- Live 2026-12-07 (`--task`): Asli updated, llsa registered. The first Register/Troops tap after opening the tab is often lost (guide hand playing), so it is tapped until the page is gone. A character's first Register opens a "Welcome!" popup ("Tap anywhere to exit", closed, then Register again) and the lane screen a "Tap on troops" tooltip (the first card tap closes it).
- Never taps "No registrations" (bottom left), Team, View Deployment or the Balance popup's "All future deployments" box.

## Viking Vengeance (beta)
- Its own mode like the Bear Hunt: `VikingVengeanceMode` (rules + runner, unit-tested) and `VikingVengeanceTask` passes; started by the 30 s timer `PrepMinutes` (20; 10 left the second character ~4 min late) before `VikingVengeanceSettings.NextVikingUtc`, by the Bot tab's **⚔ Viking Vengeance** button or `--viking [--character <name>]` (no event due: one starting now, a test).
- Send phase, each ticked character with `MainCharacter` (Asli) last: recall every march (gathering and reinforcing rows share the return arrow), wait until the Marching tracker is empty, then Alliance > Members: the R5 card, then the R4/R3/R2/R1 groups opened one at a time (headers y 500/571/640/710 while collapsed). Each green "Online" card (online members list first) > Squad Help > Reinforce popup: `FreeTroops` of "184,710/1,040,000" must be >= `MinFreeTroops` (100k), else Cancel > Confirm > flag > Deploy (up to 6 flag slots `Team`..`Team6`, default only 3; the character's n-th reinforcement takes the n-th set flag, repeating from the first). One reinforcement per member per character (`VikingStatus`, keyed by the card's name OCR): the popup still offers Confirm with our troops counted in. Stops when no march is free (Deploy stays open, or Squad Help gives no Reinforce popup).
- The member popup has a red **Remove** (kick; our characters are R4) next to Squad Help: only the template-matched Squad Help is tapped. Our own card matches "Online" but opens no popup.
- Then the game stays open on the main character until start + `EventMinutes` (35), every character recalls its troops (main first), and the schedule continues.
- Rewards (`VikingVengeanceTask.Rewards.cs`): in that recall pass each character also opens Events > Viking Vengeance; "Even more rewards" (bottom) with its red dot > Defense Point (Wilson's Bounty + Lv. 1, 2, ... milestones) > Claim All > tap the Rewards card away > back. Personal / Alliance ranking rewards come by mail. Outside the mode, `--task VikingVengeance --character <name>` (or ▶) only claims the rewards. The tab sits after Bear Hunt: the shared strip paging drags from x 500 (from 620 the strip stopped short of it).
- Live test 2026-11-18 (`--viking`, no event): llsa and Asli each recalled their gatherers and reinforced 6 online members (6/6 marches). Not yet seen: the Task List row (expected 2026-11-19), the event itself.

## Eternity's Reach (beta)
- A one-day event every other Tuesday (Events > "Eternity's Reach" tab; the calendar shows it only as an unlabelled icon, so it is not in `EventCalendar.BarNames`). Each character signs up for one UTC slot of the day (03:00, 05:00, 11:00, 14:00, 16:00, 18:00; registration closes 10 min before) and plays a 30-minute battlefield.
- Cycle task `EternitysReachTask` (Scheduled events list, `DailyGate`), only on the event day (`IsEventDay`; ▶ runs any day): the day of the map Task List's "Eternity's Reach" row, saved by "Read events" in `EternitysReachSettings.NextEventDayUtc` (row wording not seen yet: any "etern" title), else every other Tuesday from 2026-12-01 (the calendar's icon has no label to read). Opens the tab; not signed up ("Registration closes in" + "Sign up now") > ticks the row of the character's slot (`EternitysReachSettings.SlotsText`, "llsa=14:00, Asli=18:00", Eternity's Reach tab) > Confirmation; then reads "Opens In 04:33:24" into the character's `EternitysReachEntry.NextStartUtc`.
- Mode (`EternitysReachMode`, unit-tested; `MainViewModel.RunEternitysReachAsync`, 30 s timer, button, `--eternitys-reach [--character <name>]`): `PrepMinutes` (10) before a character's start it stops the cycle and runs one long pass (`ILongRunningTask`, 55 min) on that character, then the schedule continues. A battle the mode ran for is not started again (`EternitysReachStatus.MarkHandled`). The tab warns when a battle overlaps a known bear or Viking Vengeance.
- Battle pass (`EternitysReachTask.Battle.cs`, played by hand on llsa 2026-12-01 14:00: 91,900 Copper Ores, rank 94): recall marches + auto-join off; tab shows "Setting up the battlefield" then "Enter" at the start > Shield popup Confirm > guide X > battlefield (~2:30 countdown, then 30 min). Hunt: the search button (45,870) centres on the nearest Lv. 1-2 Cesares Soldiers and opens its card (above or below it) > Attack > (once a day "Soldiers ... unlimited" Confirm) > Deploy, while the Marching tracker shows a free queue (6). Kills give Frontier XP; skills unlock at 200/500/900/1500/2300 XP total and are free: the EXP flask (45,960) > node > "Learn Skills" (popup above or below): right, right, left, left, right. End: "Battle ended" card > Retreat back to the tab > the Copper Ore rewards (`EternitysReachTask.Rewards.cs`): Rewards (right column) only with its red dot > Reward Details (Gathering) > Claim All (else a row's Claim) > tap the Rewards card away > X. Lost when the event ends at 00:00 UTC; the cycle task claims them too when it finds the tab after the battle. Skills are tried as soon as the EXP flask shows its red dot (kills give copper only once skill 1 is learned), else every minute.
- Never tap the battlefield map itself: an empty tile offers a teleport. The Teleport button (right) is free every few minutes; not used.
- Not built: veins (Attack a vein's guards, then it gathers; the Lv. 3 skill gives +5,000 per vein occupied once a minute: recall/resend every 60 s), Fracture Veins, coins next to a first-visited vein, the Copper Hauler active skill (leaf button), teleports.

## Blizzard Brawl (beta)
- A 2-day solo event (Events > "Blizzard Brawl"; calendar bar "Blizza"): 10-player, 10-minute battlefields (30 s prep + 9:30), matchmaking only in four daily windows, 02:00/09:00/14:00/19:00 UTC, 2 h each (`BlizzardBrawlSchedule`, unit-tested). 6 attempts per character per season, used on entering. Rewards: 6 matches with points > 0, 15 airdrop items used, 25,000 points.
- Mode like Eternity's Reach (`BlizzardBrawlMode` + `BlizzardBrawlStatus`, unit-tested; `MainViewModel.RunBlizzardBrawlAsync`, 30 s timer, Blizzard Brawl tab, `--blizzard-brawl [--character <name>]`): at a window picked in `BlizzardBrawlSettings.WindowsText` (default all four) it stops the cycle and runs one pass per ticked character with attempts left: up to `MatchesPerWindow` (3) matches while 15 min of the window are left. The cycle task alone only reads the attempts and claims rewards once a day.
- Entry conditions (the game refuses otherwise): no march out (scouts included), no other governor's reinforcement in our city (map > own city > Reinforcements > Expel All, a Viking leftover blocked it), auto-join off. The pass does all three first.
  - While waiting for the marches the prep recalls again every 30 s (19:00 window 2026-12-03: right after a character switch a recall left 2 of 6 gatherers out), and the mode gives a failed pass one more go while the window is open. Rally joins (eye icon) can't be recalled: it waits for them.
  - "Event attempts: 0" shows a red 0 that the light-blue mask drops: `ReadAttempts` counts red pixels after the label. A character read at 0 is left out for 3 days.
- Queue: Same-Gen > "Match Found" > **Ready** (25 s; it sits where "Cancel Matching" is, so only tapped on a template match). A room that doesn't fill drops back to the page: queue again.
- Match (`BlizzardBrawlTask.Battle.cs`): the free teleport into a crate pool (Battle Map pool > empty tile > Teleport > Advanced Teleporter Free > Confirm), then Gather every crate without a red pin (150 points, 30 s, 6 marches): 3,000-6,600 points a match. Every minute Rocket Bombs (one free every ~2 min) on the Vault of Valor's garrison, the Medkit once after 7 min; both count as items (~5-7 a match). Buildings are held by much stronger players (lost two attacks), so the task leaves them alone.
- **Never Back on the battlefield**: it opens "Quit game?" (leaving = no rejoin, possibly 0 points = a wasted attempt). The top-left arrow is the avatar there (Profile); only the deploy screen's and Profile's own arrows are tapped. A teleport stuck in placement mode wasted a whole match by hand: the pass checks for the Airdrop Items panel and closes the teleport bar.

## Occasional events (Scheduled events tab)
- The Bot tab has two task lists: **Daily tasks** and **Scheduled events**. The second one holds the tasks of events that come and go, the keys of `EventCalendar.BarNames`: Voyage of Light, Alchemy Junction, Alliance Mobilization, Governor Duel, Champion's Way, Blizzard Brawl, Cesares Fury, Fishing and Buccaneer Bounty. It also shows a summary of the calendar. Both lists share the `TaskRowTemplate` row.
- **Event calendar** (`EventCalendar`, read by "Read events" = `BearHuntTask.Calendar.cs` right after the Task List; a failure only logs a warning):
  - Events icon in the city > Calendar tab: a 7-day view with one bar per event, from two days before today to four days after (today is the teal third header cell; on a Wednesday it looks like Mon–Sun). The read dates column 0 from today's column (`TodayColumn`); `CalendarRead.WeekStart` is that first day.
  - The icon is matched with Alliance Mobilization's template and 0.65 threshold, because it is animated and often carries a red dot (0.77). A miss logs the score and saves `logs/screenshots/bearhunt/calendar-no-events-icon-*.png`.
  - Bars are found by colour. Day columns are 15–112 … 608–706, and the end day comes from the arrow tip − 15 px.
  - Labels are read by OCR; `CleanLabel` drops stray letters from the icons and the text after "...".
  - The read is saved to `data/event_calendar.json`.
  - `MayRun(task, now)` is permissive. It skips a task ("Not on the event calendar today") only when a read whose view covers today has ≥ 6 bars and lacks the event's bar on that day. With no read, an old read or a poor one, the task's own check decides.
  - The bar names are "Brew Workshop" (the Alchemy Junction group header is not a bar), "Voyage of Light" and "Alliance Mobilization". Mobilization's name hasn't been seen on the calendar yet: check the first read of a week that has it.
- **Alchemy Junction** (`AlchemyJunctionTask`, `AlchemyBoard` vision, `AlchemySolver` pure logic, unit and screenshot tested):
  - Entry: the event icon in the city's right column, found by its purple-hair blob (456–460 px in a 42x39 box). The icon is animated and its label scrolls, so templates scored 0.63–0.98. A miss on a calendar day rechecks in 1 h instead of waiting for the reset.
  - The tab strip scrolls, so Brewmaster Stall (the shop) can sit where Daily Missions was. Tabs are found by their label template (an unselected tab) and confirmed by the page title (a selected tab shows only its icon). Never tap tabs by coordinates.
  - Then:
    - Daily Missions: tap the green Claims.
    - Brewtiful Bonanza: Claim All when it shows (only with several rewards), else the free column's white-framed cell, one at a time.
    - Brew Workshop > Stage: the minigame, then the milestone chest (lit yellow card) before and after playing.
  - Minigame:
    - Each jar placed costs 1 Magic Brew. Once the row is full, right jars stay on green platforms and wrong ones go back, leaving a splash of their colour in that slot's history row.
    - A colour-only Mastermind: never put a colour where it already failed. Exclusions come from the visible history rows (every 195 px above the current row at y 1005) plus `data/alchemy_junction_exclusions.json`.
    - One jar per step, re-reading the board each time (a tap can miss).
    - It stops when the brew count OCR (white digits in the pill) reads 0, and never taps while the count is unreadable. A lone "6" reads empty as a single line, so an empty read is retried as a single word.
    - A jar tapped at 0 brews opens the **Magic Brew Pack** shop (real money). The `brew-pack.png` guard backs out of it.
    - The workshop page's counter can show more than the pill (2 vs 0 on 2026-11-18); the pill is the one that counts.
    - Saved exclusions are keyed per character and slot count, and dropped on a fresh order (no history row, nothing kept or placed).
    - Never taps the green "+" (buys brews), "Go", Brewmaster Stall or the locked Bonanza columns.
  - Timer `data/alchemy_junction_times.json`: 4 h after a run (brews come from missions other tasks finish: troop power, alliance contributions, a Terror rally); no icon → next reset. Priority 26, late in the cycle.
  - Played by hand 2026-11-18: Asli orders 1–7, llsa 1–13.

- **Alliance Mobilization** (`AllianceMobilizationTask`, settings `AllianceMobilizationSettings` on the Settings tab):
  - First the daily free attempt: the "+" next to "Attempts: 7/10" only while it has a red dot, then only the green **Free** (without the dot the "+" opens a gems purchase popup, closed by its X).
  - Then the finished missions: the green **Completed** over a card (own row, and on each page of the walk) is tapped to claim the points; the slot then refreshes for 5 min with its "Refresh 500" gems button just below, so only the template's match is tapped. A finished card still shows its coin, so the claim runs before the own coins are judged.
  - Then the character's own two missions in the top row (`AllianceMobilizationTask.Own.cs`, no R4 needed): the Exclusive Mission popup's description decides. "Terror" and "train" (not "troop": heal missions) are accepted when worth >= `MinPoints` (300), anything else is refreshed. An own slot can carry a red bonus badge ("200%", "120%"; OCR'd after levelling the tilted text, `ReadOwnBonus`): the popup's points include it (Asli's +520 at 200% completed as +260), so `MinPoints` is checked on points / bonus; an unreadable badge leaves the mission alone (free, a new one in 2 min). Switches: Keep Terror, Keep troop training; with both off the own missions are left alone. No Accept at 0 attempts. Accepted and refreshing slots show no points coin, so the "Refresh 500" gems button is never near a tap.
  - Then the open missions below: fist (troop training) and lion (Terror) cards are opened and accepted by the same text + `MinPoints` rule while attempts are left (any rank, `CheckOpenCardAsync`); when "Refresh open missions" is on and the character has R4 (`_hasRights`), the cards not on the keep list are refreshed. The Accept template covers both popups (area 200-690).

- **Champion's Way** (`ChampionsWayTask`, screenshot tested, calibrated 2026-11-25): a 3-day event, run once per event per character (`EventRunGate`, `data/event_gates.json`, done until the calendar bar's last day; a run that stops short leaves it open).
  - Events > the "Champion's Way" tab (shared tab paging: `BaseTaskWithCommonPatterns.OpenEventsTabAsync`, also Governor Duel) > **Find Elite Rebel** (costs one event mace) centres the map on a Lv. 1 Elite Rebel > its card's Rally > Hold a rally (3 min ticked) > the flag from `ChampionsWaySettings.RallyFlag` (Settings tab; default 8, whose hero brings a rally to 20 stamina instead of 25; 0 = the game's own pick) > Deploy. One rebel at a time: the page is watched until the count rises or its button is back from "Attack Elite Rebel" to "Find Elite Rebel" (the Marching tracker read 0/0 on llsa; ~2-4 min a kill).
  - Short of stamina, Deploy opens "Get More": the free Comforting Embrace Claim, else (`UseStaminaItems`, on by default) two taps on the stamina item's green Use (+10 each, one item a tap), then Deploy again. A Use tap pops up "x18" bulk bubbles, the lower one costing gems: never tapped, nor "Buy & Use". Nothing left: the run stops (gate open).
  - Kill count: white digits under the skull (OCR); chests at 1/3/5/7/10, a lit one glows (yellow pixels) and is tapped, the Rewards popup closed by a tap. Done at 10 kills.
  - Auto-join is stopped first (`RallyTaskBase.SwitchAutoJoinOffAsync`, shared with Bear Hunt) and switched on again after when it was on (`AutoJoinRallyTask.SwitchOnFromBaseAsync`). Priority 1, before AutoHunt (stamina). Up to 50 min a run (`ILongRunningTask`; other tasks 15).
  - Never taps Redeem (left icon: maces into chests) or the gift icon's popups.

- **Cesares Fury** (`CesaresFuryTask`, screenshot tested, calibrated on Asli 2026-12-05): a 3-day event, Events > "Cesares Fury" tab (calendar bar "Cesares Fury").
  - First visit of an event: Champion's / Legend's Initiation tab > Easy … Insane > Challenge > Confirm (one difficulty per event; `CesaresFurySettings`, default Legend + Insane, Settings tab).
  - Then level after level: the page's **Scout** (15 stamina) spawns "Lv. N Cesares ..." next to the city (1 h) and opens its card > **Attack** > flag (`AttackFlag`, default 8: 8 stamina instead of 10) > Deploy; ~15 s a level. Once accepted, the map's event shortcut (Cesares helmet, right column) opens the page, or the Cesares' card while one is up.
  - A card still there after our attack (rechecked after 20 s) = it survived: the run stops and the character is done for the event (`EventRunGate`). Out of stamina / no free march: the gate stays open for the next cycle.
  - Get More (stamina) on Scout or Deploy: `RallyTaskBase.RefillStaminaAsync`, shared with Champion's Way (free Comforting Embrace, else 2 stamina items when `UseStaminaItems`).

- **Voyage of Light** (`VoyageOfLightTask`, Deals hub > ship tab, screenshot tested): Claim All, then Dispatch All (8 h voyages; Complete All costs tokens, never tapped). Then (`VoyageOfLightTask.Treasures.cs`, calibrated on Asli 2026-11-21):
  - the green "+" of the token pill opens the Sails Aloft Pack: only the Exploration Gift's green **Free** (template + colour, once a day via `DailyGate`) is tapped; the rows below are paid packs.
  - **My Treasures** tab: Merge on the top chests (Common, then Premium; the popup starts at the max), Enable on the bottom ones (Exquisite, Majestic; the popup starts at 1, the max arrow first). Active buttons are coloured (saturation 135-150), grey ones ~25.

- **Governor Duel** (`GovernorDuelTask`, screenshot tested, calibrated on llsa 2026-11-19):
  - Events icon (Alliance Mobilization's template) > the "Governor Duel" tab, found by its label while paging the strip with slow drags.
  - 10 challenges a day, reset at 00:00 UTC. The loop reads the screen each step: **Challenge** (opponent matched, "9/10" under it) > the fight (~5 s) > a victory/defeat card, closed by a tap on blank space (360,1235) > **Find Opponent** > Challenge … until "Today's Challenges Completed".
  - Then the Daily Milestone chest (top right, 1/3/5 wins): one tap on a lit chest in its popup claims them all.
  - `DailyGate` once a day; an unknown screen mid-loop leaves the gate open for the next cycle (and saves `logs/screenshots/governorduel/unknown-*.png`). Never taps Edit Squad, the formations or Battle Report.
  - **Sign-up on the event's first day (Sunday)**: missed for the event of 2026-12-13 (bar Sun-Fri, page countdown to Sun 00:00 UTC). Unregistered, the page reads "You did not register for the event and cannot participate." (`not-registered.png`): the task leaves the event alone until the bar's last day (`EventRunGate`). Registering is not built yet: the sign-up page hasn't been seen (register by hand on the next Governor Duel Sunday, or build it from that day's unknown-*.png).

- **Buccaneer Bounty** (`BuccaneerBountyTask` + `.Chests.cs`, screenshot tested, calibrated on llsa 2026-12-16): a 7-day event (calendar bar "Buccaneer Bounty"), the pirate chest icon in the city's right column. Once a day (`DailyGate`) **late in the day** like Arena: `BuccaneerBountySettings.RunAfterUtc` (21:00, on by default, Settings tab), so the day's missions are done first. Priority 26.
  - Three tabs: the chests, Emporium of Enigma (pearl shop, never opened) and Harbor Drill. Harbor Drill first (keys): the Daily Drill sub-tab's green Claims (a claimed row drops down, Continue on it), then the Harbor Drill sub-tab's milestones (rows stay in order; slow drags while its red dot shows). The page remembers the last sub-tab, so both are tapped explicitly.
  - Chests: a 3x3 board, 60 Corsair Keys a chest, classified by colour per cell (`ReadBoard`: red, blue, brown, opened; an opened blue is told apart by its orange reward card). Red ones are opened; blue too with `OpenBlueChests` (off by default); brown never. Tap > "Tips: Use 60 Corsair Key" > Confirm. Then **Refresh** while it is green ("Free", 3 a day; orange = 90 keys, never tapped); the board is empty ~1 s after it. Stops below 60 keys (OCR next to the key icon) or with no free refresh.
  - With too few keys a chest tap opens "Get More" (a €1.19 key pack): only its X. Never taps Open All, "Don't show this again today", Unlock (paid pass), Continue / Obtain Points.
  - Bot runs 2026-12-16 (`--task`): llsa 0 keys (stopped), Asli 1 claim + 2 red chests (160 > 40 keys). Not built: the chests tab's Points track (5/10/20/30/50 pearls rewards); not seen claimable yet.

## Terror Rally
- `TerrorRallyTask`, every cycle right after Farming (priority 4: the gatherers take their queues first). Flow: map search (44,876) > Terror tile > "+" x10 (greys out at the max level) > Search > the Terror's card (the panel stays under it) > Rally > Hold a rally (3 min, ticked by default; ticked again when not) > flag (`TerrorRallySettings.RallyFlag`, default 8, Settings tab) > **Clear All** > one "+" on the first troop row (infantry) > Deploy. Repeats until the Marching count is full or Deploy stays open ("March Queue limit reached!", then Back), at most 6.
- Clear All turns into **Quick Select** (refills the troops) once cleared: it is only tapped on a template match, and without it the run backs out instead of deploying.
- A second search finds another Terror. Flag 8's heroes are already out with the first rally, so later rallies go without heroes (25 stamina instead of 20). Get More: the free Comforting Embrace, items only with `UseStaminaItems` (off by default): 3 a refill (+30, covers a 25 rally; Champion's Way and Cesares Fury use 2). Deploy onto a Terror others already march to opens "Confirmation: Other Troops are marching toward the same target. Deploy anyway?": the deploy screen stays under it, dimmed (`IsDeployDimmed`), so the rally isn't counted; **Cancel** (208,789; never Confirm), then Back off the deploy screen, and the next search finds another Terror (`Outcome.SameTarget`).
- Calibrated on llsa 2026-12-08 by hand: one Lv. 8 Titan Roc rally sent; the second hit "March Queue limit reached!" (an auto-join took the last queue). Bot run 2026-12-08 (`--task`, 4/6 out): 2 rallies sent, the second without heroes, then Marching 6/6.

## Rally mode (beta)
- Its own mode like Castle Battle: the Bot tab's **Rally** tab (or `--rally [--character <name>]`) stops the cycle and runs `TerrorRallyTask` passes on one character (the selected one, else the active one) until Stop or `TerrorRallySettings.ModeHours` (8). Then Run on schedule starts, also when it wasn't running (`ExclusiveModeRunner.RunAsync(resumeSchedule: true)`).
- At most `ModeQueues` (2) own rallies out at once. A pass (`TerrorRallyTask.RallyMode.cs`) stays on the map up to `PassLength` (10 min) and looks at the Marching panel every 15 s; it sends while fewer own rallies are out and a queue is free. Own rally = a panel row with the eye button (`marching-eye.png`) and a teal icon (`CountOwnRallies`, screenshot tested): joined rallies have a beige icon, gathering rows (teal too) the return arrow, marches and returns "»" (llsa 2026-12-11; rallies are often back in 2-3 min, when others kill the Terror first). The count is the larger of the panel's and the send log (`RallyModeStatus`, `RallyModePlanner`, unit-tested: a send counts for at most `RallyLifetime`, 7 min, the tracker drops returned ones, sends under 1 min stay); with no readable count (0/0) the log decides. Out of stamina: next look after 20 min; a failed pass that sent nothing waits 1 min.
- A bear, Viking Vengeance, Castle Battle, Eternity's Reach or Blizzard Brawl that is due ends it (`MakeWayFromRallyMode` in the 30 s timer; the next tick starts the other mode). Auto-join is left as it is.

## Fishing Tournament (beta)
- `FishingTask` (`FishingTask.cs` + `FishingTask.Rewards.cs`, screenshot tested): a scheduled event (Scheduled events list, calendar bar "Fishing", 3 days; `EventCalendar.MayRun`), once a day per character (`DailyGate`), priority 26. Entry: the city's animated "Fishing Tournament" icon (right column, matched with 3 frame templates, 0.65; a miss leaves the gate open for the next cycle) > Skip Marlin's greeting > the Fishing Tournament tab (the tab strip has two scroll states, a slow drag switches them).
- Casts: bait "8/10" (white OCR at scale 3: scale 2 read "1/10" as "10" and "9/10" as "5/10") > Regular Fishing > **Normal Cast** (1 bait) > the round plays idle (~1 min: dive until the 2 shields are bumped away, the reel fills the hook up to 20) > new-species cards ("Tap anywhere to continue") > Haul > **Retreat**. Repeats until 0 bait. Never Fishing Voucher, Power Cast or Ocean Prospector (Treasure Charts); special items (Reel, Ocean Scanner, Lantern) are left unequipped.
- Rewards: the tab's gold chest (yellow pixels), Missions (green Claim on Daily Drill and Season Missions; a grey Claim matches the template too), Fishing Guild (a green **Claim All** at the bottom when several levels wait, Asli; else the free left column's glowing cell, found by a window sliding down to its local maximum, a tap claims it and the list scrolls on; the paid columns are never tapped), Guide (cyan-glowing milestone chest, red-dotted new species cards per category tab, 10 gems each).
- Steering by hand (2026-12-08, Asli): hold and drag, the hook moves 1.5 px per finger px. A steering script at ~4 frames/s dove deeper in the free Trial Stage (the "!" on the tab: 56-59 m vs 41-44 m idle) but scored no better in real casts (207 m / 230 vs idle 190 m / 260), so the task stays idle. A 10x Power Cast would trade 10 rounds for one (same points, far fewer new species for the Guide).

## Key Patterns
- **Config**: Singleton `ConfigurationManager`, JSON-serialized task settings per account.
- **Multi-instance**: Per-instance locks, cached screenshots (500 ms), progressive delays.
- **Screenshots**: ADB `exec:screencap` raw framebuffer (~270 ms). `DecodedScreenshotCache` shares decoded/gray/HSV Mats between matches on the same screenshot byte[].
- **Template matching**: Use search areas and pick thresholds from measured scores (e.g. "0.97-1.00 present, <= 0.47 elsewhere" in a comment next to the constant).
- **Delays**: The `Task.Delay` waits in tasks are tuned to game animations. Don't shorten them for speed. To speed up a step, replace a fixed wait after a tap with a poll for the next screen (`RallyTaskBase.PollAsync`: first look after 700 ms, past the 500 ms screenshot cache that taps don't clear, then every 500 ms), as the rally join/deploy steps do.
- **Scrolling lists**: use slow, short drags (e.g. 200 px over 1.5 s). A fast swipe flings the list a varying distance (300-566 px seen), so rows can skip past unjudged (Alliance Mobilization).

## Live testing on LDPlayer
- adb: `/c/LDPlayer/LDPlayer14/adb.exe`, serial `emulator-5554`, screen 720x1280. In Git Bash prefix adb shell paths with `MSYS_NO_PATHCONV=1`.
- **Never tap/swipe on the emulator while the user's GUI bot is running.** Taps collide with the bot's. Screenshots (`exec-out screencap -p`) are fine.
- Watch a GUI run by tailing the newest of `logs/logs.txt` / `logs/logs_NNN.txt`. Normal noise you can ignore:
  - `Could not find 'x.png' (best confidence ...)`
  - `Could not parse march count` (AutoHunt falls back to 1)
  - `[Locator] Could not detect any known view`, when it recovers via the back-arrow loop
- Use screenshots for coordinates. LDPlayer's `getevent` touch coordinates don't map 1:1 to screen pixels.
- Don't modify the user's `configs/config.json` or `configs/default_config.json` for tests; use a scratch copy. The GUI keeps its config loaded and may overwrite edits, so ask the user to change task toggles in the GUI.
- To test one task: the ▶ button next to it on the Bot tab, with the character selected, or restart the GUI with `--task <TaskType> --character <name>` (no GUI clicks needed). It starts LDPlayer if needed, switches character and ignores the task's own timer/daily gate and its on/off switch (`BaseTaskWithCommonPatterns.RunByHand`). The log shows `▶ Single run: ...` and `▶ Single run of X done: ok|failed ...`.
- The Bot tab is a task dashboard (`TaskDashboardViewModel`): run history in `data/task_history.json`, next run from `IScheduledTask` and `CycleManagementService.NextCycleUtc`. Characters are linked to their game account ID (`accountId` in the config) after Account Detection, so per-character data needs Change Account ("Switch characters each cycle") to have run once.
- Settings > Tasks picks which tasks show on the Bot tab (`hiddenTasks` in the config); hidden tasks never run. The task switches on the Bot tab are `enabledTasks`.
- Debug screenshots for a task go under `logs/screenshots/<task>/` next to the exe; remove the saving before committing.
- Characters on the test login: [KFC]llsa (account 1104083889) and [KFC]Asli (34431520).
- Measuring template scores: Python 3.9 with `cv2` is installed (PIL is not). Score present vs absent screenshots with `cv2.matchTemplate(..., cv2.TM_CCOEFF_NORMED)`; Python needs Windows paths (`cygpath -m`).

## Gotchas
- **Native deps via Git LFS**: the Tesseract/Leptonica DLLs (`runtimes/`) are Git LFS objects. Run `git lfs install` before cloning (or `git lfs pull` after) or OCR will fail at runtime.
- **"Device emulator-5554 not found" while LDPlayer shows Android**: LDPlayer's ADB debugging is off (`"basicSettings.adbDebug": 1` missing from `vms/config/leidian0.config`), so the emulator opens no adb port. `AdbRecoveryService` switches it back on; by hand: LDPlayer Settings > Other settings > ADB debugging > Open local connection.
- **StaticResourceExtension error**: Check for duplicate converters between App.xaml and views.
- **Version**: Pass `-p:Version=x.x.x` to the build (single source of truth).
- **Debug vs Release**: Debug allocates a console for log output.

## Git
- Push to the fork only: `git push mine main` (Carrandas/Kingshot-bot). `origin` is the upstream KingshotAuto repo, where the user has no push rights.
- Commit or push only when the user asks.

## Security / Open-source notes
- Never commit secrets/keys.
- The app sends no telemetry and performs no license or online checks.
- This automates a third-party game and may violate that game's Terms of Service (see `SECURITY.md`). Use at your own risk.

## More Info
- `README.md`: overview, prerequisites, build/run
- `CONTRIBUTING.md`: how to contribute
- `docs/ARCHITECTURE.md`: detailed architecture, code patterns, task system
- `todo.md`: open work items
