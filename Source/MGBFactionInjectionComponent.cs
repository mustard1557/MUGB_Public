using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace MUGB
{
    public class MGBFactionInjectionComponent : GameComponent
    {
        private static readonly FieldInfo ActiveLanguageField =
            AccessTools.Field(typeof(LanguageDatabase), "activeLanguage");

        private static readonly string[] KoreanGoblinNameCores =
        {
            "뼈", "무쇠", "강철", "합금", "도가니", "화로", "조형자", "완전자", "계시", "속죄",
            "잿바람", "그을음", "잉걸불", "재", "검댕", "진흙", "늪", "이끼", "곰팡이", "독안개",
            "슬래그", "피", "울음", "비명", "사슬", "올가미", "덫", "역병", "닭장", "아쎄이",
            "전우애", "인육", "내장", "골수", "갈비뼈", "척추뼈", "눈알", "두개골", "겨드랑이",
            "가랑이", "항문", "사타구니", "뱃살", "콧구멍", "발가락", "겨털", "배꼽", "엉덩이",
            "정강이", "볼살", "목젖", "땀", "침", "콧물", "방귀", "발냄새"
        };

        private static readonly string[] KoreanGoblinNameAdjectives =
        {
            "퀴퀴한", "시큼한", "악취나는", "썩어가는", "곰팡내나는", "구린", "비린", "쩐내나는",
            "검댕묻은", "누런", "얼룩진", "딱지앉은", "곪은", "물집잡힌", "쓸린", "부푼",
            "고름덮인", "침흘리는", "콧물범벅", "질질새는", "끈적한", "축축한", "쭈글쭈글한",
            "물컹한", "축늘어진", "짓이긴", "사마귀난", "기백있는", "열성적인", "오줌내나는",
            "밤꽃냄새나는"
        };

        private static readonly string[] ForcedGoblinPreceptDefNames =
        {
            "Execution_DontCare",
            "Blinding_Horrible",
            "Corpses_DontCare",
            "MUGB_InsectMeatEating_DontCare",
            "MUGB_FungusEating_DontCare",
            "Lovin_FreeApproved",
            "SpouseCount_Male_Unlimited",
            "SpouseCount_Female_Unlimited",
            "MUGB_OrganEating_Preferred",
            "MUGB_OrganEating_Important",
            "MUGB_SlaveMarriage_Acceptable",
            "MUGB_SlaveMarriage_Preferred",
            "MUGB_SlaveMarriage_Important",
            "Slavery_Acceptable",
            "Slavery_Honorable",
            "Cannibalism_Preferred",
            "Cannibalism_RequiredStrong",
            "OrganUse_Acceptable"
        };

        private static readonly string[] KoreanPrimitiveSuffixes =
        {
            "무리", "떼", "소굴", "굴", "족", "일족", "소부락", "둥지", "사랑단"
        };

        private static readonly string[] KoreanMedievalSuffixes =
        {
            "결사", "동맹", "연합체", "회", "단", "조합", "계", "학회", "전우회", "사랑단"
        };

        private static readonly string[] KoreanSavageSuffixes =
        {
            "도당", "패거리", "무리떼", "광란단", "파벌", "잔당", "사랑단"
        };

        private static readonly string[] KoreanCultistSuffixes =
        {
            "교단", "성회", "의식단", "신앙회", "순례단", "계시단", "사랑단"
        };

        private bool relationsInitialized;
        private bool nonGoblinRelationsInitialized;
        private bool playerStartedAsGoblins;
        private bool newGameGoblinRelationsEnabled;
        private bool newGamePlayerStartedAsGoblins;
        private static bool newGameGoblinRelationsActive;
        private static bool newGamePlayerStartedAsGoblinsActive;
        private int nextBeggarTravelerTick;
        private int nextKimDeokPalCaravanTick;
        private int nextTemporaryBeggarCleanupTick;

        // 한국어 의도: 플레이어 관계 초기값(고블린 시작이면 문명 고블린 -35, 나머지 적대)을
        // "세력마다 딱 한 번" 넣었는지 기록한다. 예전에는 로드할 때마다 다시 넣어서
        // 선물·외교로 올린 호감도가 세이브를 불러오면 초기값으로 되돌아갔다.
        private List<int> playerRelationInitializedFactionIds;

        // 한국어 의도: 정착지 0개로 주입된 고블린 세력에 정착지를 채워 넣는 검사를 세력마다
        // 한 번만 한다. 한 번 검사한 세력은 나중에 플레이어가 정착지를 다 밀어도 되살리지 않는다.
        private List<int> settlementCheckedFactionIds;

        public MGBFactionInjectionComponent(Game game)
        {
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref relationsInitialized, "MUGB_relationsInitialized", false);
            Scribe_Values.Look(ref nonGoblinRelationsInitialized, "MUGB_nonGoblinRelationsInitialized", false);
            Scribe_Values.Look(ref playerStartedAsGoblins, "MUGB_playerStartedAsGoblins", false);
            Scribe_Values.Look(ref newGameGoblinRelationsEnabled, "MUGB_newGameGoblinRelationsEnabled", false);
            Scribe_Values.Look(ref newGamePlayerStartedAsGoblins, "MUGB_newGamePlayerStartedAsGoblins", false);
            Scribe_Values.Look(ref nextBeggarTravelerTick, "MUGB_nextBeggarTravelerTick", 0);
            Scribe_Values.Look(ref nextKimDeokPalCaravanTick, "MUGB_nextKimDeokPalCaravanTick", 0);
            Scribe_Values.Look(ref nextTemporaryBeggarCleanupTick, "MUGB_nextTemporaryBeggarCleanupTick", 0);
            // 예전 세이브에는 이 두 목록이 없어 null로 읽힌다. null 자체가 "구버전 세이브" 표시라
            // 여기서 빈 목록으로 바꾸지 않고 LoadedGame에서 판단한다.
            Scribe_Collections.Look(ref playerRelationInitializedFactionIds, "MUGB_playerRelationInitializedFactionIds", LookMode.Value);
            Scribe_Collections.Look(ref settlementCheckedFactionIds, "MUGB_settlementCheckedFactionIds", LookMode.Value);
        }

        public override void LoadedGame()
        {
            base.LoadedGame();
            GoblinChildThoughtUtility.CleanupLegacyChildKillPenalties();
            newGameGoblinRelationsActive = newGameGoblinRelationsEnabled;
            newGamePlayerStartedAsGoblinsActive = newGamePlayerStartedAsGoblins;
            if (!relationsInitialized)
            {
                playerStartedAsGoblins = DetectGoblinStartFromPlayerPawns();
            }

            if (playerRelationInitializedFactionIds == null)
            {
                playerRelationInitializedFactionIds = new List<int>();
                if (relationsInitialized)
                {
                    // 구버전 세이브: 고블린 세력은 그동안 로드마다 관계를 받아 왔으니 이미 처리된 것으로 본다.
                    // 비고블린 세력은 예전 플래그가 켜져 있을 때만 처리된 것이다.
                    MarkLegacyPlayerRelationsInitialized(nonGoblinRelationsInitialized);
                }
            }

            settlementCheckedFactionIds = settlementCheckedFactionIds ?? new List<int>();

            EnsureGoblinFaction();
            ApplyPendingPlayerRelations(playerStartedAsGoblins);
            EnsureInjectedGoblinFactionsHaveSettlements();
            Patches.GoblinRitualEligibilityUtility.RemoveInvalidRitualsFromAllIdeos();
            relationsInitialized = true;
            nonGoblinRelationsInitialized = true;
        }

        public override void StartedNewGame()
        {
            base.StartedNewGame();
            newGameGoblinRelationsEnabled = true;
            newGameGoblinRelationsActive = true;
            playerStartedAsGoblins = DetectGoblinStartScenario();
            newGamePlayerStartedAsGoblins = playerStartedAsGoblins;
            newGamePlayerStartedAsGoblinsActive = playerStartedAsGoblins;
            playerRelationInitializedFactionIds = new List<int>();
            settlementCheckedFactionIds = new List<int>();
            EnsureGoblinFaction();
            ApplyPendingPlayerRelations(playerStartedAsGoblins);
            EnsureInjectedGoblinFactionsHaveSettlements();
            ApplyNewGameGoblinFactionRelations();
            Patches.GoblinRitualEligibilityUtility.RemoveInvalidRitualsFromAllIdeos();
            relationsInitialized = true;
            nonGoblinRelationsInitialized = true;
        }

        private void MarkLegacyPlayerRelationsInitialized(bool nonGoblinAlreadyInitialized)
        {
            foreach (Faction faction in Find.FactionManager?.AllFactionsListForReading ?? new List<Faction>())
            {
                if (faction != null && (IsGoblinFaction(faction) || nonGoblinAlreadyInitialized))
                {
                    playerRelationInitializedFactionIds.Add(faction.loadID);
                }
            }
        }

        // 한국어 의도: 아직 초기 관계를 받지 않은 세력에만 한 번 적용한다.
        // 게임 시작 때는 전부, 이후에는 다른 모드(Faction Discovery 등)가 새로 추가한 세력만 해당된다.
        private void ApplyPendingPlayerRelations(bool goblinStart)
        {
            if (Find.FactionManager == null || playerRelationInitializedFactionIds == null)
            {
                return;
            }

            bool lateAddition = relationsInitialized;
            foreach (Faction faction in Find.FactionManager.AllFactionsListForReading.ToList())
            {
                if (faction == null || faction.IsPlayer || faction.def == null || faction.def.isPlayer
                    || playerRelationInitializedFactionIds.Contains(faction.loadID))
                {
                    continue;
                }

                // 퀘스트·거지 무리 같은 임시 세력은 관계를 건드리면 퀘스트가 깨진다. 기록도 남기지 않는다.
                if (faction.temporary)
                {
                    continue;
                }

                // 게임 도중 다른 모드가 만든 숨은 비고블린 세력은 내부용일 수 있어 그대로 둔다.
                if (lateAddition && faction.Hidden && !IsGoblinFaction(faction))
                {
                    playerRelationInitializedFactionIds.Add(faction.loadID);
                    continue;
                }

                try
                {
                    ApplyPlayerRelation(faction, goblinStart);
                }
                catch (Exception ex)
                {
                    Log.Warning("[MUGB] Failed to apply initial player relation for " + faction + ".\n" + ex);
                }

                playerRelationInitializedFactionIds.Add(faction.loadID);
            }
        }

        public override void GameComponentTick()
        {
            base.GameComponentTick();
            if (Find.TickManager == null)
            {
                return;
            }

            int currentTick = Find.TickManager.TicksGame;
            // 임시 거지 세력은 퀘스트 소유가 아니므로, 통과 후에만 하루 단위로 정리한다.
            if (currentTick >= nextTemporaryBeggarCleanupTick)
            {
                nextTemporaryBeggarCleanupTick = currentTick + GenDate.TicksPerDay;
                MUGBBeggarFactionUtility.CleanupUnusedTemporaryFactions();
                // 게임 도중 다른 모드가 추가한 세력도 다음 로드까지 기다리지 않고 초기 관계를 받는다.
                ApplyPendingPlayerRelations(playerStartedAsGoblins);
            }

            // 거지 통행은 스토리텔러를 가리지 않는다. 초반 인육 공급원이 사실상 이것뿐이라
            // 김덕팔 전용으로 두면 다른 스토리텔러에서는 갈망을 채울 방법이 없다.
            TickBeggarTravelers(currentTick);

            if (!GoblinRaidPerformanceUtility.IsKimDeokPalStorytellerActive)
            {
                // 상단 일정은 김덕팔 고유 연출이므로 다른 스토리텔러에는 남기지 않는다.
                nextKimDeokPalCaravanTick = 0;
                return;
            }

            TickKimDeokPalAmbientEvents(currentTick);
        }

        // 한국어 의도: 로드마다 도는 부분이다. 아이콘·이름·이념·리더 같은 "고장 복구"만 하고,
        // 플레이어 관계는 건드리지 않는다(관계는 ApplyPendingPlayerRelations가 세력당 한 번만).
        private static void EnsureGoblinFaction()
        {
            if (Find.World == null || Find.FactionManager == null)
            {
                return;
            }

            RepairExistingGoblinFactions();
            EnsureHiddenRaidFactions();

            foreach (FactionDef factionDef in GoblinFactionDefs())
            {
                if (factionDef == null || factionDef.hidden)
                {
                    continue;
                }

                if (Find.FactionManager.FirstFactionOfDef(factionDef) != null)
                {
                    continue;
                }

                Faction goblinFaction = MakeGoblinFaction(factionDef);
                foreach (Faction other in Find.FactionManager.AllFactionsListForReading.ToList())
                {
                    goblinFaction.TryMakeInitialRelationsWith(other);
                }

                Find.FactionManager.Add(goblinFaction);
                EnsureGoblinFactionIconUsesNeutralTint(goblinFaction);
                TryApplyLocalizedGoblinFactionName(goblinFaction, replaceExistingEnglish: true);
                EnsureGoblinIdeology(goblinFaction);
                EnsureLeader(goblinFaction);

                // 정착지는 EnsureInjectedGoblinFactionsHaveSettlements가 바로 이어서 채운다.
                Log.Message("[MUGB] Added goblin faction " + factionDef.defName + " to this world.");
            }
        }

        // 한국어 의도: 숨겨진 습격 전용 세력(고블린 사냥꾼단·독립 장미기사단)을 월드에 하나씩 만든다.
        // 둘 다 requiredCountAtGameStart 0이라 월드 생성이 만들지 않고, 위 고블린 세력 주입도 숨김 세력은
        // 건너뛴다. 그래서 예전에는 사냥꾼단이 월드에 아예 없어 "복수의 처녀들"과 사냥꾼단 습격이 나오지 않았다.
        // 새 게임·기존 세이브 모두 로드 때 없으면 만든다. 관계는 NewGeneratedFaction이 모든 세력과 맺는다.
        private static void EnsureHiddenRaidFactions()
        {
            FactionManager manager = Find.FactionManager;
            if (Find.World == null || manager == null)
            {
                return;
            }

            FactionDef[] defs = { MUGBDefOf.MUGB_GoblinHunters, MUGBDefOf.MUGB_RoseKnights };
            for (int i = 0; i < defs.Length; i++)
            {
                FactionDef def = defs[i];
                if (def == null || manager.FirstFactionOfDef(def) != null)
                {
                    continue;
                }

                try
                {
                    Faction faction = FactionGenerator.NewGeneratedFaction(
                        new FactionGeneratorParms(def, default(IdeoGenerationParms), hidden: true));
                    manager.Add(faction);
                    Log.Message("[MUGB] Added hidden raid faction " + def.defName + " to this world.");
                }
                catch (Exception ex)
                {
                    Log.Warning("[MUGB] Failed to add hidden raid faction " + def.defName + ": " + ex.Message);
                }
            }
        }

        private static void RepairExistingGoblinFactions()
        {
            foreach (Faction faction in Find.FactionManager.AllFactionsListForReading.ToList())
            {
                if (!IsGoblinFaction(faction))
                {
                    continue;
                }

                EnsureGoblinFactionIconUsesNeutralTint(faction);
                TryApplyLocalizedGoblinFactionName(faction, replaceExistingEnglish: true);
                EnsureGoblinIdeology(faction);
                EnsureLeader(faction);
            }
        }

        // 한국어 의도: 기존 세이브에 MUGB를 넣으면 고블린 세력이 정착지 0개로 주입됐었다.
        // 그 상태로는 Faction Discovery 같은 모드도 "이미 있는 세력"으로 보고 넘어가서 영영 정착지가 안 생긴다.
        // 그래서 정착지가 하나도 없고 패배하지도 않은 고블린 세력에 한 번 정착지를 채운다.
        //
        // 1.6/1.7 공용으로 두려고 레이어 지정 없는 오래된 API만 쓴다
        // (WorldObjectDefOf.Settlement, TileFinder.RandomSettlementTileFor(faction) = 지표면).
        private void EnsureInjectedGoblinFactionsHaveSettlements()
        {
            if (Find.World == null || Find.FactionManager == null || Find.WorldObjects == null || settlementCheckedFactionIds == null)
            {
                return;
            }

            foreach (Faction faction in Find.FactionManager.AllFactionsListForReading.ToList())
            {
                if (!IsGoblinFaction(faction) || settlementCheckedFactionIds.Contains(faction.loadID))
                {
                    continue;
                }

                settlementCheckedFactionIds.Add(faction.loadID);
                if (faction.Hidden || faction.temporary || faction.defeated || faction.def.settlementGenerationWeight <= 0f)
                {
                    continue;
                }

                if (Find.WorldObjects.Settlements.Any(s => s.Faction == faction))
                {
                    continue;
                }

                try
                {
                    int target = TargetSettlementCountForInjectedFaction(faction);
                    int spawned = 0;
                    for (int i = 0; i < target; i++)
                    {
                        if (!TrySpawnSettlementFor(faction))
                        {
                            break;
                        }

                        spawned++;
                    }

                    Log.Message("[MUGB] Created " + spawned + " settlement(s) for goblin faction " + faction.Name + " (" + faction.def.defName + ").");
                }
                catch (Exception ex)
                {
                    Log.Warning("[MUGB] Failed to create settlements for goblin faction " + faction + ".\n" + ex);
                }
            }
        }

        // 다른 세력들의 평균 정착지 수에 맞춘다. 월드 크기·인구 설정을 따로 계산하지 않아도
        // 이미 그 설정으로 만들어진 월드의 밀도를 그대로 따라가게 된다.
        private static int TargetSettlementCountForInjectedFaction(Faction faction)
        {
            List<int> counts = Find.WorldObjects.Settlements
                .Where(s => s.Faction != null && s.Faction != faction && !s.Faction.IsPlayer && !s.Faction.Hidden && !s.Faction.temporary)
                .GroupBy(s => s.Faction)
                .Select(g => g.Count())
                .ToList();

            if (counts.Count == 0)
            {
                return 3;
            }

            return Mathf.Clamp(Mathf.RoundToInt((float)counts.Average()), 2, 12);
        }

        private static bool TrySpawnSettlementFor(Faction faction)
        {
            var tile = TileFinder.RandomSettlementTileFor(faction);
            // 바닐라는 타일을 못 찾으면 오류 로그 후 0번 타일을 돌려준다. 그 타일에 세우지 않도록 다시 검사한다.
            if (!TileFinder.IsValidTileForNewSettlement(tile))
            {
                return false;
            }

            Settlement settlement = (Settlement)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Settlement);
            settlement.SetFaction(faction);
            settlement.Tile = tile;
            settlement.Name = SettlementNameGenerator.GenerateSettlementName(settlement);
            Find.WorldObjects.Add(settlement);
            return true;
        }

        internal static bool IsGoblinFaction(Faction faction)
        {
            if (faction == null)
            {
                return false;
            }

            return GoblinFactionDefs().Contains(faction.def);
        }

        internal static bool NewGameGoblinRelationsActive => newGameGoblinRelationsActive;

        private static bool IsNpcGoblinFaction(Faction faction)
        {
            FactionDef def = faction?.def;
            return def == MUGBDefOf.MUGB_GoblinTribe
                || def == MUGBDefOf.MUGB_GoblinCivilTribe
                || def == MUGBDefOf.MUGB_GoblinCivilMedieval
                || def == MUGBDefOf.MUGB_GoblinSavageMedieval
                || def == MUGBDefOf.MUGB_GoblinCultists;
        }

        private static bool IsHostileNpcGoblinFaction(Faction faction)
        {
            FactionDef def = faction?.def;
            return def == MUGBDefOf.MUGB_GoblinTribe
                || def == MUGBDefOf.MUGB_GoblinSavageMedieval
                || def == MUGBDefOf.MUGB_GoblinCultists;
        }

        private static void ApplyNewGameGoblinFactionRelations()
        {
            if (!newGameGoblinRelationsActive || Find.FactionManager == null)
            {
                return;
            }

            List<Faction> factions = Find.FactionManager.AllFactionsListForReading.ToList();
            foreach (Faction goblin in factions.Where(IsNpcGoblinFaction).ToList())
            {
                ApplyNewGameGoblinFactionRelations(goblin, factions);
            }
        }

        internal static void ApplyNewGameGoblinFactionRelations(Faction goblin)
        {
            if (!newGameGoblinRelationsActive || !IsNpcGoblinFaction(goblin) || Find.FactionManager == null)
            {
                return;
            }

            ApplyNewGameGoblinFactionRelations(
                goblin,
                Find.FactionManager.AllFactionsListForReading.ToList());
        }

        private static void ApplyNewGameGoblinFactionRelations(Faction goblin, List<Faction> factions)
        {
            ApplyNewGameGoblinPlayerRelation(goblin);

            foreach (Faction other in factions)
            {
                if (other == null || other == goblin || other == Faction.OfPlayer)
                {
                    continue;
                }

                if (!TryGetNewGameGoblinRelation(goblin, other, out FactionRelationKind kind, out int goodwill))
                {
                    continue;
                }

                MUGBFactionRelationSafety.SetPair(goblin, other, kind, goodwill);
            }
        }

        private static void ApplyNewGameGoblinPlayerRelation(Faction goblin)
        {
            if (goblin == null || goblin == Faction.OfPlayer)
            {
                return;
            }

            if (newGamePlayerStartedAsGoblinsActive && IsCivilGoblinFaction(goblin.def))
            {
                EnsureLowNeutralToPlayer(goblin, -35);
                return;
            }

            EnsureHostileToPlayer(goblin);
        }

        private static bool TryGetNewGameGoblinRelation(
            Faction goblin,
            Faction other,
            out FactionRelationKind kind,
            out int goodwill)
        {
            kind = FactionRelationKind.Neutral;
            goodwill = -35;
            if (!IsNpcGoblinFaction(goblin)
                || other == null
                || other == Faction.OfPlayer)
            {
                return false;
            }

            if (IsHostileNpcGoblinFaction(goblin)
                || IsHostileNpcGoblinFaction(other))
            {
                kind = FactionRelationKind.Hostile;
                goodwill = -100;
                return true;
            }

            if (IsNpcGoblinFaction(other)
                && IsCivilGoblinFaction(goblin.def)
                && IsCivilGoblinFaction(other.def))
            {
                return true;
            }

            kind = FactionRelationKind.Hostile;
            goodwill = -100;
            return true;
        }

        private static IEnumerable<FactionDef> GoblinFactionDefs()
        {
            if (MUGBDefOf.MUGB_GoblinTribe != null)
            {
                yield return MUGBDefOf.MUGB_GoblinTribe;
            }

            if (MUGBDefOf.MUGB_GoblinCivilTribe != null)
            {
                yield return MUGBDefOf.MUGB_GoblinCivilTribe;
            }

            if (MUGBDefOf.MUGB_GoblinCivilMedieval != null)
            {
                yield return MUGBDefOf.MUGB_GoblinCivilMedieval;
            }

            if (MUGBDefOf.MUGB_GoblinSavageMedieval != null)
            {
                yield return MUGBDefOf.MUGB_GoblinSavageMedieval;
            }

            if (MUGBDefOf.MUGB_GoblinCultists != null)
            {
                yield return MUGBDefOf.MUGB_GoblinCultists;
            }

            if (MUGBDefOf.MUGB_GoblinHunters != null)
            {
                yield return MUGBDefOf.MUGB_GoblinHunters;
            }
        }

        private static Faction MakeGoblinFaction(FactionDef factionDef)
        {
            Faction faction = new Faction
            {
                def = factionDef,
                loadID = Find.UniqueIDsManager.GetNextFactionID(),
                colorFromSpectrum = -999f,
                hidden = false,
                defeated = false,
                temporary = false
            };

            EnsureGoblinFactionIconUsesNeutralTint(faction);
            faction.Name = GenerateFactionName(factionDef);

            if (factionDef.humanlikeFaction)
            {
                faction.ideos = new FactionIdeosTracker(faction);
                faction.ideos.ChooseOrGenerateIdeo(
                    FactionIdeosTracker.IdeoGenerationParmsForFaction_BackCompatibility(
                        factionDef,
                        !ModsConfig.IdeologyActive));
            }

            return faction;
        }

        // 한국어 의도: 어느 세력에도 속하지 않은 거지 무리가 3~5명씩 맵을 통과한다.
        // 초반에는 구제용 공급원이고, 기지가 자리를 잡은 뒤에는 변방계 풍경의 일부다.
        //
        // 30일 이후를 7일에서 평탄화한 이유: 예전 곡선은 60일 14일, 120일 20일로 계속 벌어졌는데,
        // 그건 거지무리가 편지를 띄우고 기지 앞까지 찾아오던 시절의 값이었다. 지금은 토스트 알림에
        // 맵 가장자리 통과라 무시 비용이 거의 없으므로, 후반에 사실상 사라지게 둘 이유가 없다.
        private static readonly SimpleCurve BeggarIntervalDaysByDaysPassed = new SimpleCurve
        {
            new CurvePoint(0f, 4f),
            new CurvePoint(15f, 4f),
            new CurvePoint(30f, 7f)
        };

        // 초반 9일은 3일마다 정확히 온다. 고블린 정착지가 자리를 잡기 전까지는
        // 거지무리가 인육과 번식용 암컷의 유일한 안정 공급원이라, 이 구간만은
        // 흔들리지 않고 예측 가능해야 한다.
        private const int BeggarFixedPhaseDays = 9;
        private const float BeggarFirstArrivalDays = 2f;
        private const float BeggarFixedPhaseIntervalDays = 3f;

        // 김덕팔은 청중이 지루해지는 꼴을 못 본다. 통행 사건을 조금 더 자주 끼워 넣는다.
        // 주의: 이 값은 빈도가 아니라 "간격"에 곱해진다. 1보다 작을수록 더 자주 온다.
        // 예전 0.85(빈도 약 1.18배)는 초반 공급까지 눈에 띄게 흔들어서 0.93(약 1.08배)으로 낮췄다.
        private const float BeggarKimDeokPalIntervalFactor = 0.93f;

        private static int NextBeggarDelayTicks()
        {
            // 고정 구간에는 스토리텔러 보정을 걸지 않는다. "초반 9일은 정확히 3일마다"가
            // 이 구간의 존재 이유라서, 여기까지 흔들면 고정으로 둔 의미가 없어진다.
            if (GenDate.DaysPassed < BeggarFixedPhaseDays)
            {
                return BeggarDelayTicksAfterSettings(BeggarFixedPhaseIntervalDays);
            }

            // 9일 이후에는 폭을 넓게 흔들어 "꼬박꼬박 온다"는 인상을 없앤다.
            // 0.6~1.8(평균 1.2)인 이유: 하한을 너무 낮게 잡으면 이틀도 안 되어 다시 오는 판이 나온다.
            // 슬라이더 기본값과 김덕팔 보정까지 통과하면 9~15일 구간이 최소 2일, 평균 4일대가 된다.
            float days = BeggarIntervalDaysByDaysPassed.Evaluate(GenDate.DaysPassed) * Rand.Range(0.6f, 1.8f);
            if (GoblinRaidPerformanceUtility.IsKimDeokPalStorytellerActive)
            {
                days *= BeggarKimDeokPalIntervalFactor;
            }
            return BeggarDelayTicksAfterSettings(days);
        }

        private static int BeggarDelayTicksAfterSettings(float days)
        {
            int frequencyPercent = Mathf.Clamp(MUGBMod.Settings?.passingGroupFrequencyPercent ?? 110, 0, 200);
            days /= Mathf.Max(0.1f, frequencyPercent / 100f);
            return Mathf.RoundToInt(days * GenDate.TicksPerDay);
        }

        private void TickBeggarTravelers(int currentTick)
        {
            if ((MUGBMod.Settings?.passingGroupFrequencyPercent ?? 110) <= 0)
            {
                nextBeggarTravelerTick = 0;
                return;
            }

            if (nextBeggarTravelerTick <= 0)
            {
                float initialDays = GenDate.DaysPassed < BeggarFixedPhaseDays
                    ? BeggarFirstArrivalDays
                    : BeggarIntervalDaysByDaysPassed.Evaluate(GenDate.DaysPassed);
                nextBeggarTravelerTick = currentTick + BeggarDelayTicksAfterSettings(initialDays);
                return;
            }

            if (currentTick < nextBeggarTravelerTick)
            {
                return;
            }

            nextBeggarTravelerTick = currentTick + NextBeggarDelayTicks();
            Map map = Find.Maps?.Where(candidate => candidate.IsPlayerHome).RandomElementWithFallback();
            if (map == null || !IncidentWorker_BeggarTravelerGroup.TryFire(map))
            {
                nextBeggarTravelerTick = currentTick + GenDate.TicksPerDay;
            }
        }

        private void TickKimDeokPalAmbientEvents(int currentTick)
        {
            if (nextKimDeokPalCaravanTick <= 0)
            {
                nextKimDeokPalCaravanTick = currentTick + Rand.RangeInclusive(5, 7) * GenDate.TicksPerDay;
            }

            if (currentTick >= nextKimDeokPalCaravanTick)
            {
                // 한국어 의도: 김덕팔은 분기(15일)마다 적어도 두 번 정도 상단을 보게 하는 이야기꾼이다.
                nextKimDeokPalCaravanTick = currentTick + Rand.RangeInclusive(5, 7) * GenDate.TicksPerDay;
                if (!TryFireKimDeokPalTraderCaravan())
                {
                    nextKimDeokPalCaravanTick = currentTick + GenDate.TicksPerDay;
                }
            }
        }

        private static bool TryFireKimDeokPalTraderCaravan()
        {
            Map map = Find.Maps?.Where(candidate => candidate.IsPlayerHome).RandomElementWithFallback();
            IncidentDef incident = DefDatabase<IncidentDef>.GetNamedSilentFail("TraderCaravanArrival");
            if (map == null || incident?.Worker == null)
            {
                return false;
            }

            IncidentParms parms = StorytellerUtility.DefaultParmsNow(incident.category, map);
            parms.target = map;
            return incident.Worker.CanFireNow(parms) && incident.Worker.TryExecute(parms);
        }

        private static string GenerateFactionName(FactionDef factionDef)
        {
            if (!factionDef.fixedName.NullOrEmpty())
            {
                return factionDef.fixedName;
            }

            if (TryGenerateKoreanGoblinFactionName(factionDef, out string koreanName))
            {
                return koreanName;
            }

            try
            {
                if (factionDef.factionNameMaker != null)
                {
                    for (int i = 0; i < 10; i++)
                    {
                        string generatedName = NameGenerator.GenerateName(
                            factionDef.factionNameMaker,
                            Find.FactionManager.AllFactionsVisible.Select(faction => faction.Name));

                        if (!generatedName.NullOrEmpty() && generatedName.Length <= 20)
                        {
                            return generatedName;
                        }
                    }

                    string fallbackGeneratedName = NameGenerator.GenerateName(
                        factionDef.factionNameMaker,
                        Find.FactionManager.AllFactionsVisible.Select(faction => faction.Name));

                    if (!fallbackGeneratedName.NullOrEmpty())
                    {
                        return fallbackGeneratedName;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warning("[MUGB] Failed to generate goblin faction name. Falling back to faction label.\n" + ex);
            }

            return factionDef.LabelCap;
        }

        internal static void TryApplyLocalizedGoblinFactionName(Faction faction, bool replaceExistingEnglish = false)
        {
            if (!IsGoblinFaction(faction) || !TryGenerateKoreanGoblinFactionName(faction.def, out string koreanName))
            {
                return;
            }

            if (faction.Name.NullOrEmpty()
                || replaceExistingEnglish && ContainsLatinLetters(faction.Name))
            {
                faction.Name = koreanName;
            }
        }

        internal static bool TryGenerateKoreanGoblinFactionName(FactionDef factionDef, out string name)
        {
            name = null;
            if (!IsKoreanActive() || factionDef == null || !TryGetKoreanGoblinNameSettings(factionDef, out string[] suffixes, out float adjectiveChance))
            {
                return false;
            }

            // RulePackDef는 영어 원본을 보존하고, 한국어 환경에서는 전용 한국어 이름 은행으로 직접 조합한다.
            // 구조는 [형용사(확률)] + [코어단어] + [접미사]다.
            for (int i = 0; i < 10; i++)
            {
                string core = KoreanGoblinNameCores.RandomElement();
                string suffix = suffixes.RandomElement();
                string generated = Rand.Chance(adjectiveChance)
                    ? KoreanGoblinNameAdjectives.RandomElement() + " " + core + suffix
                    : core + suffix;

                if (Find.FactionManager == null || !Find.FactionManager.AllFactionsVisible.Any(faction => faction.Name == generated))
                {
                    name = generated;
                    return true;
                }
            }

            name = KoreanGoblinNameCores.RandomElement() + suffixes.RandomElement();
            return true;
        }

        private static bool TryGetKoreanGoblinNameSettings(FactionDef factionDef, out string[] suffixes, out float adjectiveChance)
        {
            switch (factionDef.defName)
            {
                case "MUGB_GoblinCivilTribe":
                    suffixes = KoreanPrimitiveSuffixes;
                    adjectiveChance = 0.70f;
                    return true;
                case "MUGB_GoblinTribe":
                    suffixes = KoreanSavageSuffixes;
                    adjectiveChance = 0.70f;
                    return true;
                case "MUGB_GoblinCivilMedieval":
                    suffixes = KoreanMedievalSuffixes;
                    adjectiveChance = 0.50f;
                    return true;
                case "MUGB_GoblinSavageMedieval":
                    suffixes = KoreanSavageSuffixes;
                    adjectiveChance = 0.50f;
                    return true;
                case "MUGB_GoblinCultists":
                    suffixes = KoreanCultistSuffixes;
                    adjectiveChance = 0.30f;
                    return true;
                default:
                    suffixes = null;
                    adjectiveChance = 0f;
                    return false;
            }
        }

        internal static bool IsKoreanActive()
        {
            try
            {
                LoadedLanguage language = ActiveLanguageField?.GetValue(null) as LoadedLanguage;
                if (language == null)
                {
                    return false;
                }

                if (string.Equals(language.LegacyFolderName, "Korean", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (!language.FriendlyNameNative.NullOrEmpty() && language.FriendlyNameNative.Contains("한국어"))
                {
                    return true;
                }

                if (!language.FriendlyNameEnglish.NullOrEmpty() && language.FriendlyNameEnglish.IndexOf("Korean", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            catch
            {
            }

            return false;
        }

        internal static void EnsureGoblinFactionIconUsesNeutralTint(Faction faction)
        {
            if (faction?.def == null || !IsGoblinFaction(faction))
            {
                return;
            }

            // 월드맵 아이콘 PNG 자체에 색이 있으므로 빨강/초록 같은 세력 색 틴트를 추가하지 않는다.
            // FactionDef의 colorSpectrum은 흰색만 두고, 기존 세이브에 남은 이전 틴트도 흰색 중립값으로 되돌린다.
            faction.colorFromSpectrum = 0.5f;
        }

        private static bool ContainsLatinLetters(string text)
        {
            if (text.NullOrEmpty())
            {
                return false;
            }

            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c >= 'A' && c <= 'Z' || c >= 'a' && c <= 'z')
                {
                    return true;
                }
            }

            return false;
        }

        private static void ApplyPlayerRelation(Faction faction, bool goblinStart)
        {
            Faction player = Faction.OfPlayer;
            if (faction == null || faction.def == null || faction == player)
            {
                return;
            }

            if (IsCivilGoblinFaction(faction.def) && goblinStart)
            {
                EnsureLowNeutralToPlayer(faction, -35);
                return;
            }

            if (goblinStart
                && faction.def.humanlikeFaction
                && !IsGoblinFaction(faction)
                && faction.def != MUGBDefOf.MUGB_NeutralBeggarBand)
            {
                EnsureHostileToPlayer(faction);
                return;
            }

            if (IsGoblinFaction(faction) || faction.def == MUGBDefOf.MUGB_GoblinHunters)
            {
                EnsureHostileToPlayer(faction);
            }
        }

        private static bool IsCivilGoblinFaction(FactionDef factionDef)
        {
            return factionDef == MUGBDefOf.MUGB_GoblinCivilTribe
                || factionDef == MUGBDefOf.MUGB_GoblinCivilMedieval;
        }

        private static bool IsSavageGoblinFaction(FactionDef factionDef)
        {
            return factionDef == MUGBDefOf.MUGB_GoblinTribe
                || factionDef == MUGBDefOf.MUGB_GoblinSavageMedieval;
        }

        private static bool IsCultistGoblinFaction(FactionDef factionDef)
        {
            return factionDef == MUGBDefOf.MUGB_GoblinCultists;
        }

        private static void EnsureGoblinIdeology(Faction faction)
        {
            // Classic mode deliberately shares the player's Astropolitan ideoligion with every faction.
            // Treating that shared object as a goblin-faction ideology contaminates every pawn's beliefs.
            if (!ModsConfig.IdeologyActive
                || Find.IdeoManager?.classicMode == true
                || faction?.def == null
                || faction.def == MUGBDefOf.MUGB_GoblinHunters)
            {
                return;
            }

            if (!IsGoblinFaction(faction))
            {
                return;
            }

            Ideo ideo = faction.ideos?.PrimaryIdeo;
            if (ideo == null)
            {
                return;
            }

            int profile = ResolveGoblinIdeologyProfile(faction, ideo);
            if (profile < 0)
            {
                return;
            }

            EnsureCommonGoblinPrecepts(ideo, faction.def);

            if (profile == ProfileCultist)
            {
                SetIssuePrecept(ideo, faction.def, "MUGB_OrganEating_Important");
                SetIssuePrecept(ideo, faction.def, "MUGB_SlaveMarriage_Important");
                SetIssuePrecept(ideo, faction.def, "Slavery_Honorable");
                SetIssuePrecept(ideo, faction.def, "Cannibalism_RequiredStrong");
                SetIssuePrecept(ideo, faction.def, "OrganUse_Acceptable");
                return;
            }

            if (profile == ProfileSavage)
            {
                SetIssuePrecept(ideo, faction.def, "MUGB_OrganEating_Important");
                SetIssuePrecept(ideo, faction.def, "MUGB_SlaveMarriage_Preferred");
                SetIssuePrecept(ideo, faction.def, "Slavery_Honorable");
                SetIssuePrecept(ideo, faction.def, "Cannibalism_Preferred");
                SetIssuePrecept(ideo, faction.def, "OrganUse_Acceptable");
                return;
            }

            SetIssuePrecept(ideo, faction.def, "MUGB_OrganEating_Preferred");
            SetIssuePrecept(ideo, faction.def, "MUGB_SlaveMarriage_Acceptable");
            SetIssuePrecept(ideo, faction.def, "Slavery_Acceptable");
            SetIssuePrecept(ideo, faction.def, "Cannibalism_Preferred");
            SetIssuePrecept(ideo, faction.def, "OrganUse_Acceptable");
        }

        // 한국어 의도: 이 이념을 실제로 어느 강도로 덮어쓸지 결정합니다.
        // 바닐라는 조건이 맞으면 이념 하나를 여러 세력이 함께 씁니다. 고블린끼리 공유했다면
        // 가장 과격한 쪽(광신도 > 야만 > 문명)에 맞춥니다. 문명 고블린이 야만 계율을 갖는 편이
        // 계율이 아예 안 붙어 밋밋해지는 것보다 낫고, 최댓값이라 세력 처리 순서와도 무관합니다.
        // 고블린이 아닌 세력이 하나라도 끼어 있으면 남의 이념이므로 건드리지 않습니다.
        private static int ResolveGoblinIdeologyProfile(Faction owner, Ideo ideo)
        {
            if (owner == null || ideo == null || Find.FactionManager == null)
            {
                return -1;
            }

            int resolved = GoblinIdeologyProfile(owner.def);
            if (resolved < 0)
            {
                return -1;
            }

            foreach (Faction sharer in Find.FactionManager.AllFactionsListForReading)
            {
                if (sharer?.ideos?.PrimaryIdeo != ideo)
                {
                    continue;
                }

                int sharerProfile = GoblinIdeologyProfile(sharer.def);
                if (sharerProfile < 0)
                {
                    return -1;
                }

                if (sharerProfile > resolved)
                {
                    resolved = sharerProfile;
                }
            }

            return resolved;
        }

        // 과격한 순서대로 커집니다. ResolveGoblinIdeologyProfile이 최댓값을 고르는 데 이 순서를 씁니다.
        private const int ProfileCivil = 0;
        private const int ProfileSavage = 1;
        private const int ProfileCultist = 2;

        private static int GoblinIdeologyProfile(FactionDef factionDef)
        {
            if (IsCivilGoblinFaction(factionDef))
            {
                return ProfileCivil;
            }

            if (IsSavageGoblinFaction(factionDef))
            {
                return ProfileSavage;
            }

            if (IsCultistGoblinFaction(factionDef))
            {
                return ProfileCultist;
            }

            return -1;
        }

        internal static bool TryRepairClassicIdeologyContamination(out int repairedElements)
        {
            repairedElements = 0;
            if (!ModsConfig.IdeologyActive || Find.IdeoManager?.classicMode != true)
            {
                return true;
            }

            Ideo sharedIdeo = Faction.OfPlayerSilentFail?.ideos?.PrimaryIdeo;
            if (sharedIdeo == null || Find.FactionManager == null)
            {
                return false;
            }

            bool sharedWithGoblinFaction = Find.FactionManager.AllFactionsListForReading.Any(faction =>
                IsGoblinFaction(faction) && faction.ideos?.PrimaryIdeo == sharedIdeo);
            if (!sharedWithGoblinFaction)
            {
                return true;
            }

            HashSet<MemeDef> contaminatedMemes = new HashSet<MemeDef>
            {
                MUGBDefOf.MUGB_ChildrenOfBlinia,
                MUGBDefOf.MUGB_GoblinSupremacy,
                DefDatabase<MemeDef>.GetNamedSilentFail("Cannibal"),
                DefDatabase<MemeDef>.GetNamedSilentFail("Raider"),
                DefDatabase<MemeDef>.GetNamedSilentFail("MaleSupremacy")
            };
            contaminatedMemes.Remove(null);

            HashSet<PreceptDef> memeRequiredPrecepts = contaminatedMemes
                .Where(meme => sharedIdeo.memes.Contains(meme) && meme.requireOne != null)
                .SelectMany(meme => meme.requireOne)
                .Where(group => group != null)
                .SelectMany(group => group)
                .Where(def => def != null && !def.classic)
                .ToHashSet();
            repairedElements += sharedIdeo.memes.RemoveAll(contaminatedMemes.Contains);

            HashSet<PreceptDef> forcedDefs = ForcedGoblinPreceptDefNames
                .Select(DefDatabase<PreceptDef>.GetNamedSilentFail)
                .Where(def => def != null && !def.classic)
                .ToHashSet();
            forcedDefs.UnionWith(memeRequiredPrecepts);
            List<Precept> contaminatedPrecepts = sharedIdeo.PreceptsListForReading
                .Where(precept => precept?.def != null && forcedDefs.Contains(precept.def))
                .ToList();

            foreach (Precept contaminated in contaminatedPrecepts)
            {
                IssueDef issue = contaminated.def.issue;
                sharedIdeo.RemovePrecept(contaminated, true);
                repairedElements++;

                if (issue == null || sharedIdeo.PreceptsListForReading.Any(precept => precept?.def?.issue == issue))
                {
                    continue;
                }

                PreceptDef classicDefault = DefDatabase<PreceptDef>.AllDefsListForReading
                    .Where(def => def.issue == issue && def.classic)
                    .OrderByDescending(def => def.defaultSelectionWeight)
                    .FirstOrDefault();
                if (classicDefault != null)
                {
                    sharedIdeo.AddPrecept(
                        PreceptMaker.MakePrecept(classicDefault),
                        true,
                        Faction.OfPlayerSilentFail?.def,
                        null);
                }
            }

            if (repairedElements > 0)
            {
                sharedIdeo.SortMemesInDisplayOrder();
                sharedIdeo.RecachePrecepts();
            }

            return true;
        }

        private static void EnsureCommonGoblinPrecepts(Ideo ideo, FactionDef factionDef)
        {
            // 한국어 의도: 고블린 세력 이념이 인간 기준의 어색한 금기보다 고블린 로어에 맞는 기본 규율을 갖도록 강제합니다.
            // 버섯/곤충고기는 바닐라에 "신경쓰지 않음" 단계가 없어 MUGB 전용 무효 precept를 사용합니다.
            SetIssuePrecept(ideo, factionDef, "Execution_DontCare");
            SetIssuePrecept(ideo, factionDef, "Blinding_Horrible");
            SetIssuePrecept(ideo, factionDef, "Corpses_DontCare");
            SetIssuePrecept(ideo, factionDef, "MUGB_InsectMeatEating_DontCare");
            SetIssuePrecept(ideo, factionDef, "MUGB_FungusEating_DontCare");
            SetIssuePrecept(ideo, factionDef, "Lovin_FreeApproved");
            SetIssuePrecept(ideo, factionDef, "SpouseCount_Male_Unlimited");
            SetIssuePrecept(ideo, factionDef, "SpouseCount_Female_Unlimited");
        }

        private static void SetIssuePrecept(Ideo ideo, FactionDef factionDef, string preceptDefName)
        {
            PreceptDef targetDef = DefDatabase<PreceptDef>.GetNamedSilentFail(preceptDefName);
            if (ideo == null || targetDef?.issue == null)
            {
                return;
            }

            if (ideo.HasPrecept(targetDef))
            {
                return;
            }

            List<Precept> existing = ideo.PreceptsListForReading
                .Where(precept => precept?.def?.issue == targetDef.issue)
                .ToList();

            foreach (Precept precept in existing)
            {
                ideo.RemovePrecept(precept, true);
            }

            Precept newPrecept = PreceptMaker.MakePrecept(targetDef);
            if (newPrecept == null)
            {
                return;
            }

            ideo.AddPrecept(newPrecept, true, factionDef, null);
            ideo.RecachePrecepts();
        }

        private static void EnsureLowNeutralToPlayer(Faction faction, int targetGoodwill)
        {
            Faction player = Faction.OfPlayer;
            if (player == null || faction == null || faction.def.permanentEnemy)
            {
                return;
            }

            if (faction.HostileTo(player))
            {
                faction.SetRelationDirect(player, FactionRelationKind.Neutral, canSendHostilityLetter: false);
            }

            int current = faction.GoodwillWith(player);
            if (current != targetGoodwill)
            {
                faction.TryAffectGoodwillWith(player, targetGoodwill - current, canSendMessage: false, canSendHostilityLetter: false);
            }
        }

        private static void EnsureHostileToPlayer(Faction faction)
        {
            Faction player = Faction.OfPlayer;
            if (player == null || faction == null || faction.HostileTo(player))
            {
                return;
            }

            bool changedGoodwill = player.TryAffectGoodwillWith(
                faction,
                player.GoodwillToMakeHostile(faction),
                canSendMessage: false,
                canSendHostilityLetter: false);

            if (!changedGoodwill && !faction.HostileTo(player))
            {
                faction.SetRelationDirect(player, FactionRelationKind.Hostile, canSendHostilityLetter: false);
            }
        }

        private static bool DetectGoblinStartScenario()
        {
            try
            {
                return Find.Scenario?.AllParts?.Any(part => part is ScenPart_MUGB_GoblinStartMarker) == true;
            }
            catch (Exception ex)
            {
                Log.Warning("[MUGB] Failed to detect goblin start scenario. Falling back to player pawn scan.\n" + ex);
                return DetectGoblinStartFromPlayerPawns();
            }
        }

        private static bool DetectGoblinStartFromPlayerPawns()
        {
            try
            {
                List<Pawn> pawns = new List<Pawn>();
                foreach (Map map in Find.Maps)
                {
                    pawns.AddRange(map.mapPawns.AllPawnsSpawned.Where(pawn => pawn.Faction == Faction.OfPlayer));
                }

                foreach (Caravan caravan in Find.WorldObjects.Caravans)
                {
                    pawns.AddRange(caravan.PawnsListForReading.Where(pawn => pawn.Faction == Faction.OfPlayer));
                }

                pawns = pawns
                    .Where(pawn => pawn != null && !pawn.Dead && !pawn.InCryptosleep)
                    .Distinct()
                    .ToList();
                return pawns.Count > 0 && pawns.Count(pawn => GoblinUtility.IsGoblin(pawn)) >= pawns.Count;
            }
            catch (Exception ex)
            {
                Log.Warning("[MUGB] Failed to detect goblin start from player pawns.\n" + ex);
                return false;
            }
        }

        private static void EnsureLeader(Faction faction)
        {
            if (faction == null || faction.leader != null || faction.def == null || !faction.def.humanlikeFaction)
            {
                return;
            }

            if (!TryGenerateLeader(faction) && !TryGenerateFallbackLeader(faction))
            {
                Log.Warning("[MUGB] Failed to repair a goblin faction leader for " + faction.Name + ".");
            }
        }

        private static bool TryGenerateLeader(Faction faction)
        {
            try
            {
                faction.TryGenerateNewLeader();
                return faction.leader != null;
            }
            catch (Exception ex)
            {
                Log.Warning("[MUGB] Failed to generate a goblin faction leader.\n" + ex);
                return false;
            }
        }

        private static bool TryGenerateFallbackLeader(Faction faction)
        {
            try
            {
                PawnKindDef kindDef = faction.def.fixedLeaderKinds?.FirstOrDefault()
                    ?? faction.def.basicMemberKind
                    ?? MUGBDefOf.MUGB_HobgoblinBareBrawler
                    ?? MUGBDefOf.MUGB_GoblinBareBrawler
                    ?? PawnKindDefOf.Colonist;

                PawnGenerationRequest request = new PawnGenerationRequest(
                    kindDef,
                    faction,
                    PawnGenerationContext.NonPlayer,
                    forceGenerateNewPawn: true,
                    canGeneratePawnRelations: false,
                    mustBeCapableOfViolence: false,
                    colonistRelationChanceFactor: 0f,
                    forceNoIdeo: !ModsConfig.IdeologyActive,
                    developmentalStages: DevelopmentalStage.Adult);

                Pawn leader = PawnGenerator.GeneratePawn(request);
                if (leader == null)
                {
                    return false;
                }

                if (leader.Faction != faction)
                {
                    leader.SetFaction(faction);
                }

                faction.leader = leader;
                Find.WorldPawns.PassToWorld(leader, PawnDiscardDecideMode.KeepForever);
                Log.Message("[MUGB] Repaired missing goblin faction leader for " + faction.Name + ".");
                return faction.leader != null;
            }
            catch (Exception ex)
            {
                Log.Warning("[MUGB] Fallback goblin faction leader generation failed.\n" + ex);
                return false;
            }
        }
    }

    public class ScenPart_MUGB_GoblinStartMarker : ScenPart
    {
        public override string Summary(Scenario scen)
        {
            return "MUGB goblin start marker";
        }
    }

    [HarmonyPatch(typeof(FactionGenerator), "NewGeneratedFaction", typeof(PlanetLayer), typeof(FactionGeneratorParms))]
    public static class FactionGenerator_NewGeneratedFaction_MUGBGoblinLocalizationPatch
    {
        public static void Postfix(ref Faction __result)
        {
            if (__result == null)
            {
                return;
            }

            // Korean source intent: 바닐라 월드 생성은 FactionDef.factionNameMaker를 직접 써서 DefInjected 번역을 거치지 않는다.
            // 한국어 환경에서는 생성 직후 고블린 세력명을 전용 한국어 이름풀로 다시 뽑는다.
            MGBFactionInjectionComponent.TryApplyLocalizedGoblinFactionName(__result, replaceExistingEnglish: true);
            MGBFactionInjectionComponent.EnsureGoblinFactionIconUsesNeutralTint(__result);
            MGBFactionInjectionComponent.ApplyNewGameGoblinFactionRelations(__result);
        }
    }

    /// <summary>
    /// 한국어 의도: 세력 관계 목록을 Faction.RelationWith를 거치지 않고 직접 다룹니다.
    ///
    /// Rim War가 Faction.RelationWith에 프리픽스를 걸어 두는데, 관계가 아직 없으면 자기 쪽
    /// 헬퍼를 부르고 그 헬퍼는 관계를 목록에 넣기 전에 CheckKindThresholds를 돌립니다.
    /// CheckKindThresholds -> GoodwillWith -> RelationWith 로 되돌아와도 관계는 여전히
    /// 없으므로 같은 경로가 무한 반복되어 스택 오버플로로 게임이 죽습니다.
    ///
    /// 그래서 새로 만든 세력을 다루기 전에 여기서 관계를 먼저 채워 둡니다. 조회 자체를
    /// 하지 않으므로 그 함정이 열리지 않고, Rim War가 없어도 동작이 달라지지 않습니다.
    /// (관계가 이미 있으면 아무것도 바꾸지 않습니다.)
    /// </summary>
    public static class MUGBFactionRelationSafety
    {
        private static readonly FieldInfo RelationsField = AccessTools.Field(typeof(Faction), "relations");

        public static bool Available => RelationsField != null;

        /// <summary>
        /// 양방향 관계를 만들거나 갱신합니다.
        /// 호감도는 관계 종류와 같은 방향으로 넣어, 나중에 CheckKindThresholds가 돌아도 뒤집히지 않게 합니다.
        /// </summary>
        public static void SetPair(Faction a, Faction b, FactionRelationKind kind, int goodwill)
        {
            WriteSide(a, b, kind, goodwill);
            WriteSide(b, a, kind, goodwill);
        }

        /// <summary>
        /// 구형 세이브처럼 한쪽 관계가 빠진 경우에만 보충합니다. 이미 존재하는 적대/중립 상태는 덮어쓰지 않습니다.
        /// </summary>
        public static void EnsurePair(Faction a, Faction b, FactionRelationKind defaultKind, int defaultGoodwill)
        {
            if (a == null || b == null)
            {
                return;
            }

            FactionRelation relationA = FindRelation(a, b);
            FactionRelation relationB = FindRelation(b, a);
            FactionRelation existing = relationA ?? relationB;
            FactionRelationKind kind = existing?.kind ?? defaultKind;
            int goodwill = existing?.baseGoodwill ?? defaultGoodwill;

            if (relationA == null)
            {
                WriteSide(a, b, kind, goodwill);
            }
            if (relationB == null)
            {
                WriteSide(b, a, kind, goodwill);
            }
        }

        private static FactionRelation FindRelation(Faction from, Faction to)
        {
            if (!(RelationsField.GetValue(from) is List<FactionRelation> relations))
            {
                return null;
            }

            for (int i = 0; i < relations.Count; i++)
            {
                if (relations[i]?.other == to)
                {
                    return relations[i];
                }
            }

            return null;
        }

        private static void WriteSide(Faction from, Faction to, FactionRelationKind kind, int goodwill)
        {
            if (from == null || to == null || !(RelationsField.GetValue(from) is List<FactionRelation> relations))
            {
                return;
            }

            FactionRelation relation = FindRelation(from, to);
            if (relation == null)
            {
                relation = new FactionRelation { other = to };
                relations.Add(relation);
            }

            relation.kind = kind;
            relation.baseGoodwill = goodwill;
        }
    }
}
