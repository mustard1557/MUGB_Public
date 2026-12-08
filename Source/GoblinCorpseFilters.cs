using RimWorld;
using Verse;

namespace MUGB
{
    /// <summary>
    /// 한국어 의도: 고블린은 별도 종족이 아니라 Human 종족의 제노타입이라 고블린 시체와
    /// 인간 시체가 같은 Corpse_Human def를 씁니다. ThingFilter는 def 단위로 거르므로
    /// 카테고리로는 둘을 나눌 수 없고, 바닐라 "식민지인 시체 허용"과 같은 특수 필터로
    /// 시체 안의 폰을 보고 나눕니다.
    ///
    /// 고블린 판정은 도축 시 고블린 고기로 바꾸는 규칙(ButcheryResourcePatches)과 같은
    /// GoblinUtility.IsGoblin을 씁니다. 홉고블린도 여기에 포함됩니다.
    ///
    /// 세이브 호환: 특수 필터는 "꺼진 것"만 저장됩니다. 두 필터 모두 기본 허용이라
    /// 기존 세이브의 계획서·저장구역은 그대로 동작하고, 모드를 빼도 꺼둔 항목의
    /// def 참조 경고만 남습니다.
    /// </summary>
    public abstract class SpecialThingFilterWorker_GoblinCorpseBase : SpecialThingFilterWorker
    {
        protected static bool IsHumanlikeCorpse(Thing t, out Pawn innerPawn)
        {
            innerPawn = (t as Corpse)?.InnerPawn;
            return innerPawn?.RaceProps?.Humanlike == true;
        }

        public override bool CanEverMatch(ThingDef def)
        {
            return def != null && def.IsCorpse && def.ingestible?.sourceDef?.race?.Humanlike == true;
        }
    }

    public class SpecialThingFilterWorker_CorpsesGoblin : SpecialThingFilterWorker_GoblinCorpseBase
    {
        public override bool Matches(Thing t)
        {
            return IsHumanlikeCorpse(t, out Pawn innerPawn) && GoblinUtility.IsGoblin(innerPawn);
        }
    }

    public class SpecialThingFilterWorker_CorpsesNonGoblinHumanlike : SpecialThingFilterWorker_GoblinCorpseBase
    {
        public override bool Matches(Thing t)
        {
            return IsHumanlikeCorpse(t, out Pawn innerPawn) && !GoblinUtility.IsGoblin(innerPawn);
        }
    }
}
