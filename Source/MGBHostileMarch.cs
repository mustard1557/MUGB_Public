using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace MUGB
{
    // 한국어 의도: 적대 세력의 무장 행군대가 정착지를 노리지 않고 맵을 가로질러 지나간다.
    // 습격 점수에 맞춘 진짜 전투 부대라서, 플레이어가 건드리면 그때부터 바닐라 습격과 똑같이 기지를 친다.
    //
    // - 스토리텔러가 직접 뽑지 않는다(baseChance 0). MUGBPassingGroupPatches 프리픽스가
    //   바닐라 TravelerGroup의 작은 몫을 이걸로 바꿔치기한다.
    // - earliestDay·minRefireDays는 Def에서 정한다. 직접 TryExecute하면 바닐라가 쿨타임을 기록하지 않으므로
    //   TryFire에서 lastFireTicks를 직접 적는다(적대 상단과 같은 방식).
    // - 병력: 현재 습격 점수의 70%. 스토리텔러 위협 예산 밖에서 나오는 부대라 일반 습격보다 낮춘다.
    //   단, 최소 220점은 보장한다(초반에 1명짜리 행군이 나오지 않고 2~3명은 오게).
    // - 경로: 후보 진입점·출구 쌍을 여러 개 뽑아 정착지 건물에서 가장 멀리 지나는 쌍을 고른다.
    //   포탑 사거리를 스치면 의도치 않게 습격으로 바뀌기 때문이다. 실제 이동은 길찾기를 따르므로 근사치다.
    public class IncidentWorker_HostileMarch : IncidentWorker
    {
        private const float ThreatPointsFactor = 0.7f;
        private const float MinMarchPoints = 220f;
        private const int RouteCandidates = 24;
        private const int ColonyCellSamples = 200;

        public static bool TryFire(Map map)
        {
            IncidentDef incident = MUGBDefOf.MUGB_HostileMarch;
            if (map == null || incident?.Worker == null || map.StoryState == null)
            {
                return false;
            }

            if (incident.Worker.FiredTooRecently(map))
            {
                return false;
            }

            IncidentParms parms = new IncidentParms { target = map };
            if (!incident.Worker.CanFireNow(parms) || !incident.Worker.TryExecute(parms))
            {
                return false;
            }

            map.StoryState.lastFireTicks[incident] = Find.TickManager.TicksGame;
            return true;
        }

        private static bool FactionCanMarch(Faction f, IncidentParms parms)
        {
            return f != null
                && f.def.humanlikeFaction
                && MUGBHostilePassingUtility.CanBeSource(f, parms, PawnGroupKindDefOf.Combat, desperate: true);
        }

        protected override bool CanFireNowSub(IncidentParms parms)
        {
            if (!(parms.target is Map map))
            {
                return false;
            }

            foreach (GameCondition condition in map.GameConditionManager.ActiveConditions)
            {
                if (condition.def.preventNeutralVisitors)
                {
                    return false;
                }
            }

            return Find.FactionManager.AllFactionsListForReading.Any(f => FactionCanMarch(f, parms));
        }

        protected override bool TryExecuteWorker(IncidentParms parms)
        {
            Map map = (Map)parms.target;
            if (parms.faction == null
                && !Find.FactionManager.AllFactionsListForReading.Where(f => FactionCanMarch(f, parms)).TryRandomElement(out parms.faction))
            {
                return false;
            }

            if (!TryFindRoute(map, out IntVec3 entry, out IntVec3 travelDest))
            {
                return false;
            }

            parms.spawnCenter = entry;
            parms.raidStrategy = RaidStrategyDefOf.ImmediateAttack;
            float minPoints = parms.faction.def.MinPointsToGeneratePawnGroup(PawnGroupKindDefOf.Combat);
            parms.points = Mathf.Max(StorytellerUtility.DefaultThreatPointsNow(map) * ThreatPointsFactor, Mathf.Max(MinMarchPoints, minPoints));

            PawnGroupMakerParms groupParms = IncidentParmsUtility.GetDefaultPawnGroupMakerParms(PawnGroupKindDefOf.Combat, parms, ensureCanGenerateAtLeastOnePawn: true);
            List<Pawn> pawns = PawnGroupMakerUtility.GeneratePawns(groupParms, warnOnZeroResults: false).ToList();
            if (pawns.Count == 0)
            {
                return false;
            }

            for (int i = 0; i < pawns.Count; i++)
            {
                IntVec3 cell = CellFinder.RandomClosewalkCellNear(entry, map, 8);
                GenSpawn.Spawn(pawns[i], cell, map);
            }

            LordMaker.MakeNewLord(parms.faction, new LordJob_MUGBHostileMarch(travelDest), map, pawns);

            TaggedString label = "MUGB_HostileMarchPassingLabel".Translate(parms.faction.Name);
            TaggedString text = "MUGB_HostileMarchPassingText".Translate(parms.faction.NameColored, pawns.Count);
            PawnRelationUtility.Notify_PawnsSeenByPlayer_Letter(
                pawns,
                ref label,
                ref text,
                "LetterRelatedPawnsNeutralGroup".Translate(Faction.OfPlayer.def.pawnsPlural),
                informEvenIfSeenBefore: true);
            // 빨간 큰 위협 편지: 습격처럼 자동 일시정지(기본 설정 "큰 위협")와 다급한 알림음이 붙는다.
            SendStandardLetter(label, text, LetterDefOf.ThreatBig, parms, new LookTargets(pawns));
            return true;
        }

        // 정착지 건물에서 가장 멀리 지나는 진입점·출구 쌍을 고른다. 이벤트가 생길 때 한 번만 돈다.
        private static bool TryFindRoute(Map map, out IntVec3 entry, out IntVec3 exit)
        {
            entry = IntVec3.Invalid;
            exit = IntVec3.Invalid;

            List<IntVec3> colonyCells = new List<IntVec3>();
            List<Building> buildings = map.listerBuildings.allBuildingsColonist;
            if (buildings.Count > 0)
            {
                int step = Mathf.Max(1, buildings.Count / ColonyCellSamples);
                for (int i = 0; i < buildings.Count; i += step)
                {
                    colonyCells.Add(buildings[i].Position);
                }
            }
            foreach (Pawn colonist in map.mapPawns.FreeColonistsSpawned)
            {
                colonyCells.Add(colonist.Position);
            }

            float bestScore = -1f;
            for (int i = 0; i < RouteCandidates; i++)
            {
                if (!RCellFinder.TryFindRandomPawnEntryCell(out IntVec3 candidateEntry, map, CellFinder.EdgeRoadChance_Hostile)
                    || !RCellFinder.TryFindTravelDestFrom(candidateEntry, map, out IntVec3 candidateExit))
                {
                    continue;
                }

                float score = float.MaxValue;
                for (int j = 0; j < colonyCells.Count; j++)
                {
                    score = Mathf.Min(score, DistanceToSegment(colonyCells[j], candidateEntry, candidateExit));
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    entry = candidateEntry;
                    exit = candidateExit;
                }

                if (colonyCells.Count == 0)
                {
                    break;
                }
            }

            return entry.IsValid && exit.IsValid;
        }

        private static float DistanceToSegment(IntVec3 point, IntVec3 a, IntVec3 b)
        {
            Vector2 p = new Vector2(point.x, point.z);
            Vector2 start = new Vector2(a.x, a.z);
            Vector2 end = new Vector2(b.x, b.z);
            Vector2 segment = end - start;
            float lengthSquared = segment.sqrMagnitude;
            if (lengthSquared <= 0.001f)
            {
                return Vector2.Distance(p, start);
            }

            float t = Mathf.Clamp01(Vector2.Dot(p - start, segment) / lengthSquared);
            return Vector2.Distance(p, start + segment * t);
        }
    }

    // 행군 → (플레이어가 건드림) → 바닐라 습격 그래프.
    // 세이브에는 travelDest만 저장한다. 그래프는 로드 때 CreateGraph로 다시 만들어지고,
    // 바닐라 Lord.SetJob이 loadID로 Rand를 고정하므로 매번 같은 모양이 나온다.
    public class LordJob_MUGBHostileMarch : LordJob
    {
        private IntVec3 travelDest;

        public LordJob_MUGBHostileMarch()
        {
        }

        public LordJob_MUGBHostileMarch(IntVec3 travelDest)
        {
            this.travelDest = travelDest;
        }

        public override StateGraph CreateGraph()
        {
            StateGraph graph = new StateGraph();

            // 이동 단계는 바닐라 LordJob_Travel과 같다.
            LordToil_Travel travel = new LordToil_Travel(travelDest);
            graph.StartingToil = travel;
            LordToil_DefendPoint defend = new LordToil_DefendPoint(canSatisfyLongNeeds: false);
            graph.AddToil(defend);
            LordToil_ExitMap exit = new LordToil_ExitMap();
            graph.AddToil(exit);

            // 건드리면 바닐라 습격(시간 초과·만족 후 철수, 납치, 절도 포함)으로 넘어간다.
            LordToil assault = graph.AttachSubgraph(new LordJob_AssaultColony(
                lord?.faction,
                canKidnap: true,
                canTimeoutOrFlee: true,
                sappers: false,
                useAvoidGridSmart: false,
                canSteal: true).CreateGraph()).StartingToil;

            // 플레이어 쪽 공격(정착민·포탑·함정·박격포) 또는 체포 시도 → 습격 전환.
            // 아래 일반 피격 전환보다 먼저 넣어야 먼저 검사된다.
            Transition provoked = new Transition(travel, assault);
            provoked.AddSource(defend);
            provoked.AddSource(exit);
            provoked.AddTrigger(new Trigger_MUGBProvokedByPlayer());
            provoked.AddPreAction(new TransitionAction_MUGBMarchProvokedLetter());
            provoked.AddPostAction(new TransitionAction_WakeAll());
            provoked.AddPostAction(new TransitionAction_EndAllJobs());
            graph.AddTransition(provoked);

            // 플레이어가 아닌 쪽(짐승, 다른 세력)에게 맞으면 바닐라 여행객처럼 그 자리에서만 방어한다.
            Transition harmed = new Transition(travel, defend);
            harmed.AddTrigger(new Trigger_PawnHarmed());
            harmed.AddPreAction(new TransitionAction_SetDefendLocalGroup());
            harmed.AddPostAction(new TransitionAction_EndAllJobs());
            graph.AddTransition(harmed);

            Transition calm = new Transition(defend, travel);
            calm.AddTrigger(new Trigger_TicksPassedWithoutHarm(1200));
            calm.AddPreAction(new TransitionAction_EnsureHaveExitDestination());
            graph.AddTransition(calm);

            Transition arrived = new Transition(travel, exit);
            arrived.AddTrigger(new Trigger_Memo("TravelArrived"));
            graph.AddTransition(arrived);

            return graph;
        }

        public override void ExposeData()
        {
            Scribe_Values.Look(ref travelDest, "travelDest");
        }
    }

    public class Trigger_MUGBProvokedByPlayer : Trigger
    {
        public override bool ActivateOn(Lord lord, TriggerSignal signal)
        {
            if (signal.type == TriggerSignalType.PawnArrestAttempted)
            {
                return true;
            }

            if (signal.type == TriggerSignalType.PawnDamaged || signal.type == TriggerSignalType.PawnLost)
            {
                Faction instigatorFaction = signal.dinfo.Instigator?.Faction;
                return instigatorFaction != null && instigatorFaction == Faction.OfPlayer;
            }

            return false;
        }
    }

    public class TransitionAction_MUGBMarchProvokedLetter : TransitionAction
    {
        public override void DoAction(Transition trans)
        {
            Lord lord = trans.target?.lord;
            if (lord?.faction == null || lord.ownedPawns.NullOrEmpty())
            {
                return;
            }

            Find.LetterStack.ReceiveLetter(
                "MUGB_HostileMarchProvokedLabel".Translate(lord.faction.Name),
                "MUGB_HostileMarchProvokedText".Translate(lord.faction.NameColored),
                LetterDefOf.ThreatBig,
                new LookTargets(lord.ownedPawns),
                lord.faction);
        }
    }
}
