using System;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace MUGB.Patches
{
    // 한국어 의도: 고블린 무기는 MUGB가 맞춘 자세를 우선합니다.
    // SQUISHY Ranged/Melee와 Yayo 애니메이션은 같은 무기 그리기 경로에서 자기 자세를 덧씌우는데,
    // 고블린 무기는 그림이 대각선이고 각도 보정이 커서 그 자세가 겹치면 엉뚱한 방향을 겨눕니다.
    // - Squishy: 공격 중이 아닐 때(징집 대기·평상시) 고블린 무기에 자세·걷기 흔들림을 씌우지 않습니다.
    //   공격 중에는 그대로 둬서 Squishy 반동·휘두르기 연출은 유지합니다.
    // - Yayo: 고블린 원거리 무기에만 사격 중 기울이기·들어올리기를 끕니다. 걷기·근접 연출은 그대로입니다.
    // 대상 모드가 없거나 내부 이름이 바뀌면 Prepare에서 조용히 빠지므로 PatchAll 전체에는 영향이 없습니다.
    internal static class GoblinWeaponPoseCompatUtility
    {
        internal static Pawn HoldingPawn(Thing eq)
        {
            return (eq?.ParentHolder as Pawn_EquipmentTracker)?.pawn;
        }

        internal static bool ShouldKeepMugbIdlePose(Thing eq)
        {
            if (!PawnRenderUtility_DrawEquipmentAiming_MugbRangedPatch.PoseAdjustmentsEnabled)
            {
                return false;
            }

            if (!PawnRenderUtility_DrawEquipmentAiming_MugbRangedPatch.IsMugbPoseWeapon(eq?.def))
            {
                return false;
            }

            Pawn pawn = HoldingPawn(eq);
            return pawn != null && !(pawn.stances?.curStance is Stance_Busy);
        }
    }

    [HarmonyPatch]
    public static class SquishyRanged_DrawEquipmentAiming_MugbPosePatch
    {
        private static MethodBase target;

        public static bool Prepare()
        {
            target = AccessTools.Method(AccessTools.TypeByName("GunRecoil.Patch_DrawEquipmentAiming"), "Prefix");
            return target != null && target.GetParameters().Length == 4;
        }

        public static MethodBase TargetMethod()
        {
            return target;
        }

        // Squishy Prefix(Thing eq, ref Vector3 drawLoc, ref float aimAngle, out float __state)
        public static bool Prefix(Thing __0, ref float __2, ref float __3)
        {
            if (!GoblinWeaponPoseCompatUtility.ShouldKeepMugbIdlePose(__0))
            {
                return true;
            }

            // Squishy의 Postfix가 읽는 상태값은 원래 각도를 그대로 넘깁니다.
            __3 = __2;
            return false;
        }
    }

    [HarmonyPatch]
    public static class SquishyMelee_DrawEquipmentAiming_MugbPosePatch
    {
        private static MethodBase target;

        public static bool Prepare()
        {
            target = AccessTools.Method(AccessTools.TypeByName("SquishyMelee.Patch_DrawEquipmentAiming"), "Prefix");
            return target != null && target.GetParameters().Length == 4;
        }

        public static MethodBase TargetMethod()
        {
            return target;
        }

        // Squishy Melee Prefix(Thing eq, ref Vector3 drawLoc, ref float aimAngle, out float __state)
        public static bool Prefix(Thing __0, ref float __3)
        {
            if (!GoblinWeaponPoseCompatUtility.ShouldKeepMugbIdlePose(__0))
            {
                return true;
            }

            // Squishy Melee의 Finalizer는 상태값이 NaN이 아니면 무기 각도 보정을 그 값으로 되돌립니다.
            // 건너뛸 때 NaN을 넘겨야 고블린 무기 Def의 equippedAngleOffset이 0으로 덮이지 않습니다.
            __3 = float.NaN;
            return false;
        }
    }

    [HarmonyPatch]
    public static class Yayo_DrawEquipmentAndApparelExtras_MugbAimPatch
    {
        private static FieldInfo currentPawnField;

        public static bool Prepare()
        {
            Type aimingPatch = AccessTools.TypeByName("YayoAnimation.HarmonyPatches.PawnPatches.AimingPatch");
            currentPawnField = aimingPatch == null ? null : AccessTools.Field(aimingPatch, "CurrentPawn");
            return currentPawnField != null
                && currentPawnField.IsStatic
                && currentPawnField.FieldType == typeof(Pawn)
                && TargetMethod() != null;
        }

        public static MethodBase TargetMethod()
        {
            return AccessTools.Method(typeof(PawnRenderUtility), "DrawEquipmentAndApparelExtras");
        }

        // Yayo는 자기 Prefix에서 CurrentPawn을 잡아 두고, 그 값이 있을 때만 조준 각도에 연출을 섞습니다.
        // Yayo Prefix 다음에 돌면서 고블린 원거리 무기를 든 폰이면 비워 바닐라 각도로 그리게 합니다.
        [HarmonyPriority(Priority.Last)]
        public static void Prefix(Pawn __0)
        {
            if (!PawnRenderUtility_DrawEquipmentAiming_MugbRangedPatch.PoseAdjustmentsEnabled)
            {
                return;
            }

            ThingDef weapon = __0?.equipment?.Primary?.def;
            if (weapon == null || !PawnRenderUtility_DrawEquipmentAiming_MugbRangedPatch.IsMugbRangedWeapon(weapon))
            {
                return;
            }

            try
            {
                currentPawnField.SetValue(null, null);
            }
            catch (Exception)
            {
                // Yayo 내부 구조가 바뀐 경우 연출을 끄지 못할 뿐, 그리기 자체는 계속 진행합니다.
            }
        }
    }
}
