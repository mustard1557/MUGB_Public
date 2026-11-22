using System;
using RimWorld;
using Verse;

namespace MUGB.Patches
{
    public static class GoblinPregnancyDurationUtility
    {
        public const float DefaultDays = 3.75f;
        public const float MinDays = 1f;
        public const float HumanDays = 18f;
        public const float MaxDays = HumanDays + 3f;
        public const float DefaultExtraSeverityPerTick =
            ((1f / DefaultDays) - (1f / HumanDays)) / GenDate.TicksPerDay;

        public static float CurrentDays => NormalizeDays(MUGBMod.Settings?.goblinPregnancyDays ?? DefaultDays);

        public static float NormalizeDays(float days)
        {
            if (float.IsNaN(days) || float.IsInfinity(days))
            {
                return DefaultDays;
            }
            return (float)Math.Round(Math.Max(MinDays, Math.Min(MaxDays, days)) * 4f,
                MidpointRounding.AwayFromZero) / 4f;
        }

        public static float ExtraSeverityPerTick(float days)
        {
            return ((1f / NormalizeDays(days)) - (1f / HumanDays)) / GenDate.TicksPerDay;
        }
    }
}
