using System;
using System.Collections.Generic;
using System.Linq;

namespace BlackWhale.Shared
{
    public static class StockRules
    {
        public const long InitialAssets = 100000000;
        public const int Turns = 6, Supply = 20, Slots = 30, PersonalLimit = 10;
        public const int BankSupply = 120, DraftSeconds = 7, DraftRounds = 2, SharesPerPick = 15, DaySeconds = 2, FinalDayPauseSeconds = 2, InvestmentSeconds = 30 * DaySeconds + FinalDayPauseSeconds;
        // ProcessedDay is the latest revealed close; highlight that day so the yellow band and its bar appear together.
        public static int? CurrentDay(PublicState state, PortfolioState portfolio) => state?.stockSystem == true
            && state.phase == Protocol.Investment && portfolio != null && portfolio.processedDay > 0
            ? Math.Min(30, portfolio.processedDay) : (int?)null;
        public const string AugmentPhase = "AUGMENT_SELECTION";
        /// <summary>증강 선택이 나오는 턴: 교환 턴(기본 5턴)만 빼고 매 턴. 증강은 고른 그 턴에만 적용되고, 교환 턴에는 증강이 없다.</summary>
        public static bool IsAugmentTurn(int turn) => turn >= 1 && !SwapRules.IsSwapTurn(turn);
        public const string Position = "SET_STOCK_POSITION";
        public const string Trade = "DRAFT_SHARES", Pass = "PASS_DRAFT", Choose = "CHOOSE_AUGMENT", Priority = "USE_DRAFT_PRIORITY";
        public const string Reroll = "REROLL_AUGMENT";
        public const string RiskCategory = "(위험)", LongTermCategory = "(장기)", DiversifyCategory = "(분산)", ItemCategory = "(아이템)", AttackCategory = "(공격)";
        public static readonly string[] Augments = { "MAJOR_SHAREHOLDER", "DIVERSIFY", "LONG_TERM", "HIDDEN_LOSS_CONTROL", "STEADY_BUY", "HOLD_TO_END", "DOWNTURN_EXPLORER", LeverageRules.Id };
        private static readonly Dictionary<string, string> _nameOverrides = new Dictionary<string, string>();
        private static readonly Dictionary<string, string> _descOverrides = new Dictionary<string, string>();
        private static readonly Dictionary<string, string> _catOverrides = new Dictionary<string, string>();
        public static void SetNameOverride(string id, string v) => _nameOverrides[id] = v;
        public static void SetDescriptionOverride(string id, string v) => _descOverrides[id] = v;
        public static void SetCategoryOverride(string id, string v) => _catOverrides[id] = v;
        public static void ClearOverrides(string id) { _nameOverrides.Remove(id); _descOverrides.Remove(id); _catOverrides.Remove(id); }

        public const int DiversifyMinCompanies = 3, DiversifyMinShares = 3, DiversifyTargetDays = 8;
        public const int MajorExcessMultiplier = 4;
        public const int LongTermMaxCompanies = 2;
        public const int SteadyBuyMaxCompanies = 2, SteadyBuyMinDays = 3, SteadyBuyMinHeldDays = 15;
        public const int HoldToEndMaxCompanies = 1, HoldToEndMinHeldDays = 20;
        public const int DownturnShareLimit = 10, DownturnMultiplierPct = 250, DownturnLiquidationBps = -5000;
        public static int DiversifyBonusPercent(int days) => days >= DiversifyTargetDays ? 50 : 0;
        public static bool CanShort(string[] augments, string company)
            => !string.IsNullOrEmpty(company) && augments != null && Array.IndexOf(augments, "DOWNTURN_EXPLORER") >= 0;

