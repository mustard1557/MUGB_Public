using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace MUGB.Patches
{
    public static class MUGBPassingGroupFrequencyUtility
    {
        private static readonly Dictionary<StorytellerCompProperties_FactionInteraction, float> OriginalRates =
            new Dictionary<StorytellerCompProperties_FactionInteraction, float>();

        public static void ApplyStorytellerFrequency()
        {
            int percent = Mathf.Clamp(MUGBMod.Settings?.passingGroupFrequencyPercent ?? 110, 0, 200);
            float configuredFactor = percent / 100f;

            foreach (StorytellerDef storyteller in DefDatabase<StorytellerDef>.AllDefsListForReading)
            {
                if (storyteller?.comps == null)
                {
                    continue;
                }

                float storytellerFactor = storyteller.defName == "MUGB_KimDeokPal" ? 1.15f : 1f;
                for (int i = 0; i < storyteller.comps.Count; i++)
                {
                    if (!(storyteller.comps[i] is StorytellerCompProperties_FactionInteraction props)
                        || props.incident?.defName != "TravelerGroup")
                    {
                        continue;
                    }

                    if (!OriginalRates.TryGetValue(props, out float originalRate))
                    {
                        originalRate = props.baseIncidentsPerYear;
                        OriginalRates.Add(props, originalRate);
                    }

                    props.baseIncidentsPerYear = originalRate * configuredFactor * storytellerFactor;
                }
            }
        }
    }

    public static class MUGBPassingGroupShares
    {
        public const int DefaultBeggarPercent = 30;
        public const int DefaultHostilePercent = 25;
        public const int DefaultCaravanPercent = 10;
        public const int DefaultMarchPercent = 10;

        // 합이 100을 넘으면 뒤쪽(적대 여행객, 적대 상단, 행군 순)부터 깎는다. 남는 몫은 바닐라 여행객이다.
        public static void Get(out float beggarShare, out float hostileShare, out float caravanShare, out float marchShare)
        {
            int beggar = Mathf.Clamp(MUGBMod.Settings?.beggarTravelerSharePercent ?? DefaultBeggarPercent, 0, 100);
            int hostile = Mathf.Clamp(MUGBMod.Settings?.hostileTravelerSharePercent ?? DefaultHostilePercent, 0, 100 - beggar);
            int caravan = Mathf.Clamp(MUGBMod.Settings?.hostileCaravanSharePercent ?? DefaultCaravanPercent, 0, 100 - beggar - hostile);
            int march = Mathf.Clamp(MUGBMod.Settings?.hostileMarchSharePercent ?? DefaultMarchPercent, 0, 100 - beggar - hostile - caravan);
            beggarShare = beggar / 100f;
            hostileShare = hostile / 100f;
            caravanShare = caravan / 100f;
            marchShare = march / 100f;
        }
    }

    public static class MUGBTravelerRelationGenerationContext
    {
        [ThreadStatic]
        private static int depth;

        public static bool Active => depth > 0;

        public static void Enter()
        {
            depth++;
        }

        public static void Exit()
        {
            depth = Math.Max(0, depth - 1);
        }
    }

    [HarmonyPatch(typeof(IncidentWorker_TravelerGroup), "TryExecuteWorker")]
    public static class IncidentWorker_TravelerGroup_RelationPatch
    {
        public static bool Prefix(
            IncidentWorker_TravelerGroup __instance,
            IncidentParms parms,
            ref bool __result)
        {
            MUGBTravelerRelationGenerationContext.Enter();

            // Replace part of the vanilla passing-traveler incidents instead of firing an
            // additional event. The custom beggar/hostile incidents use this same worker base,
            // so the exact def check also prevents recursive replacement.
            //
            // 한국어 의도: 한 번 굴려서 세 갈래로 나눈다. 거지무리 / 적대 세력 여행객 / 바닐라.
            // 바닐라 몫은 비적대 세력(고블린 판에선 대개 고블린)이 지나간다.
            // 고른 갈래가 실패하면(적대 후보 세력 없음 등) 바닐라로 넘어가 이벤트가 사라지지 않게 한다.
            if ((Faction.OfPlayer?.def == MUGBDefOf.MUGB_PlayerGoblinFaction
                    || Find.Storyteller?.def == MUGBDefOf.MUGB_KimDeokPal)
                && __instance?.def?.defName == "TravelerGroup"
                && parms?.target is Map map)
            {
                MUGBPassingGroupShares.Get(out float beggarShare, out float hostileShare, out float caravanShare, out float marchShare);
                float roll = Rand.Value;
                bool replaced;
                if (roll < beggarShare)
                {
                    replaced = IncidentWorker_BeggarTravelerGroup.TryFire(map);
                }
                else if (roll < beggarShare + hostileShare)
                {
                    replaced = IncidentWorker_HostileTravelerGroup.TryFire(map);
                }
                else if (roll < beggarShare + hostileShare + caravanShare)
                {
                    // 6일 전이거나 4일 쿨타임 중이면 실패하고 바닐라 여행객으로 넘어간다.
                    replaced = IncidentWorker_HostileTraderCaravan.TryFire(map);
                }
                else if (roll < beggarShare + hostileShare + caravanShare + marchShare)
                {
                    // 8일 전이거나 3일 쿨타임 중이면 실패하고 바닐라 여행객으로 넘어간다.
                    replaced = IncidentWorker_HostileMarch.TryFire(map);
                }
                else
                {
                    replaced = false;
                }
                if (replaced)
                {
                    __result = true;
                    return false;
                }
            }

            return true;
        }

        public static Exception Finalizer(Exception __exception)
        {
            MUGBTravelerRelationGenerationContext.Exit();
            return __exception;
        }
    }
}
