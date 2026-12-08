using System;
using System.Collections.Generic;
using System.Linq;
using KCSG;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;
using KCSGLayoutDef = KCSG.StructureLayoutDef;

namespace MUGB
{
    public enum MUGBStartScenarioKind
    {
        Exile,
        StrandedSquad,
        GoldenCaravan,
        HuntedToHunter
    }

    public sealed class ScenPart_MUGB_PlayerPawnsArriveAtEdge : ScenPart
    {
        private const int WalkInDistance = 10;

        private Map arrivalMap;
        private IntVec3 walkInCenter = IntVec3.Invalid;
        private readonly List<Pawn> arrivingPawns = new List<Pawn>();
        private readonly List<Thing> pendingStartingThings = new List<Thing>();
        private int expectedStartingThingGroups;

        public override void GenerateIntoMap(Map map)
        {
            GameInitData initData = Find.GameInitData;
            if (initData?.startingAndOptionalPawns.NullOrEmpty() != false)
            {
                Log.Error("[MUGB] The goblin starting party could not be placed because no starting pawns were configured.");
                return;
            }

            List<Thing> party = initData.startingAndOptionalPawns.Cast<Thing>().ToList();
            List<Thing> startingThings = Find.Scenario.AllParts
                .SelectMany(part => part.PlayerStartingThings())
                .ToList();
            for (int i = 0; i < startingThings.Count; i++)
            {
                Thing thing = startingThings[i];
                if (thing.def.CanHaveFaction)
                {
                    thing.SetFactionDirect(Faction.OfPlayer);
                }
                party.Add(thing);
            }

            int pawnCount = party.Count(thing => thing is Pawn);
            IntVec3 arrivalCell;
            if (!RCellFinder.TryFindRandomPawnEntryCell(out arrivalCell, map, 1f, false)
                || NearbyStandableCells(arrivalCell, map, pawnCount).Count < pawnCount)
            {
                arrivalCell = FindClosestStandableCellToEdge(map, pawnCount);
            }
            if (!arrivalCell.IsValid)
            {
                Log.Error("[MUGB] The goblin starting party could not find any standable edge approach on the starting map.");
                return;
            }

            List<IntVec3> spawnCells = NearbyStandableCells(arrivalCell, map, pawnCount);
            if (spawnCells.Count < pawnCount)
            {
                Log.Error("[MUGB] The goblin starting party could not find enough distinct cells near one map edge.");
                return;
            }

            arrivalMap = map;
            walkInCenter = FindWalkInCenter(arrivalCell, map);
            arrivingPawns.Clear();
            pendingStartingThings.Clear();
            expectedStartingThingGroups = startingThings.Count;
            int spawnCellIndex = 0;
            foreach (Thing thing in party)
            {
                IntVec3 spawnCell = spawnCells[Math.Min(spawnCellIndex, spawnCells.Count - 1)];
                if (thing is Pawn pawn)
                {
                    GenSpawn.Spawn(pawn, spawnCell, map, Rot4.Random);
                    arrivingPawns.Add(pawn);
                    spawnCellIndex++;
                }
                else
                {
                    // 한국어 의도: 시작 물품은 여기서 바로 깔지 않고 맵 생성이 다 끝난 뒤
                    // PostGameStart에서 폰 발치에 놓습니다. 이 시점 뒤에도 다른 모드의 생성 단계
                    // (예: As Above, So Below의 지층 깎기)가 맵을 고쳐 쓰는데, 그때 가장자리에
                    // 놓인 물품이 통째로 지워졌습니다. 폰은 그 모드가 구조해 주지만 물품은 아닙니다.
                    pendingStartingThings.Add(thing);
                }
            }
        }

        public override void PostGameStart()
        {
            if (arrivalMap == null || !walkInCenter.IsValid)
            {
                return;
            }

            RelocatePartyToEdgeIfMoved();

            // 다른 모드가 폰을 옮겼을 수 있으니, 원래 잡아둔 지점보다 실제 폰 위치를 먼저 씁니다.
            Pawn anchor = arrivingPawns.FirstOrDefault(p => p != null && p.Spawned && p.Map == arrivalMap);
            IntVec3 dropCenter = anchor != null ? anchor.Position : walkInCenter;
            int lostStartingThings = 0;
            for (int i = pendingStartingThings.Count - 1; i >= 0; i--)
            {
                Thing thing = pendingStartingThings[i];
                if (thing.Destroyed)
                {
                    Log.Warning($"[MUGB] Starting item {thing.def?.defName ?? "<unknown>"} was destroyed before it could be placed.");
                    pendingStartingThings.RemoveAt(i);
                    lostStartingThings++;
                    continue;
                }
                if (thing.Spawned
                    || GenPlace.TryPlaceThing(thing, dropCenter, arrivalMap, ThingPlaceMode.Near)
                    || GenPlace.TryPlaceThing(thing, walkInCenter, arrivalMap, ThingPlaceMode.Near))
                {
                    pendingStartingThings.RemoveAt(i);
                }
            }

            foreach (Thing thing in pendingStartingThings)
            {
                Log.Error($"[MUGB] Failed to place starting item {thing.def?.defName ?? "<unknown>"} after retrying on the completed map.");
            }

            for (int i = 0; i < arrivingPawns.Count; i++)
            {
                Pawn pawn = arrivingPawns[i];
                if (!pawn.Spawned || pawn.Map != arrivalMap)
                {
                    continue;
                }

                IntVec3 destination = FindReachableWalkInCell(pawn, walkInCenter, arrivalMap, i);
                if (!destination.IsValid || destination == pawn.Position)
                {
                    continue;
                }

                Job job = JobMaker.MakeJob(JobDefOf.Goto, destination);
                job.locomotionUrgency = LocomotionUrgency.Walk;
                pawn.jobs.StartJob(job, JobCondition.InterruptForced);
            }

            int placedStartingThingGroups = expectedStartingThingGroups - pendingStartingThings.Count - lostStartingThings;
            Log.Message($"[MUGB] Starting party placed with {arrivingPawns.Count} pawns and {placedStartingThingGroups}/{expectedStartingThingGroups} starting item groups.");
            arrivingPawns.Clear();
            pendingStartingThings.Clear();
            arrivalMap = null;
            walkInCenter = IntVec3.Invalid;
        }

        // 한국어 의도: As Above, So Below II는 맵 생성 끝에 지형을 "지표 띠"로 깎으면서, 띠 밖에 있던
        // 플레이어 폰을 바닐라 시작 지점(대개 맵 중앙, 고대 유적 안일 때도 있음)으로 순간이동시킵니다.
        // 그러면 가장자리에서 걸어 들어오는 연출이 깨지고 폰이 맵 한가운데서 "뿅" 하고 나타납니다.
        // 그래서 맵 생성이 완전히 끝난 지금, 파티가 가장자리에서 떨어져 있으면 지금 지형 기준으로
        // 걸어서 닿는 가장자리를 다시 골라 옮깁니다. 가장자리에 그대로 있으면 아무것도 하지 않습니다.
        private const int EdgeTolerance = 8;

        private void RelocatePartyToEdgeIfMoved()
        {
            Map map = arrivalMap;
            List<Pawn> party = arrivingPawns.Where(p => p != null && p.Spawned && p.Map == map).ToList();
            if (party.Count == 0)
            {
                return;
            }

            // 한 명만 구조돼 옮겨진 경우도 있으므로, 가장자리에서 떨어진 폰을 기준으로 삼습니다.
            Pawn anchor = party.FirstOrDefault(p => EdgeDistance(p.Position, map) > EdgeTolerance);
            if (anchor == null)
            {
                return;
            }

            TraverseParms traverse = TraverseParms.For(TraverseMode.PassDoors);
            bool CanWalkInFrom(IntVec3 cell)
            {
                return map.reachability.CanReach(cell, anchor.Position, PathEndMode.OnCell, traverse)
                    && NearbyStandableCells(cell, map, party.Count).Count >= party.Count;
            }

            if (!RCellFinder.TryFindRandomPawnEntryCell(out IntVec3 edgeCell, map, 1f, false, CanWalkInFrom)
                && !RCellFinder.TryFindRandomPawnEntryCell(out edgeCell, map, 1f, true, CanWalkInFrom))
            {
                Log.Warning("[MUGB] The starting party was moved away from the map edge by another mod, and no reachable edge was found to move it back.");
                return;
            }

            List<IntVec3> cells = NearbyStandableCells(edgeCell, map, party.Count);
            for (int i = 0; i < party.Count; i++)
            {
                Pawn pawn = party[i];
                pawn.Position = cells[Math.Min(i, cells.Count - 1)];
                pawn.Notify_Teleported(endCurrentJob: true, resetTweenedPos: true);
            }

            walkInCenter = FindWalkInCenter(edgeCell, map);
            Log.Message($"[MUGB] Moved the starting party back to the map edge at {edgeCell} after another mod relocated it.");
        }