        public static string Category(string id)
        {
            if (id != null && _catOverrides.TryGetValue(id, out var ov)) return ov;
            switch (id)
            {
                case "MAJOR_SHAREHOLDER": case "BIO_RESEARCH": case "SPACE_PIONEER": case "CONCENTRATION": case LeverageRules.Id: return RiskCategory;
                case "LONG_TERM": case "STEADY_BUY": case "HOLD_TO_END": return LongTermCategory;
                case "DIVERSIFY": case "HIDDEN_LOSS_CONTROL": case "DOWNTURN_EXPLORER": case "ANALYST": case "CASH_INTEREST": return DiversifyCategory;
                default: return "";
            }
        }
        public static int ShareLimit(string[] augments, string company)
        {
            if (augments?.Contains("MAJOR_SHAREHOLDER") == true) return 15;
            if (augments?.Contains("DOWNTURN_EXPLORER") == true) return DownturnShareLimit;
            if (company == "BIO" && augments?.Contains("BIO_RESEARCH") == true || company == "SPACE" && augments?.Contains("SPACE_PIONEER") == true) return 15;
            return augments?.Contains("CONCENTRATION") == true ? 12 : PersonalLimit;
        }
        public static string Name(string id)
        {
            if (id != null && _nameOverrides.TryGetValue(id, out var ov)) return ov;
            switch (id)
            {
                case "ANALYST": return "내부 분석가";
                case "MAJOR_SHAREHOLDER": return "대주주";
                case "BIO_RESEARCH": return "바이오 연구원";
                case "SPACE_PIONEER": return "우주 개척자";
                case "CASH_INTEREST": return "복리의 마법";
                case "DIVERSIFY": return "위험 분산";
                case "LONG_TERM": return "장기 투자의 힘";
                case "HIDDEN_LOSS_CONTROL": return "HIDDEN 손실 제어";
                case "CONCENTRATION": return "집중 투자자";
                case "STEADY_BUY": return "분할 매수";
                case "HOLD_TO_END": return "끝까지 보유";
                case "DOWNTURN_EXPLORER": return "하락장 탐색기";
                case LeverageRules.Id: return "풀베팅 (위험)";
                default: return id ?? "";
            }
        }
        public static string Description(string id)
        {
            if (id != null && _descOverrides.TryGetValue(id, out var ov)) return ov;
            switch (id)
            {
                case "PRIORITY": return "게임당 1회, 아직 시작하지 않은 내 차례를 한 자리 앞당깁니다.";
                case "FLEXIBLE": return "여러 기업 동시 주문은 기본 규칙으로 통합되었습니다. 이 증강은 새 후보로 등장하지 않습니다.";
                case "OPPORTUNITY": return "유효 매수가 잔여 물량 부족으로 실패하면 턴당 1회, 다음 정보 구매에 쓸 2일 할인권을 받습니다.";
                case "TREND": return "직전 턴 마지막 3일 연속 상승 기업의 이번 턴 1~3일 정보를 추가 확인합니다.";
                case "ANALYST": return "매 턴 정보 코인을 2개 더 받습니다. 선택한 턴부터 적용됩니다.";
                case "CASH_INTEREST": return "BANK 예금액에 예금 하루당 0.5%의 추가 이자를 받습니다. 30일 예금 시 최대 15%입니다.";
                case "MAJOR_SHAREHOLDER": return "기업당 최대 15주까지 보유할 수 있습니다.\n10주를 넘긴 초과분(11~15주) 수익률 4배 (15주 시 총 2배)";
                case "BIO_RESEARCH": return "BIO 주식을 최대 15주까지 보유할 수 있습니다.";
                case "SPACE_PIONEER": return "SPACE 주식을 최대 15주까지 보유할 수 있습니다.";
                case "DOWNTURN_EXPLORER": return "하락에 투자하는 매도 전용 모드입니다. (기업당 최대 10주)\n수익·손실 2.5배 · 투자금 손실이 -50% 이상이면 강제 종료됩니다.";
                case "DIVERSIFY": return "모든 기업 손실이 항상 40% 줄어듭니다.\n3개 이상 기업을 각 3주씩 8일 함께 보유하면 수익률 1.5배.";
                case "LONG_TERM": return "한 기업을 연속 10일 이상 보유하면 수익률이 2배가 됩니다.\n(턴당 최대 2개 기업 적용)";
                case "HIDDEN_LOSS_CONTROL": return "26~30일 히든 구간의 손실은 절반(0.5배), 수익은 2배가 됩니다.\n(모든 기업 적용)";
                case "CONCENTRATION": return "모든 기업의 개인 보유 한도를 12주로 높입니다.";
                case "STEADY_BUY": return "서로 다른 날 3번 이상 나눠 사고 15일 이상 보유하면 수익률 3배.\n(턴당 최대 2개 기업 적용)";
                case "HOLD_TO_END": return "20일 이상 보유하고 마지막 날(30일)까지 팔지 않으면 수익률 4배.\n(1개 기업 한정 적용)";
                case LeverageRules.Id: return "원하는 1개 기업에 1회, 수익·손실 4배를 겁니다.\n투자금 손실이 -60% 이상이면 그 기업 투자가 강제 종료됩니다.";
                default: return "";
            }
        }
    }
    [Serializable] public sealed class ShareOrder { public string companyId; public int targetShares; }
    [Serializable] public struct StockFill { public string playerId; public int day, quantity; }
    [Serializable] public sealed class ShareOwner { public string playerId; public int shares, reserved; }
    [Serializable] public sealed class CompanyShareState
    {
        public string companyId;
        public int totalShares = StockRules.Supply;
        public ShareOwner[] owners;
        public StockFill[] fills;
    }
    [Serializable] public sealed class PortfolioHolding
    {
        public string companyId;
        public int shares, activeShares, consecutiveTurns;
        public int buyDays, heldDays, totalHeldDays, shortReturnBps;
        public bool steadyBuyReady, holdToEndReady, longTermReady, majorShareholderReady, majorShareholderBanked, soldInTurn, shortLiquidated;
        public long estimatedAugmentBonus;
        public int liveReturnBps;
        public long liveProfit;
        /// <summary>평단가: 지금 들고 있는 주식의 평균 매수가(0일 대비 bps, 차트 세로축과 같은 단위). 매수가 = 산 날 봉의 종가.
        /// entryDay = 그중 가장 먼저 산 날(1~30). 0이면 아직 체결이 확정된 주식이 없어 평단가가 없다.</summary>
        public int averageEntryBps, entryDay;
    }
    [Serializable] public sealed class StockInsight { public string companyId, message; public int probabilityBps; }
    [Serializable] public sealed class PortfolioState
    {
        public int processedDay;
        public int capacity = StockRules.Slots, usedSlots, informationDiscount;
        public int draftSharesRemaining = StockRules.SharesPerPick;
        public PortfolioHolding[] holdings;
        public string[] augments, candidates;
        public bool[] candidateRerolled;
        /// <summary>다시 뽑기로 새로 나올 증강 후보가 하나도 없음. 이미 고른 증강은 다시 안 나오므로 뒤 턴일수록 후보가 줄어든다.</summary>
        public bool augmentRerollsExhausted;
        public int downturnEntries, diversifyDays;
        public bool augmentChosen, priorityUsed;
        public string concentrationCompany;
        public long realizedAugmentBonus;
        public StockInsight[] insights;
        /// <summary>[실험] 풀베팅: 레버리지를 쓴 턴(0 = 아직 안 씀), 보유 중 누적 사용 횟수, 건 기업, 건 다음 날부터의 누적 수익률(4배 적용), 강제 청산 여부.</summary>
        public int leverageTurn, leverageUses, leverageStartDay, leverageReturnBps;
        public string leverageCompany;
        public bool leverageLiquidated;
        public int CashSlots => capacity - usedSlots;
        public int AvailableToBuy(CompanyShareState market)
        {
            if (market == null || StockRules.CanShort(augments, market.companyId)) return 0;
            int signed = holdings?.FirstOrDefault(h => h.companyId == market.companyId)?.activeShares ?? 0;
            if (signed < 0) return 0;
            int supply = market.totalShares - (market.owners?.Sum(o => Math.Abs(o.shares)) ?? 0);
            return Math.Max(0, Math.Min(CashSlots, Math.Min(LimitFor(market.companyId) - signed, supply)));
        }
        public int AvailableToShort(CompanyShareState market)
        {
            if (market == null || !StockRules.CanShort(augments, market.companyId)) return 0;
            var holding = holdings?.FirstOrDefault(h => h.companyId == market.companyId);
            if (holding != null && holding.shortLiquidated) return 0;
            int signed = holding?.activeShares ?? 0;
            if (signed > 0) return 0;
            int mine = -signed;
            int supply = market.totalShares - (market.owners?.Sum(o => Math.Abs(o.shares)) ?? 0);
            return Math.Max(0, Math.Min(CashSlots, Math.Min(LimitFor(market.companyId) - mine, supply)));
        }
        public int LimitFor(string company) => StockRules.ShareLimit(augments, company);
    }
    public interface IStockMarketSystem
    {
        bool StockEnabled { get; }
        CompanyShareState[] GetShareMarket();
        LiveAssetRow[] GetLiveAssets();
        PortfolioState GetPortfolio(string playerId);
        void BeginDraftPick(string playerId);
        RuleResult TradeShares(RequestContext context, ShareOrder[] orders);
        void BeginAugmentSelection();
        RuleResult ChooseAugment(RequestContext context, string id, string company);
        RuleResult RerollAugment(RequestContext context, string id);
        bool AllAugmentsChosen { get; }
        void CompleteAugmentSelection();
        RuleResult ConsumePriority(string playerId);
        int ProcessedDay { get; }
        int ShortLiquidatedThisTurn { get; }
        void BeginLiveTrading();
        RuleResult SetPosition(RequestContext context, ShareOrder order);
        void SimulateDay();
        void LockPortfolios();
        int InformationDiscount(string playerId);
        void ConsumeInformationDiscount(string playerId, int days);
        VisibleInformationWindow[] AnalysisWindows(string playerId);
    }
}
