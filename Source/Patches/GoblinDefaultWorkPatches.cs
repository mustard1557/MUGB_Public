using HarmonyLib;
using RimWorld;
using Verse;

namespace MUGB
{
    // 한국어 의도: 고블린은 처음 작업 설정을 받을 때(시작 정착민·영입·노예화 등) 청소를 꺼 둔다.
    // 결격(incapable)이 아니라 우선순위 0일 뿐이라, 유저가 작업 탭에서 체크하면 그대로 한다.
    // EnableAndInitialize는 처음 한 번만 불리므로 이후 유저 설정을 덮어쓰지 않는다.
    [HarmonyPatch(typeof(Pawn_WorkSettings), nameof(Pawn_WorkSettings.EnableAndInitialize))]
    public static class Pawn_WorkSettings_EnableAndInitialize_GoblinNoCleaningPatch
    {
        private static readonly AccessTools.FieldRef<Pawn_WorkSettings, Pawn> PawnField =
            AccessTools.FieldRefAccess<Pawn_WorkSettings, Pawn>("pawn");

        public static void Postfix(Pawn_WorkSettings __instance)
        {
            Pawn pawn = PawnField(__instance);
            WorkTypeDef cleaning = WorkTypeDefOf.Cleaning;
            if (pawn == null || cleaning == null || !GoblinUtility.IsGoblin(pawn)
                || pawn.WorkTypeIsDisabled(cleaning))
            {
                return;
            }

            __instance.SetPriority(cleaning, 0);
        }
    }

    // 게임 시작 정착민은 EnableAndInitialize 뒤에 GameInitData.PrepForMapGen이 우선순위를 다시 매긴다.
    // 청소는 alwaysStartActive라 여기서 다시 3이 되므로, 끝난 뒤 고블린만 한 번 더 끈다.
    [HarmonyPatch(typeof(GameInitData), nameof(GameInitData.PrepForMapGen))]
    public static class GameInitData_PrepForMapGen_GoblinNoCleaningPatch
    {
        public static void Postfix(GameInitData __instance)
        {
            WorkTypeDef cleaning = WorkTypeDefOf.Cleaning;
            if (__instance?.startingAndOptionalPawns == null || cleaning == null)
            {
                return;
            }

            foreach (Pawn pawn in __instance.startingAndOptionalPawns)
            {
                if (pawn?.workSettings != null && GoblinUtility.IsGoblin(pawn) && !pawn.WorkTypeIsDisabled(cleaning))
                {
                    pawn.workSettings.SetPriority(cleaning, 0);
                }
            }
        }
    }
}
