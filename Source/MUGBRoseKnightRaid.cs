using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace MUGB
{
    // 한국어 의도: "장미기사단의 무단 출정" — 고블린에게 가족을 잃은 여성 군사집단이 지휘관 만류를 무시하고
    // 멋대로 출병한 습격. 진행은 바닐라 적 습격과 똑같고(무장·전략·도착 방식·전리품), 차이는 세 가지뿐이다.
    //
    // 1) 세력: 고블린 사냥꾼단. 미디블 오버홀이 켜져 있으면 미디블 오버홀 세력과 중세 기술 수준의
    //    비고블린 인간형 적대 세력도 후보에 넣는다. FactionCanBeGroupSource에서 거르므로
    //    바닐라의 가중 추첨·발생 가능 판정이 그대로 이 후보만 보게 된다.
    // 2) 병력: 습격 점수 × 설정값(기본 80%). 정식 부대가 아닌 의욕만 앞선 무단 출정이라 약간 약하다.
    // 3) 인원: 생성되는 인간형 전투원을 전부 14~30세 여성(인간은 Female 체형)으로 고정한다.
    //    PawnGenerator 프리픽스는 이 사건이 실행되는 동안에만 켜지는 플래그를 본다.
    public class IncidentWorker_MUGBRoseKnightRaid : IncidentWorker_RaidEnemy
    {
        private const string MedievalOverhaulPackageId = "dankpyon.medieval.overhaul";

        protected override bool CanFireNowSub(IncidentParms parms)
        {
            return IsGoblinColony() && base.CanFireNowSub(parms);
        }

        public override bool FactionCanBeGroupSource(Faction f, IncidentParms parms, bool desperate = false)
        {
            return IsRoseKnightFactionCandidate(f) && base.FactionCanBeGroupSource(f, parms, desperate);
        }

        protected override bool TryResolveRaidFaction(IncidentParms parms)
        {
            // 바닐라는 미리 지정된 적대 세력을 그대로 통과시킨다. 후보가 아닌 세력은 버리고 다시 뽑는다.
            if (parms.faction != null && !IsRoseKnightFactionCandidate(parms.faction))
            {
                parms.faction = null;
            }

            return base.TryResolveRaidFaction(parms);
        }

        protected override void ResolveRaidPoints(IncidentParms parms)
        {
            base.ResolveRaidPoints(parms);
            int percent = Mathf.Clamp(MUGBMod.Settings?.roseKnightRaidPointsPercent ?? 80, 10, 200);
            parms.points *= percent / 100f;
        }

        public override void ResolveRaidAgeRestriction(IncidentParms parms)
        {
            // 어린이 습격(Biotech)으로 바뀌지 않게 한다. 나이는 아래 생성 패치가 정한다.
            parms.raidAgeRestriction = null;
        }

        protected override bool TryExecuteWorker(IncidentParms parms)
        {
            RoseKnightGenerationContext.Begin();
            try
            {
                return base.TryExecuteWorker(parms);
            }
            finally
            {
                RoseKnightGenerationContext.End();
            }
        }

        // 한국어 의도: 고블린 사냥꾼단이면 "복수의 처녀들", 그 외(미디블·중세 세력)면 "○○의 장미기사단".
        private static bool IsVengefulMaidens(IncidentParms parms)
        {
            return parms.faction?.def == MUGBDefOf.MUGB_GoblinHunters;
        }

        protected override string GetLetterLabel(IncidentParms parms)
        {
            string key = IsVengefulMaidens(parms) ? "MUGB_VengefulMaidensRaidLetterLabel" : "MUGB_RoseKnightRaidLetterLabel";
            return key.Translate(parms.faction?.Name ?? "?");
        }

        protected override string GetLetterText(IncidentParms parms, List<Pawn> pawns)
        {
            // 로어 문단 + 바닐라 습격 편지(도착 방식·전략·지휘관) 그대로.
            string key = IsVengefulMaidens(parms) ? "MUGB_VengefulMaidensRaidLetterText" : "MUGB_RoseKnightRaidLetterText";
            string lore = key.Translate(parms.faction?.Name ?? "?").Resolve();
            return lore + "\n\n" + base.GetLetterText(parms, pawns);
        }

        // 한국어 의도: 70% 확률로 바닐라 "남성혐오자", 30% 확률로 MUGB "여성스러움" 특성을 붙인다.
        // 두 판정은 따로 굴린다. 충돌 특성이 있으면 건너뛴다.
        // 여성스러움은 설정에서 그 특성을 끈 경우(enableFeminineTrait=false) 주지 않는다.
        private const float MisandristChance = 0.7f;
        private const float FeminineChance = 0.3f;

        protected override void PostProcessSpawnedPawns(IncidentParms parms, List<Pawn> pawns)
        {
            base.PostProcessSpawnedPawns(parms, pawns);
            if (!IsVengefulMaidens(parms))
            {
                RoseKnightEquipmentUtility.UpgradeGear(pawns);
            }
            if (pawns.NullOrEmpty())
            {
                return;
            }

            TraitDef misandrist = DefDatabase<TraitDef>.GetNamedSilentFail("DislikesMen");
            TraitDef feminine = MUGBMod.Settings?.enableFeminineTrait == false
                ? null
                : DefDatabase<TraitDef>.GetNamedSilentFail("MGB_Feminine");

            for (int i = 0; i < pawns.Count; i++)
            {
                Pawn pawn = pawns[i];
                if (pawn?.story?.traits == null || pawn.gender != Gender.Female || !pawn.RaceProps.Humanlike)
                {
                    continue;
                }

                TryGiveTrait(pawn, misandrist, MisandristChance, 0x4D495341);
                TryGiveTrait(pawn, feminine, FeminineChance, 0x46454D49);
            }
        }

        private static void TryGiveTrait(Pawn pawn, TraitDef def, float chance, int salt)
        {
            TraitSet traits = pawn.story.traits;
            if (def == null || traits.HasTrait(def) || !Rand.ChanceSeeded(chance, pawn.thingIDNumber ^ salt))
            {
                return;
            }

            for (int t = 0; t < traits.allTraits.Count; t++)
            {
                if (traits.allTraits[t].def.ConflictsWith(def) || def.ConflictsWith(traits.allTraits[t]))
                {
                    return;
                }
            }

            traits.GainTrait(new Trait(def));
        }

        public static bool IsRoseKnightFactionCandidate(Faction faction)
        {
            FactionDef def = faction?.def;
            if (def == null || faction.IsPlayer || faction.defeated || faction.temporary)
            {
                return false;
            }

            if (def == MUGBDefOf.MUGB_GoblinHunters)
            {
                return true;
            }

            if (!ModsConfig.IsActive(MedievalOverhaulPackageId))
            {
                return false;
            }

            if (!def.humanlikeFaction || IsGoblinFactionDef(def))
            {
                return false;
            }

            string packageId = def.modContentPack?.PackageId;
            bool fromMedievalOverhaul = packageId != null
                && packageId.IndexOf(MedievalOverhaulPackageId, StringComparison.OrdinalIgnoreCase) >= 0;
            return fromMedievalOverhaul || def.techLevel == TechLevel.Medieval;
        }

        private static bool IsGoblinFactionDef(FactionDef def)
        {
            return def == MUGBDefOf.MUGB_GoblinTribe
                || def == MUGBDefOf.MUGB_GoblinCivilTribe
                || def == MUGBDefOf.MUGB_GoblinCivilMedieval
                || def == MUGBDefOf.MUGB_GoblinSavageMedieval
                || def == MUGBDefOf.MUGB_GoblinCultists;
        }

        // 고블린 스타트이거나, 자유 정착민 중에 고블린이 있으면 "고블린 무리"로 본다.
        private static bool IsGoblinColony()
        {
            if (Find.Scenario?.AllParts?.Any(part => part is ScenPart_MUGB_GoblinStartMarker) == true)
            {
                return true;
            }

            List<Pawn> colonists = PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_FreeColonists_NoCryptosleep;
            for (int i = 0; i < colonists.Count; i++)
            {
                if (GoblinUtility.IsGoblin(colonists[i]))
                {
                    return true;
                }
            }
            return false;
        }
    }

    // 한국어 의도: 장미기사단(미디블 오버홀 귀족 가문)은 그 가문 문장이 들어간 병종만 내보낸다.
    // MO 귀족 가문은 공용 병종(빌맨·궁수·농민·영주)과 가문 전용 병종(○○ 보병·기수·츠바이헨더·기사,
    // 문장 투구 고정)을 섞어 쓴다. 다른 가문과 겹치지 않는 병종 = 가문 전용으로 보고, 그것만으로
    // 전투 그룹을 다시 짠다. 소수정예라 기사 비중은 1.5배, 보병 1.5배, 공용 석궁병 약 6%.
    public static class RoseKnightHouseGroupUtility
    {
        private const string NobleHousePrefix = "DankPyon_NobleHouse";
        private const float KnightWeightFactor = 1.5f;
        private const string ArbalesterKind = "DankPyon_Medieval_Arbalester";
        private const float ArbalesterShare = 0.06f;
        private const float FootmanWeightFactor = 1.5f;

        private static readonly Dictionary<FactionDef, PawnGroupMaker> cache = new Dictionary<FactionDef, PawnGroupMaker>();
        private static Dictionary<PawnKindDef, int> houseKindUseCount;

        public static PawnGroupMaker HouseOnlyCombatGroup(FactionDef faction)
        {
            if (faction?.defName == null || !faction.defName.StartsWith(NobleHousePrefix, StringComparison.Ordinal))
            {
                return null;
            }

            if (cache.TryGetValue(faction, out PawnGroupMaker cached))
            {
                return cached;
            }

            EnsureKindUseCounts();
            Dictionary<PawnKindDef, float> weights = new Dictionary<PawnKindDef, float>();
            foreach (PawnGenOption option in CombatOptions(faction))
            {
                if (option?.kind == null || houseKindUseCount[option.kind] != 1)
                {
                    continue;
                }

                weights.TryGetValue(option.kind, out float old);
                weights[option.kind] = Mathf.Max(old, option.selectionWeight);
            }

            PawnGroupMaker group = null;
            if (weights.Count > 0)
            {
                group = new PawnGroupMaker
                {
                    kindDef = PawnGroupKindDefOf.Combat,
                    commonality = 100f
                };
                foreach (KeyValuePair<PawnKindDef, float> pair in weights)
                {
                    float weight = pair.Value;
                    if (pair.Key.defName.IndexOf("Knight", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        weight *= KnightWeightFactor;
                    }
                    else if (pair.Key.defName.IndexOf("Footman", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        weight *= FootmanWeightFactor;
                    }
                    group.options.Add(new PawnGenOption { kind = pair.Key, selectionWeight = weight });
                }

                // 공용 석궁병을 조금만 섞는다(전체 가중치의 약 6%). 근접만 오면 단조롭다.
                PawnKindDef arbalester = DefDatabase<PawnKindDef>.GetNamedSilentFail(ArbalesterKind);
                if (arbalester != null)
                {
                    float total = group.options.Sum(o => o.selectionWeight);
                    group.options.Add(new PawnGenOption { kind = arbalester, selectionWeight = total * ArbalesterShare / (1f - ArbalesterShare) });
                }
            }

            cache[faction] = group;
            return group;
        }

        private static IEnumerable<PawnGenOption> CombatOptions(FactionDef faction)
        {
            if (faction.pawnGroupMakers == null)
            {
                yield break;
            }

            foreach (PawnGroupMaker maker in faction.pawnGroupMakers)
            {
                if (maker?.kindDef != PawnGroupKindDefOf.Combat || maker.options == null)
                {
                    continue;
                }
                foreach (PawnGenOption option in maker.options)
                {
                    yield return option;
                }
            }
        }

        // 귀족 가문 전체에서 각 병종이 몇 가문에 쓰이는지 센다.
        private static void EnsureKindUseCounts()
        {
            if (houseKindUseCount != null)
            {
                return;
            }

            houseKindUseCount = new Dictionary<PawnKindDef, int>();
            foreach (FactionDef def in DefDatabase<FactionDef>.AllDefsListForReading)
            {
                if (def.defName == null || !def.defName.StartsWith(NobleHousePrefix, StringComparison.Ordinal))
                {
                    continue;
                }

                HashSet<PawnKindDef> kinds = new HashSet<PawnKindDef>();
                foreach (PawnGenOption option in CombatOptions(def))
                {
                    if (option?.kind != null)
                    {
                        kinds.Add(option.kind);
                    }
                }
                foreach (PawnKindDef kind in kinds)
                {
                    houseKindUseCount.TryGetValue(kind, out int count);
                    houseKindUseCount[kind] = count + 1;
                }
            }
        }
    }

    [HarmonyPatch(typeof(PawnGroupMakerUtility), nameof(PawnGroupMakerUtility.TryGetRandomPawnGroupMaker))]
    public static class PawnGroupMakerUtility_TryGetRandomPawnGroupMaker_RoseKnightPatch
    {
        public static void Postfix(PawnGroupMakerParms __0, ref PawnGroupMaker __1, ref bool __result)
        {
            if (!RoseKnightGenerationContext.Active || __0?.groupKind != PawnGroupKindDefOf.Combat)
            {
                return;
            }

            PawnGroupMaker house = RoseKnightHouseGroupUtility.HouseOnlyCombatGroup(__0.faction?.def);
            if (house != null && house.CanGenerateFrom(__0))
            {
                __1 = house;
                __result = true;
            }
        }
    }

    // 한국어 의도: 소수정예 — 무기·옷 품질을 조금 올리고 내구도를 가득 채운다.
    // 보통 30% / 좋음 50% / 훌륭함 20%(걸작 없음). "잘 차려입은 부대" 정도로만. 원래 더 좋은 품질이면 그대로 둔다.
    public static class RoseKnightEquipmentUtility
    {
        public static void UpgradeGear(List<Pawn> pawns)
        {
            if (pawns.NullOrEmpty())
            {
                return;
            }

            for (int i = 0; i < pawns.Count; i++)
            {
                Pawn pawn = pawns[i];
                if (pawn?.RaceProps?.Humanlike != true)
                {
                    continue;
                }

                if (pawn.equipment?.AllEquipmentListForReading != null)
                {
                    foreach (ThingWithComps eq in pawn.equipment.AllEquipmentListForReading)
                    {
                        Upgrade(eq);
                    }
                }
                if (pawn.apparel?.WornApparel != null)
                {
                    foreach (Apparel apparel in pawn.apparel.WornApparel)
                    {
                        Upgrade(apparel);
                    }
                }
            }
        }

        private static void Upgrade(ThingWithComps thing)
        {
            if (thing == null)
            {
                return;
            }

            CompQuality quality = thing.TryGetComp<CompQuality>();
            if (quality != null)
            {
                float roll = Rand.Value;
                QualityCategory target = roll < 0.30f ? QualityCategory.Normal
                    : (roll < 0.80f ? QualityCategory.Good : QualityCategory.Excellent);
                if (quality.Quality < target)
                {
                    quality.SetQuality(target, ArtGenerationContext.Outsider);
                }
            }

            if (thing.def.useHitPoints)
            {
                thing.HitPoints = thing.MaxHitPoints;
            }
        }
    }

    // 한국어 의도: 고블린 스타트에서는 일반 습격 세력 추첨 때 고블린 사냥꾼단 가중치를 1.2배로.
    // 인간 세력이 전부 적대라 후보가 많아 사냥꾼단이 묻히던 걸 조금만 끌어올린다.
    // 장미기사단 사건 안에서는 건드리지 않는다(그쪽 후보 구성은 그대로).
    [HarmonyPatch(typeof(FactionDef), nameof(FactionDef.RaidCommonalityFromPoints))]
    public static class FactionDef_RaidCommonalityFromPoints_GoblinHuntersPatch
    {
        private const float GoblinStartHunterFactor = 1.2f;

        public static void Postfix(FactionDef __instance, ref float __result)
        {
            if (__instance == null || __instance != MUGBDefOf.MUGB_GoblinHunters
                || RoseKnightGenerationContext.Active || __result <= 0f)
            {
                return;
            }

            if (Find.Scenario?.AllParts?.Any(part => part is ScenPart_MUGB_GoblinStartMarker) == true)
            {
                __result *= GoblinStartHunterFactor;
            }
        }
    }

    // 한국어 의도: 설정 슬라이더(0~300%)로 사건 발생 가중치(baseChance)를 조절한다.
    // 100% = Def 원래 값(2.0 ≈ 큰 위협 중 8~10%). 0%면 스토리텔러가 아예 고르지 않는다.
    public static class RoseKnightRaidFrequencyUtility
    {
        private const string IncidentDefName = "MUGB_RoseKnightRaid";
        private const float FallbackBaseChance = 2f;
        private static float? originalBaseChance;

        private static IncidentDef Incident => DefDatabase<IncidentDef>.GetNamedSilentFail(IncidentDefName);

        private static float OriginalBaseChance
        {
            get
            {
                if (!originalBaseChance.HasValue)
                {
                    IncidentDef def = Incident;
                    if (def == null)
                    {
                        return FallbackBaseChance;
                    }
                    originalBaseChance = def.baseChance;
                }
                return originalBaseChance.Value;
            }
        }

        public static float BaseChanceFor(int percent)
        {
            return OriginalBaseChance * Mathf.Clamp(percent, 0, 300) / 100f;
        }

        public static void Apply()
        {
            IncidentDef def = Incident;
            if (def == null)
            {
                return;
            }

            // 덮어쓰기 전에 원래 값을 먼저 잡아 둔다(OriginalBaseChance 첫 호출이 def 값을 기억).
            if (OriginalBaseChance < 0f)
            {
                return;
            }
            def.baseChance = BaseChanceFor(MUGBMod.Settings?.roseKnightRaidWeightPercent ?? 100);
        }
    }

    public static class RoseKnightGenerationContext
    {
        private const float MinAge = 14f;
        private const float MaxAge = 30f;
        private const float HumanLifeExpectancy = 80f;

        private static int activeDepth;
        private static int generationDepth;

        public static bool Active => activeDepth > 0;

        public static void Begin()
        {
            activeDepth++;
        }

        public static void End()
        {
            activeDepth = Math.Max(0, activeDepth - 1);
        }

        // 바깥쪽 생성(습격 전투원)만 건드린다. 그 안에서 같이 만들어지는 친척 폰(아버지 등)까지
        // 여자로 바꾸면 관계가 꼬이므로 깊이 1일 때만 적용한다.
        public static void Enter(ref PawnGenerationRequest request)
        {
            generationDepth++;
            if (!Active || generationDepth != 1)
            {
                return;
            }

            PawnKindDef kind = request.KindDef;
            RaceProperties race = kind?.race?.race;
            if (race == null || !race.Humanlike || !race.hasGenders
                || (request.ForcedXenotype != null && GoblinUtility.IsGoblinXenotype(request.ForcedXenotype)))
            {
                return;
            }

            if (kind.fixedGender.HasValue && kind.fixedGender.Value != Gender.Female)
            {
                return;
            }

            request.FixedGender = Gender.Female;

            // 수명이 다른 종족모드는 인간 기준 14~30세를 수명 비율로 늘려 잡는다.
            float scale = race.lifeExpectancy > 0f ? race.lifeExpectancy / HumanLifeExpectancy : 1f;
            float min = Mathf.Max(MinAge * scale, kind.minGenerationAge);
            float max = Mathf.Min(MaxAge * scale, kind.maxGenerationAge);
            if (min <= max && !request.FixedBiologicalAge.HasValue)
            {
                request.FixedBiologicalAge = Rand.Range(min, max);
            }
        }

        public static void Exit(Pawn pawn)
        {
            bool outermost = generationDepth == 1;
            generationDepth = Math.Max(0, generationDepth - 1);
            if (!Active || !outermost || pawn?.story == null || pawn.gender != Gender.Female)
            {
                return;
            }

            // 체형은 바닐라 인간만 Female로 맞춘다. 종족모드는 고유 체형 목록이 있어 건드리지 않는다.
            if (pawn.def != ThingDefOf.Human || pawn.DevelopmentalStage != DevelopmentalStage.Adult)
            {
                return;
            }

            BodyTypeDef body = pawn.story.bodyType;
            if (body != null && body != BodyTypeDefOf.Female
                && (body == BodyTypeDefOf.Male || body == BodyTypeDefOf.Thin
                    || body == BodyTypeDefOf.Fat || body == BodyTypeDefOf.Hulk))
            {
                pawn.story.bodyType = BodyTypeDefOf.Female;
                pawn.Drawer?.renderer?.SetAllGraphicsDirty();
            }
        }

        public static void ResetDepth()
        {
            generationDepth = 0;
        }
    }

    [HarmonyPatch(typeof(PawnGenerator), nameof(PawnGenerator.GeneratePawn), new[] { typeof(PawnGenerationRequest) })]
    public static class PawnGenerator_GeneratePawn_RoseKnightPatch
    {
        public static void Prefix(ref PawnGenerationRequest __0)
        {
            RoseKnightGenerationContext.Enter(ref __0);
        }

        public static void Postfix(Pawn __result)
        {
            RoseKnightGenerationContext.Exit(__result);
        }

        // 생성 중 예외가 나면 Postfix가 안 돌아 깊이가 꼬인다. 바깥 생성이 끝났으면 0으로 되돌린다.
        public static Exception Finalizer(Exception __exception)
        {
            if (__exception != null)
            {
                RoseKnightGenerationContext.ResetDepth();
            }
            return __exception;
        }
    }
}
