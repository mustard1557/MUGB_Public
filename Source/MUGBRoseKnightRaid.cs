using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI.Group;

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

            if (parms.faction == null)
            {
                parms.faction = PickRoseKnightFaction(parms);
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
            lastSpawnedPawns = null;
            try
            {
                bool result = base.TryExecuteWorker(parms);
                if (result)
                {
                    // 로드(Lord)는 PostProcessSpawnedPawns 뒤에 만들어지므로 여기서 등록한다.
                    MUGBRoseKnightLordTracker.Register(lastSpawnedPawns);
                }
                return result;
            }
            finally
            {
                lastSpawnedPawns = null;
                RoseKnightGenerationContext.End();
            }
        }

        // 한국어 의도: 세 갈래를 같은 비중으로 뽑는다.
        //   복수의 처녀들(사냥꾼단) 1 : 독립 장미기사단 1 : 미디블 귀족가 장미기사단(전부 합쳐) 1
        // 미디블이 없으면 처녀들과 독립 기사단이 반반. 미디블이 있으면 장미기사단 안에서 독립과 귀족가가 반반.
        // 귀족가가 여러 개면 그 1을 나눠 가진다. 뽑을 수 있는 후보가 없으면 null(바닐라 추첨으로 넘어감).
        private Faction PickRoseKnightFaction(IncidentParms parms)
        {
            List<Faction> others = new List<Faction>();
            Faction maidens = null;
            Faction order = null;
            List<Faction> factions = Find.FactionManager.AllFactionsListForReading;
            for (int i = 0; i < factions.Count; i++)
            {
                Faction f = factions[i];
                if (f == null || !f.HostileTo(Faction.OfPlayer) || !FactionCanBeGroupSource(f, parms))
                {
                    continue;
                }

                if (f.def == MUGBDefOf.MUGB_GoblinHunters)
                {
                    maidens = maidens ?? f;
                }
                else if (f.def == MUGBDefOf.MUGB_RoseKnights)
                {
                    order = order ?? f;
                }
                else
                {
                    others.Add(f);
                }
            }

            List<KeyValuePair<Faction, float>> weighted = new List<KeyValuePair<Faction, float>>();
            if (maidens != null)
            {
                weighted.Add(new KeyValuePair<Faction, float>(maidens, 1f));
            }
            if (order != null)
            {
                weighted.Add(new KeyValuePair<Faction, float>(order, 1f));
            }
            for (int i = 0; i < others.Count; i++)
            {
                weighted.Add(new KeyValuePair<Faction, float>(others[i], 1f / others.Count));
            }

            if (weighted.Count == 0)
            {
                return null;
            }
            return weighted.RandomElementByWeight(pair => pair.Value).Key;
        }

        // 한국어 의도: 고블린 사냥꾼단이면 "복수의 처녀들", 독립 장미기사단이면 "장미기사단의 습격",
        // 그 외(미디블·중세 세력)면 "○○의 장미기사단: 무단 출정".
        private static bool IsVengefulMaidens(IncidentParms parms)
        {
            return parms.faction?.def == MUGBDefOf.MUGB_GoblinHunters;
        }

        private static bool IsIndependentOrder(IncidentParms parms)
        {
            return parms.faction?.def != null && parms.faction.def == MUGBDefOf.MUGB_RoseKnights;
        }

        private static string LetterKeyPrefix(IncidentParms parms)
        {
            if (IsVengefulMaidens(parms))
            {
                return "MUGB_VengefulMaidensRaidLetter";
            }
            return IsIndependentOrder(parms) ? "MUGB_RoseKnightOrderRaidLetter" : "MUGB_RoseKnightRaidLetter";
        }

        protected override string GetLetterLabel(IncidentParms parms)
        {
            string key = LetterKeyPrefix(parms) + "Label";
            return key.Translate(parms.faction?.Name ?? "?");
        }

        protected override string GetLetterText(IncidentParms parms, List<Pawn> pawns)
        {
            // 로어 문단 + 바닐라 습격 편지(도착 방식·전략·지휘관) 그대로.
            string key = LetterKeyPrefix(parms) + "Text";
            string lore = key.Translate(parms.faction?.Name ?? "?").Resolve();
            return lore + "\n\n" + base.GetLetterText(parms, pawns);
        }

        // 한국어 의도: 70% 확률로 바닐라 "남성혐오자", 30% 확률로 MUGB "여성스러움" 특성을 붙인다.
        // 두 판정은 따로 굴린다. 충돌 특성이 있으면 건너뛴다.
        // 여성스러움은 설정에서 그 특성을 끈 경우(enableFeminineTrait=false) 주지 않는다.
        private const float MisandristChance = 0.7f;
        private const float FeminineChance = 0.3f;

        private static List<Pawn> lastSpawnedPawns;

        protected override void PostProcessSpawnedPawns(IncidentParms parms, List<Pawn> pawns)
        {
            base.PostProcessSpawnedPawns(parms, pawns);
            lastSpawnedPawns = pawns;
            bool maidens = IsVengefulMaidens(parms);
            RoseKnightApparelUtility.Apply(pawns, maidens, parms.target as Map);
            if (!maidens)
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

            if (def == MUGBDefOf.MUGB_GoblinHunters || def == MUGBDefOf.MUGB_RoseKnights)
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
        internal static bool IsGoblinColony()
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

    // 한국어 의도: 장미기사단 전용 장비 입히기.
    //   장미기사단(미디블 귀족가): 흉갑 60%. 투구는 가문 문장 투구를 살리려고 그대로 둔다.
    //   복수의 처녀들: 근접병만 흉갑 40%(그중 절반은 깃털 투구도), 그리스풍 여성복은 누구나 낮은 확률(20%).
    //   독립 장미기사단(병종 확장 있음): 바닐라 의상 생성은 끄고(apparelTags가 아무것도 안 맞음) 여기서 전부 입힌다.
    //     옷: 키톤/페플로스(dressChance) 아니면 바닐라 몸싸개 → 흉갑·투구(병종 확률)
    //     → 추우면(바깥 0℃ 미만) 흉갑 없는 폰만 파카
    //     → 미디블 오버홀이 켜져 있으면 낮은 확률(moFillChance)로 빈 자리(겹치지 않는 부위)를 MO 장비로 채운다.
    // 총잡이에게 판금을 입히는 건 설정상 어색해서 원거리병은 흉갑을 받지 않는다.
    public class RoseKnightGearExtension : DefModExtension
    {
        public float moFillChance = 0.3f;
        public float cuirassChance;
        public float helmetChance;
        public float visorHelmShare = 0.5f;
        public float dressChance;
    }

    public static class RoseKnightApparelUtility
    {
        private const float KnightCuirassChance = 0.6f;
        private const float MaidenMeleeCuirassChance = 0.4f;
        private const float MaidenHelmetWithCuirassChance = 0.5f;
        private const float MaidenDressChance = 0.2f;

        private static ThingDef cuirass;
        private static ThingDef[] helmets;
        private static ThingDef[] dresses;
        private static ThingDef tribalwear;
        private static ThingDef parka;
        private static List<ThingDef> moFill;
        private static bool resolved;

        private const float ParkaBelowTemperature = 0f;
        private const int MoFillMaxItems = 2;

        // MO 병사용 태그(가문 문장·이름 붙은 장비는 제외). 이 태그가 붙은 MO 의상만 빈 자리 채우기 후보.
        private static readonly HashSet<string> MoFillTags = new HashSet<string>
        {
            "DankPyon_Footman", "DankPyon_FootmanHelmet", "DankPyon_Knight", "DankPyon_KnightHelmet",
            "DankPyon_Archer", "DankPyon_ArbalesterHelmet", "MedievalMilitaryBasic", "MedievalMilitaryDecent"
        };

        private static void Resolve()
        {
            if (resolved)
            {
                return;
            }
            resolved = true;
            cuirass = DefDatabase<ThingDef>.GetNamedSilentFail("MUGB_Apparel_RoseKnightCuirass");
            helmets = new[]
            {
                DefDatabase<ThingDef>.GetNamedSilentFail("MUGB_Apparel_RoseKnightVisorHelm"),
                DefDatabase<ThingDef>.GetNamedSilentFail("MUGB_Apparel_RoseKnightCrestedHelm")
            }.Where(d => d != null).ToArray();
            dresses = new[]
            {
                DefDatabase<ThingDef>.GetNamedSilentFail("MUGB_Apparel_MaidenChiton"),
                DefDatabase<ThingDef>.GetNamedSilentFail("MUGB_Apparel_MaidenPeplos")
            }.Where(d => d != null).ToArray();
            tribalwear = DefDatabase<ThingDef>.GetNamedSilentFail("Apparel_TribalA");
            parka = DefDatabase<ThingDef>.GetNamedSilentFail("Apparel_Parka");

            moFill = new List<ThingDef>();
            if (ModsConfig.IsActive("DankPyon.Medieval.Overhaul"))
            {
                foreach (ThingDef def in DefDatabase<ThingDef>.AllDefsListForReading)
                {
                    if (def.apparel?.tags == null || def.modContentPack == null
                        || !string.Equals(def.modContentPack.PackageId, "dankpyon.medieval.overhaul", StringComparison.OrdinalIgnoreCase)
                        || def.apparel.gender == Gender.Male || def.generateCommonality <= 0f)
                    {
                        continue;
                    }
                    if (def.apparel.tags.Any(tag => MoFillTags.Contains(tag)))
                    {
                        moFill.Add(def);
                    }
                }
            }
        }

        public static void Apply(List<Pawn> pawns, bool maidens, Map map = null)
        {
            if (pawns.NullOrEmpty())
            {
                return;
            }
            Resolve();

            for (int i = 0; i < pawns.Count; i++)
            {
                Pawn pawn = pawns[i];
                if (pawn?.RaceProps?.Humanlike != true || pawn.apparel == null || pawn.gender != Gender.Female)
                {
                    continue;
                }

                try
                {
                    RoseKnightGearExtension gear = pawn.kindDef?.GetModExtension<RoseKnightGearExtension>();
                    if (gear != null)
                    {
                        ApplyFromExtension(pawn, gear, map);
                        continue;
                    }

                    if (!maidens)
                    {
                        if (Rand.Chance(KnightCuirassChance))
                        {
                            TryWear(pawn, cuirass, true);
                        }
                        continue;
                    }

                    bool ranged = pawn.equipment?.Primary?.def?.IsRangedWeapon == true;
                    if (Rand.Chance(MaidenDressChance) && dresses.Length > 0)
                    {
                        TryWear(pawn, dresses.RandomElement(), false);
                    }
                    if (!ranged && Rand.Chance(MaidenMeleeCuirassChance) && TryWear(pawn, cuirass, true)
                        && helmets.Length > 0 && Rand.Chance(MaidenHelmetWithCuirassChance))
                    {
                        TryWear(pawn, helmets.RandomElement(), true);
                    }
                }
                catch (Exception ex)
                {
                    Log.WarningOnce("[MUGB] Rose knight apparel failed for " + pawn + ": " + ex.Message, 0x524B4150);
                }
            }
        }

        // 독립 장미기사단: 병종별 확률. 옷 → 흉갑 → 투구 순서로 입혀야 겉옷이 속옷을 벗기지 않는다.
        private static void ApplyFromExtension(Pawn pawn, RoseKnightGearExtension gear, Map map)
        {
            // 바닐라가 체온용으로 끼워 준 옷 등은 모두 치우고 처음부터 입힌다.
            List<Apparel> old = pawn.apparel.WornApparel;
            for (int i = old.Count - 1; i >= 0; i--)
            {
                Apparel a = old[i];
                pawn.apparel.Remove(a);
                a.Destroy();
            }

            bool dressed = dresses.Length > 0 && Rand.Chance(gear.dressChance)
                && TryWear(pawn, dresses.RandomElement(), false);
            if (!dressed)
            {
                TryWear(pawn, tribalwear, false);
            }

            bool armored = Rand.Chance(gear.cuirassChance) && TryWear(pawn, cuirass, true);
            if (helmets.Length > 0 && Rand.Chance(gear.helmetChance))
            {
                ThingDef helmet = helmets.Length > 1
                    ? (Rand.Chance(gear.visorHelmShare) ? helmets[0] : helmets[1])
                    : helmets[0];
                TryWear(pawn, helmet, true);
            }

            if (!armored && parka != null && map != null
                && map.mapTemperature.OutdoorTemp < ParkaBelowTemperature)
            {
                TryWear(pawn, parka, false);
            }

            if (moFill.Count > 0 && Rand.Chance(gear.moFillChance))
            {
                FillWithMedieval(pawn);
            }
        }

        // 이미 입은 것과 겹치지 않는 MO 장비만 고른다(아무것도 벗기지 않음). 최대 2점.
        private static void FillWithMedieval(Pawn pawn)
        {
            BodyDef body = pawn.RaceProps.body;
            for (int n = 0; n < MoFillMaxItems; n++)
            {
                List<Apparel> worn = pawn.apparel.WornApparel;
                IEnumerable<ThingDef> fits = moFill.Where(def =>
                    def.apparel.PawnCanWear(pawn) && ApparelUtility.HasPartsToWear(pawn, def)
                    && worn.All(w => ApparelUtility.CanWearTogether(def, w.def, body)));
                if (!fits.TryRandomElementByWeight(def => def.generateCommonality, out ThingDef pick))
                {
                    return;
                }
                bool metal = pick.stuffCategories?.Contains(StuffCategoryDefOf.Metallic) == true;
                TryWear(pawn, pick, metal);
            }
        }

        private static bool TryWear(Pawn pawn, ThingDef def, bool metal)
        {
            if (def == null || !ApparelUtility.HasPartsToWear(pawn, def)
                || !def.apparel.PawnCanWear(pawn))
            {
                return false;
            }

            ThingDef stuff = null;
            if (def.MadeFromStuff)
            {
                stuff = metal ? ThingDefOf.Steel : GenStuff.RandomStuffInexpensiveFor(def, pawn.Faction);
                if (stuff == null || !GenStuff.AllowedStuffsFor(def).Contains(stuff))
                {
                    stuff = GenStuff.DefaultStuffFor(def);
                }
            }

            Apparel apparel = (Apparel)ThingMaker.MakeThing(def, stuff);
            PawnGenerator.PostProcessGeneratedGear(apparel, pawn);

            List<Apparel> worn = pawn.apparel.WornApparel;
            for (int i = worn.Count - 1; i >= 0; i--)
            {
                Apparel old = worn[i];
                if (!ApparelUtility.CanWearTogether(def, old.def, pawn.RaceProps.body))
                {
                    pawn.apparel.Remove(old);
                    old.Destroy();
                }
            }

            pawn.apparel.Wear(apparel, false);
            return apparel.Wearer == pawn;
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
            if (__instance == null || RoseKnightGenerationContext.Active || __result <= 0f)
            {
                return;
            }

            // 독립 장미기사단은 장미기사단 사건 전용. 일반 습격 후보에서는 뺀다.
            if (__instance == MUGBDefOf.MUGB_RoseKnights)
            {
                __result = 0f;
                return;
            }

            if (__instance != MUGBDefOf.MUGB_GoblinHunters)
            {
                return;
            }

            // 사냥꾼단은 고블린을 쫓는 세력이라 고블린이 없는 정착지에는 일반 습격을 오지 않는다.
            if (!IncidentWorker_MUGBRoseKnightRaid.IsGoblinColony())
            {
                __result = 0f;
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

    // 한국어 의도: 소수 장미기사단(처음 인원 N명 이하)은 피해를 입어도 도주하지 않고 끝까지 싸운다.
    // N명 초과는 바닐라 도주 규칙(세력의 attackersDownPercentageRangeForAutoFlee) 그대로.
    // 시간 초과 포기·정착지 피해 만족 후 퇴각 같은 다른 퇴각은 건드리지 않는다.
    // 비용: 로드 신호(폰 잃음 등)가 올 때만 판정하며 틱마다 돌지 않는다.
    public class MUGBRoseKnightLordTracker : GameComponent
    {
        private HashSet<int> lordIds = new HashSet<int>();

        public MUGBRoseKnightLordTracker(Game game)
        {
        }

        public static MUGBRoseKnightLordTracker Instance => Current.Game?.GetComponent<MUGBRoseKnightLordTracker>();

        public static int NoFleeMaxPawns => Mathf.Clamp(MUGBMod.Settings?.roseKnightNoFleeMaxPawns ?? 4, 0, 10);

        public static void Register(List<Pawn> pawns)
        {
            MUGBRoseKnightLordTracker tracker = Instance;
            if (tracker == null || pawns == null)
            {
                return;
            }

            for (int i = 0; i < pawns.Count; i++)
            {
                Lord lord = pawns[i]?.GetLord();
                if (lord != null)
                {
                    tracker.lordIds.Add(lord.loadID);
                }
            }
        }

        public bool Contains(Lord lord)
        {
            return lord != null && lordIds.Contains(lord.loadID);
        }

        public override void ExposeData()
        {
            if (Scribe.mode == LoadSaveMode.Saving)
            {
                // 이미 끝난 습격의 로드 번호는 버린다.
                HashSet<int> alive = new HashSet<int>();
                List<Map> maps = Find.Maps;
                for (int m = 0; m < maps.Count; m++)
                {
                    List<Lord> lords = maps[m].lordManager.lords;
                    for (int l = 0; l < lords.Count; l++)
                    {
                        if (lordIds.Contains(lords[l].loadID))
                        {
                            alive.Add(lords[l].loadID);
                        }
                    }
                }
                lordIds = alive;
            }

            Scribe_Collections.Look(ref lordIds, "roseKnightLordIds", LookMode.Value);
            if (lordIds == null)
            {
                lordIds = new HashSet<int>();
            }
        }
    }

    [HarmonyPatch(typeof(Trigger_FractionPawnsLost), nameof(Trigger_FractionPawnsLost.ActivateOn))]
    public static class Trigger_FractionPawnsLost_RoseKnightPatch
    {
        public static void Postfix(Lord __0, ref bool __result)
        {
            if (!__result || __0 == null || __0.numPawnsEverGained > MUGBRoseKnightLordTracker.NoFleeMaxPawns)
            {
                return;
            }

            if (MUGBRoseKnightLordTracker.Instance?.Contains(__0) == true)
            {
                __result = false;
            }
        }
    }
}
