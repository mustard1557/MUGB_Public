using HarmonyLib;
using MUGB.Patches;
using RimWorld;
using System.Collections.Generic;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace MUGB.Squads
{
    // 한국어 의도: 분대 하나 = Lord 하나. 분대장과 '퇴각 압박' 점수를 기억한다.
    public sealed class MUGB_SquadRecord : IExposable
    {
        public Lord lord;
        public Pawn leader;
        public float pressure;
        public bool routed;
        public bool routePending;
        public int cohesionOffset;
        public float nearbyPressure;
        public int initialSize;
        public float leaderAliveFleeFraction = 0.6f;

        public void ExposeData()
        {
            Scribe_References.Look(ref lord, "lord");
            Scribe_References.Look(ref leader, "leader");
            Scribe_Values.Look(ref pressure, "pressure");
            Scribe_Values.Look(ref routed, "routed");
            Scribe_Values.Look(ref routePending, "routePending");
            Scribe_Values.Look(ref cohesionOffset, "cohesionOffset");
            Scribe_Values.Look(ref nearbyPressure, "nearbyPressure");
            Scribe_Values.Look(ref initialSize, "initialSize");
            Scribe_Values.Look(ref leaderAliveFleeFraction, "leaderAliveFleeFraction", 0.6f);
        }
    }

    // 분대장 사망 사기 + 분대별 느슨한 대형.
    // 성능 원칙:
    //  - 사기는 폰이 쓰러지거나 죽는 순간에만 계산한다(매 틱 0).
    //  - 대형은 30틱마다 깨어나서, 그 구간에 차례가 온 분대만 본다. 분대마다 10초에 한 번,
    //    시작 시점이 흩어져 있어서 120마리가 와도 한 틱에 몰리지 않는다.
    //  - 길찾기는 분대장에게서 멀어진 분대원에게만 새로 건다.
    public sealed class MUGB_SquadCommandManager : MapComponent
    {
        private const int WakeIntervalTicks = 30;
        private const int CohesionIntervalTicks = 600;
        private const int PruneIntervalTicks = 2500;

        // 분대장에게서 이만큼 멀어지면 다시 모인다. 모일 때는 분대장 주변 RegroupRadius 칸 안으로.
        // 기준(13)과 목표(5)를 크게 벌려 두어야 모였다 흩어졌다를 반복하며 버벅이지 않는다.
        private const float DriftDistance = 13f;
        private const float GiveUpDistance = 45f;
        private const int RegroupRadius = 5;
        private const int RecentCombatTicks = 300;

        private const float RoutThreshold = 100f;
        private const float LeaderLostOwnPressure = 70f;
        private const float LeaderLostNearbyPressure = 15f;
        // 분대장이 살아 있는 동안 분대원 손실은 이 시스템이 세지 않는다(바닐라 도주만 50~70%로).
        // 분대장이 죽은 뒤 손실 1명당: 처음 3~4인 분대는 +30(분대장 포함 2명째에 퇴각),
        // 5~6인 분대는 +15(분대장 포함 3명째에 퇴각).
        private const float LeaderlessLossPressureSmall = 30f;
        private const float LeaderlessLossPressureLarge = 15f;
        private const int SmallSquadMaxSize = 4;
        private const float NearbyRadius = 13f;
        private const float NearbyPressureCap = 30f;
        // 10초마다 이만큼 회복한다. 한순간 충격은 버티고, 계속 두들겨 맞아야 무너진다.
        private const float PressureRecoveryPerCheck = 5f;

        // 분대장이 싸우는 중일 때는 훨씬 느슨하게: 멀리 떨어져 놀고 있는 분대원만 근처로 붙인다.
        private const float CombatDriftDistance = 24f;
        private const int CombatRegroupRadius = 9;

        private static readonly HashSet<Pawn> ActiveLeaders = new HashSet<Pawn>();
        private static Game leadersGame;

        private List<MUGB_SquadRecord> squads = new List<MUGB_SquadRecord>();
        private readonly Dictionary<Lord, MUGB_SquadRecord> byLord = new Dictionary<Lord, MUGB_SquadRecord>();
        private bool anyRoutPending;

        public MUGB_SquadCommandManager(Map map) : base(map)
        {
        }

        public static bool IsRegisteredLeader(Pawn pawn)
        {
            return pawn != null && Current.Game == leadersGame && ActiveLeaders.Contains(pawn);
        }

        private static void EnsureGame()
        {
            if (Current.Game != leadersGame)
            {
                ActiveLeaders.Clear();
                leadersGame = Current.Game;
            }
        }

        public static void RegisterSquad(Map map, Lord lord, IList<Pawn> squadPawns)
        {
            if (map == null || lord == null)
            {
                return;
            }

            map.GetComponent<MUGB_SquadCommandManager>()?.Register(lord, squadPawns);
        }

        private void Register(Lord lord, IList<Pawn> squadPawns)
        {
            // 분대 시스템을 끈 유저에게는 분대장 표시·사기·대형도 전부 없다.
            if (MUGBMod.Settings?.enableGoblinSquadSystem != true || byLord.ContainsKey(lord))
            {
                return;
            }

            Pawn leader = null;
            if (squadPawns != null)
            {
                for (int i = 0; i < squadPawns.Count; i++)
                {
                    Pawn pawn = squadPawns[i];
                    if (pawn != null && GoblinSquadLeaderNameColorUtility.IsLeaderKind(pawn.kindDef))
                    {
                        leader = pawn;
                        break;
                    }
                }
            }

            MUGB_SquadRecord record = new MUGB_SquadRecord
            {
                lord = lord,
                leader = leader,
                cohesionOffset = Rand.Range(0, CohesionIntervalTicks),
                initialSize = squadPawns?.Count ?? 0,
                leaderAliveFleeFraction = Rand.Range(0.5f, 0.7f)
            };
            squads.Add(record);
            byLord.Add(lord, record);
            if (leader != null)
            {
                EnsureGame();
                ActiveLeaders.Add(leader);
            }
        }

        // Lord.Notify_PawnLost에서 '폭력적 손실'(사망/쓰러짐/포획)일 때만 불린다.
        internal void NotifyViolentLoss(Lord lord, Pawn pawn)
        {
            if (lord == null || pawn == null || !byLord.TryGetValue(lord, out MUGB_SquadRecord own) || own.routed)
            {
                return;
            }

            if (own.leader == pawn)
            {
                ActiveLeaders.Remove(pawn);
                own.leader = null;
                AddPressure(own, LeaderLostOwnPressure);

                IntVec3 where = pawn.PositionHeld;
                float nearbySq = NearbyRadius * NearbyRadius;
                for (int i = 0; i < squads.Count; i++)
                {
                    MUGB_SquadRecord other = squads[i];
                    if (other == own || other.routed || other.lord?.faction != lord.faction)
                    {
                        continue;
                    }

                    Pawn anchor = AnchorOf(other);
                    if (anchor != null && anchor.Position.DistanceToSquared(where) <= nearbySq)
                    {
                        // 남의 분대장 죽음으로 받는 압박은 상한이 있다. 로켓 한 방에 분대장 여럿이
                        // 죽어도, 직접 맞지 않은 분대가 그것만으로 무너지지는 않게 한다.
                        float amount = Mathf.Min(LeaderLostNearbyPressure, NearbyPressureCap - other.nearbyPressure);
                        if (amount > 0f)
                        {
                            other.nearbyPressure += amount;
                            AddPressure(other, amount);
                        }
                    }
                }
            }
            else if (own.leader == null)
            {
                AddPressure(own, own.initialSize <= SmallSquadMaxSize ? LeaderlessLossPressureSmall : LeaderlessLossPressureLarge);
            }
        }

        private void AddPressure(MUGB_SquadRecord record, float amount)
        {
            record.pressure += amount;
            if (record.pressure >= RoutThreshold && !record.routePending)
            {
                // Lord 알림이 다 풀린 뒤에 퇴각시킨다. 알림 도중에 toil을 바꾸면 바닐라 처리와 엉킨다.
                record.routePending = true;
                anyRoutPending = true;
            }
        }

        private static Pawn AnchorOf(MUGB_SquadRecord record)
        {
            if (record.leader != null && record.leader.Spawned && !record.leader.Dead)
            {
                return record.leader;
            }

            List<Pawn> owned = record.lord?.ownedPawns;
            if (owned == null)
            {
                return null;
            }

            for (int i = 0; i < owned.Count; i++)
            {
                if (owned[i] != null && owned[i].Spawned && !owned[i].Downed)
                {
                    return owned[i];
                }
            }

            return null;
        }

        public override void MapComponentTick()
        {
            if (squads.Count == 0)
            {
                return;
            }

            int now = Find.TickManager.TicksGame;
            if ((now + map.uniqueID) % WakeIntervalTicks != 0)
            {
                return;
            }

            if (anyRoutPending)
            {
                anyRoutPending = false;
                ProcessRouts();
            }

            if (now % PruneIntervalTicks < WakeIntervalTicks)
            {
                Prune();
            }

            for (int i = 0; i < squads.Count; i++)
            {
                MUGB_SquadRecord record = squads[i];
                if ((now + record.cohesionOffset) % CohesionIntervalTicks < WakeIntervalTicks)
                {
                    UpdateCohesion(record, now);
                }
            }
        }

        private void ProcessRouts()
        {
            int routedCount = 0;
            Pawn witness = null;
            Faction faction = null;
            for (int i = 0; i < squads.Count; i++)
            {
                MUGB_SquadRecord record = squads[i];
                if (!record.routePending || record.routed)
                {
                    continue;
                }

                record.routePending = false;
                Lord lord = record.lord;
                if (lord == null || !map.lordManager.lords.Contains(lord) || lord.faction == null
                    || !lord.faction.HostileTo(Faction.OfPlayer) || !lord.faction.def.autoFlee || lord.faction.neverFlee)
                {
                    continue;
                }

                LordToil flee = lord.Graph?.lordToils.Find(toil => toil is LordToil_PanicFlee);
                if (flee == null || lord.CurLordToil == flee)
                {
                    record.routed = true;
                    continue;
                }

                record.routed = true;
                if (record.leader != null)
                {
                    ActiveLeaders.Remove(record.leader);
                }
                lord.GotoToil(flee);
                QuestUtility.SendQuestTargetSignals(lord.questTags, "Fleeing", lord.Named("SUBJECT"));
                Pawn anchor = AnchorOf(record);
                if (anchor != null)
                {
                    routedCount++;
                    witness ??= anchor;
                    faction ??= lord.faction;
                }
            }

            if (routedCount > 0 && witness != null)
            {
                Messages.Message(
                    "MUGB_SquadRouted".Translate(faction.Name, routedCount),
                    new LookTargets(witness),
                    MessageTypeDefOf.NeutralEvent,
                    historical: false);
            }
        }

        private void UpdateCohesion(MUGB_SquadRecord record, int now)
        {
            if (record.routed || MUGBMod.Settings?.enableGoblinSquadSystem != true)
            {
                return;
            }

            // 회복은 옆 분대 충격분만. 자기 분대장을 잃은 충격은 시간이 지나도 가시지 않는다.
            if (!record.routePending && record.nearbyPressure > 0f)
            {
                float recovered = Mathf.Min(PressureRecoveryPerCheck, record.nearbyPressure);
                record.nearbyPressure -= recovered;
                record.pressure = Mathf.Max(0f, record.pressure - recovered);
            }

            Lord lord = record.lord;
            Pawn leader = record.leader;
            if (lord == null || !(lord.CurLordToil is LordToil_AssaultColony)
                || leader == null || !leader.Spawned || leader.Downed || leader.InMentalState
                || leader.GetLord() != lord)
            {
                return;
            }

            // 실제 군대도 교전이 붙으면 대열이 풀린다. 분대장이 싸우는 중이면 훨씬 느슨하게 본다:
            // 교전 중인 분대원(근접이든 원거리든 이미 목표가 있는 폰)은 그대로 두고,
            // 목표 없이 멀리(24칸+) 떨어져 노는 분대원만 분대장 쪽 9칸 안으로 붙인다.
            // 원거리 분대원이 근접 분대장 옆까지 끌려가지 않도록 반경을 넉넉히 둔다.
            bool leaderFighting = IsInCombat(leader, now);

            List<Pawn> owned = lord.ownedPawns;
            float drift = leaderFighting ? CombatDriftDistance : DriftDistance;
            float driftSq = drift * drift;
            float giveUpSq = GiveUpDistance * GiveUpDistance;
            int regroupRadius = leaderFighting ? CombatRegroupRadius : RegroupRadius;

            // 분대장이 어딘가로 가는 중이면 그 목적지를 기준으로 앞/뒤를 가른다.
            // 앞서 나간 분대원을 뒤로 끌어당기면 '후퇴'처럼 보여서 어색하다. 뒤처진 쪽만 따라붙게 한다.
            IntVec3 leaderDest = !leaderFighting && leader.CurJobDef == JobDefOf.Goto ? leader.CurJob.targetA.Cell : IntVec3.Invalid;
            bool hasDest = leaderDest.IsValid;
            int leaderToDestSq = hasDest ? leader.Position.DistanceToSquared(leaderDest) : 0;

            int members = 0;
            int straggling = 0;
            for (int i = 0; i < owned.Count; i++)
            {
                Pawn pawn = owned[i];
                if (pawn == leader || pawn == null || !pawn.Spawned || pawn.Downed)
                {
                    continue;
                }

                members++;
                float distSq = pawn.Position.DistanceToSquared(leader.Position);
                if (distSq <= driftSq || distSq > giveUpSq)
                {
                    continue;
                }

                if (hasDest && pawn.Position.DistanceToSquared(leaderDest) < leaderToDestSq)
                {
                    continue;
                }

                straggling++;
                if (IsFreeToRegroup(pawn, now))
                {
                    TryRegroup(pawn, leader, regroupRadius);
                }
            }

            // 분대 절반 이상이 뒤처졌으면 분대장이 잠깐 멈춰 기다린다. Wait_Combat이라 적이 보이면 바로 쏜다.
            if (!leaderFighting && straggling >= 2 && straggling * 2 >= members && IsFreeToRegroup(leader, now)
                && leader.CurJobDef == JobDefOf.Goto)
            {
                Job wait = JobMaker.MakeJob(JobDefOf.Wait_Combat);
                wait.expiryInterval = Rand.Range(120, 240);
                wait.checkOverrideOnExpire = true;
                leader.jobs.StartJob(wait, JobCondition.InterruptOptional, null, false, false);
            }
        }

        // 교전 중이거나, 무언가를 들고 있거나, 이동·대기 말고 다른 일을 하는 폰은 건드리지 않는다.
        private static bool IsFreeToRegroup(Pawn pawn, int now)
        {
            if (pawn.InMentalState || pawn.Drafted || pawn.jobs == null || pawn.mindState == null
                || pawn.carryTracker?.CarriedThing != null)
            {
                return false;
            }

            if (IsInCombat(pawn, now))
            {
                return false;
            }

            // 다음 일이 줄 서 있으면(예: RJW가 쓰러진 폰에게 가는 이동 뒤에 본 작업을 붙여 둔 경우) 건드리지 않는다.
            if (pawn.jobs.jobQueue != null && pawn.jobs.jobQueue.Count > 0)
            {
                return false;
            }

            Job cur = pawn.CurJob;
            if (cur == null)
            {
                return true;
            }

            // 쓰러진 폰(RJW 강간·납치 대상)이나 물건을 향한 이동/대기는 목적이 있는 행동이라 끊지 않는다.
            // 바닐라 '가장 가까운 적에게 이동'은 서 있는 적이나 건물이 대상이라 계속 대형 대상이다.
            if (cur.playerForced || IsPurposefulTarget(cur.targetA) || IsPurposefulTarget(cur.targetB))
            {
                return false;
            }

            JobDef job = cur.def;
            return job == JobDefOf.Goto
                || job == JobDefOf.GotoWander
                || job == JobDefOf.Wait
                || job == JobDefOf.Wait_Wander;
        }

        private static bool IsPurposefulTarget(LocalTargetInfo target)
        {
            Thing thing = target.Thing;
            if (thing == null)
            {
                return false;
            }

            if (thing is Pawn targetPawn)
            {
                return targetPawn.Downed;
            }

            return !(thing is Building);
        }

        private static bool IsInCombat(Pawn pawn, int now)
        {
            Pawn_MindState mind = pawn.mindState;
            return mind != null
                && (mind.enemyTarget != null || now - mind.lastEngageTargetTick < RecentCombatTicks);
        }

        // 분대마다 Lord가 따로라 바닐라 습격 알림(물러남/만족/납치/도주)이 분대 수만큼 뜬다.
        // 같은 문구는 실제 시간 3초 안에 한 번만 띄운다. 동시에 무너진 분대들은 한 줄로 합쳐지고,
        // 시간차를 두고 따로 무너진 분대는 다시 알려 준다. 바닐라 MessagesRepeatAvoider와 같은 방식.
        private const float SquadMessageCooldownSeconds = 3f;

        internal static bool AllowSquadLordMessage(Lord lord, string message)
        {
            if (lord == null || message.NullOrEmpty() || !IsRegisteredSquadLord(lord))
            {
                return true;
            }

            return MessagesRepeatAvoider.MessageShowAllowed("MUGB_Squad|" + message, SquadMessageCooldownSeconds);
        }

        // 분대장이 살아서 분대에 남아 있으면 바닐라 도주 기준(세력 기본 40~70%) 대신
        // 분대마다 굴린 50~70%를 쓴다. 분대장이 죽은 순간에는 이미 Lord에서 빠져 있으므로
        // 이 판정에서 '살아 있음'으로 보지 않는다.
        internal static bool TryGetLeaderAliveFleeFraction(Lord lord, out float fraction)
        {
            fraction = 0f;
            MUGB_SquadCommandManager manager = lord?.Map?.GetComponent<MUGB_SquadCommandManager>();
            if (manager == null || !manager.byLord.TryGetValue(lord, out MUGB_SquadRecord record))
            {
                return false;
            }

            Pawn leader = record.leader;
            if (leader == null || leader.Dead || leader.Downed || !leader.Spawned || leader.GetLord() != lord)
            {
                return false;
            }

            fraction = record.leaderAliveFleeFraction;
            return true;
        }

        private static bool IsRegisteredSquadLord(Lord lord)
        {
            MUGB_SquadCommandManager manager = lord.Map?.GetComponent<MUGB_SquadCommandManager>();
            return manager != null && manager.byLord.ContainsKey(lord);
        }

        private void TryRegroup(Pawn pawn, Pawn leader, int radius)
        {
            Map m = map;
            if (!CellFinder.TryFindRandomCellNear(
                    leader.Position,
                    m,
                    radius,
                    c => c.Standable(m) && c.GetFirstPawn(m) == null && pawn.CanReach(c, PathEndMode.OnCell, Danger.Deadly),
                    out IntVec3 cell,
                    10))
            {
                return;
            }

            Job job = JobMaker.MakeJob(JobDefOf.Goto, cell);
            job.locomotionUrgency = LocomotionUrgency.Jog;
            // 도착 전이라도 잠시 뒤 바닐라 습격 AI가 다시 판단하게 둔다. 고정 행진처럼 보이지 않게.
            job.expiryInterval = Rand.Range(300, 480);
            job.checkOverrideOnExpire = true;
            pawn.jobs.StartJob(job, JobCondition.InterruptOptional, null, false, false);
        }

        private void Prune()
        {
            for (int i = squads.Count - 1; i >= 0; i--)
            {
                MUGB_SquadRecord record = squads[i];
                if (record.lord != null && map.lordManager.lords.Contains(record.lord))
                {
                    if (record.leader != null && (record.leader.Dead || record.leader.Destroyed || record.leader.GetLord() != record.lord))
                    {
                        ActiveLeaders.Remove(record.leader);
                        record.leader = null;
                    }
                    continue;
                }

                if (record.leader != null)
                {
                    ActiveLeaders.Remove(record.leader);
                }
                if (record.lord != null)
                {
                    byLord.Remove(record.lord);
                }
                squads.RemoveAt(i);
            }
        }

        public override void ExposeData()
        {
            base.ExposeData();
            if (Scribe.mode == LoadSaveMode.Saving)
            {
                Prune();
            }

            Scribe_Collections.Look(ref squads, "squads", LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                squads ??= new List<MUGB_SquadRecord>();
                squads.RemoveAll(r => r == null || r.lord == null);
            }
        }

        public override void FinalizeInit()
        {
            base.FinalizeInit();
            EnsureGame();
            byLord.Clear();
            anyRoutPending = false;
            for (int i = 0; i < squads.Count; i++)
            {
                MUGB_SquadRecord record = squads[i];
                if (record.lord == null || byLord.ContainsKey(record.lord))
                {
                    continue;
                }

                byLord.Add(record.lord, record);
                if (record.leader != null && !record.routed)
                {
                    ActiveLeaders.Add(record.leader);
                }
                if (record.routePending)
                {
                    anyRoutPending = true;
                }
            }
        }
    }

    [HarmonyPatch(typeof(Trigger_FractionPawnsLost), nameof(Trigger_FractionPawnsLost.ActivateOn))]
    internal static class MUGB_SquadLeaderAliveFleePatch
    {
        private static void Postfix(Lord __0, TriggerSignal __1, ref bool __result)
        {
            if (__1.type != TriggerSignalType.PawnLost
                || !MUGB_SquadCommandManager.TryGetLeaderAliveFleeFraction(__0, out float fraction))
            {
                return;
            }

            __result = __0.numPawnsLostViolently >= __0.numPawnsEverGained * fraction;
        }
    }

    [HarmonyPatch(typeof(TransitionAction_Message), nameof(TransitionAction_Message.DoAction))]
    internal static class MUGB_SquadLordMessageCooldownPatch
    {
        private static bool Prefix(TransitionAction_Message __instance, Transition __0)
        {
            return MUGB_SquadCommandManager.AllowSquadLordMessage(__0?.target?.lord, __instance.message);
        }
    }

    [HarmonyPatch(typeof(Lord), nameof(Lord.Notify_PawnLost))]
    internal static class MUGB_SquadMoralePawnLostPatch
    {
        private static void Prefix(Lord __instance, out int __state)
        {
            __state = __instance.numPawnsLostViolently;
        }

        private static void Postfix(Lord __instance, Pawn __0, int __state)
        {
            if (__instance.numPawnsLostViolently > __state)
            {
                __instance.Map?.GetComponent<MUGB_SquadCommandManager>()?.NotifyViolentLoss(__instance, __0);
            }
        }
    }
}
