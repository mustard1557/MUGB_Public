using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;
using Verse.AI.Group;

namespace MUGB
{
    // 적대 여행객·적대 상단이 같이 쓰는 세력 필터.
    // 바닐라 IncidentWorker_NeutralGroup은 적대 세력을 걸러낸다. 부모를 건너뛸 수 없으므로
    // 조부모(IncidentWorker_PawnsArrive)와 NeutralGroup의 조건을 적대 판정만 뒤집어 다시 적었다.
    public static class MUGBHostilePassingUtility
    {
        public static bool CanBeSource(Faction f, IncidentParms parms, PawnGroupKindDef groupKind, bool desperate)
        {
            if (f == null || f.IsPlayer || f.defeated || f.temporary || f.Hidden)
            {
                return false;
            }

            Faction player = Faction.OfPlayer;
            if (player == null || !f.HostileTo(player))
            {
                return false;
            }

            // 고블린 세력은 바닐라 경로로 이미 지나다닌다. 거지무리 임시 세력도 제외.
            if (MGBFactionInjectionComponent.IsGoblinFaction(f) || f.def == MUGBDefOf.MUGB_NeutralBeggarBand)
            {
                return false;
            }

            // 해적처럼 해당 그룹(Peaceful/Trader)이 없는 세력은 여기서 자동으로 빠진다.
            if (f.def.pawnGroupMakers == null || !f.def.pawnGroupMakers.Any(x => x.kindDef == groupKind))
            {
                return false;
            }

            if (!(parms?.target is Map map))
            {
                return false;
            }

            if (!desperate
                && (!f.def.allowedArrivalTemperatureRange.Includes(map.mapTemperature.OutdoorTemp)
                    || !f.def.allowedArrivalTemperatureRange.Includes(map.mapTemperature.SeasonalTemp)))
            {
                return false;
            }

            // 같은 행성 레이어에 정착지가 있는 세력만. 궤도·지하 맵에 지상 무리가 나타나지 않게 한다.
            if (map.Tile.Valid && !Find.WorldObjects.AnyFactionSettlementOnLayer(f, map.Tile.Layer))
            {
                return false;
            }

            PlanetLayerDef layerDef = map.Tile.LayerDef;
            if (!f.def.arrivalLayerWhitelist.NullOrEmpty() && !f.def.arrivalLayerWhitelist.Contains(layerDef))
            {
                return false;
            }
            if (!f.def.arrivalLayerBlacklist.NullOrEmpty() && f.def.arrivalLayerBlacklist.Contains(layerDef))
            {
                return false;
            }
            if (layerDef != null
                && layerDef.onlyAllowWhitelistedArrivals
                && (f.def.arrivalLayerWhitelist.NullOrEmpty() || !f.def.arrivalLayerWhitelist.Contains(layerDef)))
            {
                return false;
            }
            if (!f.def.neutralArrivalLayerWhitelist.NullOrEmpty() && !f.def.neutralArrivalLayerWhitelist.Contains(layerDef))
            {
                return false;
            }
            if (!f.def.neutralArrivalLayerBlacklist.NullOrEmpty() && f.def.neutralArrivalLayerBlacklist.Contains(layerDef))
            {
                return false;
            }

            return true;
        }
    }

    // 한국어 의도: 고블린 스타트에서는 인간 세력이 거의 다 적대라, 바닐라 여행객 이벤트가
    // 고블린 무리만 뽑는다. 이 워커는 바닐라 여행객과 똑같은 그림(작은 무리가 맵을 가로질러
    // 빠져나감)을 적대 인간 세력으로 만들어, 플레이어가 자연스럽게 길목 약탈을 할 수 있게 한다.
    //
    // 새 이벤트를 추가로 굴리지 않는다. MUGBPassingGroupPatches의 TravelerGroup 프리픽스가
    // 바닐라 여행객 일부를 이걸로 바꿔치기한다. 그래서 전체 빈도는 그대로다.
    //
    // Hospitality 손님(VisitorGroup)은 자기 스케줄러로 따로 오므로 이 비율과 무관하다.
    // 다만 손님 도착 순간 맵에 적대 폰이 있으면 Hospitality가 "안전한가" 팝업을 띄운다.
    public class IncidentWorker_HostileTravelerGroup : IncidentWorker_TravelerGroup
    {
        public static bool TryFire(Map map)
        {
            IncidentDef incident = MUGBDefOf.MUGB_HostileTravelerGroup;
            if (map == null || incident?.Worker == null)
            {
                return false;
            }

            IncidentParms parms = new IncidentParms { target = map };
            return incident.Worker.CanFireNow(parms) && incident.Worker.TryExecute(parms);
        }

        public override bool FactionCanBeGroupSource(Faction f, IncidentParms parms, bool desperate = false)
        {
            return MUGBHostilePassingUtility.CanBeSource(f, parms, PawnGroupKindDef, desperate);
        }

        // 바닐라 TravelerGroup.TryExecuteWorker와 같다. 알림 대신 적대 무리용 편지를 보낸다.
        // 바닐라 LordJob_TravelAndExit을 그대로 쓰므로 기지를 공격하지 않는다.
        // 맞으면 그 자리에서 방어하고, 1200틱 동안 안 맞으면 다시 길을 간다.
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

            LordMaker.MakeNewLord(parms.faction, new LordJob_TravelAndExit(travelDest), map, pawns);

            // 오른쪽 편지로 띄운다. 적대 무리라 건드리면 맞서 싸운다는 걸 분명히 알려야 해서
            // 흘러가는 알림이 아니라 편지로 둔다.
            TaggedString label = "MUGB_HostileTravelersPassingLabel".Translate(parms.faction.Name);
            TaggedString text = "MUGB_HostileTravelersPassingText".Translate(parms.faction.NameColored, pawns.Count);
            PawnRelationUtility.Notify_PawnsSeenByPlayer_Letter(
                pawns,
                ref label,
                ref text,
                "LetterRelatedPawnsNeutralGroup".Translate(Faction.OfPlayer.def.pawnsPlural),
                informEvenIfSeenBefore: true);
            // 주황 작은 위협 편지: 다급한 알림음은 나지만 기본 설정("큰 위협"만 일시정지)에서는 멈추지 않는다.
            // 1~3명 소규모라 자주 오는데, 매번 게임을 멈추면 피로하다.
            SendStandardLetter(label, text, LetterDefOf.ThreatSmall, parms, new LookTargets(pawns));
            return true;
        }
    }
}
