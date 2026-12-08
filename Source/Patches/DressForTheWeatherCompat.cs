using System;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace MUGB.Patches
{
    // Dress For The Weather 호환 (2026-11-24).
    //
    // 그 모드는 중립 무리(상단·손님)와 습격대가 맵에 들어오는 순간 IncidentWorker_NeutralGroup.SpawnPawns /
    // IncidentWorker_Raid.TryGenerateRaidInfo 포스트픽스에서 날씨에 맞게 옷을 더 입힌다.
    // 고블린 상단의 판매용 노예는 일부러 몸끈·목줄(고블린은 허리감개)만 입혀 두는데, 추운 맵이면
    // 이 모드가 보온을 채우려고 장비를 10벌 넘게 껴입혀 버렸다. 추적 로그로 확인한 원인이다.
    //
    // 판매용 노예와 MUGB 노예 폰(노예자폭병 등 "헐벗은" 컨셉)만 그 옷 입히기에서 뺀다.
    // 다른 폰은 그 모드가 원래대로 입힌다. 모드가 없으면 Prepare에서 패치를 건너뛴다.
    [HarmonyPatch]
    public static class DressForTheWeatherCompat
    {
        private const string UtilityTypeName = "DressForTheWeather.PawnsArriveUtilities";

        private static readonly Type UtilityType = AccessTools.TypeByName(UtilityTypeName);

        public static bool Prepare()
        {
            return TargetMethod() != null;
        }

        public static MethodBase TargetMethod()
        {
            return UtilityType == null
                ? null
                : AccessTools.Method(UtilityType, "DressPawnAppropriately", new[] { typeof(Pawn), typeof(Map) });
        }

        // 인자 이름이 다른 모드 업데이트로 바뀌어도 PatchAll 전체가 죽지 않게 위치로 받는다.
        public static bool Prefix(Pawn __0)
        {
            return !ShouldKeepSaleOutfit(__0);
        }

        private static bool ShouldKeepSaleOutfit(Pawn pawn)
        {
            if (pawn == null)
            {
                return false;
            }

            string kindName = pawn.kindDef?.defName;
            if (kindName != null && kindName.StartsWith("MUGB_GoblinKind_") && kindName.Contains("Slave"))
            {
                return true;
            }

            Faction faction = pawn.Faction;
            return faction != null
                && !faction.IsPlayer
                && pawn.guest != null
                && pawn.guest.IsSlave
                && MGBFactionInjectionComponent.IsGoblinFaction(faction);
        }
    }
}
