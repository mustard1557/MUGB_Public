using HarmonyLib;
using RimWorld;
using System;
using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace MUGB
{
    public class Need_FleshCraving : Need
    {
        private const int TickInterval = 150;
        private const float GoblinDaysToEmpty = 10f;
        private const float HobgoblinDaysToEmpty = 8f;
        private const float StableCellDecayFactor = 0.75f;
        private const float UnstableCellDecayFactor = 1.25f;

        // 한국어 참고: 게이지 구간. 평소엔 괜찮다가 오래 굶으면 아픈 구조.
        //   기분 페널티 50% / 30% / 15%, 경고 45%, 쇠약 40%(이하 단계는 hediff minSeverity 0.6/0.8/0.9)
        public const float MoodThreshold = 0.5f;
        public const float MoodThirstThreshold = 0.3f;
        public const float MoodStarvedThreshold = 0.15f;
        public const float AlertThreshold = 0.45f;
        public const float WeaknessThreshold = 0.4f;

        public Need_FleshCraving(Pawn pawn) : base(pawn)
        {
            threshPercents = new List<float> { MoodStarvedThreshold, MoodThirstThreshold, WeaknessThreshold, MoodThreshold };
        }

        public override int GUIChangeArrow => -1;

        public override void SetInitialLevel()
        {
            CurLevel = MaxLevel;
        }

        public override void NeedInterval()
        {
            if (IsFrozen)
            {
                return;
            }

            CurLevel -= FallPerInterval();
            UpdateWeaknessHediff();
        }

        public void Satisfy(float amount)
        {
            if (amount <= 0f)
            {
                return;
            }

            CurLevel = Mathf.Min(MaxLevel, CurLevel + amount);
            UpdateWeaknessHediff();
        }

        public int CravingStage
        {
            get
            {
                if (CurLevelPercentage <= MoodStarvedThreshold)
                {
                    return 2;
                }
                if (CurLevelPercentage <= MoodThirstThreshold)
                {
                    return 1;
                }
                if (CurLevelPercentage <= MoodThreshold)
                {
                    return 0;
                }
                return -1;
            }
        }

        private float FallPerInterval()
        {
            float daysToEmpty = GoblinUtility.IsHobgoblin(pawn) ? HobgoblinDaysToEmpty : GoblinDaysToEmpty;
            float factor = 1f;
            if (pawn.genes?.HasActiveGene(MUGBDefOf.MUGB_Gene_GoblinStableCellMetabolism) == true)
            {
                factor *= StableCellDecayFactor;
            }
            if (pawn.genes?.HasActiveGene(MUGBDefOf.MUGB_Gene_GoblinUnstableCellMetabolism) == true)
            {
                factor *= UnstableCellDecayFactor;
            }

            int percent = MUGBMod.Settings?.fleshCravingDecayPercent ?? 100;
            factor *= Mathf.Clamp(percent, 50, 200) / 100f;

            return TickInterval / (GenDate.TicksPerDay * daysToEmpty) * factor;
        }

        private void UpdateWeaknessHediff()
        {
            if (pawn?.health?.hediffSet == null)
            {
                return;
            }

            Hediff hediff = pawn.health.hediffSet.GetFirstHediffOfDef(MUGBDefOf.MUGB_FleshCravingWeakness);
            if (CurLevelPercentage > WeaknessThreshold)
            {
                if (hediff != null)
                {
                    pawn.health.RemoveHediff(hediff);
                }
                return;
            }

            if (hediff == null)
            {
                hediff = HediffMaker.MakeHediff(MUGBDefOf.MUGB_FleshCravingWeakness, pawn);
                pawn.health.AddHediff(hediff);
            }

            hediff.Severity = Mathf.Clamp01(1f - CurLevelPercentage);
        }
    }

    // 한국어 의도: 쇠약 직전(45%)부터 오른쪽 흰 글씨 경고. 정착민 목록 스캔은 250틱마다 한 번만 한다.
    public sealed class Alert_MUGBFleshCraving : Alert
    {
        private const int RefreshIntervalTicks = 250;

        private readonly List<Pawn> cravingPawns = new List<Pawn>();
        private int nextRefreshTick = -1;

        public Alert_MUGBFleshCraving()
        {
            defaultPriority = AlertPriority.Medium;
        }

        public override AlertReport GetReport()
        {
            RefreshCache();
            return AlertReport.CulpritsAre(cravingPawns);
        }

        public override string GetLabel()
        {
            RefreshCache();
            return "MUGB_FleshCravingAlertLabel".Translate(cravingPawns.Count);
        }

        public override TaggedString GetExplanation()
        {
            RefreshCache();
            System.Text.StringBuilder names = new System.Text.StringBuilder();
            for (int i = 0; i < cravingPawns.Count; i++)
            {
                Pawn p = cravingPawns[i];
                Need_FleshCraving need = p.needs?.TryGetNeed<Need_FleshCraving>();
                names.Append("  - ").Append(p.LabelShort);
                if (need != null)
                {
                    names.Append(" (").Append(need.CurLevelPercentage.ToStringPercent()).Append(")");
                }
                names.AppendLine();
            }
            return "MUGB_FleshCravingAlertDesc".Translate(names.ToString().TrimEndNewlines());
        }

        private void RefreshCache()
        {
            int now = Find.TickManager?.TicksGame ?? 0;
            if (nextRefreshTick >= 0 && now < nextRefreshTick && now >= nextRefreshTick - RefreshIntervalTicks)
            {
                return;
            }

            nextRefreshTick = now + RefreshIntervalTicks;
            cravingPawns.Clear();
            if (Current.ProgramState != ProgramState.Playing)
            {
                return;
            }

            List<Pawn> colonists = PawnsFinder.AllMaps_FreeColonistsSpawned;
            for (int i = 0; i < colonists.Count; i++)
            {
                Pawn p = colonists[i];
                Need_FleshCraving need = p?.needs?.TryGetNeed<Need_FleshCraving>();
                if (need != null && need.CurLevelPercentage <= Need_FleshCraving.AlertThreshold)
                {
                    cravingPawns.Add(p);
                }
            }
        }
    }

    public class ThoughtWorker_FleshCravingLow : ThoughtWorker
    {
        protected override ThoughtState CurrentStateInternal(Pawn p)
        {
            if (MUGBSurgeryUtility.HasNosePickedLobotomy(p))
            {
                return ThoughtState.Inactive;
            }

            Need_FleshCraving need = p?.needs?.TryGetNeed<Need_FleshCraving>();
            if (need == null)
            {
                return ThoughtState.Inactive;
            }

            int stage = need.CravingStage;
            return stage >= 0 ? ThoughtState.ActiveAtStage(stage) : ThoughtState.Inactive;
        }
    }

    [HarmonyPatch(typeof(Thing), nameof(Thing.Ingested), typeof(Pawn), typeof(float))]
    public static class Thing_Ingested_FleshCraving_Patch
    {
        public static void Postfix(Thing __instance, Pawn ingester, float nutritionWanted)
        {
            Need_FleshCraving need = ingester?.needs?.TryGetNeed<Need_FleshCraving>();
            if (need == null || __instance?.def == null)
            {
                return;
            }

            float satisfaction = GoblinFleshFoodUtility.FleshCravingSatisfaction(__instance, nutritionWanted);
            if (satisfaction > 0f)
            {
                need.Satisfy(satisfaction);
            }
        }
    }

    public static class GoblinFleshFoodUtility
    {
        // 한국어 의도: def -> 등급 판정은 문자열 비교가 여러 번 들어갑니다. 먹을 때 한 번만
        // 부르던 시절에는 문제가 없었지만, 음식 선호도 계산(FoodOptimality)은 탐색 한 번마다
        // 맵 위 음식 후보 전부에 대해 불리기 때문에 def 단위로 캐싱해 둡니다.
        private static readonly Dictionary<ThingDef, FleshFoodKind> FleshFoodKindCache = new Dictionary<ThingDef, FleshFoodKind>();

        public static float FleshCravingSatisfaction(Thing food, float nutritionWanted)
        {
            float fixedSatisfaction = FixedFleshCravingSatisfaction(food?.def);
            if (fixedSatisfaction > 0f)
            {
                return fixedSatisfaction;
            }

            FleshFoodKind kind = FleshFoodKindOf(food, null);
            if (kind == FleshFoodKind.None)
            {
                return 0f;
            }

            float baseAmount = Mathf.Clamp(nutritionWanted, 0.05f, 1f);
            switch (kind)
            {
                // 기준: 갈망 게이지는 고블린 기준 10일에 1.0이 빠지므로 하루 약 0.1입니다.
                // 배부르게 한 끼 먹었을 때 며칠을 버티는지로 환산해 잡았습니다.
                //   인육 0.25 -> 약 2.5일
                //   고블린 고기 0.375 -> 약 3.75일 (인육의 정확히 1.5배)
                //   고블린 장기 0.50 -> 약 5일 (고블린 고기의 약 1.33배, 기존 등급 간격 유지)
                case FleshFoodKind.Humanlike:
                    return baseAmount * 0.25f;
                case FleshFoodKind.Goblin:
                    return baseAmount * 0.375f;
                case FleshFoodKind.GoblinOrgan:
                    return baseAmount * 0.5f;
                default:
                    return 0f;
            }
        }

        private static float FixedFleshCravingSatisfaction(ThingDef def)
        {
            // 짝이 있는 요리는 고블린판이 인간판의 정확히 1.5배입니다.
            //   HBBQ 0.25 -> GBBQ 0.375
            //   leg,armHBBQ 0.20 -> leg,armGBBQ 0.30
            //   excHBBQ 0.45 -> excGBBQ 0.675
            // 인간판 값은 위 비율 경로의 인육 기준(0.25)에 맞춰 함께 내렸습니다.
            //
            // 창자 요리(gutsausage, gutstew)는 인간 창자와 고블린 창자를 모두 재료로
            // 받기 때문에 어느 쪽으로 만들었는지 구분할 수 없어 그대로 둡니다.
            switch (def?.defName)
            {
                case "MUGB_HBBQ":
                    return 0.25f;
                case "MUGB_GBBQ":
                    return 0.375f;
                case "MUGB_legHBBQ":
                case "MUGB_armHBBQ":
                    return 0.2f;
                case "MUGB_legGBBQ":
                case "MUGB_armGBBQ":
                    return 0.3f;
                case "MUGB_gutsausage":
                    return 0.18f;
                case "MUGB_gutstew":
                    return 0.2f;
                // 뇌 스튜는 고블린 뇌가 필수 재료인 장기 등급 요리입니다. 짝이 되는
                // 인간판이 없어 1.5배 적용 대상이 아니며, GBBQ(0.375)보다 높아
                // 등급 역전도 생기지 않으므로 원래 값을 유지합니다.
                case "MUGB_Brainstew":
                    return 0.39f;
                case "MUGB_excHBBQ":
                    return 0.45f;
                case "MUGB_excGBBQ":
                    return 0.675f;
                default:
                    return 0f;
            }
        }

        // 한국어 의도: 완제품 def와 재료 목록을 함께 보고 가장 강한 등급을 돌려줍니다.
        // foodDefOverride는 영양보급기처럼 "실제로 먹게 될 def"가 따로 있는 경우에 씁니다.
        internal static FleshFoodKind FleshFoodKindOf(Thing food, ThingDef foodDefOverride)
        {
            FleshFoodKind kind = FleshFoodKindFor(foodDefOverride ?? food?.def);
            if (foodDefOverride != null && food?.def != null)
            {
                kind = Stronger(kind, FleshFoodKindFor(food.def));
            }

            CompIngredients compIngredients = food?.TryGetComp<CompIngredients>();
            if (compIngredients?.ingredients != null)
            {
                for (int i = 0; i < compIngredients.ingredients.Count; i++)
                {
                    kind = Stronger(kind, FleshFoodKindFor(compIngredients.ingredients[i]));
                }
            }

            return kind;
        }

        internal static FleshFoodKind FleshFoodKindFor(ThingDef def)
        {
            if (def == null)
            {
                return FleshFoodKind.None;
            }

            if (FleshFoodKindCache.TryGetValue(def, out FleshFoodKind cached))
            {
                return cached;
            }

            FleshFoodKind kind = ResolveFleshFoodKind(def);
            FleshFoodKindCache[def] = kind;
            return kind;
        }

        private static FleshFoodKind ResolveFleshFoodKind(ThingDef def)
        {
            string defName = def.defName;
            if (defName == "Meat_Human" || defName == "MUGB_Hchunk" || HasHumanlikeFleshName(defName)
                || IsHumanlikeMeatThought(def.ingestible?.specialThoughtDirect)
                || IsHumanlikeMeatThought(def.ingestible?.specialThoughtAsIngredient))
            {
                return FleshFoodKind.Humanlike;
            }

            if (defName == "MUGB_Ggut" || defName == "MUGB_heart" || defName == "MUGB_brain"
                || defName.Contains("Ggut") || defName.Contains("GoblinGut") || defName.Contains("GoblinBrain") || defName.Contains("GoblinHeart"))
            {
                return FleshFoodKind.GoblinOrgan;
            }

            if (defName == "Meat_Goblin" || defName == "MUGB_Gchunk"
                || (defName.Contains("Goblin") && (defName.Contains("Meat") || defName.Contains("Flesh") || defName.Contains("BBQ"))))
            {
                return FleshFoodKind.Goblin;
            }

            if (defName == "MUGB_Hgut" || defName.Contains("Hgut") || defName.Contains("HumanGut") || defName.Contains("HumanBrain") || defName.Contains("HumanHeart"))
            {
                return FleshFoodKind.Humanlike;
            }

            if (MUGBHumanlikeFoodUtility.IsHumanlikeMeatDef(def))
            {
                return FleshFoodKind.Humanlike;
            }

            return FleshFoodKind.None;
        }

        private static bool HasHumanlikeFleshName(string defName)
        {
            if (string.IsNullOrEmpty(defName)
                || defName.IndexOf("Human", StringComparison.OrdinalIgnoreCase) < 0)
            {
                return false;
            }

            return defName.IndexOf("Meat", StringComparison.OrdinalIgnoreCase) >= 0
                || defName.IndexOf("Flesh", StringComparison.OrdinalIgnoreCase) >= 0
                || defName.IndexOf("Gut", StringComparison.OrdinalIgnoreCase) >= 0
                || defName.IndexOf("Organ", StringComparison.OrdinalIgnoreCase) >= 0
                || defName.IndexOf("Heart", StringComparison.OrdinalIgnoreCase) >= 0
                || defName.IndexOf("Brain", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsHumanlikeMeatThought(ThoughtDef thought)
        {
            string defName = thought?.defName;
            return defName == "AteHumanlikeMeatDirect"
                || defName == "AteHumanlikeMeatDirectCannibal"
                || defName == "AteHumanlikeMeatAsIngredient"
                || defName == "AteHumanlikeMeatAsIngredientCannibal";
        }

        private static FleshFoodKind Stronger(FleshFoodKind a, FleshFoodKind b)
        {
            return (FleshFoodKind)Mathf.Max((int)a, (int)b);
        }

        internal enum FleshFoodKind
        {
            None = 0,
            Humanlike = 1,
            Goblin = 2,
            GoblinOrgan = 3
        }
    }
}
