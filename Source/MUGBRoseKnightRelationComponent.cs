using System;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace MUGB
{
    // 한국어 의도: 독립 장미기사단(숨김 세력)과 플레이어의 관계를 하루 한 번 조정한다.
    // - 숨김 세력은 바닐라 우호도(HasGoodwill)가 꺼져 있어 점수를 여기서 직접 들고, 관계 종류만
    //   SetRelationDirect로 바꾼다(숨김 세력이라 바닐라가 허용하는 경로).
    // - 고블린 스타트면 처음부터 적대(-100). 아니면 중립(0)에서 시작한다.
    // - 정착민 중 고블린이 있으면 하루 -30(약 3일 뒤 -75에서 적대 + 편지).
    //   없으면 3일마다 +30씩 0까지 회복하고(메시지 도배 방지), 0에 닿으면 중립으로 돌아간다(바닐라 임계값과 같은 -75/0).
    // - 장미기사단 습격은 이미 적대 세력만 후보로 쓰므로, 중립인 동안엔 오지 않는다.
    public class MUGBRoseKnightRelationComponent : GameComponent
    {
        private const int CheckInterval = GenDate.TicksPerDay;
        private const int CheckOffset = 7123;
        private const int DropPerDay = 30;
        private const int RecoverAmount = 30;
        private const int RecoverEveryDays = 3;
        private const int HostileAt = -75;
        private const int NeutralAt = 0;

        private bool initialized;
        private int goodwill;
        private int calmDays;

        public MUGBRoseKnightRelationComponent(Game game)
        {
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref initialized, "initialized", false);
            Scribe_Values.Look(ref goodwill, "goodwill", 0);
            Scribe_Values.Look(ref calmDays, "calmDays", 0);
        }

        public override void GameComponentTick()
        {
            int ticks = Find.TickManager.TicksGame;
            // 세력 주입 컴포넌트가 먼저 세력을 만들 시간을 주고 첫 초기화한다.
            if (!initialized)
            {
                if (ticks % 250 == 0)
                {
                    TryInitialize();
                }
                return;
            }

            if (ticks % CheckInterval == CheckOffset)
            {
                DailyCheck();
            }
        }

        private static Faction RoseKnights()
        {
            FactionDef def = MUGBDefOf.MUGB_RoseKnights;
            return def == null ? null : Find.FactionManager?.FirstFactionOfDef(def);
        }

        private static bool IsGoblinStart()
        {
            return Find.Scenario?.AllParts?.Any(part => part is ScenPart_MUGB_GoblinStartMarker) == true;
        }

        private void TryInitialize()
        {
            Faction faction = RoseKnights();
            Faction player = Faction.OfPlayerSilentFail;
            if (faction == null || player == null)
            {
                return;
            }

            try
            {
                if (IsGoblinStart())
                {
                    goodwill = -100;
                    SetKind(faction, FactionRelationKind.Hostile, notify: false);
                }
                else
                {
                    // 기존 세이브(예전 영구 적대)는 적대 상태에서 시작해 고블린이 없으면 서서히 풀린다.
                    goodwill = faction.HostileTo(player) ? -100 : 0;
                }
                initialized = true;
            }
            catch (Exception ex)
            {
                initialized = true;
                Log.Warning("[MUGB] Rose knight relation init failed: " + ex.Message);
            }
        }

        private void DailyCheck()
        {
            Faction faction = RoseKnights();
            if (faction == null || Faction.OfPlayerSilentFail == null)
            {
                return;
            }

            int before = goodwill;
            bool goblins = IncidentWorker_MUGBRoseKnightRaid.IsGoblinColony();
            if (goblins)
            {
                calmDays = 0;
                goodwill = Math.Max(-100, goodwill - DropPerDay);
            }
            else if (goodwill < NeutralAt)
            {
                calmDays++;
                if (calmDays >= RecoverEveryDays)
                {
                    calmDays = 0;
                    goodwill = Math.Min(NeutralAt, goodwill + RecoverAmount);
                }
            }
            else
            {
                calmDays = 0;
            }

            if (goodwill == before)
            {
                return;
            }

            if (goblins)
            {
                Messages.Message(
                    "MUGB_RoseKnightGoodwillDrop".Translate(faction.Name, before, goodwill),
                    MessageTypeDefOf.NegativeEvent, historical: false);
            }

            bool hostile = faction.HostileTo(Faction.OfPlayer);
            if (!hostile && goodwill <= HostileAt)
            {
                SetKind(faction, FactionRelationKind.Hostile, notify: true);
            }
            else if (hostile && goodwill >= NeutralAt)
            {
                SetKind(faction, FactionRelationKind.Neutral, notify: true);
            }
        }

        private static void SetKind(Faction faction, FactionRelationKind kind, bool notify)
        {
            Faction player = Faction.OfPlayer;
            if (faction.RelationKindWith(player) == kind)
            {
                return;
            }

            faction.SetRelationDirect(player, kind, canSendHostilityLetter: false);
            if (!notify)
            {
                return;
            }

            if (kind == FactionRelationKind.Hostile)
            {
                Find.LetterStack.ReceiveLetter(
                    "MUGB_RoseKnightHostileLetterLabel".Translate(),
                    "MUGB_RoseKnightHostileLetterText".Translate(faction.Name),
                    LetterDefOf.NegativeEvent);
            }
            else
            {
                Messages.Message(
                    "MUGB_RoseKnightCalmedMessage".Translate(faction.Name),
                    MessageTypeDefOf.PositiveEvent, historical: false);
            }
        }
    }
}