        private static int EdgeDistance(IntVec3 cell, Map map)
        {
            return Math.Min(Math.Min(cell.x, map.Size.x - 1 - cell.x), Math.Min(cell.z, map.Size.z - 1 - cell.z));
        }

        private static List<IntVec3> NearbyStandableCells(IntVec3 center, Map map, int required)
        {
            List<IntVec3> cells = GenRadial.RadialCellsAround(center, 5f, true)
                .Where(cell => cell.InBounds(map) && cell.Standable(map))
                .OrderBy(cell => cell.DistanceToSquared(center))
                .ToList();
            if (cells.Count == 0)
            {
                cells.Add(center);
            }
            return cells.Take(Math.Max(required, 1)).ToList();
        }

        private static IntVec3 FindWalkInCenter(IntVec3 edgeCell, Map map)
        {
            Vector3 direction = (map.Center.ToVector3Shifted() - edgeCell.ToVector3Shifted()).normalized;
            IntVec3 desired = edgeCell + new IntVec3(
                Mathf.RoundToInt(direction.x * WalkInDistance),
                0,
                Mathf.RoundToInt(direction.z * WalkInDistance));
            return desired.ClampInsideMap(map);
        }

        private static IntVec3 FindReachableWalkInCell(Pawn pawn, IntVec3 center, Map map, int offset)
        {
            foreach (IntVec3 cell in GenRadial.RadialCellsAround(center, 5f, true).Skip(offset % 8))
            {
                if (cell.InBounds(map)
                    && cell.Standable(map)
                    && map.reachability.CanReach(pawn.Position, cell, PathEndMode.OnCell, TraverseParms.For(pawn)))
                {
                    return cell;
                }
            }
            return IntVec3.Invalid;
        }

        private static IntVec3 FindClosestStandableCellToEdge(Map map, int pawnCount)
        {
            IntVec3 best = IntVec3.Invalid;
            int bestEdgeDistance = int.MaxValue;
            float bestCenterDistance = float.MaxValue;
            for (int z = 0; z < map.Size.z; z++)
            {
                for (int x = 0; x < map.Size.x; x++)
                {
                    IntVec3 cell = new IntVec3(x, 0, z);
                    if (!cell.Standable(map))
                    {
                        continue;
                    }

                    int nearbyStandable = 0;
                    foreach (IntVec3 nearby in CellRect.CenteredOn(cell, 9, 9).ClipInsideMap(map))
                    {
                        if (nearby.Standable(map))
                        {
                            nearbyStandable++;
                        }
                    }
                    if (nearbyStandable < pawnCount + 8)
                    {
                        continue;
                    }

                    int edgeDistance = Math.Min(Math.Min(x, map.Size.x - 1 - x), Math.Min(z, map.Size.z - 1 - z));
                    float centerDistance = cell.DistanceToSquared(map.Center);
                    if (edgeDistance < bestEdgeDistance || (edgeDistance == bestEdgeDistance && centerDistance < bestCenterDistance))
                    {
                        best = cell;
                        bestEdgeDistance = edgeDistance;
                        bestCenterDistance = centerDistance;
                    }
                }
            }
            return best;
        }
    }

    public sealed class ScenPart_MUGB_StartScenarioController : ScenPart
    {
        // 미디블 오버홀은 권장 선행이지 필수가 아닙니다. 마을 레이아웃처럼 그 모드의
        // 물건에 기대는 부분은 이 값으로 켜져 있는지 확인하고 갈라집니다.
        private const string MedievalOverhaulPackageId = "DankPyon.Medieval.Overhaul";

        public MUGBStartScenarioKind scenarioKind;

        private bool initialMapHandled;
        private bool startingLoadoutApplied;
        private bool startingResearchApplied;
        private bool startDialogShown;
        private bool scheduledThreatExecuted;
        private bool villageNeutralized;
        private bool villageLetterSent;
        private bool returnWarningSent;
        private bool returnRaidExecuted;
        private bool villageInteriorFogApplied;
        private int villageFogVersion;
        private int scheduledThreatTick = -1;
        private int forcedReturnTick = -1;
        private int returnRaidTick = -1;
        private int nextVillageCheckTick = -1;
        private Map villageMap;
        private IntVec3 villageCenter = IntVec3.Invalid;
        private int villageRectMinX = -1;
        private int villageRectMinZ = -1;
        private int villageRectMaxX = -1;
        private int villageRectMaxZ = -1;
        private List<Pawn> villageResidents = new List<Pawn>();

        // '사냥감에서 사냥꾼으로' 전용 상태입니다.
        // 습격 3회는 시작 틱 기준 고정 날짜에 한 번씩만 옵니다. 매 틱 하는 일은
        // 정수 비교 한 번뿐이고, 실제 계산은 다음 습격 시점에만 돕니다.
        private int huntedStartTick = -1;
        private int huntedWaveIndex;
        private int huntedNextWaveTick = -1;
        private bool huntedSlaveHandled;

        // 척후 2일차, 고블린 사냥꾼 5일차, 배신당한 고블린 무리 6일차.
        private static readonly int[] HuntedWaveDays = { 2, 5, 6 };

