using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace MUGB
{
    // 한국어 의도: 적대 인간 세력의 상단이 교역하러 오지 않고 맵을 가로질러 지나간다.
    // 고블린 스타트에서 "길목 약탈" 대상이다. 가뭄에 콩 나듯 나와야 한다.
    //
    // - 스토리텔러가 직접 뽑지 않는다(baseChance 0). MUGBPassingGroupPatches 프리픽스가
    //   바닐라 TravelerGroup의 작은 몫을 이걸로 바꿔치기한다. 바닐라 상단(교역) 몫은 건드리지 않는다.
    //   고블린 판의 교역은 대부분 고블린 상단이라, 그걸 줄이면 플레이어 경제가 마른다.
    // - 게임 시작 6일 후부터(earliestDay). 한 번 지나가면 minRefireDays 동안 다시 안 나온다.
    //   프리픽스에서 직접 TryExecute를 부르면 바닐라가 lastFireTicks를 기록하지 않으므로 여기서 직접 기록한다.
    // - 호위 포인트 500~900(바닐라 550~1000). 상품은 은까지 포함해 바닐라 상단의 약 60% 값어치만 남긴다.
    // - 행동은 LordJob_TravelAndExit. 선공하지 않고, 맞으면 그 자리에서 방어한다.
    public class IncidentWorker_HostileTraderCaravan : IncidentWorker_TraderCaravanArrival
    {
        private const float GuardPointsMin = 500f;
        private const float GuardPointsMax = 900f;

        // 상품 중 남기는 비율(은 포함). 여러 개짜리 묶음은 개수를 줄이고, 낱개는 이 확률로 남긴다.
        // 기대값 기준 바닐라 상단 전리품의 약 60%.
        private const float KeptWaresFraction = 0.6f;

        public static bool TryFire(Map map)
        {
            IncidentDef incident = MUGBDefOf.MUGB_HostileTraderCaravan;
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

        public override bool FactionCanBeGroupSource(Faction f, IncidentParms parms, bool desperate = false)
        {
            if (!MUGBHostilePassingUtility.CanBeSource(f, parms, PawnGroupKindDef, desperate)
                || f.def.caravanTraderKinds.NullOrEmpty())
            {
                return false;
            }

            Map map = (Map)parms.target;
            // 바닐라 가중치를 그대로 쓴다. 칭호 허가가 필요한 상단(제국 일부)은 여기서 0이 되어 빠진다.
            return f.def.caravanTraderKinds.Any(t => TraderKindCommonality(t, map, f) > 0f);
        }

        protected override void ResolveParmsPoints(IncidentParms parms)
        {
            parms.points = Rand.Range(GuardPointsMin, GuardPointsMax);
        }

        // 바닐라 TraderCaravanArrival.TryExecuteWorker와 같은 순서다.
        // 다른 점: 적대 검사 없음, 상품 감량, 교역 대신 지나가기, 편지 문구.
        protected override bool TryExecuteWorker(IncidentParms parms)
        {
            Map map = (Map)parms.target;
            if (!TryResolveParms(parms))
            {
                return false;
            }

            if (!RCellFinder.TryFindTravelDestFrom(parms.spawnCenter, map, out IntVec3 travelDest))
            {
                return false;
            }

            List<Pawn> pawns = SpawnPawns(parms);
            if (pawns.Count == 0)
            {
                return false;
            }

            TraderKindDef traderKind = null;
            for (int i = 0; i < pawns.Count; i++)
            {
                Pawn pawn = pawns[i];
                if (pawn.needs?.food != null)
                {
                    pawn.needs.food.CurLevel = pawn.needs.food.MaxLevel;
                }
                if (traderKind == null && pawn.TraderKind != null)
                {
                    traderKind = pawn.TraderKind;
                }
            }

            ThinWares(pawns);

            LordMaker.MakeNewLord(parms.faction, new LordJob_TravelAndExit(travelDest), map, pawns);
            SendHostileCaravanLetter(parms, pawns, traderKind);
            return true;
        }

        private void SendHostileCaravanLetter(IncidentParms parms, List<Pawn> pawns, TraderKindDef traderKind)
        {
            string traderLabel = traderKind?.label ?? "MUGB_HostileCaravanFallbackTraderLabel".Translate().ToString();
            TaggedString label = "MUGB_HostileCaravanPassingLabel".Translate(parms.faction.Name, traderLabel).CapitalizeFirst();
            TaggedString text = "MUGB_HostileCaravanPassingText".Translate(parms.faction.NameColored, traderLabel).CapitalizeFirst();
            PawnRelationUtility.Notify_PawnsSeenByPlayer_Letter(
                pawns,
                ref label,
                ref text,
                "LetterRelatedPawnsNeutralGroup".Translate(Faction.OfPlayer.def.pawnsPlural),
                informEvenIfSeenBefore: true);
            // 빨간 큰 위협 편지: 습격처럼 자동 일시정지(기본 설정 "큰 위협")와 다급한 알림음이 붙는다.
            SendStandardLetter(label, text, LetterDefOf.ThreatBig, parms, pawns[0]);
        }

        // 상품은 짐 동물 인벤토리에 들어 있다(GenerateCarriers). 짐 동물이 모자라면 상인에게도 들어갈 수 있다.
        // 호위의 개인 소지품(식량·약)은 건드리지 않는다. 팔려고 데려온 노예·동물(폰)도 건드리지 않는다.
        private static void ThinWares(List<Pawn> pawns)
        {
            List<Pawn> holders = pawns
                .Where(p => p?.inventory != null && (p.TraderKind != null || (p.RaceProps != null && p.RaceProps.packAnimal)))
                .ToList();
            if (holders.Count == 0)
            {
                return;
            }

            foreach (Pawn holder in holders)
            {
                // 컬렉션을 도는 중에 빼면 안 되므로 복사본을 돈다.
                List<Thing> things = holder.inventory.innerContainer.ToList();
                for (int i = 0; i < things.Count; i++)
                {
                    Thing thing = things[i];
                    if (thing == null || thing.Destroyed || thing is Pawn)
                    {
                        continue;
                    }

                    if (thing.stackCount > 1)
                    {
                        int keep = Mathf.Max(1, Mathf.RoundToInt(thing.stackCount * KeptWaresFraction));
                        int remove = thing.stackCount - keep;
                        if (remove > 0)
                        {
                            // SplitOff가 부분 스택이면 새 Thing을 떼어 주고 원본은 컨테이너에 남는다.
                            thing.SplitOff(remove).Destroy();
                        }
                    }
                    else if (!Rand.Chance(KeptWaresFraction))
                    {
                        holder.inventory.innerContainer.Remove(thing);
                        thing.Destroy();
                    }
                }
            }
        }
    }
}