        private const int VillageCheckInterval = 250;
        private const int CurrentVillageFogVersion = 2;

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref scenarioKind, "scenarioKind");
            Scribe_Values.Look(ref initialMapHandled, "initialMapHandled");
            Scribe_Values.Look(ref startingLoadoutApplied, "startingLoadoutApplied");
            Scribe_Values.Look(ref startingResearchApplied, "startingResearchApplied");
            Scribe_Values.Look(ref startDialogShown, "startDialogShown");
            Scribe_Values.Look(ref scheduledThreatExecuted, "scheduledThreatExecuted");
            Scribe_Values.Look(ref villageNeutralized, "villageNeutralized");
            Scribe_Values.Look(ref villageLetterSent, "villageLetterSent");
            Scribe_Values.Look(ref returnWarningSent, "returnWarningSent");
            Scribe_Values.Look(ref returnRaidExecuted, "returnRaidExecuted");
            Scribe_Values.Look(ref villageInteriorFogApplied, "villageInteriorFogApplied");
            Scribe_Values.Look(ref villageFogVersion, "villageFogVersion");
            Scribe_Values.Look(ref scheduledThreatTick, "scheduledThreatTick", -1);
            Scribe_Values.Look(ref forcedReturnTick, "forcedReturnTick", -1);
            Scribe_Values.Look(ref returnRaidTick, "returnRaidTick", -1);
            Scribe_Values.Look(ref nextVillageCheckTick, "nextVillageCheckTick", -1);
            Scribe_References.Look(ref villageMap, "villageMap");
            Scribe_Values.Look(ref villageCenter, "villageCenter", IntVec3.Invalid);
            Scribe_Values.Look(ref villageRectMinX, "villageRectMinX", -1);
            Scribe_Values.Look(ref villageRectMinZ, "villageRectMinZ", -1);
            Scribe_Values.Look(ref villageRectMaxX, "villageRectMaxX", -1);
            Scribe_Values.Look(ref villageRectMaxZ, "villageRectMaxZ", -1);
            Scribe_Collections.Look(ref villageResidents, "villageResidents", LookMode.Reference);
            Scribe_Values.Look(ref huntedStartTick, "huntedStartTick", -1);
            Scribe_Values.Look(ref huntedWaveIndex, "huntedWaveIndex");
            Scribe_Values.Look(ref huntedNextWaveTick, "huntedNextWaveTick", -1);
            Scribe_Values.Look(ref huntedSlaveHandled, "huntedSlaveHandled");
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                villageResidents ??= new List<Pawn>();
            }
        }

        public override string Summary(Scenario scen)
        {
            return "MUGB_StartScenarioSummary".Translate();
        }

        public override void Notify_PawnGenerated(Pawn pawn, PawnGenerationContext context, bool redressed)
        {
            if (scenarioKind == MUGBStartScenarioKind.StrandedSquad
                && context == PawnGenerationContext.PlayerStarter
                && GoblinUtility.IsGoblin(pawn))
            {
                EquipStrandedCandidate(pawn);
            }
            else if (scenarioKind == MUGBStartScenarioKind.HuntedToHunter
                && context == PawnGenerationContext.PlayerStarter
                && GoblinUtility.IsGoblin(pawn))
            {
                // 시작 화면에서도 갑옷 차림이 보이도록 생성 시점에 입힙니다.
                // 무기는 정해진 4종을 나눠 줘야 해서 게임 시작 때 지급합니다.
                ResetCombatLoadout(pawn);
                WearSquadArmor(pawn, GoblinUtility.IsHobgoblin(pawn));
            }
        }

        public override void PostMapGenerate(Map map)
        {
            if (initialMapHandled)
            {
                return;
            }

            if (Find.Maps.Any(existing => existing != map && existing.IsPlayerHome))
            {
                initialMapHandled = true;
                Log.Warning("[MUGB] Starting village generation was skipped because this is not the first player home map.");
                return;
            }

            initialMapHandled = true;
            if (scenarioKind == MUGBStartScenarioKind.StrandedSquad)
            {
                TryGenerateStartingVillage(map);
            }
        }

        public override void PostGameStart()
        {
            int now = Find.TickManager.TicksGame;
            TryApplyStartingVillageInteriorFog();
            if (!startingLoadoutApplied)
            {
                ApplyStartingLoadout();
                startingLoadoutApplied = true;
            }
            if (!startingResearchApplied)
            {
                ApplyStartingResearch();
                startingResearchApplied = true;
            }

            if (scheduledThreatTick < 0)
            {
                scheduledThreatTick = scenarioKind switch
                {
                    MUGBStartScenarioKind.Exile => now + 3 * GenDate.TicksPerDay,
                    MUGBStartScenarioKind.GoldenCaravan => now + Rand.RangeInclusive(4, 6) * GenDate.TicksPerDay,
                    _ => -1
                };
            }

            if (scenarioKind == MUGBStartScenarioKind.HuntedToHunter)
            {
                if (!huntedSlaveHandled)
                {
                    // 시작 노예는 한 번만 시도합니다. 실패해도 다시 만들지 않아
                    // 불러오기마다 노예가 늘어나는 일이 없습니다.
                    huntedSlaveHandled = true;
                    try
                    {
                        SpawnHuntedSlave();
                    }
                    catch (Exception ex)
                    {
                        Log.Error("[MUGB] Starting slave could not be created. The scenario will continue without her.\n" + ex);
                    }
                }
                if (huntedStartTick < 0)
                {
                    huntedStartTick = now;
                    huntedWaveIndex = 0;
                    huntedNextWaveTick = now + HuntedWaveDays[0] * GenDate.TicksPerDay;
                }
            }

            if (scenarioKind == MUGBStartScenarioKind.StrandedSquad && forcedReturnTick < 0)
            {
                forcedReturnTick = now + Rand.RangeInclusive(10, 15) * GenDate.TicksPerDay;
                nextVillageCheckTick = now + VillageCheckInterval;
            }

            if (!startDialogShown)
            {
                Find.WindowStack.Add(new Dialog_MessageBox(StartTextForScenario(), "Close".Translate()));
                startDialogShown = true;
            }
        }

        public override void Tick()
        {
            int now = Find.TickManager.TicksGame;
            if (scenarioKind == MUGBStartScenarioKind.HuntedToHunter)
            {
                // 습격이 다 끝나면 huntedNextWaveTick이 -1이 되어 이후로는 비교 한 번으로 끝납니다.
                if (huntedNextWaveTick >= 0 && now >= huntedNextWaveTick)
                {
                    ExecuteNextHuntedWave();
                }
                return;
            }
            if (scenarioKind == MUGBStartScenarioKind.StrandedSquad
                && villageFogVersion < CurrentVillageFogVersion)
            {
                TryApplyStartingVillageInteriorFog();
            }
            if (!scheduledThreatExecuted && scheduledThreatTick >= 0 && now >= scheduledThreatTick)
            {
                scheduledThreatExecuted = true;
                if (scenarioKind == MUGBStartScenarioKind.Exile)
                {
                    SpawnExileTrackers();
                }
                else if (scenarioKind == MUGBStartScenarioKind.GoldenCaravan)
                {
                    ExecuteGoldenRaid();
                }
            }

            if (scenarioKind != MUGBStartScenarioKind.StrandedSquad || returnRaidExecuted)
            {
                return;
            }

            if (!returnWarningSent && forcedReturnTick > 0 && now >= forcedReturnTick - GenDate.TicksPerDay)
            {
                SendReturnWarning();
                returnWarningSent = true;
            }

            if (!villageNeutralized && nextVillageCheckTick > 0 && now >= nextVillageCheckTick)
            {
                nextVillageCheckTick = now + VillageCheckInterval;
                if (!VillageHasActiveDefender())
                {
                    villageNeutralized = true;
                    returnRaidTick = now + 2 * GenDate.TicksPerDay;
                    SendVillageNeutralizedLetter();
                }
            }

            int dueTick = villageNeutralized ? returnRaidTick : forcedReturnTick;
            if (dueTick > 0 && now >= dueTick)
            {
                returnRaidExecuted = true;
                SpawnVillageReturners();
            }
        }

        private TaggedString StartTextForScenario()
        {
            return scenarioKind switch
            {
                MUGBStartScenarioKind.Exile => "MUGB_ExileStartText".Translate(),
                MUGBStartScenarioKind.StrandedSquad => "MUGB_StrandedStartText".Translate(),
                MUGBStartScenarioKind.HuntedToHunter => "MUGB_HuntedStartText".Translate(),
                _ => "MUGB_GoldenStartText".Translate()
            };
        }

        private void ApplyStartingResearch()
        {
            if (scenarioKind != MUGBStartScenarioKind.StrandedSquad
                || !ModsConfig.IsActive(MedievalOverhaulPackageId))
            {
                return;
            }

            FinishStartingResearch("DankPyon_Lumber");
            FinishStartingResearch("Stonecutting");
        }

        private static void FinishStartingResearch(string defName)
        {
            ResearchProjectDef project = DefDatabase<ResearchProjectDef>.GetNamedSilentFail(defName);
            if (project != null && !project.IsFinished)
            {
                Find.ResearchManager.FinishProject(project, false, null, false);
            }
        }

        private void ApplyStartingLoadout()
        {
            List<Pawn> pawns = Find.Maps
                .SelectMany(map => map.mapPawns.FreeColonistsSpawned)
                .Where(GoblinUtility.IsGoblin)
                .OrderByDescending(GoblinUtility.IsHobgoblin)
                .ToList();
            if (pawns.Count == 0)
            {
                Log.Warning("[MUGB] No spawned starting goblins were found for scenario loadout.");
                return;
            }

            switch (scenarioKind)
            {
                case MUGBStartScenarioKind.Exile:
                    EquipExile(pawns[0]);
                    break;
                case MUGBStartScenarioKind.StrandedSquad:
                    EquipStrandedSquad(pawns);
                    break;
                case MUGBStartScenarioKind.GoldenCaravan:
                    EquipGoldenCaravan(pawns);
                    break;
                case MUGBStartScenarioKind.HuntedToHunter:
                    EquipHuntedSquad(pawns);
                    break;
            }
        }

        private static void EquipExile(Pawn pawn)
        {
            ResetCombatLoadout(pawn);
            Wear(pawn, RandomDef("MUGB_Apparel_GoblinBodyWrap", "MUGB_Apparel_GoblinLoincloth"), QualityCategory.Poor, 0.75f);
            Wear(pawn, DefDatabase<ThingDef>.GetNamedSilentFail("MUGB_Apparel_HumanHideMantle"), QualityCategory.Poor, 0.70f);
            Equip(pawn, DefDatabase<ThingDef>.GetNamedSilentFail("MUGB_GoblinRepeatingCrossbow"), QualityCategory.Good);

            ThingDef melee = RandomDef("MUGB_GoblinDagger", "MUGB_GoblinCleaver", "MUGB_GoblinCurvedBlade", "MUGB_GoblinBoneAxe");
            SpawnNear(pawn, MakeThing(melee, QualityCategory.Poor));

            ThingDef specialDef = MUGBSpecialWeaponUtility.EligibleDefNames
                .Select(DefDatabase<ThingDef>.GetNamedSilentFail)
                .Where(def => def != null)
                .RandomElementWithFallback();
            Thing special = MakeThing(specialDef, QualityCategory.Normal);
            if (special != null)
            {
                MUGBSpecialWeaponUtility.Activate(special, 1, 2);
                SpawnNear(pawn, special);
            }
        }

        private static void EquipStrandedSquad(List<Pawn> pawns)
        {
            string[] reserveWeapons =
            {
                "MUGB_GoblinDagger", "MUGB_GoblinChainSnare", "MUGB_GoblinBlowdart"
            };

            foreach (Pawn pawn in pawns)
            {
                if (pawn.equipment?.Primary == null || pawn.apparel?.WornApparelCount < 2)
                {
                    EquipStrandedCandidate(pawn);
                }
            }

            Pawn anchor = pawns[0];
            foreach (string defName in reserveWeapons)
            {
                SpawnNear(anchor, MakeThing(DefDatabase<ThingDef>.GetNamedSilentFail(defName), QualityCategory.Normal));
            }
        }

        private static void EquipStrandedCandidate(Pawn pawn)
        {
            bool hob = GoblinUtility.IsHobgoblin(pawn);
            ResetCombatLoadout(pawn);
            WearSquadArmor(pawn, hob);

            ThingDef weapon = RandomDef(
                "MUGB_GoblinMusket",
                "MUGB_GoblinCrossbow",
                "MUGB_GoblinSpear",
                "MUGB_GoblinCurvedBlade",
                "MUGB_GoblinMachete");
            Equip(pawn, weapon, hob ? QualityCategory.Good : QualityCategory.Normal);
        }

        // 낙오 분대와 '사냥감에서 사냥꾼으로'가 같이 쓰는 대충 걸친 분대 갑옷입니다.
        private static void WearSquadArmor(Pawn pawn, bool hob)
        {
            WearGoblinUnderlayer(pawn, hob ? QualityCategory.Normal : QualityCategory.Poor);
            Wear(pawn,
                hob
                    ? RandomDef("MUGB_Apparel_GoblinScaleArmor", "MUGB_Apparel_GoblinChestplate", "MUGB_Apparel_GoblinTorsoArmorA")
                    : RandomDef("MUGB_Apparel_GoblinChainArmor", "MUGB_Apparel_WoodArmorA", "MUGB_Apparel_GoblinChestplate"),
                hob ? QualityCategory.Normal : QualityCategory.Poor,
                Rand.Range(0.55f, 0.90f));

            if (hob || Rand.Chance(0.75f))
            {
                Wear(pawn,
                    hob
                        ? RandomDef("MUGB_Apparel_KettleHelmetA", "MUGB_Apparel_WarHelmetA", "MUGB_Apparel_HammerHelmet")
                        : RandomDef("MUGB_Apparel_CrudeHelmetA", "MUGB_Apparel_BirdHelmetA", "MUGB_Apparel_KettleHelmetA"),
                    hob ? QualityCategory.Normal : QualityCategory.Poor,
                    Rand.Range(0.55f, 0.90f));
            }
        }

        private static void EquipHuntedSquad(List<Pawn> pawns)
        {
            // 석궁·장궁·창은 셋에게 하나씩 쥐여주고, 칼류 하나는 여분으로 발치에 둡니다.
            string[] weapons = { "MUGB_GoblinCrossbow", "Bow_Great", "MUGB_GoblinSpear" };
            for (int i = 0; i < pawns.Count; i++)
            {
                Pawn pawn = pawns[i];
                if (pawn.apparel == null || pawn.apparel.WornApparelCount < 2)
                {
                    ResetCombatLoadout(pawn);
                    WearSquadArmor(pawn, GoblinUtility.IsHobgoblin(pawn));
                }
                if (i < weapons.Length)
                {
                    Equip(pawn, DefDatabase<ThingDef>.GetNamedSilentFail(weapons[i]), QualityCategory.Normal);
                }
            }

            ThingDef blade = RandomDef("MUGB_GoblinDagger", "MUGB_GoblinCurvedBlade", "MUGB_GoblinMachete", "MUGB_GoblinCleaver");
            SpawnNear(pawns[0], MakeThing(blade, QualityCategory.Normal));
        }

        private void SpawnHuntedSlave()
        {
            // 노예 상태와 노예 목줄·몸싸개는 모두 Ideology 기능입니다.
            // DLC가 없으면 억지로 죄수 등으로 바꾸지 않고 그냥 생략합니다.
            if (!ModsConfig.IdeologyActive)
            {
                Log.Message("[MUGB] Ideology is not active, so the starting slave was skipped.");
                return;
            }

            PawnKindDef kind = DefDatabase<PawnKindDef>.GetNamedSilentFail("MUGB_StartHuntedSlave");
            Pawn anchor = Find.Maps
                .SelectMany(map => map.mapPawns.FreeColonistsSpawned)
                .FirstOrDefault(GoblinUtility.IsGoblin);
            if (kind == null || anchor?.Map == null)
            {
                Log.Warning("[MUGB] Starting slave could not find her PawnKind or a goblin to follow.");
                return;
            }

            Map map = anchor.Map;
            List<TraitDef> forcedTraits = new[] { "MGB_Feminine", "Delicate" }
                .Select(DefDatabase<TraitDef>.GetNamedSilentFail)
                .Where(def => def != null)
                .ToList();
            float age = Rand.Range(18f, 20.9f);
            // 원래 소속은 상단에 정보를 받은 고블린 사냥꾼으로 둡니다. 반란해 도망치면 그쪽으로 갑니다.
            Faction origin = FindHunterFaction();
            PawnGenerationRequest request = new PawnGenerationRequest(
                kind,
                origin,
                PawnGenerationContext.NonPlayer,
                map.Tile,
                forceGenerateNewPawn: true,
                canGeneratePawnRelations: false,
                fixedBiologicalAge: age,
                fixedChronologicalAge: age,
                fixedGender: Gender.Female,
                forcedTraits: forcedTraits,
                developmentalStages: DevelopmentalStage.Adult,
                dontGiveWeapon: true,
                // 사냥꾼 세력의 제노타입 비율을 따르지 않고 일반 인간으로 고정합니다.
                forcedXenotype: ModsConfig.BiotechActive ? XenotypeDefOf.Baseliner : null);
            Pawn slave = PawnGenerator.GeneratePawn(request);

            // 체형은 여성형이나 마른 체형 중 하나로 고정합니다. 옷을 입히기 전에 바꿔야
            // 옷 그래픽도 그 체형으로 잡힙니다.
            if (slave.story != null)
            {
                slave.story.bodyType = Rand.Bool ? BodyTypeDefOf.Female : BodyTypeDefOf.Thin;
            }

            // 상단에 끌려다니던 포로라 손에 익은 기술이 거의 없습니다.
            if (slave.skills != null)
            {
                foreach (SkillRecord skill in slave.skills.skills)
                {
                    if (!skill.TotallyDisabled)
                    {
                        skill.Level = Math.Min(skill.Level, Rand.RangeInclusive(0, 3));
                        skill.xpSinceLastLevel = 0f;
                    }
                }
            }

            // 옷은 바닐라 몸싸개(Apparel_TribalA)와 노예 목줄만 고정으로 입힙니다. 노예 구속구는 쓰지 않습니다.
            ResetCombatLoadout(slave);
            Wear(slave, DefDatabase<ThingDef>.GetNamedSilentFail("Apparel_TribalA"), QualityCategory.Poor, Rand.Range(0.6f, 0.85f));
            Wear(slave, DefDatabase<ThingDef>.GetNamedSilentFail("Apparel_Collar"), QualityCategory.Poor, Rand.Range(0.6f, 0.85f));

            IntVec3 cell = CellFinder.RandomClosewalkCellNear(anchor.Position, map, 3);
            GenSpawn.Spawn(slave, cell, map, Rot4.Random);
            // 생성 후 체형을 바꿨으니 몸·옷 그래픽을 새 체형으로 다시 그리게 합니다.
            slave.Drawer?.renderer?.SetAllGraphicsDirty();
            slave.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Slave);
            // 노예 상태로 바뀐 뒤에 필요 욕구를 다시 붙여야 억압 수치가 생깁니다.
            slave.needs?.AddOrRemoveNeedsAsAppropriate();
            Need_Suppression suppression = slave.needs?.TryGetNeed<Need_Suppression>();
            if (suppression != null)
            {
                suppression.CurLevel = suppression.MaxLevel;
            }

            // 고블린들과 같은 곳으로 걸어 들어오게 합니다.
            IntVec3 destination = anchor.CurJob != null && anchor.CurJob.targetA.Cell.IsValid
                ? anchor.CurJob.targetA.Cell
                : anchor.Position;
            destination = CellFinder.RandomClosewalkCellNear(destination, map, 2);
            if (destination.IsValid && destination != slave.Position
                && map.reachability.CanReach(slave.Position, destination, PathEndMode.OnCell, TraverseParms.For(slave)))
            {
                Job job = JobMaker.MakeJob(JobDefOf.Goto, destination);
                job.locomotionUrgency = LocomotionUrgency.Walk;
                slave.jobs.StartJob(job, JobCondition.InterruptForced);
            }
        }

        private void ExecuteNextHuntedWave()
        {
            // 먼저 다음 단계로 넘겨 둡니다. 습격 생성이 예외로 실패해도
            // 같은 습격을 매 틱 다시 시도하며 로그를 쏟아내지 않습니다.
            int wave = huntedWaveIndex;
            huntedWaveIndex++;
            huntedNextWaveTick = huntedWaveIndex < HuntedWaveDays.Length
                ? huntedStartTick + HuntedWaveDays[huntedWaveIndex] * GenDate.TicksPerDay
                : -1;

            Map map = Find.AnyPlayerHomeMap;
            if (map == null)
            {
                Log.Warning("[MUGB] Hunted scenario wave was skipped because there is no player home map.");
                return;
            }

            try
            {
                switch (wave)
                {
                    case 0:
                        SpawnHuntedScout(map);
                        break;
                    case 1:
                        SpawnHuntedHunters(map);
                        break;
                    case 2:
                        SpawnHuntedGoblinHorde(map);
                        break;
                }
            }
            catch (Exception ex)
            {
                Log.Error($"[MUGB] Hunted scenario wave {wave} failed and will not be retried.\n" + ex);
            }
        }

        private static void SpawnHuntedScout(Map map)
        {
            Faction faction = FindHunterFaction();
            PawnKindDef kind = DefDatabase<PawnKindDef>.GetNamedSilentFail("MUGB_HumanKind_GoblinHunterScout");
            if (faction == null || kind == null)
            {
                Log.Warning("[MUGB] Hunted scout could not find the hunter faction or PawnKind.");
                return;
            }
            EnsureHostile(faction);
            List<Pawn> scouts = SpawnAssaultGroup(map, faction, new[] { kind });
            Find.LetterStack.ReceiveLetter("MUGB_HuntedScoutLabel".Translate(), "MUGB_HuntedScoutText".Translate(), LetterDefOf.ThreatSmall, scouts.FirstOrDefault());
        }

        private static void SpawnHuntedHunters(Map map)
        {
            Faction faction = FindHunterFaction();
            PawnKindDef captor = DefDatabase<PawnKindDef>.GetNamedSilentFail("MUGB_HumanKind_GoblinHunterCaptor");
            List<PawnKindDef> shooters = new[]
                {
                    "MUGB_HumanKind_GoblinHunter",
                    "MUGB_HumanKind_GoblinHunterCrossbowman",
                    "MUGB_HumanKind_GoblinHunterMusketeer"
                }
                .Select(DefDatabase<PawnKindDef>.GetNamedSilentFail)
                .Where(def => def != null)
                .ToList();
            if (faction == null || (captor == null && shooters.Count == 0))
            {
                Log.Warning("[MUGB] Hunted hunter raid could not find the hunter faction or PawnKinds.");
                return;
            }

            // 포획조를 하나 끼워 '잡아가러 온' 느낌을 줍니다. 5명이면 포획조가 둘입니다.
            int count = Rand.RangeInclusive(3, 5);
            List<PawnKindDef> kinds = new List<PawnKindDef>();
            int captorCount = captor == null ? 0 : (count >= 5 ? 2 : 1);
            for (int i = 0; i < captorCount; i++)
            {
                kinds.Add(captor);
            }
            while (kinds.Count < count)
            {
                kinds.Add(shooters.Count > 0 ? shooters.RandomElement() : captor);
            }

            EnsureHostile(faction);
            List<Pawn> hunters = SpawnAssaultGroup(map, faction, kinds);
            Find.LetterStack.ReceiveLetter("MUGB_HuntedHuntersLabel".Translate(), "MUGB_HuntedHuntersText".Translate(hunters.Count), LetterDefOf.ThreatBig, hunters.FirstOrDefault());
        }

        private static void SpawnHuntedGoblinHorde(Map map)
        {
            Faction faction = FindBetrayedGoblinFaction();
            List<PawnKindDef> pool = new[]
                {
                    "MUGB_GoblinKind_MedievalLowSoldier",
                    "MUGB_GoblinKind_MedievalFootman",
                    "MUGB_GoblinKind_MedievalSpear",
                    "MUGB_GoblinKind_MedievalArcher"
                }
                .Select(DefDatabase<PawnKindDef>.GetNamedSilentFail)
                .Where(def => def != null)
                .ToList();
            if (faction == null || pool.Count == 0)
            {
                Log.Warning("[MUGB] Hunted goblin horde could not find a goblin faction or medieval PawnKinds.");
                return;
            }

            int count = Rand.RangeInclusive(3, 4);
            List<PawnKindDef> kinds = new List<PawnKindDef>();
            for (int i = 0; i < count; i++)
            {
                kinds.Add(pool.RandomElement());
            }

            EnsureHostile(faction);
            List<Pawn> goblins = SpawnAssaultGroup(map, faction, kinds);
            Find.LetterStack.ReceiveLetter("MUGB_HuntedHordeLabel".Translate(), "MUGB_HuntedHordeText".Translate(goblins.Count), LetterDefOf.ThreatBig, goblins.FirstOrDefault());
        }

        private static Faction FindHunterFaction()
        {
            FactionManager manager = Find.FactionManager;
            if (manager == null)
            {
                return null;
            }
            Faction hunters = MUGBDefOf.MUGB_GoblinHunters != null ? manager.FirstFactionOfDef(MUGBDefOf.MUGB_GoblinHunters) : null;
            if (hunters != null && !hunters.defeated)
            {
                return hunters;
            }
            // 사냥꾼 세력이 없는 세계라면 적대적인 인간 세력 아무나 대신 보냅니다.
            return manager.AllFactionsVisible
                .Where(f => f != null
                    && !f.IsPlayer
                    && !f.defeated
                    && !f.def.hidden
                    && f.def.humanlikeFaction
                    && f.HostileTo(Faction.OfPlayer)
                    && !MGBFactionInjectionComponent.IsGoblinFaction(f))
                .RandomElementWithFallback();
        }

        private static Faction FindBetrayedGoblinFaction()
        {
            // 원래 무리는 중세 고블린 세력을 우선합니다. 이미 적대인 세력을 먼저 고르고,
            // 없을 때만 우호 세력을 적대로 돌립니다.
            FactionDef[] preferred =
            {
                MUGBDefOf.MUGB_GoblinSavageMedieval,
                MUGBDefOf.MUGB_GoblinCivilMedieval,
                MUGBDefOf.MUGB_GoblinTribe,
                MUGBDefOf.MUGB_GoblinCivilTribe
            };
            List<Faction> candidates = Find.FactionManager.AllFactionsListForReading
                .Where(f => f != null && !f.IsPlayer && !f.defeated && !f.def.hidden && Array.IndexOf(preferred, f.def) >= 0)
                .OrderBy(f => Array.IndexOf(preferred, f.def))
                .ToList();
            return candidates.FirstOrDefault(f => f.HostileTo(Faction.OfPlayer)) ?? candidates.FirstOrDefault();
        }

        private static void EquipGoldenCaravan(List<Pawn> pawns)
        {
            string[] weapons =
            {
                "MUGB_GoblinMusket", "MUGB_GoblinCurvedBlade", "MUGB_GoblinCurvedBlade",
                "MUGB_GoblinSpear", "MUGB_GoblinMachete", "MUGB_GoblinDagger"
            };
            for (int i = 0; i < pawns.Count; i++)
            {
                Pawn pawn = pawns[i];
                bool hob = GoblinUtility.IsHobgoblin(pawn);
                ResetCombatLoadout(pawn);
                WearGoblinUnderlayer(pawn, hob ? QualityCategory.Normal : QualityCategory.Poor);
                if (hob)
                {
                    Wear(pawn, RandomDef("MUGB_Apparel_GoblinScaleArmor", "MUGB_Apparel_GoblinChestplate", "MUGB_Apparel_GoblinTorsoArmorA"), QualityCategory.Normal, Rand.Range(0.75f, 1f));
                    Wear(pawn, RandomDef("MUGB_Apparel_KettleHelmetA", "MUGB_Apparel_WarHelmetA", "MUGB_Apparel_HammerHelmet"), QualityCategory.Normal, Rand.Range(0.75f, 1f));
                }
                Equip(pawn, DefDatabase<ThingDef>.GetNamedSilentFail(weapons[Math.Min(i, weapons.Length - 1)]), hob ? QualityCategory.Good : QualityCategory.Normal);
            }
        }

        private void TryGenerateStartingVillage(Map map)
        {
            // 한국어 의도: 원래 마을 레이아웃은 미디블 오버홀 물건으로 채워져 있습니다.
            // 주의할 점은, 그 모드가 없어도 레이아웃 Def 자체는 그대로 남는다는 것입니다.
            // KCSG의 modRequirements는 Def를 지우는 게 아니라 "쓸 수 있음" 표시만 끕니다
            // (StructureLayoutDef.RequiredModLoaded). 그 표시는 internal이라 여기서 읽을 수 없어,
            // 미디블이 켜져 있는지를 직접 확인합니다.
            // 예전에는 Def 존재 여부만 보고 판단해서, 미디블이 없어도 미디블 마을을 골랐고
            // 건물이 전부 빠진 빈 터가 생겼습니다.
            List<string> layoutDefNames = new List<string>
            {
                "MUGB_StartVillageSmall1", "MUGB_StartVillageSmall2"
            };
            if (ModsConfig.IsActive(MedievalOverhaulPackageId))
            {
                layoutDefNames.AddRange(new[] { "MUGB_StartVillage1", "MUGB_StartVillage2", "MUGB_StartVillage3" });
            }
            List<KCSGLayoutDef> layouts = layoutDefNames
                .Select(DefDatabase<KCSGLayoutDef>.GetNamedSilentFail)
                .Where(layout => layout != null)
                .ToList();
            KCSGLayoutDef fallback = DefDatabase<KCSGLayoutDef>.GetNamedSilentFail("MUGB_StartVillageVanilla1");
            KCSGLayoutDef compactFallback = DefDatabase<KCSGLayoutDef>.GetNamedSilentFail("MUGB_StartVillageVanillaCompact");
            if (layouts.Count == 0 && fallback == null && compactFallback == null)
            {
                Log.Error("[MUGB] Starting village could not be generated because no village layout is available.");
                return;
            }

            // Try the authored villages in random order, then the compact core-only village.
            // This keeps unusual landforms intact while avoiding a missing village when one
            // large layout happens not to fit on the selected starting map.
            layouts = layouts.InRandomOrder().ToList();
            if (fallback != null && !layouts.Contains(fallback))
            {
                layouts.Add(fallback);
            }
            if (compactFallback != null && !layouts.Contains(compactFallback))
            {
                layouts.Add(compactFallback);
            }

            Faction villageFaction = GetOrCreateVillageFaction();
            if (villageFaction == null)
            {
                Log.Error("[MUGB] Starting village could not create its scenario-only faction.");
                return;
            }

            EnsureHostile(villageFaction);
            KCSGLayoutDef layout = null;
            CellRect rect = default;
            bool fullClean = false;
            foreach (KCSGLayoutDef candidate in layouts)
            {
                if (TryFindVillageRect(map, candidate, out rect, out fullClean))
                {
                    layout = candidate;
                    break;
                }
            }

            if (layout == null)
            {
                Log.Warning("[MUGB] No safe starting-village rectangle was found. The scenario will continue without a village.");
                return;
            }

            try
            {
                LayoutUtils.CleanRect(layout, map, rect, fullClean);
                GenOption.GetAllMineableIn(rect, map);
                List<Thing> spawned = new List<Thing>();
                layout.Generate(rect, map, spawned, villageFaction);
                villageCenter = rect.CenterCell;
                villageMap = map;
                villageRectMinX = rect.minX;
                villageRectMinZ = rect.minZ;
                villageRectMaxX = rect.maxX;
                villageRectMaxZ = rect.maxZ;
                SpawnVillageFoodAndField(map, rect);
                SpawnVillageResidents(map, villageFaction, rect);
                Log.Message($"[MUGB] Starting village generated with layout {layout.defName} at {rect.CenterCell}.");
            }
            catch (Exception ex)
            {
                Log.Error("[MUGB] Starting village generation failed. The scenario will continue without retrying on later maps.\n" + ex);
            }
        }

        private void TryApplyStartingVillageInteriorFog()
        {
            if (villageFogVersion >= CurrentVillageFogVersion
                || scenarioKind != MUGBStartScenarioKind.StrandedSquad)
            {
                return;
            }
            if (villageMap == null
                || villageRectMinX < 0 || villageRectMinZ < 0 || villageRectMaxX < villageRectMinX || villageRectMaxZ < villageRectMinZ)
            {
                villageInteriorFogApplied = true;
                villageFogVersion = CurrentVillageFogVersion;
                return;
            }

            CellRect villageRect = CellRect.FromLimits(villageRectMinX, villageRectMinZ, villageRectMaxX, villageRectMaxZ)
                .ClipInsideMap(villageMap);
            CellRect outerRing = CellRect.FromLimits(
                    villageRect.minX - 1,
                    villageRect.minZ - 1,
                    villageRect.maxX + 1,
                    villageRect.maxZ + 1)
                .ClipInsideMap(villageMap);
            List<IntVec3> revealedOuterCells = outerRing.Cells
                .Where(cell => !villageRect.Contains(cell)
                    && !cell.Fogged(villageMap)
                    && (cell.GetEdifice(villageMap) == null || !cell.GetEdifice(villageMap).def.MakeFog))
                .ToList();

            villageMap.fogGrid.Refog(villageRect);
            foreach (IntVec3 cell in revealedOuterCells)
            {
                bool bordersFog = false;
                for (int i = 0; i < 4; i++)
                {
                    IntVec3 adjacent = cell + GenAdj.CardinalDirections[i];
                    if (adjacent.InBounds(villageMap) && adjacent.Fogged(villageMap))
                    {
                        bordersFog = true;
                        break;
                    }
                }
                if (bordersFog)
                {
                    villageMap.fogGrid.FloodUnfogAdjacent(cell, sendLetters: false);
                }
            }

            foreach (Pawn pawn in villageMap.mapPawns.FreeColonistsSpawned)
            {
                if (villageRect.Contains(pawn.Position) && pawn.Position.Fogged(villageMap))
                {
                    villageMap.fogGrid.FloodUnfogAdjacent(pawn.Position, sendLetters: false);
                }
            }

            villageInteriorFogApplied = true;
            villageFogVersion = CurrentVillageFogVersion;
        }

        private static bool TryFindVillageRect(Map map, KCSGLayoutDef layout, out CellRect result, out bool fullClean)
        {
            result = default;
            fullClean = false;
            int width = layout.Sizes.x;
            int height = layout.Sizes.z;
            List<IntVec3> playerCells = map.mapPawns.FreeColonistsSpawned.Select(pawn => pawn.Position).ToList();

            int mapWidth = map.Size.x;
            int mapHeight = map.Size.z;
            int[,] waterPrefix = new int[mapWidth + 1, mapHeight + 1];
            int[,] impassablePrefix = new int[mapWidth + 1, mapHeight + 1];
            for (int z = 0; z < mapHeight; z++)
            {
                for (int x = 0; x < mapWidth; x++)
                {
                    IntVec3 cell = new IntVec3(x, 0, z);
                    TerrainDef terrain = cell.GetTerrain(map);
                    int water = terrain.IsWater || terrain.IsRiver ? 1 : 0;
                    int impassable = cell.Impassable(map) ? 1 : 0;
                    waterPrefix[x + 1, z + 1] = water + waterPrefix[x, z + 1] + waterPrefix[x + 1, z] - waterPrefix[x, z];
                    impassablePrefix[x + 1, z + 1] = impassable + impassablePrefix[x, z + 1] + impassablePrefix[x + 1, z] - impassablePrefix[x, z];
                }
            }

            // First preserve passable terrain, then permit KCSG to clear rock and other
            // impassable obstacles. Water and rivers are never overwritten.
            for (int cleanPass = 0; cleanPass < 2; cleanPass++)
            {
                bool allowFullClean = cleanPass > 0;
                if (TryFindVillageRectPass(map, width, height, playerCells, allowFullClean,
                    waterPrefix, impassablePrefix, out result))
                {
                    fullClean = allowFullClean;
                    return true;
                }
            }
            return false;
        }

        private static bool TryFindVillageRectPass(
            Map map,
            int width,
            int height,
            List<IntVec3> playerCells,
            bool allowFullClean,
            int[,] waterPrefix,
            int[,] impassablePrefix,
            out CellRect result)
        {
            result = default;
            int edgeMargin = Math.Max(width, height) / 2 + 6;
            float bestDistance = float.MaxValue;
            int minX = edgeMargin;
            int maxX = map.Size.x - edgeMargin - 1;
            int minZ = edgeMargin;
            int maxZ = map.Size.z - edgeMargin - 1;
            for (int z = minZ; z <= maxZ; z++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    IntVec3 center = new IntVec3(x, 0, z);
                    float distance = center.DistanceToSquared(map.Center);
                    if (distance >= bestDistance || (playerCells.Count > 0 && playerCells.Any(p => p.DistanceTo(center) < 35f)))
                    {
                        continue;
                    }

                    CellRect rect = CellRect.CenteredOn(center, width, height);
                    if (rect.Width != width || rect.Height != height || !rect.FullyContainedWithin(new CellRect(0, 0, map.Size.x, map.Size.z)))
                    {
                        continue;
                    }

                    if (PrefixRectSum(waterPrefix, rect) != 0 || (!allowFullClean && PrefixRectSum(impassablePrefix, rect) != 0))
                    {
                        continue;
                    }

                    result = rect;
                    bestDistance = distance;
                }
            }

            return result.Area > 0;
        }

        private static int PrefixRectSum(int[,] prefix, CellRect rect)
        {
            int minX = rect.minX;
            int minZ = rect.minZ;
            int maxX = rect.maxX + 1;
            int maxZ = rect.maxZ + 1;
            return prefix[maxX, maxZ] - prefix[minX, maxZ] - prefix[maxX, minZ] + prefix[minX, minZ];
        }

        private static void SpawnVillageFoodAndField(Map map, CellRect rect)
        {
            Thing pemmican = ThingMaker.MakeThing(ThingDefOf.Pemmican);
            pemmican.stackCount = 200;
            GenPlace.TryPlaceThing(pemmican, rect.CenterCell, map, ThingPlaceMode.Near);

            ThingDef potato = DefDatabase<ThingDef>.GetNamedSilentFail("Plant_Potato");
            CellRect field = CellRect.CenteredOn(new IntVec3(rect.minX + 5, 0, rect.minZ + 5), 5, 6).ClipInsideMap(map);
            foreach (IntVec3 cell in field.Cells)
            {
                if (!cell.Standable(map) || cell.GetEdifice(map) != null)
                {
                    continue;
                }
                map.terrainGrid.SetTerrain(cell, TerrainDefOf.Soil);
                if (potato != null && cell.GetPlant(map) == null && Rand.Chance(0.8f))
                {
                    Plant plant = (Plant)ThingMaker.MakeThing(potato);
                    plant.Growth = Rand.Range(0.25f, 0.85f);
                    GenSpawn.Spawn(plant, cell, map);
                }
            }
        }

        private void SpawnVillageResidents(Map map, Faction faction, CellRect rect)
        {
            PawnKindDef kind = DefDatabase<PawnKindDef>.GetNamedSilentFail("MUGB_StartVillageWoman");
            TraitDef feminine = DefDatabase<TraitDef>.GetNamedSilentFail("MGB_Feminine");
            if (kind == null)
            {
                Log.Error("[MUGB] Starting village resident PawnKind is missing.");
                return;
            }

            int count = Rand.RangeInclusive(4, 6);
            for (int i = 0; i < count; i++)
            {
                float age = i == 0 ? 35f : i == 1 ? 16f : Rand.RangeInclusive(16, 35);
                IEnumerable<TraitDef> forcedTraits = feminine != null && Rand.Chance(0.7f)
                    ? new[] { feminine }
                    : null;
                PawnGenerationRequest request = new PawnGenerationRequest(
                    kind,
                    faction,
                    PawnGenerationContext.NonPlayer,
                    map.Tile,
                    forceGenerateNewPawn: true,
                    canGeneratePawnRelations: false,
                    fixedBiologicalAge: age,
                    fixedChronologicalAge: age,
                    fixedGender: Gender.Female,
                    forcedTraits: forcedTraits,
                    developmentalStages: DevelopmentalStage.Adult,
                    dontGiveWeapon: true);
                Pawn pawn = PawnGenerator.GeneratePawn(request);
                if (Rand.Chance(0.2f))
                {
                    Wear(pawn, DefDatabase<ThingDef>.GetNamedSilentFail("DankPyon_Headgear_coif"), QualityCategory.Poor, Rand.Range(0.65f, 1f));
                }
                IntVec3 cell = CellFinder.RandomClosewalkCellNear(rect.CenterCell, map, Math.Min(12, Math.Max(rect.Width, rect.Height) / 2));
                GenSpawn.Spawn(pawn, cell, map);
                villageResidents.Add(pawn);
            }

            if (villageResidents.Count >= 2)
            {
                villageResidents[1].relations.AddDirectRelation(PawnRelationDefOf.Parent, villageResidents[0]);
            }

            GiveVillageImprovisedWeapons();
            LordMaker.MakeNewLord(
                faction,
                new LordJob_DefendPoint(rect.CenterCell, wanderRadius: 12f, defendRadius: 18f),
                map,
                villageResidents);
        }

        private void GiveVillageImprovisedWeapons()
        {
            int armedCount = Math.Min(villageResidents.Count, Rand.Chance(0.35f) ? 2 : 1);
            foreach (Pawn pawn in villageResidents.InRandomOrder().Take(armedCount))
            {
                ThingDef weapon = Rand.Chance(0.6f)
                    ? DefDatabase<ThingDef>.GetNamedSilentFail("DankPyon_MeleeWeapon_Pitchfork")
                    : DefDatabase<ThingDef>.GetNamedSilentFail("DankPyon_MeleeWeapon_ButcherCleaver");
                Equip(pawn, weapon, Rand.Chance(0.25f) ? QualityCategory.Normal : QualityCategory.Poor);
            }
        }

        private bool VillageHasActiveDefender()
        {
            return villageResidents.Any(pawn => pawn != null
                && !pawn.Dead
                && pawn.Spawned
                && !pawn.Downed
                && !pawn.IsPrisonerOfColony
                && pawn.Faction != Faction.OfPlayer);
        }

        private void SendVillageNeutralizedLetter()
        {
            if (villageLetterSent)
            {
                return;
            }
            Find.LetterStack.ReceiveLetter(
                "MUGB_VillageNeutralizedLabel".Translate(),
                "MUGB_VillageNeutralizedText".Translate(),
                LetterDefOf.ThreatSmall,
                villageCenter.IsValid && villageMap != null ? new TargetInfo(villageCenter, villageMap) : TargetInfo.Invalid);
            villageLetterSent = true;
        }

        private void SendReturnWarning()
        {
            Find.LetterStack.ReceiveLetter(
                "MUGB_VillageReturnWarningLabel".Translate(),
                "MUGB_VillageReturnWarningText".Translate(),
                LetterDefOf.ThreatSmall,
                villageCenter.IsValid && villageMap != null ? new TargetInfo(villageCenter, villageMap) : TargetInfo.Invalid);
        }

        private void SpawnVillageReturners()
        {
            Map map = villageMap ?? Find.AnyPlayerHomeMap;
            Faction faction = GetOrCreateVillageFaction();
            PawnKindDef kind = DefDatabase<PawnKindDef>.GetNamedSilentFail("MUGB_StartVillageReturner");
            if (map == null || faction == null || kind == null)
            {
                Log.Warning("[MUGB] Village return raid could not find its map, faction, or PawnKind.");
                return;
            }
            EnsureHostile(faction);
            int count = Rand.RangeInclusive(3, 4);
            List<Pawn> raiders = SpawnAssaultGroup(map, faction, Enumerable.Repeat(kind, count));
            List<Pawn> wives = villageResidents.Where(p => p != null).InRandomOrder().ToList();
            for (int i = 0; i < raiders.Count && i < wives.Count; i++)
            {
                Pawn husband = raiders[i];
                Pawn wife = wives[i];
                if (!husband.relations.DirectRelationExists(PawnRelationDefOf.Spouse, wife))
                {
                    husband.relations.AddDirectRelation(PawnRelationDefOf.Spouse, wife);
                }
            }
            Find.LetterStack.ReceiveLetter("MUGB_VillageReturnRaidLabel".Translate(), "MUGB_VillageReturnRaidText".Translate(), LetterDefOf.ThreatBig, raiders.FirstOrDefault());
        }

        private void SpawnExileTrackers()
        {
            Map map = Find.AnyPlayerHomeMap;
            Faction faction = Find.FactionManager.FirstFactionOfDef(MUGBDefOf.MUGB_GoblinTribe)
                ?? Find.FactionManager.AllFactionsVisible.FirstOrDefault(f => f.def == MUGBDefOf.MUGB_GoblinCivilTribe);
            PawnKindDef kind = DefDatabase<PawnKindDef>.GetNamedSilentFail("MUGB_GoblinKind_PrimitiveMelee");
            if (map == null || faction == null || kind == null)
            {
                Log.Warning("[MUGB] Exile trackers could not be spawned.");
                return;
            }
            EnsureHostile(faction);
            List<Pawn> trackers = SpawnAssaultGroup(map, faction, Enumerable.Repeat(kind, 4));
            Find.LetterStack.ReceiveLetter("MUGB_ExileTrackersLabel".Translate(), "MUGB_ExileTrackersText".Translate(), LetterDefOf.ThreatSmall, trackers.FirstOrDefault());
        }

        private static void ExecuteGoldenRaid()
        {
            Map map = Find.AnyPlayerHomeMap;
            if (map == null)
            {
                return;
            }
            Faction faction = Find.FactionManager.AllFactionsVisible
                .Where(f => f != null
                    && f.HostileTo(Faction.OfPlayer)
                    && f.def.humanlikeFaction
                    && !f.def.hidden
                    && f.def.pawnGroupMakers?.Any(maker => maker.kindDef == PawnGroupKindDefOf.Combat) == true)
                .RandomElementWithFallback();
            if (faction == null)
            {
                Log.Warning("[MUGB] Golden caravan raid found no eligible humanlike hostile faction.");
                return;
            }

            HashSet<Pawn> before = map.mapPawns.AllPawnsSpawned.ToHashSet();
            IncidentParms parms = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.ThreatBig, map);
            parms.faction = faction;
            parms.points = Mathf.Max(350f, parms.points * 0.8f);
            parms.raidStrategy = RaidStrategyDefOf.ImmediateAttack;
            parms.raidArrivalMode = PawnsArrivalModeDefOf.EdgeWalkIn;
            if (!IncidentDefOf.RaidEnemy.Worker.TryExecute(parms))
            {
                Log.Warning("[MUGB] Golden caravan raid incident failed to execute.");
                return;
            }

            Pawn carrier = map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => !before.Contains(p) && p.Faction == faction && p.equipment != null);
            if (carrier == null)
            {
                return;
            }
            ThingDef specialDef = MUGBSpecialWeaponUtility.EligibleDefNames.Select(DefDatabase<ThingDef>.GetNamedSilentFail).Where(def => def != null).RandomElementWithFallback();
            Thing special = MakeThing(specialDef, QualityCategory.Good);
            if (special is ThingWithComps equipment)
            {
                MUGBSpecialWeaponUtility.Activate(equipment, 1, 2);
                carrier.equipment.DestroyAllEquipment();
                carrier.equipment.AddEquipment(equipment);
            }
            Messages.Message("MUGB_GoldenRaidMessage".Translate(), carrier, MessageTypeDefOf.ThreatBig);
        }

        private static List<Pawn> SpawnAssaultGroup(Map map, Faction faction, IEnumerable<PawnKindDef> kinds)
        {
            if (!RCellFinder.TryFindRandomPawnEntryCell(out IntVec3 entry, map, CellFinder.EdgeRoadChance_Hostile, false, null))
            {
                entry = CellFinder.RandomEdgeCell(map);
            }
            List<Pawn> pawns = new List<Pawn>();
            foreach (PawnKindDef kind in kinds)
            {
                PawnGenerationRequest request = new PawnGenerationRequest(
                    kind,
                    faction,
                    PawnGenerationContext.NonPlayer,
                    map.Tile,
                    forceGenerateNewPawn: true,
                    canGeneratePawnRelations: false,
                    mustBeCapableOfViolence: true,
                    developmentalStages: DevelopmentalStage.Adult);
                Pawn pawn = PawnGenerator.GeneratePawn(request);
                GenSpawn.Spawn(pawn, CellFinder.RandomClosewalkCellNear(entry, map, 5), map, Rot4.Random);
                pawns.Add(pawn);
            }
            if (pawns.Count > 0)
            {
                LordMaker.MakeNewLord(faction, new LordJob_AssaultColony(faction, canKidnap: true, canTimeoutOrFlee: true), map, pawns);
            }
            return pawns;
        }

        private static void EnsureHostile(Faction faction)
        {
            Faction player = Faction.OfPlayer;
            if (faction == null || player == null || faction.HostileTo(player))
            {
                return;
            }
            faction.SetRelationDirect(player, FactionRelationKind.Hostile, canSendHostilityLetter: false);
        }

        private static Faction GetOrCreateVillageFaction()
        {
            FactionManager manager = Find.FactionManager;
            FactionDef def = DefDatabase<FactionDef>.GetNamedSilentFail("MUGB_StartVillageFaction");
            if (manager == null || def == null)
            {
                return null;
            }

            Faction faction = manager.FirstFactionOfDef(def);
            if (faction != null)
            {
                return faction;
            }

            try
            {
                faction = FactionGenerator.NewGeneratedFaction(
                    new FactionGeneratorParms(def, default(IdeoGenerationParms), hidden: true));
                manager.Add(faction);
                // 관계는 FactionGenerator.NewGeneratedFaction이 이미 모든 세력과 만들어 둡니다.
                // (내부에서 TryMakeInitialRelationsWith를 전부 돌림) 그래서 여기서 따로 채울 필요가 없습니다.
                return faction;
            }
            catch (Exception ex)
            {
                Log.Error("[MUGB] Failed to create the starting-village faction.\n" + ex);
                return null;
            }
        }

        private static void ResetCombatLoadout(Pawn pawn)
        {
            pawn.equipment?.DestroyAllEquipment();
            if (pawn.apparel != null)
            {
                foreach (Apparel apparel in pawn.apparel.WornApparel.ToList())
                {
                    pawn.apparel.Remove(apparel);
                    apparel.Destroy();
                }
            }
        }

        private static void WearGoblinUnderlayer(Pawn pawn, QualityCategory quality)
        {
            Wear(pawn, RandomDef("MUGB_Apparel_GoblinBodyWrap", "MUGB_Apparel_GoblinLoincloth"), quality, Rand.Range(0.65f, 1f));
        }

        private static void Wear(Pawn pawn, ThingDef def, QualityCategory quality, float hitPointFactor)
        {
            if (pawn?.apparel == null || def == null)
            {
                return;
            }
            Apparel apparel = ThingMaker.MakeThing(def, GenStuff.DefaultStuffFor(def)) as Apparel;
            if (apparel == null || !ApparelUtility.HasPartsToWear(pawn, def))
            {
                apparel?.Destroy();
                return;
            }
            apparel.TryGetComp<CompQuality>()?.SetQuality(quality, ArtGenerationContext.Colony);
            apparel.HitPoints = Mathf.Clamp(Mathf.RoundToInt(apparel.MaxHitPoints * hitPointFactor), 1, apparel.MaxHitPoints);
            pawn.apparel.Wear(apparel, dropReplacedApparel: true);
        }

        private static void Equip(Pawn pawn, ThingDef def, QualityCategory quality)
        {
            if (pawn?.equipment == null || def == null)
            {
                return;
            }
            Thing thing = MakeThing(def, quality);
            if (thing is ThingWithComps equipment)
            {
                pawn.equipment.DestroyAllEquipment();
                pawn.equipment.AddEquipment(equipment);
            }
        }

        private static Thing MakeThing(ThingDef def, QualityCategory quality)
        {
            if (def == null)
            {
                return null;
            }
            Thing thing = ThingMaker.MakeThing(def, GenStuff.DefaultStuffFor(def));
            thing.TryGetComp<CompQuality>()?.SetQuality(quality, ArtGenerationContext.Colony);
            return thing;
        }

        private static void SpawnNear(Pawn pawn, Thing thing)
        {
            if (pawn?.Map != null && thing != null)
            {
                GenPlace.TryPlaceThing(thing, pawn.Position, pawn.Map, ThingPlaceMode.Near);
            }
        }

        private static ThingDef RandomDef(params string[] defNames)
        {
            return defNames.Select(DefDatabase<ThingDef>.GetNamedSilentFail).Where(def => def != null).RandomElementWithFallback();
        }
    }
}
